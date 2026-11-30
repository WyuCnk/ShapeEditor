using System.IO;
using System.Collections.Concurrent;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Engine;
using ShapeEditor.Core.Enums;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;
using ShapeEditor.Core.Storage;
using EngineCollapseMode = ShapeEditor.Core.Engine.CollapseMode;
using PhysicsCollapseMode = ShapeEditor.Core.Physics.CollapseMode;

namespace ShapeEditor.Tests;

/// <summary>
/// 位运算引擎（ShapeEngine）对基准裁判（ShapePhysics / PhysicsGrid）的差分校准。
///
/// 约定：
/// - 基准（裁判）永远是 ShapePhysics / PhysicsGrid，不改它；
/// - 待校准的是 ShapeEngine；
/// - 每个语料图形跑：坍落 / 半破（东西两半）/ 顶针 / 堆叠，
///   外加 粘连组划分（Grouped、Simplified 两套引擎）/ 支撑判定 / 结晶。
///
/// 文档尺寸的选择（必须写清楚，否则对不上）：
/// - 坍落 / 结晶：用「图形实际层数」的文档（ShapeBridge.ToDocument(value, config, layers)）。
///   旧引擎的 CrystallizeValue 只处理图形已有层；ShapePhysics.Crystallize 按文档尺寸处理，
///   所以把文档裁到图形实际层数后两者语义才相同（详见报告「Core 自身问题记录」）。
/// - 半破 / 顶针 / 堆叠：用完整 config 层数的文档，与旧引擎「机器上限 = config.Layer」一致。
/// </summary>
internal static class MigrationP0Calibration
{
    public enum Op
    {
        CollapseGroupedCycles,
        CollapseGroupedFloor,
        CollapseSimplifiedCycles,
        CollapseSimplifiedFloor,
        CutWestGrouped,
        CutWestSimplified,
        CutEastGrouped,
        CutEastSimplified,
        PinGrouped,
        PinSimplified,
        StackGrouped,
        GroupingGrouped,
        GroupingSimplified,
        Support,
        Crystallize,
        Count,
    }

    public static readonly string[] OpNames =
    [
        "坍落·Grouped 引擎 vs Physics(IncludeCycles)",
        "坍落·Grouped 引擎 vs Physics(FloorOnly)",
        "坍落·Simplified 引擎 vs Physics(IncludeCycles)",
        "坍落·Simplified 引擎 vs Physics(FloorOnly)",
        "半破西半·Grouped 引擎",
        "半破西半·Simplified 引擎",
        "半破东半·Grouped 引擎",
        "半破东半·Simplified 引擎",
        "顶针·Grouped 引擎",
        "顶针·Simplified 引擎",
        "堆叠·Grouped 引擎",
        "粘连组·Grouped 引擎",
        "粘连组·Simplified 引擎",
        "支撑判定",
        "结晶",
    ];

    public sealed class Result
    {
        public long CorpusCount { get; set; }

        public long ComparedCount { get; set; }

        public long DifferenceCount { get; set; }

        public long[] Compared { get; } = new long[(int)Op.Count];

        public long[] Differences { get; } = new long[(int)Op.Count];

        public List<string> Samples { get; } = [];

        public string Describe()
        {
            var parts = new List<string>
            {
                $"语料 {CorpusCount}，比对 {ComparedCount} 次，差异 {DifferenceCount} 次"
            };

            for (int i = 0; i < (int)Op.Count; i++)
            {
                if (Compared[i] == 0 && Differences[i] == 0)
                    continue;

                parts.Add($"{OpNames[i]}: 比对 {Compared[i]}，差异 {Differences[i]}");
            }

            foreach (string sample in Samples)
            {
                parts.Add("  " + sample);
            }

            return string.Join(Environment.NewLine + "  ", parts);
        }
    }

