using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ShapeEditor.Cli;
using ShapeEditor.Core.Collections;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Research.Compare;
using ShapeEditor.Core.Research.Search;
using ShapeEditor.Core.Research.Sets;
using ShapeEditor.Core.Search;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Tests;

/// <summary>
/// 搜索性能/内存探针（不是常规测试项）。
///
/// 触发方式：
///   SHAPE_SEARCH_PERF=1（或 run）
///
/// 可调环境变量：
///   SHAPE_SEARCH_LAYER / SHAPE_SEARCH_PART / SHAPE_SEARCH_DATASET
///       尺寸，默认 4/4/grouped。硬性拒绝 Layer * Part &gt; 16 的配置
///       （4q5l = 4×5 = 20 会爆 11 GB，不允许在本机跑）。
///   SHAPE_SEARCH_TAG
///       报告目录名，默认 run。
///   SHAPE_SEARCH_OUT
///       输出根目录，默认 artifacts/search-perf。
///   SHAPE_SEARCH_DIAG=0
///       关闭诊断（用于测「纯搜索」耗时；此时报告里没有分阶段数据）。
///   SHAPE_SEARCH_EXPECT=none
///       不校验 6 个 SHA256（小尺寸冒烟用）。
///
/// 产物（全部在 &lt;out&gt;/&lt;tag&gt;/）：
///   report.md / report.json / 6 个搜索输出文件。
/// 退出码：0 = 全部通过；1 = 计数或 SHA256 不一致；2 = 参数/异常。
/// </summary>
internal static class SearchPerfProbe
{
    /// <summary>4q4l 交付基线（验收标准，必须逐字节一致）。</summary>
    private static readonly (string FileName, string ExpectedSha256)[] ExpectedHashes =
    [
        ("corners-raw.bin", "7CE489406C07AAE5C46A57419C1C07B9516CFB42FB811C72642AD7DF8B414A4B"),
        ("halves-raw.bin", "18FE80608A4FDB3E3509DFF734F9DA856C919AE4EF1C4048F4E548B69E3A1F32"),
        ("shapes-raw.bin", "FB6AB84CE51FD4145ABB407606B0BD8A2BF49937CF0A3141B82C349CA67DD73E"),
        ("corners.bin", "6BA4504EEF66B72E2D86508A9B6A176B656F3D2946E56CC85D689122E9ED0B0A"),
        ("halves.bin", "94E9E0C8C6BCD56024F56198BA66F82F547197272224EE4E89F4C13722DBEDA3"),
        ("unswappable-shapes.bin", "F312B47178F673D984106BF845B6398AD179B42A7297D35B0046021DD28A8CA6"),
    ];

