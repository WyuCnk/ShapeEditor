using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Collections;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Engine;
using ShapeEditor.Core.Enums;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Research.Sets;
using System.Diagnostics;

namespace ShapeEditor.Core.Search;

/// <summary>
/// 不可交换图形搜索器。
/// 
/// 这是旧项目 StrictLegacySearcherMemorySafe 的新版合并版。
/// 
/// 合并内容：
/// - StrictLegacySearcherMemorySafe 主流程
/// - ConservativeCornerSearcher
/// - SingleLayerPieceFactory
/// 
/// 设计原则：
/// - 搜索算法集中在一个类里，不再拆成过多小服务。
/// - 热路径尽量使用 ulong。
/// - Core 不负责文件 IO，只返回集合。
/// - App / Tools 负责 raw bin 写入、排序、summary。
/// </summary>
public sealed class UnswappableShapeSearcher
{
    private readonly ShapeEngine _engine;
    private readonly SearchOptions _options;
    private readonly CancellationToken _cancellationToken;
    private readonly bool _canCancel;

    private readonly ULongHashSet? _shapes;
    private readonly HierarchicalBitset? _shapesBitset;
    private readonly ShapeOrderLog? _shapeOrderLog;
    private readonly bool _useBitset;
    private readonly int _parallelism;
    private readonly long _maxShapes;
    private bool _stoppedByLimit;

    /*
     * 并行提交阶段仍可能补半边：纯计算在后台线程跑，状态写入（含 _halves）
     * 全部回到主线程串行执行，因此不需要额外的并发容器。
     */

    private readonly List<ulong> _halves = [];
    private readonly ULongLongMap _halvesIdx;
    private readonly ULongHashSet _quarters;
    private readonly ULongQueue _queue;
    private readonly List<ulong> _singleLayerShapes;
    private readonly ULongHashSet _temp;

    /*
     * 两半组合去重：
     * - 同一个 canonical 组合值可能在不同 half 批次里被反复处理；
     * - ProcessShape 对同一 value 是幂等的（quarter / half / 入队都是「已存在则无变化」），
     *   唯一的副作用是遍历计数，所以重复时只补计数、跳过重活；
     * - 缓存容量有上限，超过后自动关闭，避免 4q5l 这类大配置多占内存。
     */
    private ULongHashSet? _processedCombined;
    private readonly int _processedCombinedLimit;

    /*
     * Enqueue 路径的「已确认可交换」正缓存。
     *
     * 只缓存 Combinable == true：
     * - true 一旦成立就不会再变（_halvesIdx 只增不减），可以永久复用；
     * - false 不缓存，避免 half 增长后缓存过期。
     * 键值直接存原始 value，槽位冲突只会导致 miss，不会误判。
     */
    private readonly ulong[]? _combinableCache;
    private readonly int _combinableCacheShift;

    private int _nextHalf;
    private long _count;
    private long _nextLogCount;
    private DateTime _begin;
    private int _cancelCheckCounter;

    /*
     * 诊断开关与计数器。
     *
     * 全部只在 CollectDiagnostics = true 且串行时写入；
     * 关闭时热路径只多一个「未命中」分支，不改变任何搜索决策与输出顺序。
     */
    private readonly bool _collectDiagnostics;

    /// <summary>
    /// 热路径计数是否开启：并行模式下关闭内部调用计数，避免原子操作拖慢热路径。
    /// </summary>
    private readonly bool _diagEnabled;

    private long _tickCornerSearch;
    private long _tickHalfPrecompute;
    private long _tickHalfCombinationLoop;
    private long _tickQueueDrainLoop;

    private long _diagHalfPairCandidates;
    private long _diagProcessShapeCalls;
    private long _diagProcessShapeFromHalfLoop;
    private long _diagProcessShapeFromQueue;
    private long _diagEnqueueCalls;
    private long _diagCombinableCalls;
    private long _diagCanonicalizeCalls;
    private long _diagCutCalls;
    private long _diagPinCalls;
    private long _diagCrystallizeCalls;
    private long _diagStackCalls;
    private long _diagQueueDequeues;
    private long _diagStackSameValue;
    private long _diagDedupHits;
    private long _diagCombinableCacheHits;
    private long _diagCombinableCacheMisses;
    private bool _diagDedupSaturated;

    private long _maxQueueCount;
    private long _maxTempCount;
    private long _maxHalvesCount;
    private long _maxShapesCount;

    /*
     * 抽样计时（仅诊断用）：
     * 每 128 次 ProcessShape 采一次，每 64 个两半组合采样一次；
     * 用样本均值外推总耗时，用来定位热点。
     */
    private long _diagProcessShapeSamples;
    private long _diagHalfPairSamples;
    private long _tickDiagRotateCount;
    private long _tickDiagQuarters;
    private long _tickDiagCuts;
    private long _tickDiagStack;
    private long _tickDiagPin;
    private long _tickDiagCrystal;
    private long _tickDiagEnqueue;
    private long _tickDiagHalfCombinable;
    private long _tickDiagHalfCanonical;
    private bool _diagSamplingProcess;

    public UnswappableShapeSearcher(
        ShapeEngine engine,
        SearchOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        _engine = engine;
        _options = options ?? new SearchOptions();
        _cancellationToken = cancellationToken;
        _canCancel = cancellationToken.CanBeCanceled;
        _collectDiagnostics = _options.CollectDiagnostics;

        _parallelism = Math.Max(1, _options.Parallelism);
        _maxShapes = _options.MaxShapes > 0 ? _options.MaxShapes : 0;

        /*
         * 并行必须用位集：ULongHashSet 不是线程安全的。
         * UseBitset 打开时按 Part * Layer * 2 得到键空间：
         * 4q4l=32bit、4q5l=40bit、4q6l=48bit、4q8l=64bit。
         */
        _useBitset = _options.UseBitset || _parallelism > 1;

        if (_parallelism > 1 && engine.Config.Part != 4)
        {
            throw new NotSupportedException(
                "并行搜索目前只支持 Part == 4（半边在预计算阶段已闭合）。");
        }

        if (_useBitset)
        {
            int keyBits = engine.Config.Part * engine.Config.Layer * 2;

            _shapesBitset = new HierarchicalBitset(
                keyBits,
                _options.BitsetBitsPerLevel,
                stateBits: 2);

            _shapeOrderLog = new ShapeOrderLog(
                _options.BitsetOrderLogCapacity,
                keyBits);
        }

        _diagEnabled = _collectDiagnostics && _parallelism <= 1;

        _nextLogCount = _options.PerLogCount > 0
            ? _options.PerLogCount
            : long.MaxValue;

        _singleLayerShapes = CreateTopLayerPieces();

        if (!_useBitset)
            _shapes = new ULongHashSet(_options.ShapeSetInitialCapacity);

        _halvesIdx = new ULongLongMap(_options.HalfIndexInitialCapacity);
        _quarters = new ULongHashSet(_options.QuarterSetInitialCapacity);
        _queue = new ULongQueue(_options.QueueInitialCapacity);
        _temp = new ULongHashSet(_options.TempInitialCapacity);

        /*
         * 只对 Part == 4 开启组合去重：
         * 该配置下「两半组合值一定可交换」的推导成立（见 Combinable 的注释），
         * 重复处理因此严格幂等。其它 Part 保持原行为。
         */
        _processedCombinedLimit = _engine.Config.Part == 4
            ? _options.CombinedDedupCapacity
            : 0;

        if (_parallelism > 1 && _processedCombinedLimit > 0)
        {
            throw new NotSupportedException(
                "并行搜索不支持 CombinedDedupCapacity（会改变遍历计数），请关闭该选项。");
        }

        if (_processedCombinedLimit > 0)
        {
            _processedCombined = new ULongHashSet(
                Math.Min(_processedCombinedLimit, 1_000_000));
        }

        int combinableCacheBits = Math.Clamp(_options.CombinableCacheBits, 0, 24);

        if (combinableCacheBits > 0)
        {
            _combinableCache = new ulong[1 << combinableCacheBits];
            _combinableCacheShift = 64 - combinableCacheBits;
        }
    }