    /// <summary>
    /// 跑一遍差分校准。
    /// </summary>
    /// <param name="corpus">文件路径 + 最多读取条数（0 表示全部）。</param>
    /// <param name="parallel">是否多线程。差异样本仍按固定上限收集。</param>
    /// <param name="collectDiffs">每个操作最多保留多少条差异样本。</param>
    public static Result Run(
        IEnumerable<(string File, long Limit)> corpus,
        bool parallel,
        int collectDiffs)
    {
        var config = MigrationP0Tests.Config4x4;

        var context = new Context(config);

        var result = new Result();
        var logs = new DiffLog[(int)Op.Count];

        for (int i = 0; i < logs.Length; i++)
        {
            logs[i] = new DiffLog(collectDiffs);
        }

        foreach ((string file, long limit) in corpus)
        {
            if (!File.Exists(file))
                throw new FileNotFoundException("缺少差分语料", file);

            List<ulong> values = ReadCorpus(file, limit);

            result.CorpusCount += values.Count;

            if (parallel)
            {
                Parallel.For(
                    0,
                    values.Count,
                    () => new Accumulator(logs),
                    (index, _, accumulator) =>
                    {
                        context.Compare(values[index], accumulator);
                        return accumulator;
                    },
                    accumulator => accumulator.Flush());
            }
            else
            {
                var accumulator = new Accumulator(logs);

                foreach (ulong value in values)
                {
                    context.Compare(value, accumulator);
                }

                accumulator.Flush();
            }

            values.Clear();
        }

        for (int i = 0; i < logs.Length; i++)
        {
            result.Compared[i] += logs[i].Compared;
            result.Differences[i] += logs[i].Differences;
            result.ComparedCount += logs[i].Compared;
            result.DifferenceCount += logs[i].Differences;
        }

        for (int i = 0; i < logs.Length; i++)
        {
            result.Samples.AddRange(logs[i].Samples);
        }

        return result;
    }

    /// <summary>
    /// 派生语料：把语料图形整体上抬 1 层（超出 config 的位丢弃），得到「不稳定」输入。
    /// 语料本身都是坍落稳定的，直接拿它比坍落只能验证幂等；
    /// 上抬一层后才能验证落点、侧向接触、整组下落这些行为。
    /// </summary>
    public static Result RunLifted(
        IEnumerable<(string File, long Limit, int Stride)> corpus,
        bool parallel,
        int collectDiffs)
    {
        var config = MigrationP0Tests.Config4x4;
        var context = new Context(config);

        var result = new Result();
        var logs = new DiffLog[(int)Op.Count];

        for (int i = 0; i < logs.Length; i++)
        {
            logs[i] = new DiffLog(collectDiffs);
        }

        foreach ((string file, long limit, int stride) in corpus)
        {
            List<ulong> values = ReadCorpus(file, limit);

            var shifted = new List<ulong>(values.Count);

            for (int i = 0; i < values.Count; i++)
            {
                if (stride > 1 && i % stride != 0)
                    continue;

                ulong lift = (values[i] << (2 * config.Part)) & context.TotalMask;

                if (lift != 0)
                    shifted.Add(lift);
            }

            values.Clear();

            result.CorpusCount += shifted.Count;

            if (parallel)
            {
                Parallel.For(
                    0,
                    shifted.Count,
                    () => new Accumulator(logs),
                    (index, _, accumulator) =>
                    {
                        context.CompareCollapseOnly(shifted[index], accumulator);
                        return accumulator;
                    },
                    accumulator => accumulator.Flush());
            }
            else
            {
                var accumulator = new Accumulator(logs);

                foreach (ulong value in shifted)
                {
                    context.CompareCollapseOnly(value, accumulator);
                }

                accumulator.Flush();
            }

            _ = stride;
        }

        for (int i = 0; i < logs.Length; i++)
        {
            result.Compared[i] += logs[i].Compared;
            result.Differences[i] += logs[i].Differences;
            result.ComparedCount += logs[i].Compared;
            result.DifferenceCount += logs[i].Differences;
        }

        for (int i = 0; i < logs.Length; i++)
        {
            result.Samples.AddRange(logs[i].Samples);
        }

        return result;
    }

    /// <summary>
    /// 对给定的一组 value 跑完整比对（用于穷举语料）。
    /// </summary>
    public static Result RunValues(
        IEnumerable<ulong> values,
        bool parallel,
        int collectDiffs)
    {
        var config = MigrationP0Tests.Config4x4;
        var context = new Context(config);
        var logs = new DiffLog[(int)Op.Count];

        for (int i = 0; i < logs.Length; i++)
        {
            logs[i] = new DiffLog(collectDiffs);
        }

        List<ulong> list = values.ToList();

        var result = new Result
        {
            CorpusCount = list.Count,
        };

        if (parallel)
        {
            Parallel.For(
                0,
                list.Count,
                () => new Accumulator(logs),
                (index, _, accumulator) =>
                {
                    context.Compare(list[index], accumulator);
                    return accumulator;
                },
                accumulator => accumulator.Flush());
        }
        else
        {
            var accumulator = new Accumulator(logs);

            foreach (ulong value in list)
            {
                context.Compare(value, accumulator);
            }

            accumulator.Flush();
        }

        for (int i = 0; i < logs.Length; i++)
        {
            result.Compared[i] += logs[i].Compared;
            result.Differences[i] += logs[i].Differences;
            result.ComparedCount += logs[i].Compared;
            result.DifferenceCount += logs[i].Differences;
            result.Samples.AddRange(logs[i].Samples);
        }

        return result;
    }

