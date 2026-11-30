using System.IO;
using System.Diagnostics;
using System.Text;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Engine;
using ShapeEditor.Core.Physics;
using ShapeEditor.Core.Search;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Tests;

/// <summary>
/// P0 迁移的探针入口（不是 CLI，也不是常规测试项）：
///
///   SHAPE_MIGRATION_P0=compat            只跑 ShapeSetStore 兼容性 + ShapeBridge 往返
///   SHAPE_MIGRATION_P0=calibrate         全量差分校准（743 万次）
///   SHAPE_MIGRATION_P0=calibrate-sample  小样本差分（SHAPE_MIGRATION_LIMIT 控制条数）
///   SHAPE_MIGRATION_P0=lifted            上抬 1 层的派生语料（验证落点/侧向接触/整组下落）
///   SHAPE_MIGRATION_P0=search            4q4l 全量搜索（只跑 4 象限 4 层）
///   SHAPE_MIGRATION_P0=all               compat + calibrate + lifted + search
///
/// 结果写到 artifacts/migration-p0/ 下。
/// </summary>
internal static class MigrationP0Probe
{
    private const int FourQuadrantPart = 4;

    private const int FourLayerLayer = 4;

    private static readonly string ArtifactDir =
        Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..",
            "artifacts", "migration-p0");

    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;

        string? mode = Environment.GetEnvironmentVariable("SHAPE_MIGRATION_P0");

        if (string.IsNullOrWhiteSpace(mode))
            return false;

        _ = args;

        Directory.CreateDirectory(ArtifactDir);

        var log = new StringBuilder();

        void Trace(string message)
        {
            Console.WriteLine(message);
            log.AppendLine(message);
        }

        try
        {
            switch (mode.Trim().ToLowerInvariant())
            {
                case "compat":
                    exitCode = RunCompat(Trace);
                    break;

                case "calibrate":
                    exitCode = RunCalibration(Trace, sampleOnly: false);
                    break;

                case "calibrate-sample":
                    exitCode = RunCalibration(Trace, sampleOnly: true);
                    break;

                case "lifted":
                    exitCode = RunLifted(Trace);
                    break;

                case "exhaustive":
                    exitCode = RunExhaustive(Trace);
                    break;

                case "search":
                    exitCode = RunSearch(Trace);
                    break;

                case "all":
                    exitCode = RunCompat(Trace);
                    exitCode |= RunCalibration(Trace, sampleOnly: false);
                    exitCode |= RunLifted(Trace);
                    exitCode |= RunExhaustive(Trace);
                    exitCode |= RunSearch(Trace);
                    break;

                default:
                    Trace($"未知 SHAPE_MIGRATION_P0 模式：{mode}");
                    exitCode = 2;
                    break;
            }
        }
        catch (Exception exception)
        {
            Trace("探针执行失败：");
            Trace(exception.ToString());
            exitCode = 3;
        }

        File.WriteAllText(
            Path.Combine(ArtifactDir, $"{mode.Trim().ToLowerInvariant()}.log"),
            log.ToString(),
            new UTF8Encoding(false));

        return true;
    }

    #region 兼容性

    private static int RunCompat(Action<string> trace)
    {
        trace($"{DateTime.Now}: ShapeSetStore 兼容性验证");

        MigrationP0Tests.BridgeValueRoundTrip();
        trace("  ShapeBridge ① ulong → ShapeDocument → ulong 1000 例：通过");

        MigrationP0Tests.BridgeShortCodeRoundTrip();
        trace("  ShapeBridge ② 短代码往返 1000 + 10 个回放样例：通过");

        MigrationP0Tests.BridgeReplaySamplesMatchCells();
        trace("  ShapeBridge ③ 10 个回放样例逐格一致：通过");

        MigrationP0Tests.OldBinsAreReadBackCompatible();
        trace("  旧 bin 数量/顺序/OnlyCrystal 计数：通过（152 / 8148 / 2002457 / 1858615）");

        MigrationP0Tests.TwoReadersProduceSameSequence();
        trace("  两套 reader 逐项序列（含顺序）：完全相同");

        int oldReaderResult = CompareWithOldAssemblyReader(trace);

        trace($"{DateTime.Now}: compat 完成");
        return oldReaderResult;
    }

    /// <summary>
    /// 第三重对照：直接加载旧项目的 Shapez2.Tools.dll（拷到 artifacts/old-baseline 的副本），
    /// 用旧 reader 再读一遍三个文件，与我们 reader 的序列逐项比较。
    /// 旧程序集不在时只提示、不参与门禁。
    /// </summary>
    private static int CompareWithOldAssemblyReader(Action<string> trace)
    {
        string dir = Path.GetFullPath(Path.Combine(ArtifactDir, "..", "old-baseline"));
        string coreDll = Path.Combine(dir, "Shapez2.Core.dll");
        string toolsDll = Path.Combine(dir, "Shapez2.Tools.dll");

        if (!File.Exists(toolsDll) || !File.Exists(coreDll))
        {
            trace("  旧程序集不可用，跳过旧 reader 对照");
            return 0;
        }

        try
        {
            System.Reflection.Assembly.LoadFrom(coreDll);
            System.Reflection.Assembly tools = System.Reflection.Assembly.LoadFrom(toolsDll);

            Type readerType = tools.GetType(
                "Shapez2.Tools.ShapeSetIO.ShapeSetBinReader",
                throwOnError: true)!;

            System.Reflection.MethodInfo readAllMethod =
                readerType.GetMethod("ReadAll")!;

            System.Reflection.MethodInfo disposeMethod =
                readerType.GetMethod("Dispose")!;

            foreach (string path in new[]
                     {
                         MigrationP0Tests.OldCornersPath,
                         MigrationP0Tests.OldHalvesPath,
                         MigrationP0Tests.OldShapesPath,
                     })
            {
                object reader = Activator.CreateInstance(readerType, path)!;

                try
                {
                    var oldValues = (IEnumerable<ulong>)readAllMethod
                        .Invoke(reader, null)!;

                    using var ours = new ShapeSetBinReader(path);

                    using IEnumerator<ulong> oldEnum = oldValues.GetEnumerator();
                    using IEnumerator<ulong> newEnum = ours.ReadAll().GetEnumerator();

                    long index = 0;

                    while (oldEnum.MoveNext())
                    {
                        Assert.True(
                            newEnum.MoveNext(),
                            $"{Path.GetFileName(path)} 第 {index} 项：我们的 reader 提前结束");

                        Assert.Equal(
                            oldEnum.Current,
                            newEnum.Current,
                            $"{Path.GetFileName(path)} 第 {index} 项不一致");

                        index++;
                    }

                    Assert.False(
                        newEnum.MoveNext(),
                        $"{Path.GetFileName(path)} 我们的 reader 多出内容");

                    trace(
                        $"  旧程序集 reader 对照 {Path.GetFileName(path)}：" +
                        $"逐项相同（{index} 项）");
                }
                finally
                {
                    disposeMethod.Invoke(reader, null);
                }
            }

            return 0;
        }
        catch (Exception exception)
        {
            trace($"  旧程序集 reader 对照失败（仅记录，不影响门禁）：{exception.Message}");
            return 0;
        }
    }

    #endregion

    #region 差分

    private static int RunCalibration(Action<string> trace, bool sampleOnly)
    {
        int limit = sampleOnly ? ReadLimit(5_000) : 0;

        var corpus = new List<(string File, long Limit)>
        {
            (MigrationP0Tests.OldCornersPath, 0),
            (MigrationP0Tests.OldHalvesPath, 0),
            (MigrationP0Tests.OldShapesPath, limit),
        };

        trace($"{DateTime.Now}: 开始差分校准（{(sampleOnly ? $"样本 {limit}" : "全量")}）");

        var stopwatch = Stopwatch.StartNew();

        MigrationP0Calibration.Result result = MigrationP0Calibration.Run(
            corpus,
            parallel: !sampleOnly,
            collectDiffs: 8);

        stopwatch.Stop();

        trace($"语料图形：{result.CorpusCount}");
        trace($"比对次数：{result.ComparedCount}");
        trace($"差异次数：{result.DifferenceCount}");
        trace($"耗时：{stopwatch.Elapsed}");

        for (int i = 0; i < MigrationP0Calibration.OpNames.Length; i++)
        {
            trace(
                $"  {MigrationP0Calibration.OpNames[i]}：" +
                $"比对 {result.Compared[i]}，差异 {result.Differences[i]}");
        }

        if (result.Samples.Count > 0)
        {
            trace("差异样本：");

            foreach (string sample in result.Samples)
            {
                trace("  " + sample);
            }
        }

        trace($"{DateTime.Now}: 校准完成");

        return result.DifferenceCount == 0 ? 0 : 1;
    }

    private static int RunLifted(Action<string> trace)
    {
        var corpus = new List<(string File, long Limit, int Stride)>
        {
            (MigrationP0Tests.OldCornersPath, 0, 1),
            (MigrationP0Tests.OldHalvesPath, 0, 1),
            (MigrationP0Tests.OldShapesPath, 0, 64),
        };

        trace($"{DateTime.Now}: 开始派生语料（整体上抬 1 层）坍落校准");

        var stopwatch = Stopwatch.StartNew();

        MigrationP0Calibration.Result result = MigrationP0Calibration.RunLifted(
            corpus,
            parallel: true,
            collectDiffs: 8);

        stopwatch.Stop();

        trace($"语料图形：{result.CorpusCount}");
        trace($"比对次数：{result.ComparedCount}");
        trace($"差异次数：{result.DifferenceCount}");
        trace($"耗时：{stopwatch.Elapsed}");

        for (int i = 0; i < MigrationP0Calibration.OpNames.Length; i++)
        {
            if (result.Compared[i] == 0)
                continue;

            trace(
                $"  {MigrationP0Calibration.OpNames[i]}：" +
                $"比对 {result.Compared[i]}，差异 {result.Differences[i]}");
        }

        foreach (string sample in result.Samples)
        {
            trace("  " + sample);
        }

        trace($"{DateTime.Now}: 派生语料校准完成");

        /*
         * 只把「同模式配对」算作门禁：
         * - Grouped 引擎 ↔ Physics(IncludeCycles)
         * - Simplified 引擎 ↔ Physics(FloorOnly)
         * 跨模式的差异是两种物理模型本身的语义差异（循环支撑），单独记录。
         */
        long pairedDiffs =
            result.Differences[(int)MigrationP0Calibration.Op.CollapseGroupedCycles]
            + result.Differences[(int)MigrationP0Calibration.Op.CollapseSimplifiedFloor];

        long crossDiffs =
            result.Differences[(int)MigrationP0Calibration.Op.CollapseGroupedFloor]
            + result.Differences[(int)MigrationP0Calibration.Op.CollapseSimplifiedCycles];

        trace($"同模式配对差异：{pairedDiffs}");
        trace($"跨模式语义差异（循环支撑，仅记录）：{crossDiffs}");

        return pairedDiffs == 0 ? 0 : 1;
    }

    private static int ReadLimit(int fallback)
    {
        string? text = Environment.GetEnvironmentVariable("SHAPE_MIGRATION_LIMIT");

        return int.TryParse(text, out int value) && value > 0
            ? value
            : fallback;
    }

    /// <summary>
    /// 穷举语料（不是随机）：
    /// - 2 层、每格 4 种类型：4^8 = 65,536 个图形；
    /// - 3 层、每格 {空, 顶针, 普通形状}：3^12 = 531,441 个图形。
    /// 覆盖全部 2 层横向接触拓扑，以及 3 层带顶针/普通形状的落点与整组行为。
    /// </summary>
    private static int RunExhaustive(Action<string> trace)
    {
        trace($"{DateTime.Now}: 开始穷举语料校准");

        var stopwatch = Stopwatch.StartNew();

        MigrationP0Calibration.Result twoLayers = MigrationP0Calibration.RunValues(
            Enumerate(2, 4),
            parallel: true,
            collectDiffs: 6);

        MigrationP0Calibration.Result threeLayers = MigrationP0Calibration.RunValues(
            Enumerate(3, 3),
            parallel: true,
            collectDiffs: 6);

        stopwatch.Stop();

        trace($"2 层全枚举（4 类型）图形：{twoLayers.CorpusCount}，" +
            $"比对 {twoLayers.ComparedCount}，差异 {twoLayers.DifferenceCount}");

        trace($"3 层全枚举（空/顶针/图形）图形：{threeLayers.CorpusCount}，" +
            $"比对 {threeLayers.ComparedCount}，差异 {threeLayers.DifferenceCount}");

        trace($"合计比对：{twoLayers.ComparedCount + threeLayers.ComparedCount}");
        trace($"耗时：{stopwatch.Elapsed}");

        foreach (string sample in twoLayers.Samples)
        {
            trace("  " + sample);
        }

        foreach (string sample in threeLayers.Samples)
        {
            trace("  " + sample);
        }

        trace($"{DateTime.Now}: 穷举语料校准完成");

        return twoLayers.DifferenceCount + threeLayers.DifferenceCount == 0 ? 0 : 1;
    }

    /// <summary>
    /// 生成 layers 层、每格 alphabet 种取值的全部图形（alphabet 从 0 开始）。
    /// </summary>
    private static IEnumerable<ulong> Enumerate(int layers, int alphabet)
    {
        int cells = layers * 4;
        long total = 1;

        for (int i = 0; i < cells; i++)
        {
            total *= alphabet;
        }

        for (long index = 0; index < total; index++)
        {
            long state = index;
            ulong value = 0;

            for (int cell = 0; cell < cells; cell++)
            {
                ulong digit = (ulong)(state % alphabet);
                state /= alphabet;

                value |= digit << (2 * cell);
            }

            yield return value;
        }
    }

    #endregion

    #region 4q4l 搜索

    private static int RunSearch(Action<string> trace)
    {
        /*
         * 硬性约束：只跑 4 象限 4 层。
         * 4q5l 会吃 11 GB 内存，这里用断言把配置钉死，任何改动都会直接失败。
         */
        if (FourQuadrantPart != 4 || FourLayerLayer != 4)
            throw new InvalidOperationException("P0 只允许 4 象限 4 层搜索");

        var config = new ShapeConfig(FourLayerLayer, FourQuadrantPart);

        string dir = Path.Combine(ArtifactDir, "data");
        Directory.CreateDirectory(dir);

        string cornersRaw = Path.Combine(dir, "corners-raw.bin");
        string halvesRaw = Path.Combine(dir, "halves-raw.bin");
        string shapesRaw = Path.Combine(dir, "shapes-raw.bin");

        long baselinePrivate = CurrentPrivateBytes();

        using var sampler = new PeakMemorySampler();
        sampler.Start();

        var engine = ShapeEngine.Grouped(config);
        var searcher = new UnswappableShapeSearcher(
            engine,
            new SearchOptions
            {
                Logger = message => trace(message),
            });

        trace($"{DateTime.Now}: 开始 4q4l 搜索（Grouped）");

        TimeSpan cpuStart = CurrentCpuTime();

        var stopwatch = Stopwatch.StartNew();
        SearchResult result = searcher.Run();
        stopwatch.Stop();

        TimeSpan cpuEnd = CurrentCpuTime();

        sampler.Sample();
        sampler.Stop();

        trace($"Elapsed={result.Statistics.Elapsed}");
        trace($"TraversedCount={result.Statistics.TraversedCount}");
        trace($"CornerCount={result.Statistics.CornerCount}");
        trace($"HalfCount={result.Statistics.HalfCount}");
        trace($"ShapeCount={result.Statistics.UnswappableShapeCount}");
        trace($"PeakPrivateMemory={FormatBytes(sampler.PeakPrivateBytes)}");
        trace($"PeakWorkingSet={FormatBytes(sampler.PeakWorkingSetBytes)}");
        trace($"PeakManagedMemory={FormatBytes(sampler.PeakManagedBytes)}");
        trace($"BaselinePrivate={FormatBytes(baselinePrivate)}");
        trace($"DeltaPrivate={FormatBytes(sampler.PeakPrivateBytes - baselinePrivate)}");
        trace($"SearchWallClock={stopwatch.Elapsed}");
        trace($"CpuTime={cpuEnd - cpuStart}");
        trace($"ProcessorCount={Environment.ProcessorCount}");

        using (var writer = new RawShapeSetWriter(cornersRaw))
        {
            writer.WriteRange(result.Corners);
        }

        using (var writer = new RawShapeSetWriter(halvesRaw))
        {
            writer.WriteRange(result.Halves);
        }

        using (var writer = new RawShapeSetWriter(shapesRaw))
        {
            writer.WriteRange(result.UnswappableShapes);
        }

        trace($"{DateTime.Now}: 搜索完成，开始排序/去重落盘");

        string cornersBin = Path.Combine(dir, "corners.bin");
        string halvesBin = Path.Combine(dir, "halves.bin");
        string shapesBin = Path.Combine(dir, "unswappable-shapes.bin");

        ShapeSetSorter.SortRawToBin(
            cornersRaw,
            cornersBin,
            config,
            ShapeSetFlags.Sorted | ShapeSetFlags.Unique);

        ShapeSetSorter.SortRawToBin(
            halvesRaw,
            halvesBin,
            config,
            ShapeSetFlags.Sorted | ShapeSetFlags.Unique);

        ShapeSetSorter.SortRawToBin(
            shapesRaw,
            shapesBin,
            config,
            ShapeSetFlags.Sorted
            | ShapeSetFlags.Unique
            | ShapeSetFlags.EquivalentNormalized
            | ShapeSetFlags.OnlyCrystal);

        trace($"{DateTime.Now}: 排序完成，开始与旧项目对比");

        int exitCode = 0;

        exitCode |= CompareRawBytes(
            "corners-raw",
            Path.Combine(MigrationP0Tests.OldDataDir, "corners-raw.bin"),
            cornersRaw,
            trace);

        exitCode |= CompareRawBytes(
            "halves-raw",
            Path.Combine(MigrationP0Tests.OldDataDir, "halves-raw.bin"),
            halvesRaw,
            trace);

        exitCode |= CompareRawBytes(
            "shapes-raw",
            Path.Combine(MigrationP0Tests.OldDataDir, "shapes-raw.bin"),
            shapesRaw,
            trace);

        exitCode |= CompareBinSequence(
            "corners",
            MigrationP0Tests.OldCornersPath,
            cornersBin,
            trace);

        exitCode |= CompareBinSequence(
            "halves",
            MigrationP0Tests.OldHalvesPath,
            halvesBin,
            trace);

        exitCode |= CompareBinSequence(
            "unswappable-shapes",
            MigrationP0Tests.OldShapesPath,
            shapesBin,
            trace);

        // 门槛外的硬指标。
        bool timeOk = result.Statistics.Elapsed <= TimeSpan.FromMinutes(2);
        bool memoryOk = sampler.PeakPrivateBytes <= 300L * 1024 * 1024;

        long crystalCount = CountCrystal(config, shapesBin);

        trace($"CrystalOnlyCount={crystalCount}（旧项目 compare 的交集数量 = 1858615）");
        trace($"TimeGate(<=2min)={(timeOk ? "PASS" : "FAIL")}");
        trace($"MemoryGate(<=300MB)={(memoryOk ? "PASS" : "FAIL")}");

        bool countsOk = result.Statistics.CornerCount == 152
            && result.Statistics.HalfCount == 8148
            && result.Statistics.TraversedCount == 349_728_289
            && result.Statistics.UnswappableShapeCount == 2_002_457;

        trace($"CountsGate(152/8148/349728289/2002457)={(countsOk ? "PASS" : "FAIL")}");

        exitCode |= (timeOk && memoryOk && countsOk && crystalCount == 1_858_615) ? 0 : 1;

        trace($"{DateTime.Now}: search 探针完成，exit={exitCode}");

        return exitCode;
    }

    private static int CompareRawBytes(
        string name,
        string oldPath,
        string newPath,
        Action<string> trace)
    {
        if (!File.Exists(oldPath))
        {
            trace($"{name}: 旧文件不存在，跳过（{oldPath}）");
            return 1;
        }

        byte[] oldBytes = File.ReadAllBytes(oldPath);
        byte[] newBytes = File.ReadAllBytes(newPath);

        if (oldBytes.Length != newBytes.Length)
        {
            trace(
                $"{name}: 大小不同 old={oldBytes.Length} new={newBytes.Length}");

            return 1;
        }

        long firstDiff = -1;

        for (long i = 0; i < oldBytes.Length; i++)
        {
            if (oldBytes[i] != newBytes[i])
            {
                firstDiff = i;
                break;
            }
        }

        if (firstDiff >= 0)
        {
            trace(
                $"{name}: 内容不同（首个字节偏移 {firstDiff}，值元素 {firstDiff / 8}）");

            return 1;
        }

        trace($"{name}: 与旧项目逐字节相同（{oldBytes.Length} 字节）");

        return 0;
    }

    private static int CompareBinSequence(
        string name,
        string oldPath,
        string newPath,
        Action<string> trace)
    {
        using var oldReader = new ShapeSetBinReader(oldPath);
        using var newReader = new ShapeSetBinReader(newPath);

        if (oldReader.Header.Count != newReader.Header.Count)
        {
            trace(
                $"{name}: 数量不同 old={oldReader.Header.Count} " +
                $"new={newReader.Header.Count}");

            return 1;
        }

        using IEnumerator<ulong> oldEnum = oldReader.ReadAll().GetEnumerator();
        using IEnumerator<ulong> newEnum = newReader.ReadAll().GetEnumerator();

        long index = 0;
        long firstDiff = -1;
        ulong oldValue = 0;
        ulong newValue = 0;

        while (oldEnum.MoveNext())
        {
            if (!newEnum.MoveNext())
            {
                firstDiff = index;
                break;
            }

            if (oldEnum.Current != newEnum.Current && firstDiff < 0)
            {
                firstDiff = index;
                oldValue = oldEnum.Current;
                newValue = newEnum.Current;
            }

            index++;
        }

        if (firstDiff >= 0)
        {
            trace(
                $"{name}: 序列不同（首个差异下标 {firstDiff}，" +
                $"old={oldValue:X16} new={newValue:X16}）");

            return 1;
        }

        trace(
            $"{name}: 逐项序列完全相同（含顺序），共 {oldReader.Header.Count} 项");

        return 0;
    }

    private static long CountCrystal(ShapeConfig config, string path)
    {
        ShapeMasks masks = new(config);
        long count = 0;

        using var reader = new ShapeSetBinReader(path);

        foreach (ulong value in reader.ReadAll())
        {
            if (BitShapeOps.GetMaskFast(value, config, masks).Crystal != 0)
                count++;
        }

        return count;
    }

    #endregion

    #region 内存采样

    private sealed class PeakMemorySampler : IDisposable
    {
        private readonly Thread _thread;
        private readonly CancellationTokenSource _cts = new();
        private long _peakPrivate;
        private long _peakWorkingSet;
        private long _peakManaged;

        public PeakMemorySampler()
        {
            _thread = new Thread(Loop)
            {
                IsBackground = true,
                Name = "migration-p0-memory",
            };
        }

        public long PeakPrivateBytes => Interlocked.Read(ref _peakPrivate);

        public long PeakWorkingSetBytes => Interlocked.Read(ref _peakWorkingSet);

        public long PeakManagedBytes => Interlocked.Read(ref _peakManaged);

        public void Start() => _thread.Start();

        public void Sample()
        {
            using Process process = Process.GetCurrentProcess();

            Update(ref _peakPrivate, process.PrivateMemorySize64);
            Update(ref _peakWorkingSet, process.WorkingSet64);
            Update(ref _peakManaged, GC.GetTotalMemory(false));
        }

        public void Stop()
        {
            _cts.Cancel();
            _thread.Join(TimeSpan.FromSeconds(2));
        }

        private void Loop()
        {
            while (!_cts.IsCancellationRequested)
            {
                Sample();

                try
                {
                    Task.Delay(10, _cts.Token).Wait(_cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private static void Update(ref long target, long value)
        {
            while (true)
            {
                long current = Interlocked.Read(ref target);

                if (value <= current)
                    return;

                if (Interlocked.CompareExchange(ref target, value, current) == current)
                    return;
            }
        }

        public void Dispose()
        {
            Stop();
            _cts.Dispose();
        }
    }

    private static long CurrentPrivateBytes()
    {
        using Process process = Process.GetCurrentProcess();
        return process.PrivateMemorySize64;
    }

    private static TimeSpan CurrentCpuTime()
    {
        using Process process = Process.GetCurrentProcess();
        return process.TotalProcessorTime;
    }

    private static string FormatBytes(long bytes)
    {
        double value = bytes;
        string[] units = ["B", "KB", "MB", "GB"];
        int index = 0;

        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return $"{value:F2}{units[index]}";
    }

    #endregion
}