    /// <summary>
    /// 执行搜索。
    /// 
    /// 返回结果集合和统计信息。
    /// 文件写入由 App / Tools 层处理。
    /// </summary>
    public SearchResult Run()
    {
        _begin = DateTime.Now;

        long runStartTicks = Stopwatch.GetTimestamp();

        if (_canCancel)
            _cancellationToken.ThrowIfCancellationRequested();

        ReportProgress(
            SearchPhase.CornerSearch,
            traversed: 0,
            cornerCount: 0,
            halfCount: 0,
            shapeCount: 0,
            queueCount: 0);

        InitializeCornersAndHalves();

        Log($"{DateTime.Now}: 预计算得到{_halves.Count}个半边");

        _maxHalvesCount = _halves.Count;

        ReportProgress(
            SearchPhase.ShapeSearch,
            _count,
            _quarters.Count,
            _halves.Count,
            (int)ShapesCount,
            _queue.Count);

        Span<ulong> variants = stackalloc ulong[2];

        if (_parallelism > 1)
            RunParallelMainLoop();
        else
            RunSerialMainLoop(variants);

        _queue.Clear();

        if (_stoppedByLimit)
        {
            Log(
                $"{DateTime.Now}: 已达到 MaxShapes={_maxShapes:N0} 的采样上限，提前停止；" +
                "结果集合不完整，仅用于内存/速度评估。");
        }

        DateTime end = DateTime.Now;

        ReportProgress(
            SearchPhase.Completed,
            _count,
            _quarters.Count,
            _halves.Count,
            (int)ShapesCount,
            _queue.Count);

        Log($"{DateTime.Now}: 搜索完成！");
        Log($"遍历图形数量：{_count}");
        Log($"半边数量：{_halves.Count}");
        Log($"半边不稳定图形数量：{ShapesCount}");
        Log($"角数量：{_quarters.Count}");

        Log(
            $"结构估算内存：_shapes={FormatBytes(ShapesEstimatedMemoryBytes())}, " +
            $"_quarters={FormatBytes(_quarters.EstimatedMemoryBytes())}, " +
            $"_queue={FormatBytes(_queue.EstimatedMemoryBytes())}, " +
            $"_halvesIdx={FormatBytes(_halvesIdx.EstimatedMemoryBytes())}, " +
            $"_temp={FormatBytes(_temp.EstimatedMemoryBytes())}");

        return new SearchResult
        {
            Corners = ShapeSet.FromOwnedHashSet(_quarters),
            Halves = ShapeSet.FromOrderedValues(_halves, isSorted: false),
            UnswappableShapes = BuildUnswappableShapeSet(),
            Statistics = new SearchStatistics
            {
                TraversedCount = _count,
                CornerCount = _quarters.Count,
                HalfCount = _halves.Count,
                UnswappableShapeCount = (int)ShapesCount,
                Elapsed = end - _begin
            },
            Diagnostics = _collectDiagnostics
                ? BuildDiagnostics(runStartTicks)
                : null
        };
    }

    /// <summary>
    /// 串行主循环：原有实现，逐字节保持不变（只把 _shapes 访问换成 helper）。
    /// </summary>
    private void RunSerialMainLoop(Span<ulong> variants)
    {
        while (_queue.Count > 0 || _nextHalf < _halves.Count)
        {
            if (_canCancel)
                _cancellationToken.ThrowIfCancellationRequested();

            if (_maxShapes > 0 && ShapesCount >= _maxShapes)
            {
                _stoppedByLimit = true;
                break;
            }

            long iterationStart = _diagEnabled ? Stopwatch.GetTimestamp() : 0;

            if (_nextHalf < _halves.Count)
            {
                ulong half = _halves[_nextHalf];
                int variantCount = ShapeValueOps.GetEquivalentHalfVariantsRotated(
                    half,
                    _engine.Config,
                    _engine.Masks,
                    variants);

                _temp.Clear();

                /*
                 * 若 variants 全部落在「高半边」，则 angle = 0 的分解一定是
                 * (other 的 index, 当前 half 的 index)：
                 * - 左半 = combined & MaskCut = other；
                 * - 右半 = rotate(combined, Part/2) & MaskCut = 当前 half（或其翻转）。
                 * 其中右半的下标恰好等于 _nextHalf，永远不满足「两边都 < lastHalf」。
                 * 所以这个分支可以跳过 angle 0，结果完全不变。
                 */
                ulong cutMask = _engine.Masks.MaskCut;
                ulong variantBits = variants[0] | (variantCount > 1 ? variants[1] : 0UL);
                int startAngle = (variantBits & cutMask) == 0 ? 1 : 0;

                for (int i = 0; i <= _nextHalf; i++)
                {
                    ulong other = _halves[i];

                    for (int vi = 0; vi < variantCount; vi++)
                    {
                        ulong combinedValue = variants[vi] | other;

                        if (_diagEnabled)
                            _diagHalfPairCandidates++;

                        bool samplePair = _diagEnabled
                            && (_diagHalfPairCandidates & 0x3F) == 0;

                        long pairStart = samplePair ? Stopwatch.GetTimestamp() : 0;

                        bool combinable = Combinable(combinedValue, _nextHalf, startAngle);

                        if (samplePair)
                        {
                            _tickDiagHalfCombinable += Stopwatch.GetTimestamp() - pairStart;
                            _diagHalfPairSamples++;
                        }

                        if (combinable)
                            continue;

                        long canonicalStart = samplePair ? Stopwatch.GetTimestamp() : 0;

                        ulong eq = ShapeValueOps.EquivalentShapeValue(
                            combinedValue,
                            _engine.Config,
                            _engine.Masks);

                        if (samplePair)
                            _tickDiagHalfCanonical += Stopwatch.GetTimestamp() - canonicalStart;

                        if (_diagEnabled)
                            _diagCanonicalizeCalls++;

                        if (_temp.Add(eq))
                        {
                            if (ShapesTryClearQueued(eq))
                            {
                                ShapesRemove(eq);
                                ProcessShape(eq, fromHalfLoop: true);
                            }
                            else if (!ShapesRemove(eq))
                            {
                                ProcessShape(eq, fromHalfLoop: true);
                            }
                        }
                    }
                }

                _nextHalf++;

                if (_diagEnabled)
                {
                    _tickHalfCombinationLoop += Stopwatch.GetTimestamp() - iterationStart;

                    if (_temp.Count > _maxTempCount)
                        _maxTempCount = _temp.Count;
                }
            }
            else
            {
                ulong value = _queue.Dequeue();

                if (_diagEnabled)
                    _diagQueueDequeues++;

                if (ShapesTryClearQueued(value))
                {
                    ProcessShape(value, fromHalfLoop: false);
                }

                if (_diagEnabled)
                    _tickQueueDrainLoop += Stopwatch.GetTimestamp() - iterationStart;
            }

            if (_diagEnabled)
            {
                if (_queue.Count > _maxQueueCount)
                    _maxQueueCount = _queue.Count;

                if (_halves.Count > _maxHalvesCount)
                    _maxHalvesCount = _halves.Count;

                if (ShapesCount > _maxShapesCount)
                    _maxShapesCount = ShapesCount;
            }
        }
    }