    private static List<ulong> ReadCorpus(string path, long limit)
    {
        var values = new List<ulong>(limit > 0 && limit < int.MaxValue ? (int)limit : 0);

        using var reader = new ShapeSetBinReader(path);

        foreach (ulong value in reader.ReadAll())
        {
            values.Add(value);

            if (limit > 0 && values.Count >= limit)
                break;
        }

        return values;
    }

    #region 单个图形的比对

    private sealed class Context
    {
        private readonly ShapeConfig _config;
        private readonly ShapeMasks _masks;
        private readonly ShapeEngine _grouped;
        private readonly ShapeEngine _simplified;
        private readonly int _part;
        private readonly int _layerCellShift;
        private readonly ShapeDocument _upperDocument;
        private readonly ulong _upperPiece;

        public ulong TotalMask => _masks.TotalMask;

        public Context(ShapeConfig config)
        {
            _config = config;
            _masks = new ShapeMasks(config);
            _grouped = ShapeEngine.Grouped(config);
            _simplified = ShapeEngine.Simplified(config);
            _part = config.Part;
            _layerCellShift = 2 * config.Part;

            // 堆叠用的规范上料：一整层普通形状（搜索里 SingleLayerPieceFactory 的「整层 shape」）。
            _upperDocument = new ShapeDocument(1, config.Part);

            for (int part = 0; part < config.Part; part++)
            {
                _upperDocument[0, part] = ShapeCell.Shape('C', 'u');
            }

            _upperPiece = BitShapeOps.Repeat((ulong)ShapeType.Shape, 2, config.Part)
                << (_layerCellShift * (config.Layer - 1));
        }

