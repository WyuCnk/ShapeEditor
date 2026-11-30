using System.Diagnostics;
using System.IO;
using System.Text;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Research.Compare;
using ShapeEditor.Core.Research.Search;
using ShapeEditor.Core.Research.Sets;
using ShapeEditor.Core.Research.Verify;
using ShapeEditor.Core.Search;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Tests;

/// <summary>
/// P1 迁移探针（不是 CLI，也不是常规测试项）：
///
///   SHAPE_MIGRATION_P1=search   只跑 4 象限 4 层全量搜索 + 6 文件对照 + Compare/Verify
///   SHAPE_MIGRATION_P1=all      同 search（保留入口，便于以后加模式）
///
/// 硬约束：
/// - 只允许 4 象限 4 层；4q5l 峰值约 11 GB，探针里没有入口。
/// - 服务层不写文件；落盘和对照全部由本探针完成（模拟未来 CLI 的职责）。
///
/// 结果写到 artifacts/migration-p1/。
/// </summary>
internal static class MigrationP1Probe
{
    private const int FourQuadrantPart = 4;

    private const int FourLayerLayer = 4;

    private const string OldDataDirFromE =
        @"E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l4\grouped";

    private static readonly string ArtifactDir =
        Path.GetFullPath(
            Path.Combine(
                AppContext.BaseDirectory,
                "..", "..", "..", "..",
                "artifacts", "migration-p1"));

    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;

        string? mode = Environment.GetEnvironmentVariable("SHAPE_MIGRATION_P1");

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
                case "search":
                case "all":
                    exitCode = RunSearch(Trace);
                    break;