    /// <summary>
    /// 汇总诊断信息。只在 CollectDiagnostics 打开时调用。
    /// </summary>
    private SearchDiagnostics BuildDiagnostics(long runStartTicks)
    {
        long runEndTicks = Stopwatch.GetTimestamp();

        /*
         * 抽样计时外推：
         * 样本均值 = ticks / 样本数，再乘以真实总调用次数。
         */
        double processScale = _diagProcessShapeSamples > 0
            ? (double)_diagProcessShapeCalls / _diagProcessShapeSamples
            : 0;

        double halfScale = _diagHalfPairSamples > 0
            ? (double)_diagHalfPairCandidates / _diagHalfPairSamples
            : 0;

        double frequency = Stopwatch.Frequency;

        static double ToSeconds(long ticks, double scale, double frequency)
        {
            return ticks <= 0 ? 0 : ticks * scale / frequency;
        }

        var subStageValues = new (string Name, double Seconds)[]
        {
            ("ProcessShape:旋转 + 等价计数", ToSeconds(_tickDiagRotateCount, processScale, frequency)),
            ("ProcessShape:quarter 收集", ToSeconds(_tickDiagQuarters, processScale, frequency)),
            ("ProcessShape:Cut ×4", ToSeconds(_tickDiagCuts, processScale, frequency)),
            ("ProcessShape:QuickStack 循环", ToSeconds(_tickDiagStack, processScale, frequency)),
            ("ProcessShape:Pin", ToSeconds(_tickDiagPin, processScale, frequency)),
            ("ProcessShape:Crystallize", ToSeconds(_tickDiagCrystal, processScale, frequency)),
            ("ProcessShape:Enqueue", ToSeconds(_tickDiagEnqueue, processScale, frequency)),
            ("两半组合:Combinable(angle 0+)", ToSeconds(_tickDiagHalfCombinable, halfScale, frequency)),
            ("两半组合:canonical 化", ToSeconds(_tickDiagHalfCanonical, halfScale, frequency)),
        };

        double subStageTotal = subStageValues.Sum(item => item.Seconds);

        return new SearchDiagnostics
        {
            CornerSearch = TicksToTimeSpan(_tickCornerSearch),
            HalfPrecompute = TicksToTimeSpan(_tickHalfPrecompute),
            HalfCombinationLoop = TicksToTimeSpan(_tickHalfCombinationLoop),
            QueueDrainLoop = TicksToTimeSpan(_tickQueueDrainLoop),
            TotalSearch = TicksToTimeSpan(runEndTicks - runStartTicks),

            HalfPairCandidates = _diagHalfPairCandidates,
            ProcessShapeCalls = _diagProcessShapeCalls,
            ProcessShapeFromHalfLoop = _diagProcessShapeFromHalfLoop,
            ProcessShapeFromQueue = _diagProcessShapeFromQueue,
            EnqueueCalls = _diagEnqueueCalls,
            CombinableCalls = _diagCombinableCalls,
            CanonicalizeCalls = _diagCanonicalizeCalls,
            CutCalls = _diagCutCalls,
            PinCalls = _diagPinCalls,
            CrystallizeCalls = _diagCrystallizeCalls,
            StackCalls = _diagStackCalls,
            QueueDequeues = _diagQueueDequeues,
            StackSameValueCalls = _diagStackSameValue,
            DedupHits = _diagDedupHits,
            CombinableCacheHits = _diagCombinableCacheHits,
            CombinableCacheMisses = _diagCombinableCacheMisses,
            DedupSaturated = _diagDedupSaturated,
            DedupCount = _processedCombined?.Count ?? 0,
            DedupCapacity = _processedCombined?.Capacity ?? 0,
            DedupEstimatedBytes = _processedCombined?.EstimatedMemoryBytes() ?? 0,

            QueueMaxCount = _maxQueueCount,
            TempMaxCount = _maxTempCount,
            HalvesMaxCount = _maxHalvesCount,
            ShapesMaxCount = _maxShapesCount,

            Gen0Collections = GC.CollectionCount(0),
            Gen1Collections = GC.CollectionCount(1),
            Gen2Collections = GC.CollectionCount(2),
            GCTotalPause = GC.GetTotalPauseDuration(),
            TotalAllocatedBytes = GC.GetTotalAllocatedBytes(precise: false),

            Collections =
            [
                _shapes is not null
                    ? SnapshotHashSet("_shapes", _shapes)
                    : new SearchCollectionSnapshot(
                        "_shapes",
                        (int)ShapesCount,
                        0,
                        _shapesBitset!.EstimatedMemoryBytes(),
                        -1),
                SnapshotHashSet("_quarters", _quarters),
                SnapshotHashSet("_temp", _temp),
                _processedCombined is null
                    ? new SearchCollectionSnapshot("_processedCombined", 0, 0, 0)
                    : SnapshotHashSet("_processedCombined", _processedCombined),
                new SearchCollectionSnapshot(
                    "_queue",
                    _queue.Count,
                    _queue.Capacity,
                    _queue.EstimatedMemoryBytes()),
                new SearchCollectionSnapshot(
                    "_halves",
                    _halves.Count,
                    _halves.Capacity,
                    (long)_halves.Capacity * sizeof(ulong)),
                SnapshotMap("_halvesIdx", _halvesIdx)
            ],

            SubStages = subStageValues
                .Select(item => new SearchStageTiming(
                    item.Name,
                    item.Seconds,
                    subStageTotal > 0 ? item.Seconds / subStageTotal : 0))
                .ToArray()
        };
    }

    private static SearchCollectionSnapshot SnapshotHashSet(string name, ULongHashSet set)
    {
        return new SearchCollectionSnapshot(
            name,
            set.Count,
            set.Capacity,
            set.EstimatedMemoryBytes(),
            set.UsedCount());
    }

    private static SearchCollectionSnapshot SnapshotMap(string name, ULongLongMap map)
    {
        return new SearchCollectionSnapshot(
            name,
            map.Count,
            map.Capacity,
            map.EstimatedMemoryBytes(),
            map.UsedCount());
    }

    private static TimeSpan TicksToTimeSpan(long ticks)
    {
        if (ticks <= 0)
            return TimeSpan.Zero;

        return TimeSpan.FromSeconds((double)ticks / Stopwatch.Frequency);
    }