        public void Compare(ulong value, Accumulator accumulator)
        {
            int layers = ShapeValueOps.LayersOf(value, _config);

            if (layers < 1)
                layers = 1;

            ShapeDocument documentTrimmed = ShapeBridge.ToDocument(value, _config, layers);
            ShapeDocument documentFull = ShapeBridge.ToDocument(value, _config);

            CompareCollapse(value, documentTrimmed, accumulator);

            // ── 半破：西半 + 东半，两种引擎模式 ──
            /*
             * 两种引擎模式的支撑模型不同（实测结论，见报告）：
             * - Grouped 引擎的组依赖图天然保留「循环支撑」-> 对应 Physics(IncludeCycles)；
             * - Simplified 引擎只从地面向上传播支撑           -> 对应 Physics(FloorOnly)。
             * 因此半破/顶针也按模式取各自的裁判，跨模式比较只会暴露语义差异。
             */
            CutResult cutCycles = ShapePhysics.Cut(
                documentFull,
                PhysicsCollapseMode.IncludeCycles);

            CutResult cutFloor = ShapePhysics.Cut(
                documentFull,
                PhysicsCollapseMode.FloorOnly);

            if (!cutCycles.Success || !cutFloor.Success)
                throw new InvalidOperationException(cutCycles.Error ?? cutFloor.Error);

            ulong westRefCycles = ShapeBridge.ToValue(cutCycles.West!, _config);
            ulong eastRefCycles = ShapeBridge.ToValue(cutCycles.East!, _config);
            ulong westRefFloor = ShapeBridge.ToValue(cutFloor.West!, _config);
            ulong eastRefFloor = ShapeBridge.ToValue(cutFloor.East!, _config);

            ulong westGrouped = _grouped.CutValue(value);
            ulong westSimplified = _simplified.CutValue(value);

            int half = _part / 2;

            ulong eastGrouped = ShapeValueOps.RotateValue(
                _grouped.CutValue(ShapeValueOps.RotateValue(value, half, _config)),
                -half,
                _config);

            ulong eastSimplified = ShapeValueOps.RotateValue(
                _simplified.CutValue(ShapeValueOps.RotateValue(value, half, _config)),
                -half,
                _config);

            accumulator.Compare(Op.CutWestGrouped, value, westGrouped, westRefCycles, _config);
            accumulator.Compare(Op.CutWestSimplified, value, westSimplified, westRefFloor, _config);
            accumulator.Compare(Op.CutEastGrouped, value, eastGrouped, eastRefCycles, _config);
            accumulator.Compare(Op.CutEastSimplified, value, eastSimplified, eastRefFloor, _config);

            // ── 顶针 ──
            PhysicsResult pinnedCycles = ShapePhysics.Pin(
                documentFull,
                PhysicsCollapseMode.IncludeCycles);

            PhysicsResult pinnedFloor = ShapePhysics.Pin(
                documentFull,
                PhysicsCollapseMode.FloorOnly);

            if (!pinnedCycles.Success || !pinnedFloor.Success)
                throw new InvalidOperationException(pinnedCycles.Error ?? pinnedFloor.Error);

            ulong pinRefCycles = ShapeBridge.ToValue(pinnedCycles.Document!, _config);
            ulong pinRefFloor = ShapeBridge.ToValue(pinnedFloor.Document!, _config);

            accumulator.Compare(Op.PinGrouped, value, _grouped.PinValue(value), pinRefCycles, _config);
            accumulator.Compare(Op.PinSimplified, value, _simplified.PinValue(value), pinRefFloor, _config);

            // ── 堆叠：基准先坍落（旧引擎的 StackValue/搜索都是对已坍落的底料堆叠）──
            ulong baseValue = _grouped.CollapseValue(value);
            ShapeDocument baseDocument = ShapeBridge.ToDocument(baseValue, _config);

            PhysicsResult stacked = ShapePhysics.Stack(
                baseDocument,
                _upperDocument,
                _config.Layer);

            if (!stacked.Success)
                throw new InvalidOperationException(stacked.Error);

            ulong stackRef = ShapeBridge.ToValue(stacked.Document!, _config);
            ulong emptyMask = BitShapeOps.Find(baseValue, ShapeType.Empty, _config, _masks);

            ulong stackEngine = _grouped.QuickStackWithEmptyValue(
                baseValue,
                _upperPiece,
                emptyMask);

            accumulator.Compare(Op.StackGrouped, value, stackEngine, stackRef, _config);

            // ── 粘连组划分（两种引擎模式）──
            List<ulong> groupsGrouped = _grouped.GroupBy(value);
            List<ulong> groupsSimplified = _simplified.GroupBy(value);
            List<ulong> groupsRef = RefGroups(documentFull);

            accumulator.CompareGroups(Op.GroupingGrouped, value, groupsGrouped, groupsRef, _config);
            accumulator.CompareGroups(Op.GroupingSimplified, value, groupsSimplified, groupsRef, _config);

            // ── 支撑判定（四个掩码一起算一次比对）──
            var supportRef = RefSupport(documentFull);
            SupportResult supportEngine = _grouped.GetSupportResult(value);

            accumulator.CompareSupport(
                value,
                supportEngine,
                supportRef,
                _config);

            // ── 结晶 ──
            /*
             * 空图形（value == 0）没有 ShapeDocument 表示：
             * LayersOf(0) = 0，而 ShapeDocument 至少 1 层。
             * 引擎按「图形实际层数 0」处理 -> mask 为 0 -> 原样返回；
             * 基准按「1 层空文档」处理 -> 填满第一层。
             * 这是表示边界，不是引擎错误：跳过这唯一一类输入并在报告里写明。
             */
            if (value != 0)
            {
                PhysicsResult crystallized = ShapePhysics.Crystallize(documentTrimmed, 'r');

                if (!crystallized.Success)
                    throw new InvalidOperationException(crystallized.Error);

                ulong crystallizeRef = ShapeBridge.ToValue(crystallized.Document!, _config);

                accumulator.Compare(
                    Op.Crystallize,
                    value,
                    _grouped.CrystallizeValue(value),
                    crystallizeRef,
                    _config);
            }
        }

        public void CompareCollapseOnly(ulong value, Accumulator accumulator)
        {
            int layers = ShapeValueOps.LayersOf(value, _config);

            if (layers < 1)
                layers = 1;

            CompareCollapse(
                value,
                ShapeBridge.ToDocument(value, _config, layers),
                accumulator);
        }

