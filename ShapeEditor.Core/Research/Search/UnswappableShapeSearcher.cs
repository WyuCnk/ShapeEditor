using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Collections;
using ShapeEditor.Core.Engine;
using ShapeEditor.Core.Enums;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Research.Sets;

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

    private readonly ULongHashSet _shapes;
    private readonly List<ulong> _halves = [];
    private readonly ULongLongMap _halvesIdx;
    private readonly ULongHashSet _quarters;
    private readonly ULongQueue _queue;
    private readonly ULongHashSet _queueSet;
    private readonly List<ulong> _singleLayerShapes;
    private readonly ULongHashSet _temp;

    private int _nextHalf;
    private long _count;
    private long _nextLogCount;
    private DateTime _begin;
    private int _cancelCheckCounter;

    public UnswappableShapeSearcher(
        ShapeEngine engine,
        SearchOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        _engine = engine;
        _options = options ?? new SearchOptions();
        _cancellationToken = cancellationToken;
        _canCancel = cancellationToken.CanBeCanceled;

        _nextLogCount = _options.PerLogCount > 0
            ? _options.PerLogCount
            : long.MaxValue;

        _singleLayerShapes = CreateTopLayerPieces();

        _shapes = new ULongHashSet(_options.ShapeSetInitialCapacity);
        _halvesIdx = new ULongLongMap(_options.HalfIndexInitialCapacity);
        _quarters = new ULongHashSet(_options.QuarterSetInitialCapacity);
        _queue = new ULongQueue(_options.QueueInitialCapacity);
        _queueSet = new ULongHashSet(_options.QueueSetInitialCapacity);
        _temp = new ULongHashSet(_options.TempInitialCapacity);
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

        ReportProgress(
            SearchPhase.ShapeSearch,
            _count,
            _quarters.Count,
            _halves.Count,
            _shapes.Count,
            _queue.Count);

        Span<ulong> variants = stackalloc ulong[2];

        while (_queue.Count > 0 || _nextHalf < _halves.Count)
        {
            if (_canCancel)
                _cancellationToken.ThrowIfCancellationRequested();

            if (_nextHalf < _halves.Count)
            {
                ulong half = _halves[_nextHalf];
                int variantCount = ShapeValueOps.GetEquivalentHalfVariantsRotated(
                    half,
                    _engine.Config,
                    _engine.Masks,
                    variants);

                _temp.Clear();

                for (int i = 0; i <= _nextHalf; i++)
                {
                    ulong other = _halves[i];

                    for (int vi = 0; vi < variantCount; vi++)
                    {
                        ulong combinedValue = variants[vi] | other;

                        if (Combinable(combinedValue, _nextHalf))
                            continue;

                        ulong eq = ShapeValueOps.EquivalentShapeValue(
                            combinedValue,
                            _engine.Config,
                            _engine.Masks);

                        if (_temp.Add(eq))
                        {
                            if (_queueSet.Remove(eq))
                            {
                                _shapes.Remove(eq);
                                ProcessShape(eq);
                            }
                            else if (!_shapes.Remove(eq))
                            {
                                ProcessShape(eq);
                            }
                        }
                    }
                }

                _nextHalf++;
            }
            else
            {
                ulong value = _queue.Dequeue();

                if (_queueSet.Remove(value))
                {
                    ProcessShape(value);
                }
            }
        }

        _queue.Clear();

        DateTime end = DateTime.Now;

        ReportProgress(
            SearchPhase.Completed,
            _count,
            _quarters.Count,
            _halves.Count,
            _shapes.Count,
            _queue.Count);

        Log($"{DateTime.Now}: 搜索完成！");
        Log($"遍历图形数量：{_count}");
        Log($"半边数量：{_halves.Count}");
        Log($"半边不稳定图形数量：{_shapes.Count}");
        Log($"角数量：{_quarters.Count}");

        Log(
            $"结构估算内存：_shapes={FormatBytes(_shapes.EstimatedMemoryBytes())}, " +
            $"_quarters={FormatBytes(_quarters.EstimatedMemoryBytes())}, " +
            $"_queue={FormatBytes(_queue.EstimatedMemoryBytes())}, " +
            $"_queueSet={FormatBytes(_queueSet.EstimatedMemoryBytes())}, " +
            $"_halvesIdx={FormatBytes(_halvesIdx.EstimatedMemoryBytes())}, " +
            $"_temp={FormatBytes(_temp.EstimatedMemoryBytes())}");

        return new SearchResult
        {
            Corners = ShapeSet.FromOwnedHashSet(_quarters),
            Halves = ShapeSet.FromOrderedValues(_halves, isSorted: false),
            UnswappableShapes = ShapeSet.FromOwnedHashSet(_shapes),
            Statistics = new SearchStatistics
            {
                TraversedCount = _count,
                CornerCount = _quarters.Count,
                HalfCount = _halves.Count,
                UnswappableShapeCount = _shapes.Count,
                Elapsed = end - _begin
            }
        };
    }

    /// <summary>
    /// 初始化 corners 和 halves。
    /// 
    /// 旧项目中这里会调用 ConservativeCornerSearcher。
    /// 新版直接内联为 SearchCorners。
    /// </summary>
    private void InitializeCornersAndHalves()
    {
        HashSet<ulong> foundQuads = SearchCorners();

        Log($"{DateTime.Now}: 找到角数量为{foundQuads.Count}");

        foreach (ulong q in foundQuads)
        {
            _quarters.Add(q);
        }

        if (_engine.Config.Part == 4)
        {
            List<ulong> quads = foundQuads.ToList();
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

                if (_halvesIdx.TryAdd(half, _halves.Count))
                {
                    _halves.Add(half);
                }
            }
        }
        else
        {
            _halvesIdx.Add(0UL, 0);
            _halves.Add(0UL);
        }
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
    /// </summary>
    private bool Combinable(ulong value, long? lastHalf = null)
    {
        ulong mask = _engine.Masks.MaskCut;

        for (int angle = 0; angle < _engine.Config.Part / 2; angle++)
        {
            ulong leftValue =
                ShapeValueOps.RotateValue(value, angle, _engine.Config)
                & mask;

            ulong rightValue =
                ShapeValueOps.RotateValue(value, angle + _engine.Config.Part / 2, _engine.Config)
                & mask;

            ulong leftHalf =
                ShapeValueOps.EquivalentHalveValue(
                    leftValue,
                    _engine.Config,
                    _engine.Masks);

            ulong rightHalf =
                ShapeValueOps.EquivalentHalveValue(
                    rightValue,
                    _engine.Config,
                    _engine.Masks);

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
    private void ProcessShape(ulong value)
    {
        if (_canCancel && (++_cancelCheckCounter & 0xFFF) == 0)
            _cancellationToken.ThrowIfCancellationRequested();

        _count += ShapeValueOps.CountEquivalentShapes(
            value,
            _engine.Config,
            _engine.Masks);

        if (_options.PerLogCount > 0 && _count >= _nextLogCount)
        {
            _nextLogCount += _options.PerLogCount;

            Log(
                $"{DateTime.Now}: 当前已遍历{_count}个图形，{_quarters.Count}个角，{_nextHalf}/{_halves.Count}个半边，" +
                $"{_queueSet.Count}/{_queue.Count}/{_shapes.Count}个图形");

            ReportProgress(
                SearchPhase.ShapeSearch,
                _count,
                _quarters.Count,
                _halves.Count,
                _shapes.Count,
                _queue.Count);
        }

        // quarter 收集。
        for (int angle = 0; angle < _engine.Config.Part; angle++)
        {
            ulong rotated = ShapeValueOps.RotateValue(value, angle, _engine.Config);
            ulong quarter = rotated & _engine.Masks.MaskCorner;

            _quarters.Add(quarter);
        }

        // cut -> new half。
        for (int angle = 0; angle < _engine.Config.Part; angle++)
        {
            ulong rotated = ShapeValueOps.RotateValue(value, angle, _engine.Config);
            ulong cut = _engine.CutValue(rotated);

            ulong half = ShapeValueOps.EquivalentHalveValue(
                cut,
                _engine.Config,
                _engine.Masks);

            if (_halvesIdx.TryAdd(half, _halves.Count))
            {
                _halves.Add(half);
            }
        }

        // 对同一个 value，empty mask 固定，批量 stack 复用。
        ulong emptyMask = BitShapeOps.Find(
            value,
            ShapeType.Empty,
            _engine.Config,
            _engine.Masks);

        foreach (ulong pieceValue in _singleLayerShapes)
        {
            ulong stack = _engine.QuickStackWithEmptyValue(
                value,
                pieceValue,
                emptyMask);

            Enqueue(stack);
        }

        ulong pin = _engine.PinValue(value);
        Enqueue(pin);

        ulong crystal = _engine.CrystallizeValue(value);
        Enqueue(crystal);
    }

    private void Enqueue(ulong value)
    {
        if (Combinable(value))
            return;

        ulong eq = ShapeValueOps.EquivalentShapeValue(
            value,
            _engine.Config,
            _engine.Masks);

        if (_shapes.Add(eq))
        {
            _queue.Enqueue(eq);
            _queueSet.Add(eq);
        }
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