    /// <summary>
    /// 初始化 corners 和 halves。
    /// 
    /// 旧项目中这里会调用 ConservativeCornerSearcher。
    /// 新版直接内联为 SearchCorners。
    /// </summary>
    private void InitializeCornersAndHalves()
    {
        long cornerStartTicks = _diagEnabled ? Stopwatch.GetTimestamp() : 0;

        HashSet<ulong> foundQuads = SearchCorners();

        if (_diagEnabled)
            _tickCornerSearch = Stopwatch.GetTimestamp() - cornerStartTicks;

        Log($"{DateTime.Now}: 找到角数量为{foundQuads.Count}");

        List<ulong> halfQuads = foundQuads.ToList();
        List<ulong> precomputedHalves = BuildHalves(halfQuads);

        foreach (ulong q in foundQuads)
        {
            _quarters.Add(q);
        }

        long halfStartTicks = _diagEnabled ? Stopwatch.GetTimestamp() : 0;

        if (_engine.Config.Part == 4)
        {
            foreach (ulong half in precomputedHalves)
            {
                if (_halvesIdx.TryAdd(half, _halves.Count))
                    _halves.Add(half);
            }
        }
        else
        {
            _halvesIdx.Add(0UL, 0);
            _halves.Add(0UL);
        }

        if (_diagEnabled)
            _tickHalfPrecompute = Stopwatch.GetTimestamp() - halfStartTicks;
    }

    /// <summary>
    /// 由角集合两两组合出半边（Part == 4：每半边取 2 个角）。
    /// 与旧项目完全相同的 Collapse + EquivalentHalveValue 顺序。
    /// </summary>
    private List<ulong> BuildHalves(List<ulong> quads)
    {
        var halves = new List<ulong>();
        var seen = new HashSet<ulong>();

        int numQuads = quads.Count;
        int total = 1;

        for (int i = 0; i < _engine.Config.Part / 2; i++)
        {
            total *= numQuads;
        }

        for (int i = 0; i < total; i++)
        {
            int idx = i;
            ulong halfValue = 0UL;

            for (int part = 0; part < _engine.Config.Part / 2; part++)
            {
                int quad = idx % numQuads;
                idx /= numQuads;

                halfValue |= quads[quad] << (2 * part);
            }

            ulong collapsed = _engine.CollapseValue(halfValue);

            ulong half = ShapeValueOps.EquivalentHalveValue(
                collapsed,
                _engine.Config,
                _engine.Masks);

            if (seen.Add(half))
                halves.Add(half);
        }

        return halves;
    }

    /// <summary>
    /// 搜索保守 corner 集合。
    /// 
    /// 这是旧 ConservativeCornerSearcher 的内联版本。
    /// </summary>
    private HashSet<ulong> SearchCorners(long progressStep = 100_000)
    {
        HashSet<ulong> corners = [];
        ULongQueue queue = new();

        long traversed = 0;
        long nextLog = progressStep;

        ulong empty = 0UL;

        corners.Add(empty);
        queue.Enqueue(empty);

        while (queue.Count > 0)
        {
            if (_canCancel && (traversed & 0xFFF) == 0)
                _cancellationToken.ThrowIfCancellationRequested();

            ulong value = queue.Dequeue();
            ProcessCorner(value, corners, queue);

            traversed++;

            if (progressStep > 0 && traversed >= nextLog)
            {
                Log($"{DateTime.Now}: corner search traversed={traversed}, corners={corners.Count}, queue={queue.Count}");

                ReportProgress(
                    SearchPhase.CornerSearch,
                    traversed,
                    corners.Count,
                    halfCount: 0,
                    shapeCount: 0,
                    queue.Count);

                nextLog += progressStep;
            }
        }

        return corners;
    }

    private void ProcessCorner(
        ulong value,
        HashSet<ulong> corners,
        ULongQueue queue)
    {
        void EnqueueCorner(ulong next)
        {
            if (corners.Add(next))
            {
                queue.Enqueue(next);
            }
        }

        ulong mask = _engine.Masks.MaskCorner;
        int layers = ShapeValueOps.LayersOf(value, _engine.Config);

        ulong fillValue =
            ~mask
            & BitShapeOps.Repeat(
                (ulong)ShapeType.Shape,
                2,
                _engine.Config.Part * layers);

        // 1. 往更高层加 shape。
        for (int layer = layers; layer < _engine.Config.Layer; layer++)
        {
            ulong extended =
                value
                | ((ulong)ShapeType.Shape << (2 * _engine.Config.Part * layer));

            EnqueueCorner(extended);
        }

        // 2. 在当前最高层下一层加 pin。
        if (layers < _engine.Config.Layer)
        {
            ulong extended =
                value
                | ((ulong)ShapeType.Pin << (2 * _engine.Config.Part * layers));

            EnqueueCorner(extended);
        }

        // 3. 补满后 Pin，再投影回 corner。
        {
            ulong combined = value | fillValue;
            ulong pinned = _engine.PinValue(combined);
            ulong cornerOnly = pinned & mask;

            EnqueueCorner(cornerOnly);
        }

        // 4. 补满后 Crystallize，再投影回 corner。
        {
            ulong combined = value | fillValue;
            ulong crystal = _engine.CrystallizeValue(combined);
            ulong cornerOnly = crystal & mask;

            EnqueueCorner(cornerOnly);
        }

        // 5. 每层最右侧设为 Crystal，再 Cut，投影回 corner。
        for (int layer = 0; layer < layers; layer++)
        {
            ulong combined = value | fillValue;

            int index = layer * _engine.Config.Part + (_engine.Config.Part - 1);

            combined &= ~(3UL << (index * 2));
            combined |= (ulong)ShapeType.Crystal << (index * 2);

            ulong cut = _engine.CutValue(combined);
            ulong cornerOnly = cut & mask;

            EnqueueCorner(cornerOnly);
        }
    }