        private void CompareCollapse(
            ulong value,
            ShapeDocument documentTrimmed,
            Accumulator accumulator)
        {
            PhysicsResult cycles = ShapePhysics.Collapse(
                documentTrimmed,
                PhysicsCollapseMode.IncludeCycles);

            PhysicsResult floor = ShapePhysics.Collapse(
                documentTrimmed,
                PhysicsCollapseMode.FloorOnly);

            if (!cycles.Success || !floor.Success)
                throw new InvalidOperationException(cycles.Error ?? floor.Error);

            ulong cyclesRef = ShapeBridge.ToValue(cycles.Document!, _config);
            ulong floorRef = ShapeBridge.ToValue(floor.Document!, _config);

            ulong grouped = _grouped.CollapseValue(value);
            ulong simplified = _simplified.CollapseValue(value);

            accumulator.Compare(Op.CollapseGroupedCycles, value, grouped, cyclesRef, _config);
            accumulator.Compare(Op.CollapseGroupedFloor, value, grouped, floorRef, _config);
            accumulator.Compare(Op.CollapseSimplifiedCycles, value, simplified, cyclesRef, _config);
            accumulator.Compare(Op.CollapseSimplifiedFloor, value, simplified, floorRef, _config);
        }

        private List<ulong> RefGroups(ShapeDocument document)
        {
            ShapeCell[,] cells = PhysicsGrid.Clone(document);

            List<List<(int Layer, int Part)>> groups = PhysicsGrid.BuildGroups(
                cells,
                document.LayerCount,
                document.PartCount);

            var masks = new List<ulong>(groups.Count);

            foreach (List<(int Layer, int Part)> group in groups)
            {
                ulong mask = 0;

                foreach ((int layer, int part) in group)
                {
                    mask |= 3UL << (2 * (layer * _part + part));
                }

                masks.Add(mask);
            }

            masks.Sort();

            return masks;
        }

        /// <summary>
        /// 支撑判定基准：按 ShapePhysics 的格子语义独立实现（不用位运算抄引擎）。
        ///
        /// SupportResult 的语义（与旧项目 BitSupportSolver 一致）：
        /// - 前提：本格是 Shape/Crystal，且正下方为空；
        /// - Left：前提 + 前一个象限（part-1）是 Shape/Crystal 且其下方非空；
        /// - Right：前提 + 后一个象限（part+1）是 Shape/Crystal 且其下方非空；
        /// - OppositeLeft：前提 + 本格是普通形状 + 对侧（part+Part/2）下方非空
        ///                 + 前一个象限下方为空 + 不是 Left；
        /// - OppositeRight：与 OppositeLeft 对称。
        /// 第 0 层下方视为地面（非空）。
        /// </summary>
        private SupportRef RefSupport(ShapeDocument document)
        {
            int layers = document.LayerCount;
            int parts = document.PartCount;

            ulong left = 0;
            ulong right = 0;
            ulong oppositeLeft = 0;
            ulong oppositeRight = 0;

            static bool IsShapeLike(CellType type)
                => type is CellType.Shape or CellType.Crystal;

            bool NotEmptyUnder(int layer, int part)
            {
                if (layer == 0)
                    return true;

                return document[layer - 1, part].Type != CellType.Empty;
            }

            bool EmptyUnder(int layer, int part)
            {
                if (layer == 0)
                    return false;

                return document[layer - 1, part].Type == CellType.Empty;
            }

            for (int layer = 0; layer < layers; layer++)
            {
                for (int part = 0; part < parts; part++)
                {
                    CellType type = document[layer, part].Type;

                    if (!IsShapeLike(type) || !EmptyUnder(layer, part))
                        continue;

                    int previous = (part - 1 + parts) % parts;
                    int next = (part + 1) % parts;
                    int opposite = (part + parts / 2) % parts;

                    ulong bit = 3UL << (2 * (layer * parts + part));

                    bool leftSupport = IsShapeLike(document[layer, previous].Type)
                        && NotEmptyUnder(layer, previous);

                    bool rightSupport = IsShapeLike(document[layer, next].Type)
                        && NotEmptyUnder(layer, next);

                    if (leftSupport)
                        left |= bit;

                    if (rightSupport)
                        right |= bit;

                    bool premise = type == CellType.Shape
                        && IsShapeLike(document[layer, opposite].Type)
                        && NotEmptyUnder(layer, opposite);

                    if (!premise)
                        continue;

                    if (IsShapeLike(document[layer, previous].Type)
                        && EmptyUnder(layer, previous)
                        && !leftSupport)
                    {
                        oppositeLeft |= bit;
                    }

                    if (IsShapeLike(document[layer, next].Type)
                        && EmptyUnder(layer, next)
                        && !rightSupport)
                    {
                        oppositeRight |= bit;
                    }
                }
            }

            return new SupportRef(left, right, oppositeLeft, oppositeRight);
        }
    }

    private readonly record struct SupportRef(
        ulong Left,
        ulong Right,
        ulong OppositeLeft,
        ulong OppositeRight);