    private static readonly string ArtifactRoot = Path.GetFullPath(
        Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..",
            "artifacts", "search-perf"));

    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;

        /*
         * 只测位集本身（不跑搜索）：把一份已存在的 shapes bin 全量灌进
         * HierarchicalBitset，报告精确的 visited 内存。
         *   SHAPE_BITSET_LOAD=<path> [SHAPE_BITSET_KEYBITS=40]
         */
        string? bitsetLoadPath = Environment.GetEnvironmentVariable("SHAPE_BITSET_LOAD");

        if (!string.IsNullOrWhiteSpace(bitsetLoadPath))
        {
            try
            {
                exitCode = RunBitsetLoad(bitsetLoadPath);
            }
            catch (Exception exception)
            {
                Console.WriteLine("位集装载探针失败：");
                Console.WriteLine(exception);
                exitCode = 2;
            }

            return true;
        }

        string? mode = Environment.GetEnvironmentVariable("SHAPE_SEARCH_PERF");

        if (string.IsNullOrWhiteSpace(mode))
            return false;

        _ = args;

        try
        {
            exitCode = Run();
        }
        catch (Exception exception)
        {
            Console.WriteLine("搜索探针失败：");
            Console.WriteLine(exception);
            exitCode = 2;
        }

        return true;
    }

    /// <summary>
    /// 把一份 shapes bin 全量插入分层位集，测 visited 内存。
    /// 兼容两种格式：旧项目带 SZ2SET01 头（36 字节）或纯 raw ulong 序列。
    /// </summary>
    private static int RunBitsetLoad(string path)
    {
        int keyBits = ReadInt("SHAPE_BITSET_KEYBITS", 40);
        var bitset = new HierarchicalBitset(keyBits, stateBits: 2);

        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 1 << 20,
            FileOptions.SequentialScan);

        var header = new byte[36];
        int read = stream.Read(header, 0, header.Length);

        bool hasHeader = read == header.Length
                         && header[0] == (byte)'S'
                         && header[1] == (byte)'Z'
                         && header[2] == (byte)'2'
                         && header[3] == (byte)'S';

        if (!hasHeader)
            stream.Position = 0;

        Console.WriteLine($"[bitset] 文件：{path}");
        Console.WriteLine($"[bitset] 头：{(hasHeader ? "SZ2SET01 (36B)" : "raw")}；keyBits={keyBits}");
        Console.WriteLine($"[bitset] 装载前 managed={FormatBytes(GC.GetTotalMemory(false))}");

        var buffer = new byte[8 * 1024 * 1024];
        long inserted = 0;
        var stopwatch = Stopwatch.StartNew();

        while (true)
        {
            int bytes = stream.Read(buffer, 0, buffer.Length);

            if (bytes <= 0)
                break;

            int count = bytes / sizeof(ulong);

            for (int i = 0; i < count; i++)
            {
                bitset.TryAdd(BitConverter.ToUInt64(buffer, i * sizeof(ulong)));
                inserted++;
            }

            if (inserted % (8L * 1024 * 1024) == 0)
            {
                Console.WriteLine(
                    $"[bitset] 已读 {inserted:N0}，估算 {FormatBytes(bitset.EstimatedMemoryBytes())}，" +
                    $"{stopwatch.Elapsed.TotalSeconds:F1}s");
            }
        }

        stopwatch.Stop();

        using Process process = Process.GetCurrentProcess();

        Console.WriteLine($"[bitset] 完成：读入 {inserted:N0} 条，去重后 {bitset.Count:N0}");
        Console.WriteLine(
            $"[bitset] 节点：总数 {bitset.NodeCount:N0}，按层 " +
            string.Join(",", bitset.NodeCountsSnapshot()));
        Console.WriteLine($"[bitset] 估算内存：{FormatBytes(bitset.EstimatedMemoryBytes())}");
        Console.WriteLine($"[bitset] 进程 Private：{FormatBytes(process.PrivateMemorySize64)}");
        Console.WriteLine($"[bitset] 进程 WorkingSet：{FormatBytes(process.WorkingSet64)}");
        Console.WriteLine($"[bitset] managed：{FormatBytes(GC.GetTotalMemory(false))}");
        Console.WriteLine($"[bitset] 耗时：{stopwatch.Elapsed.TotalSeconds:F2}s");

        return 0;
    }

    private static int Run()
    {
        int layer = ReadInt("SHAPE_SEARCH_LAYER", 4);
        int part = ReadInt("SHAPE_SEARCH_PART", 4);
        string datasetName = Environment.GetEnvironmentVariable("SHAPE_SEARCH_DATASET") ?? "grouped";
        bool collectDiagnostics = Environment.GetEnvironmentVariable("SHAPE_SEARCH_DIAG") != "0";
        bool useBitset = Environment.GetEnvironmentVariable("SHAPE_SEARCH_BITSET") == "1";
        int parallelism = Math.Max(1, ReadInt("SHAPE_SEARCH_PARALLEL", 1));
        long maxShapes = ReadLong("SHAPE_SEARCH_MAX_SHAPES", 0);
        int orderLogCapacity = ReadInt("SHAPE_SEARCH_ORDER_LOG", 8_000_000);
        string? compareDir = Environment.GetEnvironmentVariable("SHAPE_SEARCH_COMPARE");
        bool expectHashes = !string.Equals(
            Environment.GetEnvironmentVariable("SHAPE_SEARCH_EXPECT"),
            "none",
            StringComparison.OrdinalIgnoreCase);

        /*
         * 内存上限保护：
         * 4q4l（layer 4 × part 4 = 16 格）是默认安全尺寸；
         * 4q5l（20 格）只有在显式 --limit（SHAPE_SEARCH_MAX_SHAPES）采样时才允许，
         * 避免误跑全量搜索。
         */
        if (layer <= 0 || part <= 0 || layer * part > 32 || (layer * part > 16 && maxShapes <= 0))
        {
            Console.WriteLine(
                $"拒绝执行：{layer}q{part}l 共 {layer * part} 格；" +
                "超过 16 格时必须用 SHAPE_SEARCH_MAX_SHAPES 指定小样本上限。");

            return 2;
        }

        string tag = Environment.GetEnvironmentVariable("SHAPE_SEARCH_TAG") ?? "run";
        string root = Environment.GetEnvironmentVariable("SHAPE_SEARCH_OUT") ?? ArtifactRoot;
        string outDir = Path.Combine(root, tag);

        Directory.CreateDirectory(outDir);

        SearchDataset dataset = string.Equals(datasetName, "simplified", StringComparison.OrdinalIgnoreCase)
            ? SearchDataset.Simplified
            : SearchDataset.Grouped;

        var config = new ShapeConfig(layer, part);

        string dataDir = Path.Combine(outDir, "data");
        Directory.CreateDirectory(dataDir);

        Console.WriteLine($"[perf] {DateTime.Now:yyyy-MM-dd HH:mm:ss} 开始 {layer}q{part}l / {datasetName}");
        Console.WriteLine($"[perf] 输出目录：{outDir}");
        Console.WriteLine($"[perf] 诊断：{(collectDiagnostics ? "开" : "关")}；" +
                          $"ServerGC={System.Runtime.GCSettings.IsServerGC}；" +
                          $"ProcessorCount={Environment.ProcessorCount}");

        long baselinePrivate = CurrentPrivateBytes();

        using var sampler = new PeakMemorySampler();
        sampler.Start();

        TimeSpan cpuStart = CurrentCpuTime();
        var stopwatch = Stopwatch.StartNew();

        var service = new UnswappableSearchService();

        SearchResult result = service.Run(
            new SearchOptions
            {
                Layer = layer,
                Part = part,
                Dataset = dataset,
                PerLogCount = 0,
                CollectDiagnostics = collectDiagnostics,
                UseBitset = useBitset,
                Parallelism = parallelism,
                MaxShapes = maxShapes,
                BitsetOrderLogCapacity = orderLogCapacity,
                Logger = message => Console.WriteLine($"[log] {message}"),
            });

        stopwatch.Stop();
        TimeSpan cpuEnd = CurrentCpuTime();

        sampler.Sample();
        sampler.Stop();

        SearchStatistics statistics = result.Statistics;
        SearchDiagnostics? diagnostics = result.Diagnostics;

        Console.WriteLine(
            $"[perf] 搜索完成：遍历={statistics.TraversedCount:N0}，" +
            $"corners={statistics.CornerCount:N0}，halves={statistics.HalfCount:N0}，" +
            $"shapes={statistics.UnswappableShapeCount:N0}，耗时={stopwatch.Elapsed}");

        /*
         * 落盘：与 CLI search 相同的 6 个文件、相同的 flags。
         * 逐项计时，得到「排序导出」阶段耗时。
         */
        var exportTimings = new List<(string Name, TimeSpan Elapsed, long Bytes)>();

        exportTimings.Add(TimeWrite(
            "corners-raw.bin",
            () =>
            {
                using var writer = new RawShapeSetWriter(Path.Combine(dataDir, "corners-raw.bin"));
                writer.WriteRange(result.Corners.StreamItems());
            },
            Path.Combine(dataDir, "corners-raw.bin")));

        exportTimings.Add(TimeWrite(
            "halves-raw.bin",
            () =>
            {
                using var writer = new RawShapeSetWriter(Path.Combine(dataDir, "halves-raw.bin"));
                writer.WriteRange(result.Halves.StreamItems());
            },
            Path.Combine(dataDir, "halves-raw.bin")));

        exportTimings.Add(TimeWrite(
            "shapes-raw.bin",
            () =>
            {
                using var writer = new RawShapeSetWriter(Path.Combine(dataDir, "shapes-raw.bin"));
                writer.WriteRange(result.UnswappableShapes.StreamItems());
            },
            Path.Combine(dataDir, "shapes-raw.bin")));

        exportTimings.Add(TimeWrite(
            "corners.bin",
            () => WriteSortedBin(Path.Combine(dataDir, "corners.bin"), result.Corners, config),
            Path.Combine(dataDir, "corners.bin")));

        exportTimings.Add(TimeWrite(
            "halves.bin",
            () => WriteSortedBin(Path.Combine(dataDir, "halves.bin"), result.Halves, config),
            Path.Combine(dataDir, "halves.bin")));

        exportTimings.Add(TimeWrite(
            "unswappable-shapes.bin",
            () => WriteSortedBin(Path.Combine(dataDir, "unswappable-shapes.bin"), result.UnswappableShapes, config),
            Path.Combine(dataDir, "unswappable-shapes.bin")));

        // 逐文件 SHA256。
        var hashes = new List<(string FileName, string Actual, string? Expected)>();

        foreach ((string fileName, string expected) in ExpectedHashes)
        {
            string path = Path.Combine(dataDir, fileName);
            string actual = ComputeSha256(path);

            /*
             * 并行模式现在也按串行顺序提交状态，6 个文件应当逐字节一致；
             * 这里不再对 shapes-raw 放行（若将来顺序变化会直接暴露为 MISMATCH）。
             */
            hashes.Add((fileName, actual, expectHashes ? expected : null));
        }

        bool hashesOk = hashes.All(hash => hash.Expected is null || hash.Actual == hash.Expected);

        bool countsOk = layer == 4 && part == 4
            ? statistics.TraversedCount == 349_728_289
              && statistics.CornerCount == 152
              && statistics.HalfCount == 8_148
              && statistics.UnswappableShapeCount == 2_002_457
            : true;

        /*
         * 集合比较：与参考目录的 shapes-raw.bin 做排序后归并（MergeJoin）。
         * 并行/位集模式用这个代替 shapes-raw 的逐字节门禁。
         */
        ComparisonResult? comparison = null;

        if (!string.IsNullOrWhiteSpace(compareDir))
        {
            string referencePath = Path.Combine(compareDir, "shapes-raw.bin");

            if (!File.Exists(referencePath))
                throw new FileNotFoundException("参考目录缺少 shapes-raw.bin", referencePath);

            ShapeSet reference = ReadRawShapeSet(referencePath);

            comparison = ShapeSetComparer.MergeJoin(
                result.UnswappableShapes.Sort().Stream(),
                reference.Sort().Stream());
        }

        long peakPrivate = sampler.PeakPrivateBytes;
        long peakWorkingSet = sampler.PeakWorkingSetBytes;
        long peakManaged = sampler.PeakManagedBytes;

        var report = new PerfReport
        {
            Tag = tag,
            Timestamp = DateTime.Now,
            Layer = layer,
            Part = part,
            Dataset = datasetName,
            DiagnosticsEnabled = collectDiagnostics,
            UseBitset = result.Diagnostics?.Collections
                .Any(c => c.Name == "_shapes" && c.Capacity == 0) ?? useBitset,
            Parallelism = parallelism,
            MaxShapes = maxShapes,
            OrderLogComplete = orderLogCapacity > 0 && statistics.UnswappableShapeCount <= orderLogCapacity,
            ServerGC = System.Runtime.GCSettings.IsServerGC,
            ProcessorCount = Environment.ProcessorCount,
            WallClockSeconds = stopwatch.Elapsed.TotalSeconds,
            CpuSeconds = (cpuEnd - cpuStart).TotalSeconds,
            StatisticsElapsedSeconds = statistics.Elapsed.TotalSeconds,
            TraversedCount = statistics.TraversedCount,
            CornerCount = statistics.CornerCount,
            HalfCount = statistics.HalfCount,
            ShapeCount = statistics.UnswappableShapeCount,
            BaselinePrivateBytes = baselinePrivate,
            PeakPrivateBytes = peakPrivate,
            PeakWorkingSetBytes = peakWorkingSet,
            PeakManagedBytes = peakManaged,
            HashGatePassed = hashesOk,
            CountsGatePassed = countsOk,
            VisitedEstimatedBytes = diagnostics is null
                ? 0
                : diagnostics.Collections.FirstOrDefault(c => c.Name == "_shapes").EstimatedBytes,
            CompareOnlyA = comparison?.OnlyACount ?? -1,
            CompareOnlyB = comparison?.OnlyBCount ?? -1,
            CompareBoth = comparison?.BothCount ?? -1,
            SetComparePassed = comparison is null
                || (comparison.OnlyACount == 0 && comparison.OnlyBCount == 0),
            Hashes = hashes.Select(h => new HashRow
            {
                FileName = h.FileName,
                Actual = h.Actual,
                Expected = h.Expected,
                Match = h.Expected is null || h.Actual == h.Expected,
            }).ToList(),
            Export = exportTimings.Select(e => new ExportRow
            {
                FileName = e.Name,
                Seconds = e.Elapsed.TotalSeconds,
                Bytes = e.Bytes,
            }).ToList(),
        };

        if (diagnostics is not null)
        {
            report.Stages = new StageRow
            {
                CornerSearchSeconds = diagnostics.CornerSearch.TotalSeconds,
                HalfPrecomputeSeconds = diagnostics.HalfPrecompute.TotalSeconds,
                HalfCombinationSeconds = diagnostics.HalfCombinationLoop.TotalSeconds,
                QueueDrainSeconds = diagnostics.QueueDrainLoop.TotalSeconds,
                TotalSearchSeconds = diagnostics.TotalSearch.TotalSeconds,
            };

            report.Counters = new CounterRow
            {
                HalfPairCandidates = diagnostics.HalfPairCandidates,
                ProcessShapeCalls = diagnostics.ProcessShapeCalls,
                ProcessShapeFromHalfLoop = diagnostics.ProcessShapeFromHalfLoop,
                ProcessShapeFromQueue = diagnostics.ProcessShapeFromQueue,
                EnqueueCalls = diagnostics.EnqueueCalls,
                CombinableCalls = diagnostics.CombinableCalls,
                CanonicalizeCalls = diagnostics.CanonicalizeCalls,
                CutCalls = diagnostics.CutCalls,
                PinCalls = diagnostics.PinCalls,
                CrystallizeCalls = diagnostics.CrystallizeCalls,
                StackCalls = diagnostics.StackCalls,
                QueueDequeues = diagnostics.QueueDequeues,
                StackSameValueCalls = diagnostics.StackSameValueCalls,
                DedupHits = diagnostics.DedupHits,
                CombinableCacheHits = diagnostics.CombinableCacheHits,
                CombinableCacheMisses = diagnostics.CombinableCacheMisses,
                DedupSaturated = diagnostics.DedupSaturated,
                DedupCount = diagnostics.DedupCount,
                DedupCapacity = diagnostics.DedupCapacity,
                DedupEstimatedBytes = diagnostics.DedupEstimatedBytes,
                QueueMaxCount = diagnostics.QueueMaxCount,
                TempMaxCount = diagnostics.TempMaxCount,
                HalvesMaxCount = diagnostics.HalvesMaxCount,
                ShapesMaxCount = diagnostics.ShapesMaxCount,
                Gen0Collections = diagnostics.Gen0Collections,
                Gen1Collections = diagnostics.Gen1Collections,
                Gen2Collections = diagnostics.Gen2Collections,
                GCPauseSeconds = diagnostics.GCTotalPause.TotalSeconds,
                TotalAllocatedBytes = diagnostics.TotalAllocatedBytes,
            };

            report.Collections = diagnostics.Collections.Select(c => new CollectionRow
            {
                Name = c.Name,
                Count = c.Count,
                Capacity = c.Capacity,
                UsedSlots = c.UsedSlots,
                EstimatedBytes = c.EstimatedBytes,
            }).ToList();

            report.SubStages = diagnostics.SubStages.Select(s => new SubStageRow
            {
                Name = s.Name,
                Seconds = s.EstimatedSeconds,
                Share = s.Share,
            }).ToList();
        }

        WriteReports(outDir, report);

        PrintSummary(report);

        return hashesOk && countsOk ? 0 : 1;
    }

    private static void WriteSortedBin(string path, ShapeSet set, ShapeConfig config)
    {
        using var writer = new ShapeSetBinWriter(
            path,
            config,
            DataLayout.SortedFlagsForOutput(path));

        writer.WriteRange(set.Sort().StreamItems());
    }

    private static (string Name, TimeSpan Elapsed, long Bytes) TimeWrite(
        string name,
        Action write,
        string path)
    {
        var stopwatch = Stopwatch.StartNew();
        write();
        stopwatch.Stop();

        long bytes = File.Exists(path) ? new FileInfo(path).Length : 0;

        return (name, stopwatch.Elapsed, bytes);
    }

    private static string ComputeSha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        byte[] hash = SHA256.HashData(stream);

        return Convert.ToHexString(hash);
    }

    /// <summary>
    /// 读取 raw 文件（8 字节小端 ulong 序列，无头）成 ShapeSet。
    /// </summary>
    private static ShapeSet ReadRawShapeSet(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);

        if (bytes.Length % sizeof(ulong) != 0)
            throw new InvalidDataException($"{path} 长度不是 8 的倍数。");

        var values = new ulong[bytes.Length / sizeof(ulong)];

        for (int i = 0; i < values.Length; i++)
            values[i] = BitConverter.ToUInt64(bytes, i * sizeof(ulong));

        return new ShapeSet(values);
    }

    private static void WriteReports(string outDir, PerfReport report)
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        File.WriteAllText(
            Path.Combine(outDir, "report.json"),
            JsonSerializer.Serialize(report, options),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        File.WriteAllText(
            Path.Combine(outDir, "report.md"),
            BuildMarkdown(report),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string BuildMarkdown(PerfReport report)
    {
        var sb = new StringBuilder();

        sb.AppendLine($"# 搜索性能报告：{report.Tag}");
        sb.AppendLine();
        sb.AppendLine($"- 时间：{report.Timestamp:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- 配置：{report.Layer}q{report.Part}l / {report.Dataset}");
        sb.AppendLine($"- visited：{(report.UseBitset ? "分层位集" : "ULongHashSet")}；" +
                      $"并行度 {report.Parallelism}；" +
                      $"样本上限 {(report.MaxShapes > 0 ? report.MaxShapes.ToString("N0", CultureInfo.InvariantCulture) : "无")}");
        sb.AppendLine($"- 诊断：{(report.DiagnosticsEnabled ? "开" : "关")}；ServerGC={report.ServerGC}；" +
                      $"ProcessorCount={report.ProcessorCount}");
        sb.AppendLine($"- 墙钟：{report.WallClockSeconds:F3} s；CPU：{report.CpuSeconds:F3} s");
        sb.AppendLine();

        sb.AppendLine("## 数量与门禁");
        sb.AppendLine();
        sb.AppendLine("| 项目 | 值 |");
        sb.AppendLine("| --- | ---: |");
        sb.AppendLine($"| 遍历 TraversedCount | {report.TraversedCount:N0} |");
        sb.AppendLine($"| corners | {report.CornerCount:N0} |");
        sb.AppendLine($"| halves | {report.HalfCount:N0} |");
        sb.AppendLine($"| shapes | {report.ShapeCount:N0} |");
        sb.AppendLine($"| visited 估算内存 | {FormatBytes(report.VisitedEstimatedBytes)} |");
        sb.AppendLine($"| 计数门禁 | {(report.CountsGatePassed ? "PASS" : "FAIL")} |");
        sb.AppendLine($"| 哈希门禁 | {(report.HashGatePassed ? "PASS" : "FAIL")} |");

        string compareText = report.CompareOnlyA < 0
            ? "-"
            : $"OnlyA={report.CompareOnlyA:N0} OnlyB={report.CompareOnlyB:N0} " +
              $"Both={report.CompareBoth:N0} {(report.SetComparePassed ? "PASS" : "FAIL")}";

        sb.AppendLine($"| 集合比较（排序后 MergeJoin） | {compareText} |");
        sb.AppendLine();

        if (report.Stages is not null)
        {
            StageRow stages = report.Stages;

            sb.AppendLine("## 分阶段耗时");
            sb.AppendLine();
            sb.AppendLine("| 阶段 | 秒 | 占比 |");
            sb.AppendLine("| --- | ---: | ---: |");

            AppendStage(sb, "角搜索", stages.CornerSearchSeconds, stages.TotalSearchSeconds);
            AppendStage(sb, "半边预计算", stages.HalfPrecomputeSeconds, stages.TotalSearchSeconds);
            AppendStage(sb, "主体 BFS：两半组合", stages.HalfCombinationSeconds, stages.TotalSearchSeconds);
            AppendStage(sb, "主体 BFS：队列出队", stages.QueueDrainSeconds, stages.TotalSearchSeconds);

            double accounted = stages.CornerSearchSeconds
                + stages.HalfPrecomputeSeconds
                + stages.HalfCombinationSeconds
                + stages.QueueDrainSeconds;

            AppendStage(sb, "其它（循环/记账）", stages.TotalSearchSeconds - accounted, stages.TotalSearchSeconds);

            sb.AppendLine($"| 搜索合计 | {stages.TotalSearchSeconds:F3} | 100.0% |");
            sb.AppendLine();
        }

        if (report.Counters is not null)
        {
            CounterRow c = report.Counters;

            sb.AppendLine("## 调用计数");
            sb.AppendLine();
            sb.AppendLine("| 计数 | 值 |");
            sb.AppendLine("| --- | ---: |");
            sb.AppendLine($"| 两半组合候选 | {c.HalfPairCandidates:N0} |");
            sb.AppendLine($"| ProcessShape 调用 | {c.ProcessShapeCalls:N0} |");
            sb.AppendLine($"| 　其中来自两半组合 | {c.ProcessShapeFromHalfLoop:N0} |");
            sb.AppendLine($"| 　其中来自队列出队 | {c.ProcessShapeFromQueue:N0} |");
            sb.AppendLine($"| Enqueue 调用 | {c.EnqueueCalls:N0} |");
            sb.AppendLine($"| Combinable 调用 | {c.CombinableCalls:N0} |");
            sb.AppendLine($"| EquivalentShapeValue 调用 | {c.CanonicalizeCalls:N0} |");
            sb.AppendLine($"| CutValue 调用 | {c.CutCalls:N0} |");
            sb.AppendLine($"| PinValue 调用 | {c.PinCalls:N0} |");
            sb.AppendLine($"| CrystallizeValue 调用 | {c.CrystallizeCalls:N0} |");
            sb.AppendLine($"| QuickStack 调用 | {c.StackCalls:N0} |");
            sb.AppendLine($"| Queue 出队 | {c.QueueDequeues:N0} |");
            sb.AppendLine($"| 堆叠结果等于源值 | {c.StackSameValueCalls:N0} |");
            sb.AppendLine($"| 组合去重命中 | {c.DedupHits:N0} |");
            sb.AppendLine($"| 组合性正缓存命中 | {c.CombinableCacheHits:N0} |");
            sb.AppendLine($"| 组合性正缓存未命中 | {c.CombinableCacheMisses:N0} |");
            sb.AppendLine($"| 组合去重元素 | {c.DedupCount:N0} / 上限 {c.DedupCapacity:N0}" +
                          $"{(c.DedupSaturated ? "（已饱和关闭）" : string.Empty)} |");
            sb.AppendLine($"| 组合去重内存 | {FormatBytes(c.DedupEstimatedBytes)} |");
            sb.AppendLine($"| Queue 长度峰值 | {c.QueueMaxCount:N0} |");
            sb.AppendLine($"| _temp 长度峰值 | {c.TempMaxCount:N0} |");
            sb.AppendLine($"| _halves 长度峰值 | {c.HalvesMaxCount:N0} |");
            sb.AppendLine($"| _shapes 长度峰值 | {c.ShapesMaxCount:N0} |");
            sb.AppendLine();

            sb.AppendLine("## GC");
            sb.AppendLine();
            sb.AppendLine("| 项目 | 值 |");
            sb.AppendLine("| --- | ---: |");
            sb.AppendLine($"| Gen0 次数 | {c.Gen0Collections:N0} |");
            sb.AppendLine($"| Gen1 次数 | {c.Gen1Collections:N0} |");
            sb.AppendLine($"| Gen2 次数 | {c.Gen2Collections:N0} |");
            sb.AppendLine($"| GC 暂停合计 | {c.GCPauseSeconds:F3} s |");
            sb.AppendLine($"| 累计托管分配 | {FormatBytes(c.TotalAllocatedBytes)} |");
            sb.AppendLine();
        }

        if (report.SubStages.Count > 0)
        {
            sb.AppendLine("## 抽样计时（外推，仅用于定位热点）");
            sb.AppendLine();
            sb.AppendLine("| 子阶段 | 估计秒 | 占已采样项 |");
            sb.AppendLine("| --- | ---: | ---: |");

            foreach (SubStageRow row in report.SubStages)
                sb.AppendLine($"| {row.Name} | {row.Seconds:F3} | {row.Share * 100:F1}% |");

            sb.AppendLine();
        }

        sb.AppendLine("## 内存");
        sb.AppendLine();
        sb.AppendLine("| 项目 | 值 |");
        sb.AppendLine("| --- | ---: |");
        sb.AppendLine($"| 基线 Private | {FormatBytes(report.BaselinePrivateBytes)} |");
        sb.AppendLine($"| Peak Private | {FormatBytes(report.PeakPrivateBytes)} |");
        sb.AppendLine($"| Peak WorkingSet | {FormatBytes(report.PeakWorkingSetBytes)} |");
        sb.AppendLine($"| Peak Managed | {FormatBytes(report.PeakManagedBytes)} |");
        sb.AppendLine();

        if (report.Collections.Count > 0)
        {
            sb.AppendLine("## 集合占用（搜索结束时；容量即峰值容量）");
            sb.AppendLine();
            sb.AppendLine("| 集合 | 元素数 | 容量/槽位 | 已用槽位 | 估算字节 |");
            sb.AppendLine("| --- | ---: | ---: | ---: | ---: |");

            long total = 0;

            foreach (CollectionRow row in report.Collections)
            {
                total += row.EstimatedBytes;

                sb.AppendLine(
                    $"| {row.Name} | {row.Count:N0} | {row.Capacity:N0} | " +
                    $"{(row.UsedSlots >= 0 ? row.UsedSlots.ToString("N0", CultureInfo.InvariantCulture) : "-")} | " +
                    $"{FormatBytes(row.EstimatedBytes)} |");
            }

            sb.AppendLine($"| 合计 | | | | {FormatBytes(total)} |");
            sb.AppendLine();
        }

        sb.AppendLine("## 导出");
        sb.AppendLine();
        sb.AppendLine("| 文件 | 秒 | 字节 |");
        sb.AppendLine("| --- | ---: | ---: |");

        foreach (ExportRow row in report.Export)
            sb.AppendLine($"| {row.FileName} | {row.Seconds:F3} | {row.Bytes:N0} |");

        sb.AppendLine();

        sb.AppendLine("## SHA256");
        sb.AppendLine();
        sb.AppendLine("| 文件 | 实际 | 期望 | 一致 |");
        sb.AppendLine("| --- | --- | --- | :---: |");

        foreach (HashRow row in report.Hashes)
        {
            sb.AppendLine(
                $"| {row.FileName} | `{row.Actual}` | " +
                $"{(row.Expected is null ? "-" : $"`{row.Expected}`")} | " +
                $"{(row.Match ? "✅" : "❌")} |");
        }

        sb.AppendLine();

        return sb.ToString();
    }

    private static void AppendStage(StringBuilder sb, string name, double seconds, double totalSeconds)
    {
        double percent = totalSeconds > 0 ? seconds / totalSeconds * 100 : 0;

        sb.AppendLine($"| {name} | {seconds:F3} | {percent:F1}% |");
    }

    private static void PrintSummary(PerfReport report)
    {
        Console.WriteLine();
        Console.WriteLine("[perf] ===== 摘要 =====");

        if (report.Stages is not null)
        {
            StageRow s = report.Stages;

            Console.WriteLine(
                $"[perf] 阶段：角={s.CornerSearchSeconds:F2}s 半边={s.HalfPrecomputeSeconds:F2}s " +
                $"两半组合={s.HalfCombinationSeconds:F2}s 队列={s.QueueDrainSeconds:F2}s " +
                $"合计={s.TotalSearchSeconds:F2}s");
        }

        foreach (SubStageRow row in report.SubStages)
        {
            Console.WriteLine($"[perf]   {row.Name}: {row.Seconds:F2}s ({row.Share * 100:F1}%)");
        }

        if (report.Counters is not null)
        {
            CounterRow c = report.Counters;

            Console.WriteLine(
                $"[perf] 计数：pairs={c.HalfPairCandidates:N0} process={c.ProcessShapeCalls:N0} " +
                $"enqueue={c.EnqueueCalls:N0} combinable={c.CombinableCalls:N0} " +
                $"canonical={c.CanonicalizeCalls:N0} cut={c.CutCalls:N0}");

            Console.WriteLine(
                $"[perf] GC：g0={c.Gen0Collections} g1={c.Gen1Collections} g2={c.Gen2Collections} " +
                $"pause={c.GCPauseSeconds:F2}s alloc={FormatBytes(c.TotalAllocatedBytes)}");

            Console.WriteLine(
                $"[perf] 去重：hits={c.DedupHits:N0} count={c.DedupCount:N0}/{c.DedupCapacity:N0} " +
                $"saturated={c.DedupSaturated} bytes={FormatBytes(c.DedupEstimatedBytes)} " +
                $"stackSame={c.StackSameValueCalls:N0}");
        }

        Console.WriteLine(
            $"[perf] 内存：peakPrivate={FormatBytes(report.PeakPrivateBytes)} " +
            $"peakWorkingSet={FormatBytes(report.PeakWorkingSetBytes)} " +
            $"peakManaged={FormatBytes(report.PeakManagedBytes)} " +
            $"visited={FormatBytes(report.VisitedEstimatedBytes)}");

        if (report.CompareOnlyA >= 0)
        {
            Console.WriteLine(
                $"[perf] 集合比较：OnlyA={report.CompareOnlyA:N0} " +
                $"OnlyB={report.CompareOnlyB:N0} Both={report.CompareBoth:N0} " +
                $"{(report.SetComparePassed ? "PASS" : "FAIL")}");
        }

        if (report.Collections.Count > 0)
        {
            long total = report.Collections.Sum(c => c.EstimatedBytes);

            Console.WriteLine($"[perf] 集合合计：{FormatBytes(total)}");
        }

        foreach (HashRow row in report.Hashes)
        {
            Console.WriteLine(
                $"[perf] {row.FileName}: {row.Actual} " +
                $"{(row.Expected is null ? "(未校验)" : row.Match ? "OK" : "MISMATCH")}");
        }

        Console.WriteLine(
            $"[perf] 门禁：counts={(report.CountsGatePassed ? "PASS" : "FAIL")} " +
            $"hashes={(report.HashGatePassed ? "PASS" : "FAIL")}");
    }

    private static int ReadInt(string name, int fallback)
    {
        string? text = Environment.GetEnvironmentVariable(name);

        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : fallback;
    }

    private static long ReadLong(string name, long fallback)
    {
        string? text = Environment.GetEnvironmentVariable(name);

        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
            ? value
            : fallback;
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
        string[] units = ["B", "KB", "MB", "GB", "TB"];

        int index = 0;

        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return $"{value:F2}{units[index]}";
    }

    /// <summary>
    /// 峰值内存采样：后台线程每 20ms 采一次 Private / WorkingSet / Managed。
    /// </summary>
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
                Name = "search-perf-memory",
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
            Update(ref _peakManaged, GC.GetTotalMemory(forceFullCollection: false));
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
                    Task.Delay(20, _cts.Token).Wait(_cts.Token);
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

    private sealed class PerfReport
    {
        public string Tag { get; set; } = string.Empty;

        public DateTime Timestamp { get; set; }

        public int Layer { get; set; }

        public int Part { get; set; }

        public string Dataset { get; set; } = string.Empty;

        public bool DiagnosticsEnabled { get; set; }

        public bool UseBitset { get; set; }

        public int Parallelism { get; set; }

        public long MaxShapes { get; set; }

        public bool OrderLogComplete { get; set; }

        public long VisitedEstimatedBytes { get; set; }

        public long CompareOnlyA { get; set; } = -1;

        public long CompareOnlyB { get; set; } = -1;

        public long CompareBoth { get; set; } = -1;

        public bool SetComparePassed { get; set; } = true;

        public bool ServerGC { get; set; }

        public int ProcessorCount { get; set; }

        public double WallClockSeconds { get; set; }

        public double CpuSeconds { get; set; }

        public double StatisticsElapsedSeconds { get; set; }

        public long TraversedCount { get; set; }

        public int CornerCount { get; set; }

        public int HalfCount { get; set; }

        public int ShapeCount { get; set; }

        public long BaselinePrivateBytes { get; set; }

        public long PeakPrivateBytes { get; set; }

        public long PeakWorkingSetBytes { get; set; }

        public long PeakManagedBytes { get; set; }

        public bool CountsGatePassed { get; set; }

        public bool HashGatePassed { get; set; }

        public StageRow? Stages { get; set; }

        public CounterRow? Counters { get; set; }

        public List<CollectionRow> Collections { get; set; } = [];

        public List<SubStageRow> SubStages { get; set; } = [];

        public List<ExportRow> Export { get; set; } = [];

        public List<HashRow> Hashes { get; set; } = [];
    }

    private sealed class StageRow
    {
        public double CornerSearchSeconds { get; set; }

        public double HalfPrecomputeSeconds { get; set; }

        public double HalfCombinationSeconds { get; set; }

        public double QueueDrainSeconds { get; set; }

        public double TotalSearchSeconds { get; set; }
    }

    private sealed class CounterRow
    {
        public long HalfPairCandidates { get; set; }

        public long ProcessShapeCalls { get; set; }

        public long ProcessShapeFromHalfLoop { get; set; }

        public long ProcessShapeFromQueue { get; set; }

        public long EnqueueCalls { get; set; }

        public long CombinableCalls { get; set; }

        public long CanonicalizeCalls { get; set; }

        public long CutCalls { get; set; }

        public long PinCalls { get; set; }

        public long CrystallizeCalls { get; set; }

        public long StackCalls { get; set; }

        public long QueueDequeues { get; set; }

        public long StackSameValueCalls { get; set; }

        public long DedupHits { get; set; }

        public long CombinableCacheHits { get; set; }

        public long CombinableCacheMisses { get; set; }

        public bool DedupSaturated { get; set; }

        public int DedupCount { get; set; }

        public int DedupCapacity { get; set; }

        public long DedupEstimatedBytes { get; set; }

        public long QueueMaxCount { get; set; }

        public long TempMaxCount { get; set; }

        public long HalvesMaxCount { get; set; }

        public long ShapesMaxCount { get; set; }

        public int Gen0Collections { get; set; }

        public int Gen1Collections { get; set; }

        public int Gen2Collections { get; set; }

        public double GCPauseSeconds { get; set; }

        public long TotalAllocatedBytes { get; set; }
    }

    private sealed class CollectionRow
    {
        public string Name { get; set; } = string.Empty;

        public int Count { get; set; }

        public int Capacity { get; set; }

        public int UsedSlots { get; set; }

        public long EstimatedBytes { get; set; }
    }

    private sealed class SubStageRow
    {
        public string Name { get; set; } = string.Empty;

        public double Seconds { get; set; }

        public double Share { get; set; }
    }

    private sealed class ExportRow
    {

        public string FileName { get; set; } = string.Empty;

        public double Seconds { get; set; }

        public long Bytes { get; set; }
    }

    private sealed class HashRow
    {
        public string FileName { get; set; } = string.Empty;

        public string Actual { get; set; } = string.Empty;

        public string? Expected { get; set; }

        public bool Match { get; set; }
    }
}