    /// <summary>
    /// 判断 value 是否可以由当前已知 half 组合得到。
    /// 
    /// lastHalf 不为空时，用于 half 主循环中的顺序限制。
    /// startAngle 允许跳过已被数学证明不可能命中的分解方向（见主循环注释）。
    /// </summary>
    private bool Combinable(ulong value, long? lastHalf = null, int startAngle = 0)
    {
        if (_diagEnabled)
            _diagCombinableCalls++;

        ShapeConfig config = _engine.Config;
        ShapeMasks masks = _engine.Masks;

        ulong mask = masks.MaskCut;
        int halfAngle = config.Part / 2;

        for (int angle = startAngle; angle < halfAngle; angle++)
        {
            ulong leftValue =
                ShapeValueOps.RotateValue(value, angle, config, masks)
                & mask;

            ulong rightValue =
                ShapeValueOps.RotateValue(value, angle + halfAngle, config, masks)
                & mask;

            ulong leftHalf =
                ShapeValueOps.EquivalentHalveValue(
                    leftValue,
                    config,
                    masks);

            ulong rightHalf =
                ShapeValueOps.EquivalentHalveValue(
                    rightValue,
                    config,
                    masks);

            if (!_halvesIdx.TryGetValue(leftHalf, out long leftIdx))
                continue;

            if (!_halvesIdx.TryGetValue(rightHalf, out long rightIdx))
                continue;

            if (!lastHalf.HasValue
                || (leftIdx < lastHalf.Value && rightIdx < lastHalf.Value))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 处理一个不可组合图形：
    /// - 统计等价数量
    /// - 收集 quarter
    /// - Cut 生成 half
    /// - Stack 单层 piece
    /// - Pin
    /// - Crystallize
    /// </summary>
    private void ProcessShape(ulong value, bool fromHalfLoop = false)
    {
        if (_canCancel && _parallelism <= 1 && (++_cancelCheckCounter & 0xFFF) == 0)
            _cancellationToken.ThrowIfCancellationRequested();

        if (_diagEnabled)
        {
            _diagProcessShapeCalls++;

            if (fromHalfLoop)
                _diagProcessShapeFromHalfLoop++;
            else
                _diagProcessShapeFromQueue++;
        }

        /*
         * 两半组合去重。
         *
         * 对同一个 canonical 组合值，ProcessShape 是幂等的：
         * - quarter / half 都是「已存在则无变化」；
         * - Enqueue 派生值要么已在 _shapes 里（Add 返回 false），
         *   要么该值后来变成可交换、会被 Combinable 提前挡掉；
         * 唯一不可省的副作用是遍历计数，所以重复时只补计数。
         */
        if (fromHalfLoop && _parallelism <= 1 && _processedCombined is not null)
        {
            if (!_processedCombined.Add(value))
            {
                if (_diagEnabled)
                    _diagDedupHits++;

                AddTraversed(ShapeValueOps.CountEquivalentShapesFast(
                    value,
                    _engine.Config,
                    _engine.Masks));

                ReportTraversalProgressIfDue();

                return;
            }

            if (_processedCombined.Count >= _processedCombinedLimit)
            {
                // 达到上限：关闭去重，后续按原逻辑处理（正确性不变，只是不再加速）。
                _processedCombined = null;
                _diagDedupSaturated = true;
            }
        }

        ShapeConfig config = _engine.Config;
        ShapeMasks masks = _engine.Masks;

        bool sample = _diagEnabled && (_diagProcessShapeCalls & 0x7F) == 0;
        long sampleStart = sample ? Stopwatch.GetTimestamp() : 0;

        if (sample)
        {
            _diagProcessShapeSamples++;
            _diagSamplingProcess = true;
        }

        /*
         * 一次性算好 Part 个旋转：quarter 收集、Cut、等价计数都用同一组值。
         * 原实现这三处各自旋转一遍，共 Part * 3 次 Rotate。
         */
        Span<ulong> rotations = stackalloc ulong[config.Part];

        rotations[0] = value;

        for (int angle = 1; angle < config.Part; angle++)
        {
            rotations[angle] = ShapeValueOps.RotateValue(value, angle, config, masks);
        }

        AddTraversed(ShapeValueOps.CountEquivalentShapesFromRotations(
            rotations,
            value,
            config,
            masks));

        ReportTraversalProgressIfDue();

        if (sample)
        {
            _tickDiagRotateCount += Stopwatch.GetTimestamp() - sampleStart;
            sampleStart = Stopwatch.GetTimestamp();
        }

        // quarter 收集。
        for (int angle = 0; angle < config.Part; angle++)
        {
            AddQuarter(rotations[angle] & masks.MaskCorner);
        }

        if (sample)
        {
            _tickDiagQuarters += Stopwatch.GetTimestamp() - sampleStart;
            sampleStart = Stopwatch.GetTimestamp();
        }

        // cut -> new half。
        for (int angle = 0; angle < config.Part; angle++)
        {
            ulong cut = _engine.CutValue(rotations[angle]);

            if (_diagEnabled)
                _diagCutCalls++;

            ulong half = ShapeValueOps.EquivalentHalveValue(
                cut,
                config,
                masks);

            if (AddHalf(half))
            {
                _halves.Add(half);
            }
        }

        if (sample)
        {
            _tickDiagCuts += Stopwatch.GetTimestamp() - sampleStart;
            sampleStart = Stopwatch.GetTimestamp();
        }

        // 对同一个 value，empty mask 固定，批量 stack 复用。
        ulong emptyMask = BitShapeOps.Find(
            value,
            ShapeType.Empty,
            config,
            masks);

        /*
         * 堆叠结果等于源 value 时，17 个 piece 会重复做同样的 Enqueue(value)。
         * 一次 Enqueue 与多次完全等价（第二次起 Add 必然返回 false），这里只保留首个。
         *
         * 另外：来自两半组合的 value 本身一定是可交换的
         * （两半都在 _halvesIdx 里，canonical 化不改变可交换性），
         * 所以这类自值 Enqueue 必然直接返回，可以整个跳过。
         */
        bool selfCombinableByConstruction = fromHalfLoop;
        bool selfEnqueued = false;

        /*
         * 顶层没有任何空格时，17 个单层 piece 都不可能放下；
         * 直接跳过整个循环（结果与原逻辑相同，只是省掉 17 次判断）。
         */
        bool topLayerHasEmpty = (emptyMask & masks.MaskBottomLayerTop) != 0;

        if (topLayerHasEmpty)
        {
            foreach (ulong pieceValue in _singleLayerShapes)
            {
                long stackStart = sample ? Stopwatch.GetTimestamp() : 0;

                ulong stack = _engine.QuickStackWithEmptyValue(
                    value,
                    pieceValue,
                    emptyMask);

                if (sample)
                    _tickDiagStack += Stopwatch.GetTimestamp() - stackStart;

                if (_diagEnabled)
                    _diagStackCalls++;

                if (stack == value)
                {
                    if (_diagEnabled)
                        _diagStackSameValue++;

                    if (!selfCombinableByConstruction && !selfEnqueued)
                    {
                        selfEnqueued = true;
                        Enqueue(value);
                    }

                    continue;
                }

                Enqueue(stack);
            }
        }

        long pinStart = sample ? Stopwatch.GetTimestamp() : 0;
        ulong pin = _engine.PinValue(value);

        if (sample)
            _tickDiagPin += Stopwatch.GetTimestamp() - pinStart;

        if (_diagEnabled)
            _diagPinCalls++;

        if (pin == value)
        {
            if (!selfCombinableByConstruction && !selfEnqueued)
            {
                selfEnqueued = true;
                Enqueue(value);
            }
        }
        else
        {
            Enqueue(pin);
        }

        long crystalStart = sample ? Stopwatch.GetTimestamp() : 0;
        ulong crystal = _engine.CrystallizeValue(value);

        if (sample)
            _tickDiagCrystal += Stopwatch.GetTimestamp() - crystalStart;

        if (_diagEnabled)
            _diagCrystallizeCalls++;

        if (crystal == value)
        {
            if (!selfCombinableByConstruction && !selfEnqueued)
                Enqueue(value);
        }
        else
        {
            Enqueue(crystal);
        }

        _diagSamplingProcess = false;
    }

    // =========================
    // visited（_shapes）的统一访问
    // =========================

    private long ShapesCount => _shapes is not null ? _shapes.Count : _shapesBitset!.Count;

    private long ShapesQueuedCount =>
        _shapes is not null ? _shapes.QueuedCount : _shapesBitset!.QueuedCount;

    private long ShapesEstimatedMemoryBytes() =>
        _shapes is not null ? _shapes.EstimatedMemoryBytes() : _shapesBitset!.EstimatedMemoryBytes();

    private bool ShapesAddQueued(ulong value)
    {
        if (_shapes is not null)
            return _shapes.AddQueued(value);

        bool added = _shapesBitset!.TryAddQueued(value);

        if (added)
            _shapeOrderLog?.Add(value);

        return added;
    }

    private bool ShapesTryClearQueued(ulong value)
    {
        return _shapes is not null
            ? _shapes.TryClearQueued(value)
            : _shapesBitset!.TryClearQueued(value);
    }

    private bool ShapesRemove(ulong value)
    {
        if (_shapes is not null)
            return _shapes.Remove(value);

        bool removed = _shapesBitset!.TryRemove(value);

        if (removed)
            _shapeOrderLog?.Remove(value);

        return removed;
    }

    private void AddTraversed(long delta)
    {
        _count += delta;
    }

    /// <summary>
    /// quarter 收集（提交阶段串行执行，无并发）。
    /// </summary>
    private void AddQuarter(ulong quarter)
    {
        _quarters.Add(quarter);
    }

    /// <summary>
    /// 半边收集（提交阶段串行执行，无并发）。
    /// </summary>
    private bool AddHalf(ulong half)
    {
        return _halvesIdx.TryAdd(half, _halves.Count);
    }

    /// <summary>
    /// 结果集合：
    /// - 哈希模式直接接管 _shapes；
    /// - 位集模式优先按「操作顺序日志」重放旧哈希布局（保证 shapes-raw 逐字节一致）；
    /// - 日志超预算时退化为升序插入（raw 顺序不同，但集合相同）。
    /// </summary>
    private ShapeSet BuildUnswappableShapeSet()
    {
        if (_shapes is not null)
            return ShapeSet.FromOwnedHashSet(_shapes);

        ULongHashSet? replayed = _shapeOrderLog?.Replay(_options.ShapeSetInitialCapacity);

        if (replayed is not null)
        {
            if (replayed.Count != ShapesCount)
            {
                Log(
                    $"{DateTime.Now}: 警告：位集顺序重放计数不一致（{replayed.Count} != {ShapesCount}），" +
                    "shapes-raw 可能无法逐字节复现。");
            }

            return ShapeSet.FromOwnedHashSet(replayed);
        }

        if (_shapeOrderLog is not null && !_shapeOrderLog.IsComplete)
        {
            Log(
                $"{DateTime.Now}: 提示：位集操作顺序日志超过预算，shapes-raw 将按升序写出" +
                "（集合与正确性不受影响）。");
        }

        var set = new ULongHashSet(
            (int)Math.Min(int.MaxValue, Math.Max(16, ShapesCount)));

        foreach (ulong value in _shapesBitset!.EnumerateValues())
            set.Add(value);

        return ShapeSet.FromOwnedHashSet(set);
    }

    /// <summary>
    /// 串行+位集模式使用的操作顺序日志。
    ///
    /// 只记录会改变旧哈希表布局的操作：
    /// - 成功插入（AddQueued 返回 true）；
    /// - 成功删除（Remove 返回 true）。
    /// TryClearQueued 只翻 queued 标记，不影响槽位，不记录。
    ///
    /// 编码：
    /// - keyBits &lt;= 32 时插入值用 uint 存（4q4l 约 8 MB）；
    /// - 其它规格用 ulong；
    /// - 删除很少（4q4l 只有 1 次），单独记「删前已插入多少个」+ 值。
    ///
    /// 超预算时整体丢弃并标记 incomplete，避免为了顺序把 4q5l 的内存又吃回去。
    /// </summary>
    private sealed class ShapeOrderLog
    {
        private readonly List<uint>? _adds32;
        private readonly List<ulong>? _adds64;
        private readonly List<(int Position, ulong Value)> _removals = [];
        private readonly int _capacity;
        private int _opCount;
        private bool _complete = true;

        public ShapeOrderLog(int capacity, int keyBits)
        {
            _capacity = capacity;

            if (capacity <= 0 || keyBits > 63)
            {
                _complete = false;
                return;
            }

            int initial = Math.Min(capacity, 1 << 20);

            if (keyBits <= 32)
                _adds32 = new List<uint>(initial);
            else
                _adds64 = new List<ulong>(initial);
        }

        public bool IsComplete => _complete;

        public void Add(ulong value)
        {
            if (!_complete)
                return;

            if (_opCount >= _capacity)
            {
                Overflow();
                return;
            }

            if (_adds32 is not null)
                _adds32.Add((uint)value);
            else
                _adds64!.Add(value);

            _opCount++;
        }

        public void Remove(ulong value)
        {
            if (!_complete)
                return;

            if (_opCount >= _capacity)
            {
                Overflow();
                return;
            }

            int position = _adds32?.Count ?? _adds64!.Count;

            _removals.Add((position, value));
            _opCount++;
        }

        private void Overflow()
        {
            _complete = false;
            _adds32?.Clear();
            _adds64?.Clear();
            _removals.Clear();
        }

        public ULongHashSet? Replay(int initialCapacity)
        {
            if (!_complete)
                return null;

            var set = new ULongHashSet(initialCapacity);

            int removalIndex = 0;
            int position = 0;

            ApplyRemovalsAt(set, position, ref removalIndex);

            if (_adds32 is not null)
            {
                foreach (uint value in _adds32)
                {
                    set.Add(value);
                    position++;
                    ApplyRemovalsAt(set, position, ref removalIndex);
                }
            }
            else if (_adds64 is not null)
            {
                foreach (ulong value in _adds64)
                {
                    set.Add(value);
                    position++;
                    ApplyRemovalsAt(set, position, ref removalIndex);
                }
            }

            ApplyRemovalsAt(set, position, ref removalIndex);

            return set;
        }

        private void ApplyRemovalsAt(
            ULongHashSet set,
            int position,
            ref int removalIndex)
        {
            while (removalIndex < _removals.Count
                   && _removals[removalIndex].Position == position)
            {
                set.Remove(_removals[removalIndex].Value);
                removalIndex++;
            }
        }
    }

    // =========================
    // 并行主循环（Part == 4）
    // =========================

    /// <summary>
    /// 并行 BFS（精确版）：
    /// 逐 i 处理，保证与串行完全相同的判定顺序与半边发现顺序。
    ///
    /// 关键观察：
    /// - `Combinable(value, lastHalf: i)` 只接受两个半边下标都 &lt; i 的分解；
    ///   处理 i 期间新发现的半边下标一定 &gt;= i + 1，因此**不会**影响当前 i 的判定；
    /// - ProcessShape 的「纯计算」（旋转 / 等价计数 / Cut / Stack / Pin / Crystallize）
    ///   只依赖 value 本身，可以提前并行算好；
    /// - 「状态写入」（_count / quarter / half / Enqueue）必须严格按 j 顺序串行执行，
    ///   否则 Enqueue 看到的半边集合与串行不同，会多入队/少入队。
    ///
    /// 因此每个 i：
    /// 1. 并行算所有 (i, j, variant) 的 Combinable + canonical；
    /// 2. 并行算每个候选的 ShapeWork；
    /// 3. 串行按 j 顺序做 _temp / _shapes 判定并立刻 Apply ShapeWork（保持原顺序）。
    ///
    /// 结果：集合、遍历计数、半边顺序、甚至 shapes-raw 顺序都与串行一致。
    /// </summary>
    private void RunParallelMainLoop()
    {
        while (_queue.Count > 0 || _nextHalf < _halves.Count)
        {
            if (_canCancel)
                _cancellationToken.ThrowIfCancellationRequested();

            if (_maxShapes > 0 && ShapesCount >= _maxShapes)
            {
                _stoppedByLimit = true;
                break;
            }

            if (_nextHalf < _halves.Count)
            {
                ProcessHalfIndex(_nextHalf);
                _nextHalf++;
            }
            else
            {
                // 队列阶段保持串行：与串行实现完全相同的出队 / 判定。
                ulong value = _queue.Dequeue();

                if (ShapesTryClearQueued(value))
                    ProcessShape(value, fromHalfLoop: false);
            }

            ReportTraversalProgressIfDue();
        }
    }

    /// <summary>
    /// 处理一个 i：先并行做纯计算，再按 j 顺序串行提交状态。
    /// </summary>
    private void ProcessHalfIndex(int index)
    {
        ulong half = _halves[index];

        Span<ulong> variants = stackalloc ulong[2];

        int variantCount = ShapeValueOps.GetEquivalentHalfVariantsRotated(
            half,
            _engine.Config,
            _engine.Masks,
            variants);

        ulong cutMask = _engine.Masks.MaskCut;
        ulong variantBits = variants[0] | (variantCount > 1 ? variants[1] : 0UL);
        int startAngle = (variantBits & cutMask) == 0 ? 1 : 0;

        int slots = (index + 1) * variantCount;

        ulong[] combinedBuffer = System.Buffers.ArrayPool<ulong>.Shared.Rent(slots);
        bool[] combinableFlags = System.Buffers.ArrayPool<bool>.Shared.Rent(slots);

        ulong variant0 = variants[0];
        ulong variant1 = variantCount > 1 ? variants[1] : 0UL;

        void Generate(int start, int end)
        {
            for (int j = start; j < end; j++)
            {
                ulong other = _halves[j];
                int offset = j * variantCount;

                for (int vi = 0; vi < variantCount; vi++)
                {
                    ulong variant = vi == 0 ? variant0 : variant1;
                    ulong combined = variant | other;
                    bool combinable = Combinable(combined, index, startAngle);

                    combinableFlags[offset + vi] = combinable;

                    if (!combinable)
                    {
                        combinedBuffer[offset + vi] = ShapeValueOps.EquivalentShapeValue(
                            combined,
                            _engine.Config,
                            _engine.Masks);

                        if (_diagEnabled)
                            _diagCanonicalizeCalls++;
                    }
                }
            }
        }

        const int parallelThreshold = 512;

        if (index + 1 >= parallelThreshold)
        {
            Parallel.For(0, index + 1, j => Generate(j, j + 1));
        }
        else
        {
            Generate(0, index + 1);
        }

        if (_diagEnabled)
            _diagHalfPairCandidates += (long)(index + 1) * variantCount;

        /*
         * 纯计算：为所有「组合后不可交换」的候选提前算好 ShapeWork。
         * 这里会多算一部分随后被 _temp 去重掉的候选（约 15%），换取并行度。
         */
        int part = _engine.Config.Part;
        int maxEnqueues = _singleLayerShapes.Count + 2;

        long[] workCounts = System.Buffers.ArrayPool<long>.Shared.Rent(slots);
        ulong[] workQuarters = System.Buffers.ArrayPool<ulong>.Shared.Rent(slots * part);
        ulong[] workCuts = System.Buffers.ArrayPool<ulong>.Shared.Rent(slots * part);
        ulong[] workEnqueues = System.Buffers.ArrayPool<ulong>.Shared.Rent(slots * maxEnqueues);
        int[] workEnqueueCounts = System.Buffers.ArrayPool<int>.Shared.Rent(slots);

        void ComputeRange(int start, int end)
        {
            for (int k = start; k < end; k++)
            {
                if (combinableFlags[k])
                    continue;

                ComputeShapeWork(
                    combinedBuffer[k],
                    k,
                    part,
                    maxEnqueues,
                    workCounts,
                    workQuarters,
                    workCuts,
                    workEnqueues,
                    workEnqueueCounts);
            }
        }

        if (slots >= parallelThreshold)
        {
            Parallel.For(0, slots, k => ComputeRange(k, k + 1));
        }
        else
        {
            ComputeRange(0, slots);
        }

        // 串行提交：顺序与串行算法逐条一致。
        _temp.Clear();

        for (int k = 0; k < slots; k++)
        {
            if (combinableFlags[k])
                continue;

            ulong eq = combinedBuffer[k];

            if (!_temp.Add(eq))
                continue;

            if (ShapesTryClearQueued(eq))
            {
                ShapesRemove(eq);
                ApplyShapeWork(k, part, workCounts, workQuarters, workCuts, workEnqueues, workEnqueueCounts);
            }
            else if (!ShapesRemove(eq))
            {
                ApplyShapeWork(k, part, workCounts, workQuarters, workCuts, workEnqueues, workEnqueueCounts);
            }
        }

        if (_diagEnabled && _temp.Count > _maxTempCount)
            _maxTempCount = _temp.Count;

        System.Buffers.ArrayPool<ulong>.Shared.Return(combinedBuffer);
        System.Buffers.ArrayPool<bool>.Shared.Return(combinableFlags);
        System.Buffers.ArrayPool<long>.Shared.Return(workCounts);
        System.Buffers.ArrayPool<ulong>.Shared.Return(workQuarters);
        System.Buffers.ArrayPool<ulong>.Shared.Return(workCuts);
        System.Buffers.ArrayPool<ulong>.Shared.Return(workEnqueues);
        System.Buffers.ArrayPool<int>.Shared.Return(workEnqueueCounts);
    }

    /// <summary>
    /// 计算 ProcessShape 的纯部分（不写任何共享状态）。
    /// 与 ProcessShape(fromHalfLoop: true) 的计算顺序逐项对应。
    /// </summary>
    private void ComputeShapeWork(
        ulong value,
        int slot,
        int part,
        int maxEnqueues,
        long[] workCounts,
        ulong[] workQuarters,
        ulong[] workCuts,
        ulong[] workEnqueues,
        int[] workEnqueueCounts)
    {
        ShapeConfig config = _engine.Config;
        ShapeMasks masks = _engine.Masks;

        Span<ulong> rotations = stackalloc ulong[part];

        rotations[0] = value;

        for (int angle = 1; angle < part; angle++)
            rotations[angle] = ShapeValueOps.RotateValue(value, angle, config, masks);

        workCounts[slot] = ShapeValueOps.CountEquivalentShapesFromRotations(
            rotations,
            value,
            config,
            masks);

        int quarterBase = slot * part;

        for (int angle = 0; angle < part; angle++)
            workQuarters[quarterBase + angle] = rotations[angle] & masks.MaskCorner;

        for (int angle = 0; angle < part; angle++)
        {
            ulong cut = _engine.CutValue(rotations[angle]);

            workCuts[quarterBase + angle] = ShapeValueOps.EquivalentHalveValue(
                cut,
                config,
                masks);
        }

        ulong emptyMask = BitShapeOps.Find(value, ShapeType.Empty, config, masks);

        int enqueueBase = slot * maxEnqueues;
        int enqueueCount = 0;

        bool topLayerHasEmpty = (emptyMask & masks.MaskBottomLayerTop) != 0;

        if (topLayerHasEmpty)
        {
            foreach (ulong pieceValue in _singleLayerShapes)
            {
                ulong stack = _engine.QuickStackWithEmptyValue(value, pieceValue, emptyMask);

                // fromHalfLoop == true：selfCombinableByConstruction，stack == value 时直接跳过。
                if (stack != value)
                    workEnqueues[enqueueBase + enqueueCount++] = stack;
            }
        }

        ulong pin = _engine.PinValue(value);

        if (pin != value)
            workEnqueues[enqueueBase + enqueueCount++] = pin;

        ulong crystal = _engine.CrystallizeValue(value);

        if (crystal != value)
            workEnqueues[enqueueBase + enqueueCount++] = crystal;

        workEnqueueCounts[slot] = enqueueCount;
    }

    /// <summary>
    /// 串行提交一个 ShapeWork：顺序与 ProcessShape(fromHalfLoop: true) 完全一致。
    /// </summary>
    private void ApplyShapeWork(
        int slot,
        int part,
        long[] workCounts,
        ulong[] workQuarters,
        ulong[] workCuts,
        ulong[] workEnqueues,
        int[] workEnqueueCounts)
    {
        AddTraversed(workCounts[slot]);

        if (_diagEnabled)
        {
            _diagProcessShapeCalls++;
            _diagProcessShapeFromHalfLoop++;
        }

        ReportTraversalProgressIfDue();

        int baseIndex = slot * part;

        for (int angle = 0; angle < part; angle++)
            AddQuarter(workQuarters[baseIndex + angle]);

        for (int angle = 0; angle < part; angle++)
        {
            ulong half = workCuts[baseIndex + angle];

            if (AddHalf(half))
                _halves.Add(half);
        }

        int enqueueBase = slot * (_singleLayerShapes.Count + 2);
        int enqueueCount = workEnqueueCounts[slot];

        for (int i = 0; i < enqueueCount; i++)
            Enqueue(workEnqueues[enqueueBase + i]);
    }

    /// <summary>
    /// 按 PerLogCount 上报进度；与原实现完全相同的触发条件。
    /// </summary>
    private void ReportTraversalProgressIfDue()
    {
        if (_options.PerLogCount <= 0 || _count < _nextLogCount)
            return;

        _nextLogCount += _options.PerLogCount;

        Log(
            $"{DateTime.Now}: 当前已遍历{_count}个图形，{_quarters.Count}个角，{_nextHalf}/{_halves.Count}个半边，" +
            $"{ShapesQueuedCount}/{_queue.Count}/{ShapesCount}个图形");

        ReportProgress(
            SearchPhase.ShapeSearch,
            _count,
            _quarters.Count,
            _halves.Count,
            (int)ShapesCount,
            _queue.Count);
    }

    private void Enqueue(ulong value)
    {
        if (_diagSamplingProcess)
        {
            long start = Stopwatch.GetTimestamp();
            EnqueueCore(value);
            _tickDiagEnqueue += Stopwatch.GetTimestamp() - start;
            return;
        }

        EnqueueCore(value);
    }

    private void EnqueueCore(ulong value)
    {
        if (_diagEnabled)
            _diagEnqueueCalls++;

        /*
         * 正缓存：只存「已确认可交换」的原始值。
         * 命中时直接跳过，语义与 Combinable 返回 true 完全一致。
         */
        if (_combinableCache is not null)
        {
            int slot = (int)((value * 0x9E3779B97F4A7C15UL) >> _combinableCacheShift);

            if (_combinableCache[slot] == ((value << 1) | 1UL))
            {
                if (_diagEnabled)
                    _diagCombinableCacheHits++;

                return;
            }

            if (_diagEnabled)
                _diagCombinableCacheMisses++;
        }

        if (Combinable(value))
        {
            RememberCombinable(value);
            return;
        }

        ulong eq = ShapeValueOps.EquivalentShapeValue(
            value,
            _engine.Config,
            _engine.Masks);

        if (_diagEnabled)
            _diagCanonicalizeCalls++;

        if (ShapesAddQueued(eq))
            _queue.Enqueue(eq);
    }

    /// <summary>
    /// 记录「value 已确认可交换」。直接映射缓存，冲突即覆盖。
    /// </summary>
    private void RememberCombinable(ulong value)
    {
        if (_combinableCache is null)
            return;

        int slot = (int)((value * 0x9E3779B97F4A7C15UL) >> _combinableCacheShift);

        _combinableCache[slot] = (value << 1) | 1UL;
    }

    /// <summary>
    /// 生成最顶层单层积木集合。
    /// 
    /// 旧项目 SingleLayerPieceFactory 的内联版本。
    /// 包括：
    /// - 单 Pin
    /// - 连续 Shape 段
    /// - 整层 Shape
    ///
    /// 迁移说明（P0）：旧实现用 Shape 对象构造再取 Value / Rotate；
    /// P0 不拷 Shapez2.Core.Models.Shape，这里改用等价的 ulong 位运算，
    /// 生成顺序（pin → len → rotation → 整层）与旧实现一致，保证列表顺序不变。
    /// </summary>
    private List<ulong> CreateTopLayerPieces()
    {
        List<ulong> pieces = [];

        var config = _engine.Config;

        // 单 pin。
        for (int part = 0; part < config.Part; part++)
        {
            pieces.Add((ulong)ShapeType.Pin << (2 * part));
        }

        // 连续普通 shape 段。
        for (int len = 1; len < config.Part; len++)
        {
            ulong shape = BitShapeOps.Repeat(
                (ulong)ShapeType.Shape,
                2,
                len);

            for (int part = 0; part < config.Part; part++)
            {
                pieces.Add(BitShapeOps.Rotate(shape, part, config));
            }
        }

        // 整层普通 shape。
        pieces.Add(
            BitShapeOps.Repeat(
                (ulong)ShapeType.Shape,
                2,
                config.Part));

        // 全部抬到最顶层。
        return pieces
            .Select(v => v << (2 * config.Part * (config.Layer - 1)))
            .Distinct()
            .ToList();
    }

    private void ReportProgress(
        SearchPhase phase,
        long traversed,
        int cornerCount,
        int halfCount,
        int shapeCount,
        int queueCount)
    {
        IProgress<SearchProgress>? progress = _options.Progress;

        if (progress is null)
            return;

        progress.Report(
            new SearchProgress(
                phase,
                traversed,
                cornerCount,
                halfCount,
                shapeCount,
                queueCount,
                GC.GetTotalMemory(forceFullCollection: false),
                DateTime.Now - _begin));
    }

    private void Log(string message)
    {
        _options.Logger?.Invoke(message);
    }

    private static string FormatBytes(long bytes)
    {
        double value = bytes;
        string[] units = ["B", "KB", "MB", "GB", "TB"];

        int idx = 0;

        while (value >= 1024 && idx < units.Length - 1)
        {
            value /= 1024;
            idx++;
        }

        return $"{value:F2}{units[idx]}";
    }
}