    #endregion

    #region 统计

    private sealed class DiffLog
    {
        private readonly int _maxSamples;

        public long Compared;
        public long Differences;
        public readonly List<string> Samples = [];

        public DiffLog(int maxSamples)
        {
            _maxSamples = maxSamples;
        }

        public void Add(long compared, long differences, string? sample)
        {
            Compared += compared;
            Differences += differences;

            if (sample is not null && Samples.Count < _maxSamples)
            {
                Samples.Add(sample);
            }
        }
    }

    /// <summary>
    /// 单线程累加器：比对计数在本地累加，结束时一次性并回全局，
    /// 避免热路径上加锁。
    /// </summary>
    private sealed class Accumulator
    {
        private readonly DiffLog[] _logs;
        private readonly long[] _compared = new long[(int)Op.Count];
        private readonly long[] _differences = new long[(int)Op.Count];
        private readonly List<string>[] _samples;

        public Accumulator(DiffLog[] logs)
        {
            _logs = logs;

            _samples = new List<string>[logs.Length];

            for (int i = 0; i < logs.Length; i++)
            {
                _samples[i] = [];
            }
        }

        public void Compare(
            Op op,
            ulong value,
            ulong engine,
            ulong reference,
            ShapeConfig config,
            string? extra = null)
        {
            int index = (int)op;

            _compared[index]++;

            if (engine == reference)
                return;

            _differences[index]++;

            if (_samples[index].Count < 4)
            {
                _samples[index].Add(
                    $"{OpNames[index]}{(extra is null ? string.Empty : "[" + extra + "]")}：" +
                    $"value={value:X16} engine={engine:X16} ref={reference:X16} " +
                    $"engineCode={ShapeBridge.ToShortCode(engine, config)} " +
                    $"refCode={ShapeBridge.ToShortCode(reference, config)}");
            }
        }

        public void CompareGroups(
            Op op,
            ulong value,
            List<ulong> engine,
            List<ulong> reference,
            ShapeConfig config)
        {
            int index = (int)op;

            _compared[index]++;

            // 两边的组顺序都不保证（引擎按最低格、基准按 layer/part 扫描），
            // 比较前统一排序，比的是「组的集合」而不是生成顺序。
            List<ulong> engineSorted = [.. engine];
            engineSorted.Sort();

            List<ulong> referenceSorted = [.. reference];
            referenceSorted.Sort();

            if (engineSorted.Count == referenceSorted.Count)
            {
                bool equal = true;

                for (int i = 0; i < engineSorted.Count; i++)
                {
                    if (engineSorted[i] != referenceSorted[i])
                    {
                        equal = false;
                        break;
                    }
                }

                if (equal)
                    return;
            }

            _differences[index]++;

            if (_samples[index].Count < 4)
            {
                _samples[index].Add(
                    $"{OpNames[index]}：value={value:X16} " +
                    $"engineGroups={engine.Count} refGroups={reference.Count} " +
                    $"code={ShapeBridge.ToShortCode(value, config)}");
            }
        }

        public void CompareSupport(
            ulong value,
            SupportResult engine,
            SupportRef reference,
            ShapeConfig config)
        {
            int index = (int)Op.Support;

            _compared[index]++;

            if (engine.Left == reference.Left
                && engine.Right == reference.Right
                && engine.OppositeLeft == reference.OppositeLeft
                && engine.OppositeRight == reference.OppositeRight)
            {
                return;
            }

            _differences[index]++;

            if (_samples[index].Count < 4)
            {
                _samples[index].Add(
                    $"{OpNames[index]}：value={value:X16} " +
                    $"engine=(L:{engine.Left:X8},R:{engine.Right:X8}," +
                    $"OL:{engine.OppositeLeft:X8},OR:{engine.OppositeRight:X8}) " +
                    $"ref=(L:{reference.Left:X8},R:{reference.Right:X8}," +
                    $"OL:{reference.OppositeLeft:X8},OR:{reference.OppositeRight:X8}) " +
                    $"code={ShapeBridge.ToShortCode(value, config)}");
            }
        }

        public void Flush()
        {
            lock (_logs)
            {
                for (int i = 0; i < _logs.Length; i++)
                {
                    if (_compared[i] == 0 && _differences[i] == 0)
                        continue;

                    _logs[i].Add(
                        _compared[i],
                        _differences[i],
                        _samples[i].Count > 0 ? _samples[i][0] : null);
                }
            }
        }
    }

    #endregion
}