                default:
                    Trace($"未知 SHAPE_MIGRATION_P1 模式：{mode}");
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
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        return true;
    }

    private static int RunSearch(Action<string> trace)
    {
        /*
         * 硬性约束：P1 回归只跑 4 象限 4 层。
         * 4q5l 需要 11 GB 内存，绝对不允许在普通开发机上跑。
         */
        if (FourQuadrantPart != 4 || FourLayerLayer != 4)
            throw new InvalidOperationException("P1 只允许 4 象限 4 层搜索");

        string oldDir = ResolveOldDataDir();

        trace($"{DateTime.Now}: P1 服务层 4q4l 回归");
        trace($"旧数据目录：{oldDir}");

        var config = new ShapeConfig(FourLayerLayer, FourQuadrantPart);

        string dir = Path.Combine(ArtifactDir, "data");
        Directory.CreateDirectory(dir);

        string cornersRaw = Path.Combine(dir, "corners-raw.bin");
        string halvesRaw = Path.Combine(dir, "halves-raw.bin");
        string shapesRaw = Path.Combine(dir, "shapes-raw.bin");

        long baselinePrivate = CurrentPrivateBytes();

        using var sampler = new PeakMemorySampler();
        sampler.Start();

        var progressCount = 0;

        var searchProgress = new ActionProgress<SearchProgress>(progress =>
        {
            progressCount++;

            trace(
                $"  [progress/{progress.Phase}] " +
                $"traversed={progress.TraversedCount}, " +
                $"corners={progress.CornerCount}, halves={progress.HalfCount}, " +
                $"shapes={progress.ShapeCount}, queue={progress.QueueCount}, " +
                $"managed={FormatBytes(progress.ManagedMemoryBytes)}, " +
                $"elapsed={progress.Elapsed}");
        });

        var service = new UnswappableSearchService();

        trace($"{DateTime.Now}: 开始 4q4l 搜索（Grouped，通过 UnswappableSearchService）");

        TimeSpan cpuStart = CurrentCpuTime();
        var stopwatch = Stopwatch.StartNew();

        SearchResult result = service.Run(
            new SearchOptions
            {
                Layer = FourLayerLayer,
                Part = FourQuadrantPart,
                Dataset = SearchDataset.Grouped,
                Logger = message => trace(message),
                Progress = searchProgress,
            });

        stopwatch.Stop();
        TimeSpan cpuEnd = CurrentCpuTime();

        sampler.Sample();
        sampler.Stop();

        trace($"Elapsed={result.Statistics.Elapsed}");
        trace($"SearchWallClock={stopwatch.Elapsed}");
        trace($"TraversedCount={result.Statistics.TraversedCount}");
        trace($"CornerCount={result.Statistics.CornerCount}");
        trace($"HalfCount={result.Statistics.HalfCount}");
        trace($"ShapeCount={result.Statistics.UnswappableShapeCount}");
        trace($"ProgressReports={progressCount}");
        trace($"PeakPrivateMemory={FormatBytes(sampler.PeakPrivateBytes)}");
        trace($"PeakWorkingSet={FormatBytes(sampler.PeakWorkingSetBytes)}");
        trace($"PeakManagedMemory={FormatBytes(sampler.PeakManagedBytes)}");
        trace($"BaselinePrivate={FormatBytes(baselinePrivate)}");
        trace($"DeltaPrivate={FormatBytes(sampler.PeakPrivateBytes - baselinePrivate)}");
        trace($"CpuTime={cpuEnd - cpuStart}");
        trace($"ProcessorCount={Environment.ProcessorCount}");

        trace($"{DateTime.Now}: 搜索完成，开始按服务层集合落盘");

        using (var writer = new RawShapeSetWriter(cornersRaw))
        {
            writer.WriteRange(result.Corners.StreamItems());
        }

        using (var writer = new RawShapeSetWriter(halvesRaw))
        {
            writer.WriteRange(result.Halves.StreamItems());
        }

        using (var writer = new RawShapeSetWriter(shapesRaw))
        {
            writer.WriteRange(result.UnswappableShapes.StreamItems());
        }

        string cornersBin = Path.Combine(dir, "corners.bin");
        string halvesBin = Path.Combine(dir, "halves.bin");
        string shapesBin = Path.Combine(dir, "unswappable-shapes.bin");

        WriteSortedBin(cornersBin, result.Corners, config);
        WriteSortedBin(halvesBin, result.Halves, config);
        WriteSortedBin(shapesBin, result.UnswappableShapes, config);

        trace($"{DateTime.Now}: 落盘完成，开始与旧项目 6 个文件对照");

        int exitCode = 0;

        exitCode |= CompareRawBytes("corners-raw", Path.Combine(oldDir, "corners-raw.bin"), cornersRaw, trace);
        exitCode |= CompareRawBytes("halves-raw", Path.Combine(oldDir, "halves-raw.bin"), halvesRaw, trace);
        exitCode |= CompareRawBytes("shapes-raw", Path.Combine(oldDir, "shapes-raw.bin"), shapesRaw, trace);

        exitCode |= CompareBinSequence("corners", Path.Combine(oldDir, "corners.bin"), cornersBin, trace);
        exitCode |= CompareBinSequence("halves", Path.Combine(oldDir, "halves.bin"), halvesBin, trace);
        exitCode |= CompareBinSequence("unswappable-shapes", Path.Combine(oldDir, "unswappable-shapes.bin"), shapesBin, trace);

        trace($"{DateTime.Now}: 开始有序双流 MergeJoin：新 sorted bin vs 旧 sorted bin");

        exitCode |= MergeJoinAgainstOld(
            "corners",
            Path.Combine(oldDir, "corners.bin"),
            cornersBin,
            trace);

        exitCode |= MergeJoinAgainstOld(
            "halves",
            Path.Combine(oldDir, "halves.bin"),
            halvesBin,
            trace);

        exitCode |= MergeJoinAgainstOld(
            "unswappable-shapes",
            Path.Combine(oldDir, "unswappable-shapes.bin"),
            shapesBin,
            trace);

        trace($"{DateTime.Now}: 开始 Compare 服务（集合版，小集合）：新集合 vs 旧 sorted bin");

        exitCode |= CompareServiceAgainstOld(
            "corners",
            result.Corners,
            Path.Combine(oldDir, "corners.bin"),
            trace);

        exitCode |= CompareServiceAgainstOld(
            "halves",
            result.Halves,
            Path.Combine(oldDir, "halves.bin"),
            trace);

        long crystalCount = CountCrystal(config, shapesBin);

        trace($"CrystalOnlyCount={crystalCount}（旧项目 compare 交集口径 = 1858615）");

        bool countsOk = result.Statistics.CornerCount == 152
            && result.Statistics.HalfCount == 8148
            && result.Statistics.TraversedCount == 349_728_289
            && result.Statistics.UnswappableShapeCount == 2_002_457
            && crystalCount == 1_858_615;

        trace($"CountsGate(152/8148/349728289/2002457/1858615)={(countsOk ? "PASS" : "FAIL")}");

        exitCode |= countsOk ? 0 : 1;

        trace($"{DateTime.Now}: 开始 Verify 服务：canonical 全量 + stable 小样本");

        var verifyProgress = new ActionProgress<VerifyProgress>(progress =>
        {
            trace(
                $"  [verify] {progress.ProcessedCount}/{progress.TotalCount}，" +
                $"通过 {progress.PassedCount}，失败 {progress.FailedCount}，" +
                $"managed={FormatBytes(progress.ManagedMemoryBytes)}");
        });

        var verifyService = new VerifyService();

        VerifyReport canonical = verifyService.Run(
            result.UnswappableShapes,
            config,
            new VerifyOptions
            {
                Experiment = "canonical",
                ProgressInterval = 500_000,
                Progress = verifyProgress,
            });

        trace($"VerifyCanonical={canonical.Describe()}");
        trace($"VerifyCanonicalFirstFailureRule={string.Join(",", canonical.FirstFailureRuleIds)}");

        VerifyReport stableCorners = verifyService.Run(
            result.Corners,
            config,
            new VerifyOptions
            {
                Experiment = "stable",
            });

        trace($"VerifyStableCorners={stableCorners.Describe()}");

        // 父任务要求的流式黑箱入口：规则由 ExperimentRegistry 生成。
        Func<ShapeDocument, bool> documentCheck =
            ExperimentRegistry.CreateDocumentCheck("in-range", config);

        VerifyReport streamedCorners = verifyService.Run(
            result.Corners.Stream(),
            config,
            documentCheck);

        trace($"VerifyStreamedCorners={streamedCorners.Describe()}");

        exitCode |= canonical.AllPassed ? 0 : 1;
        exitCode |= streamedCorners.AllPassed ? 0 : 1;

        trace($"RulesSnapshot: {string.Join(" | ", canonical.RuleSnapshot)}");

        trace($"{DateTime.Now}: P1 探针完成，exit={exitCode}");

        return exitCode;
    }

    private static string ResolveOldDataDir()
    {
        if (Directory.Exists(OldDataDirFromE))
            return OldDataDirFromE;

        string fallback = Path.GetFullPath(
            Path.Combine(
                ArtifactDir,
                "..", "old-baseline", "data", "p4_l4", "grouped"));

        if (Directory.Exists(fallback))
            return fallback;

        throw new DirectoryNotFoundException(
            "找不到旧项目 4q4l 数据目录：" +
            $"{OldDataDirFromE} 或 {fallback}");
    }

    private static void WriteSortedBin(
        string path,
        ShapeSet set,
        ShapeConfig config)
    {
        /*
         * flags 与旧项目 grouped-sort 一致：
         * corners/halves 只写 Sorted | Unique；
         * shapes 还带 EquivalentNormalized | OnlyCrystal。
         * OnlyCrystal 在旧项目里只是元信息，不做过滤。
         */
        ShapeSetFlags flags = ShapeSetFlags.Sorted | ShapeSetFlags.Unique;

        if (path.EndsWith("unswappable-shapes.bin", StringComparison.Ordinal))
        {
            flags |= ShapeSetFlags.EquivalentNormalized | ShapeSetFlags.OnlyCrystal;
        }

        using var writer = new ShapeSetBinWriter(path, config, flags);
        writer.WriteRange(set.Sort().StreamItems());
    }

    private static int MergeJoinAgainstOld(
        string name,
        string oldPath,
        string newPath,
        Action<string> trace)
    {
        using var oldStream = ShapeSetStore.OpenBatches(oldPath);
        using var newStream = ShapeSetStore.OpenBatches(newPath);

        if (oldStream.Header.Count != newStream.Header.Count)
        {
            trace($"{name}: MergeJoin 数量不同 old={oldStream.Header.Count} new={newStream.Header.Count}");
            return 1;
        }

        ComparisonResult comparison = ShapeSetComparer.MergeJoin(
            oldStream.Batches,
            newStream.Batches);

        trace(
            $"{name}: MergeJoin OnlyA={comparison.OnlyACount}, " +
            $"OnlyB={comparison.OnlyBCount}, Both={comparison.BothCount}, " +
            $"count={oldStream.Header.Count}, " +
            $"differenceSets={(comparison.HasDifferenceSets ? "yes" : "no")}");

        if (!comparison.AreEqual || comparison.BothCount != oldStream.Header.Count)
        {
            trace($"{name}: MergeJoin 判定集合不相等");
            return 1;
        }

        trace($"{name}: MergeJoin 逐项相等（O(1) 内存，不建集合）");

        return 0;
    }

    private static int CompareServiceAgainstOld(
        string name,
        ShapeSet newSet,
        string oldPath,
        Action<string> trace)
    {
        ShapeSet oldSet = ReadShapeSet(oldPath);

        ComparisonResult comparison = ShapeSetComparer.Compare(newSet, oldSet);

        trace(
            $"{name}: Compare 服务 OnlyA={comparison.OnlyACount}, " +
            $"OnlyB={comparison.OnlyBCount}, Both={comparison.BothCount}, " +
            $"new={newSet.Count}, old={oldSet.Count}");

        if (!comparison.AreEqual || comparison.BothCount != newSet.Count)
        {
            trace($"{name}: Compare 服务判定集合不相等");

            if (comparison.OnlyACount > 0)
                trace($"  首个 OnlyA={comparison.OnlyA!.Sort().ToArray()[0]:X16}");

            if (comparison.OnlyBCount > 0)
                trace($"  首个 OnlyB={comparison.OnlyB!.Sort().ToArray()[0]:X16}");

            return 1;
        }

        trace($"{name}: Compare 服务逐项相等（OnlyA=0, OnlyB=0, Both={comparison.BothCount}）");

        return 0;
    }

    private static ShapeSet ReadShapeSet(string path)
    {
        using var reader = new ShapeSetBinReader(path);

        var values = new List<ulong>((int)reader.Header.Count);

        foreach (ulong value in reader.ReadAll())
            values.Add(value);

        return new ShapeSet(values);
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
            trace($"{name}: 大小不同 old={oldBytes.Length} new={newBytes.Length}");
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
            trace($"{name}: 内容不同（首个字节偏移 {firstDiff}，值元素 {firstDiff / 8}）");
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
            trace($"{name}: 数量不同 old={oldReader.Header.Count} new={newReader.Header.Count}");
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

        trace($"{name}: 逐项序列完全相同（含顺序），共 {oldReader.Header.Count} 项");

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

    private sealed class ActionProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;

        public ActionProgress(Action<T> action)
        {
            _action = action;
        }

        public void Report(T value) => _action(value);
    }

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
                Name = "migration-p1-memory",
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
}
