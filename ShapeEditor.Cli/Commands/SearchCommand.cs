using System.Diagnostics;
using ShapeEditor.Cli.Infrastructure;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Research.Search;
using ShapeEditor.Core.Research.Sets;
using ShapeEditor.Core.Search;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Cli.Commands;

/// <summary>
/// search：运行不可交换图形 BFS 搜索，并按旧项目同名同格式写出 6 个文件。
///
/// 只做四件事：
/// - 校验尺寸：默认 4q4l；4q5l（5 层 × 4 象限 = 20 格，约 6 GB）必须显式 --allow-huge；
///   Layer*Part &gt; 32 超过 ulong 位域，始终拒绝；
/// - 调 UnswappableSearchService（不碰搜索算法，搜索仍是单线程）；
/// - 用 Core 的 Storage 落盘（RawShapeSetWriter / ShapeSetBinWriter）；
/// - 记录资源统计（--memory-log / 结束汇总），可选 --verify-against 对比旧结果。
///
/// 输出目录 = &lt;--out&gt;/&lt;dataset&gt;，与旧项目 data/p4_l5/grouped 的布局一致。
/// </summary>
public sealed class SearchCommand : ICommand
{
    private static readonly OptionDefinition[] OptionArray =
    [
        new("layer", true, "层数（4q5l 填 5；Layer*Part 为总格数）", "N"),
        new("part", true, "每层象限数（必须为正偶数；4q5l 填 4）", "N"),
        new("dataset", true, "数据集：grouped（默认）或 simplified", "NAME"),
        new("out", true, "输出根目录；实际写入 <out>/<dataset>/；支持绝对路径（--dry-run 可省略）", "DIR"),
        new("progress", true, "每处理多少条打印一次进度（默认 10000000）", "N"),
        new("allow-huge", false, "允许 4q5l（20 格，约 6 GB）及其他非 4q4l 配置"),
        new("memory-log", true, "每 30 秒追加一行内存/进度日志（UTF-8 无 BOM）", "PATH"),
        new("verify-against", true, "可选：写完后与目标目录的 6 个同名文件比较 SHA256", "DIR"),
        new("dry-run", false, "只打印将要执行的动作；不搜索、不建目录、不写文件"),
        new("bitset", false, "用分层位集替换哈希 visited（4q5l 约 765 MB，哈希约 3 GB）"),
        new("parallel", true, "并行度（默认 1 = 串行；>1 走精确并行流水线）", "N"),
    ];

    public string Name => "search";

    public string Summary => "运行不可交换图形搜索，写出 6 个与旧项目兼容的 bin";

    public string Usage =>
        "search --layer 4 --part 4 --dataset grouped --out data/p4_l4 " +
        "[--allow-huge] [--memory-log mem.log] [--verify-against DIR] [--dry-run] [--bitset] [--parallel N]";

    public IReadOnlyList<OptionDefinition> Options => OptionArray;

    public string? Notes =>
        """
        输出到 <out>/<dataset>/，文件名为：
          corners-raw.bin / halves-raw.bin / shapes-raw.bin
          corners.bin / halves.bin / unswappable-shapes.bin

        尺寸：
          - 默认只允许 4q4l（--layer 4 --part 4）；
          - 4q5l（--layer 5 --part 4，20 格）峰值约 6 GB，必须显式 --allow-huge；
            不加时会被拒绝并提示 6 GB 内存需求；
          - Layer*Part > 32 超过 ulong 位域，任何参数都不会放行。

        记录：
          --memory-log 每 30 秒写一行：时间、已遍历、shapes、queue、
          PrivateBytes、WorkingSet；文件每次运行重写，UTF-8 无 BOM。
          结束时打印墙钟、CPU、Peak Private/WorkingSet、Managed 峰值、
          GC 次数与暂停、各集合估算占用。
          进度默认每 1000 万条一行；4q5l 按 shapes 计数（251,177,410 / 1000 万
          ≈ 25 行），其他配置沿用遍历计数。

        对比：
          --verify-against 对 6 个文件逐一算 SHA256 并与目标目录同名文件比较；
          正式 bin 若哈希不同但集合相同（顺序差异），用 MergeJoin 给出
          OnlyA / OnlyB / Both（O(1) 内存）。
          --dry-run 只打印计划；4q5l 的 dry-run 也需要 --allow-huge。
        """;

    public int Execute(CommandContext context)
    {
        OptionSet options = context.Options;

        int layer = options.GetInt("layer", 4);
        int part = options.GetInt("part", 4);
        bool allowHuge = options.Has("allow-huge");
        bool dryRun = options.Has("dry-run");
        bool useBitset = options.Has("bitset");
        int parallel = Math.Max(1, options.GetInt("parallel", 1));

        ValidateDimensions(layer, part, allowHuge);

        ShapeConfig config = CommandArguments.CreateConfig(layer, part);
        SearchDataset dataset = CommandArguments.ParseDataset(options.Get("dataset"));
        string datasetName = DataLayout.DatasetDirectoryName(dataset);

        string? outputRoot = options.Get("out");

        if (!dryRun && string.IsNullOrWhiteSpace(outputRoot))
            throw new CommandLineException("缺少必需参数 --out（--dry-run 可省略）。");

        long progressInterval = CommandArguments.RequirePositive(
            options,
            "progress",
            fallback: 10_000_000);

        string? memoryLogPath = options.Get("memory-log");
        string? verifyAgainst = options.Get("verify-against");

        if (verifyAgainst is not null)
            CommandArguments.RequireExistingDirectory(verifyAgainst, "verify-against");

        string plannedOutputDirectory = string.IsNullOrWhiteSpace(outputRoot)
            ? "（未指定 --out；实际运行必须提供）"
            : Path.GetFullPath(DataLayout.SearchOutputDirectory(outputRoot, dataset));

        if (dryRun)
        {
            PrintPlan(
                context,
                layer,
                part,
                dataset,
                outputRoot,
                plannedOutputDirectory,
                progressInterval,
                memoryLogPath,
                verifyAgainst);

            return ExitCodes.Success;
        }

        string outputDirectory = Path.GetFullPath(
            DataLayout.SearchOutputDirectory(outputRoot!, dataset));

        /*
         * 资源统计：
         * - 墙钟/CPU 在命令入口开始计；
         * - 峰值内存由 ProgressReporter 后台每 200ms 采样（含写盘阶段）；
         * - GC 次数/暂停取增量。
         */
        var totalStopwatch = Stopwatch.StartNew();
        TimeSpan cpuStart = CurrentCpuTime();
        int gen0Start = GC.CollectionCount(0);
        int gen1Start = GC.CollectionCount(1);
        int gen2Start = GC.CollectionCount(2);
        TimeSpan gcPauseStart = GC.GetTotalPauseDuration();

        using var reporter = new ProgressReporter(
            context.Output,
            "search",
            progressInterval);

        using SearchMemoryLog? memoryLog = CreateMemoryLog(
            memoryLogPath,
            $"{CommandArguments.FormatConfig(layer, part)} / {datasetName}");

        /*
         * 有 --memory-log 时把进度回调加密到最多 100 万条一次：
         * 日志线程每 30 秒才能看到最新遍历数；搜索本身仍是单线程。
         * 控制台进度仍严格按 --progress（默认 1000 万）打印。
         */
        long sampleInterval = memoryLog is null
            ? progressInterval
            : Math.Min(progressInterval, 1_000_000);

        var coreMessages = new List<string>();

        /*
         * 进度口径：
         * - 4q5l 的输出规模是 2.5 亿级 shapes，按 1000 万条 shapes 打印约 25 行
         *   （任务书对 4q5l 的明确期望）；
         * - 其他配置沿用既有口径：每 1000 万条“遍历”打印一行（4q4l 约 35 行）。
         * 内存日志里的“已遍历”始终是真正的遍历数，不受这里影响。
         */
        bool progressByShapes = layer == 5 && part == 4;

        var progress = new ActionProgress<SearchProgress>(snapshot =>
        {
            memoryLog?.Update(snapshot);

            long processed = progressByShapes
                ? snapshot.ShapeCount
                : snapshot.TraversedCount;

            reporter.Report(
                processed,
                total: 0,
                detail:
                    (progressByShapes ? "计数=shapes；" : string.Empty) +
                    $"遍历={snapshot.TraversedCount:N0}；" +
                    $"corners={snapshot.CornerCount:N0}；" +
                    $"halves={snapshot.HalfCount:N0}；" +
                    $"shapes={snapshot.ShapeCount:N0}；" +
                    $"队列={snapshot.QueueCount:N0}");
        });

        reporter.Start(
            $"配置 {CommandArguments.FormatConfig(layer, part)} / {datasetName}" +
            (progressByShapes ? "；进度按 shapes 计数（每 1000 万条约 25 行）" : string.Empty));

        SearchResult result;
        var searchStopwatch = Stopwatch.StartNew();

        try
        {
            /*
             * 服务层只返回内存集合，不写文件：
             * CollectDiagnostics 只增加观测数据（不改变搜索决策与输出顺序），
             * 用来在结束时打印阶段耗时与各集合估算占用。
             */
            result = new UnswappableSearchService().Run(
                new SearchOptions
                {
                    Layer = layer,
                    Part = part,
                    Dataset = dataset,
                    PerLogCount = sampleInterval,
                    Progress = progress,
                    CollectDiagnostics = true,
                    UseBitset = useBitset,
                    Parallelism = parallel,
                    Logger = message =>
                    {
                        // 千万级遍历日志已由 ProgressReporter 打印，避免重复刷屏。
                        if (!IsTraversalLog(message))
                            coreMessages.Add(message);
                    },
                },
                context.CancellationToken);
        }
        catch (OperationCanceledException)
        {
            context.Output.WriteLine(
                $"search 已取消：已处理 {reporter.LastProcessed:N0} 条" +
                $"（{(progressByShapes ? "shapes" : "遍历")}计数）；未写出任何文件。");
            return ExitCodes.Failure;
        }

        searchStopwatch.Stop();
        reporter.SampleNow();

        TimeSpan searchWall = searchStopwatch.Elapsed;
        TimeSpan searchCpu = CurrentCpuTime() - cpuStart;
        long searchPeakPrivate = reporter.PeakPrivateBytes;
        long searchPeakWorkingSet = reporter.PeakWorkingSetBytes;
        long searchPeakManaged = reporter.PeakManagedBytes;

        SearchStatistics statistics = result.Statistics;

        context.Output.WriteLine("search 完成：");
        context.Output.WriteLine(
            $"  配置：{CommandArguments.FormatConfig(layer, part)} / {datasetName}");
        context.Output.WriteLine($"  遍历：{statistics.TraversedCount:N0}");
        context.Output.WriteLine($"  corners：{statistics.CornerCount:N0}");
        context.Output.WriteLine($"  halves：{statistics.HalfCount:N0}");
        context.Output.WriteLine($"  shapes：{statistics.UnswappableShapeCount:N0}");
        context.Output.WriteLine($"  搜索耗时（Core）：{statistics.Elapsed}");

        try
        {
            WriteSearchOutputs(outputDirectory, result, config, context);
        }
        catch (OperationCanceledException)
        {
            context.Output.WriteLine(
                "search 已取消：搜索已完成，但写文件阶段被取消，输出可能不完整。");
            return ExitCodes.Failure;
        }

        totalStopwatch.Stop();

        TimeSpan totalCpu = CurrentCpuTime() - cpuStart;

        reporter.Touch(
            progressByShapes
                ? statistics.UnswappableShapeCount
                : statistics.TraversedCount);

        reporter.Finish(
            progressByShapes
                ? statistics.UnswappableShapeCount
                : statistics.TraversedCount,
            detail: progressByShapes
                ? $"搜索 + 落盘完成；遍历={statistics.TraversedCount:N0}"
                : "搜索 + 落盘完成");

        context.Output.WriteLine($"输出目录：{outputDirectory}");

        memoryLog?.Stop();

        PrintResourceSummary(
            context,
            result.Diagnostics,
            coreMessages,
            searchWall,
            totalStopwatch.Elapsed,
            searchCpu,
            totalCpu,
            searchPeakPrivate,
            reporter.PeakPrivateBytes,
            searchPeakWorkingSet,
            reporter.PeakWorkingSetBytes,
            searchPeakManaged,
            reporter.PeakManagedBytes,
            GC.CollectionCount(0) - gen0Start,
            GC.CollectionCount(1) - gen1Start,
            GC.CollectionCount(2) - gen2Start,
            GC.GetTotalPauseDuration() - gcPauseStart);

        if (verifyAgainst is null)
            return ExitCodes.Success;

        bool verified = SearchOutputVerifier.Run(
            outputDirectory,
            verifyAgainst,
            context.Output,
            context.CancellationToken);

        return verified ? ExitCodes.Success : ExitCodes.Failure;
    }

    /// <summary>
    /// 尺寸闸门。
    ///
    /// - Part 必须为正偶数（Core 的 ShapeConfig 也会校验，这里先给中文提示）；
    /// - Layer*Part &gt; 32：ulong 位域放不下，任何情况都拒绝；
    /// - 4q5l（Layer=5 / Part=4，20 格）需要显式 --allow-huge（约 6 GB）；
    /// - 其他非 4q4l 配置也需要 --allow-huge，避免手误。
    /// </summary>
    private static void ValidateDimensions(int layer, int part, bool allowHuge)
    {
        if (layer <= 0 || part <= 0 || part % 2 != 0)
        {
            throw new CommandLineException(
                $"无效的图形尺寸（--layer {layer} --part {part}）：" +
                "Layer 必须大于 0，Part 必须为正偶数。");
        }

        long cells = (long)layer * part;

        if (cells > 32)
        {
            throw new CommandLineException(
                $"{part}q{layer}l 共 {cells} 格，超过 ulong 位域上限 32 格；" +
                "本 CLI 只支持 Layer*Part <= 32。");
        }

        if (layer == 4 && part == 4)
            return;

        if (layer == 5 && part == 4)
        {
            if (!allowHuge)
            {
                throw new CommandLineException(
                    "4q5l（5 层 × 4 象限 = 20 格）峰值内存约 6 GB，需显式 --allow-huge 才会运行；" +
                    "本次未加 --allow-huge。");
            }

            return;
        }

        if (!allowHuge)
        {
            throw new CommandLineException(
                $"默认只允许 4q4l（--layer 4 --part 4）；当前为 {part}q{layer}l（{cells} 格），" +
                "若确实要跑请显式加 --allow-huge。");
        }
    }

    private static SearchMemoryLog? CreateMemoryLog(string? path, string description)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        string fullPath;

        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CommandLineException($"内存日志路径无效：{path}（{exception.Message}）");
        }

        try
        {
            return new SearchMemoryLog(fullPath, description);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException)
        {
            throw new CommandLineException(
                $"无法创建内存日志 {fullPath}：{exception.Message}");
        }
    }

    private static bool IsTraversalLog(string message)
        => message.Contains("当前已遍历", StringComparison.Ordinal)
           || message.Contains("corner search traversed=", StringComparison.Ordinal);

    private static void PrintPlan(
        CommandContext context,
        int layer,
        int part,
        SearchDataset dataset,
        string? outputRoot,
        string plannedOutputDirectory,
        long progressInterval,
        string? memoryLogPath,
        string? verifyAgainst)
    {
        context.Output.WriteLine("search 计划（--dry-run：只打印，不执行搜索、不建目录、不写文件）：");
        context.Output.WriteLine(
            $"  配置：{CommandArguments.FormatConfig(layer, part)} / " +
            $"{DataLayout.DatasetDirectoryName(dataset)}");
        context.Output.WriteLine($"  输出根目录（--out）：{outputRoot ?? "（未指定）"}");
        context.Output.WriteLine($"  输出目录：{plannedOutputDirectory}");

        context.Output.WriteLine("  将写出 6 个文件：");

        foreach (string fileName in DataLayout.SearchFileNames)
            context.Output.WriteLine($"    {fileName}");

        context.Output.WriteLine("  线程：搜索单线程；进度/内存采样使用后台监控线程（不参与搜索）");
        context.Output.WriteLine("  诊断：开（采集阶段耗时与集合占用；不改变结果）");
        context.Output.WriteLine(
            layer == 5 && part == 4
                ? $"  进度：每 {progressInterval:N0} 条 shapes 打印一行（约 25 行）"
                : $"  进度：每 {progressInterval:N0} 条遍历打印一行");

        context.Output.WriteLine(
            $"  内存日志：{(memoryLogPath is null
                ? "未启用"
                : $"{Path.GetFullPath(memoryLogPath)}（每 30 秒一行）")}");

        context.Output.WriteLine(
            $"  结果校验：{(verifyAgainst is null
                ? "未启用"
                : Path.GetFullPath(verifyAgainst))}");

        if (layer == 5 && part == 4 && dataset == SearchDataset.Grouped)
        {
            context.Output.WriteLine(
                "  参考（旧项目 4q5l/grouped）：遍历 26,933,274,584；corners 476；" +
                "halves 67,674；shapes 251,177,410；峰值 11.11 GB");
            context.Output.WriteLine(
                "  本机预计：搜索峰值约 6 GB；落盘排序还会临时复制一份 ulong 数组（约 2 GB）。");
        }
    }

    private static void PrintResourceSummary(
        CommandContext context,
        SearchDiagnostics? diagnostics,
        IReadOnlyList<string> coreMessages,
        TimeSpan searchWall,
        TimeSpan totalWall,
        TimeSpan searchCpu,
        TimeSpan totalCpu,
        long searchPeakPrivate,
        long totalPeakPrivate,
        long searchPeakWorkingSet,
        long totalPeakWorkingSet,
        long searchPeakManaged,
        long totalPeakManaged,
        int gen0,
        int gen1,
        int gen2,
        TimeSpan gcPause)
    {
        context.Output.WriteLine("search 资源统计：");
        context.Output.WriteLine(
            $"  墙钟：搜索 {ProgressReporter.FormatElapsed(searchWall)}；" +
            $"含落盘 {ProgressReporter.FormatElapsed(totalWall)}");
        context.Output.WriteLine(
            $"  CPU：搜索 {ProgressReporter.FormatElapsed(searchCpu)}；" +
            $"含落盘 {ProgressReporter.FormatElapsed(totalCpu)}（单线程）");
        context.Output.WriteLine(
            $"  Peak Private Bytes：搜索 {ProgressReporter.FormatBytes(searchPeakPrivate)}；" +
            $"含落盘 {ProgressReporter.FormatBytes(totalPeakPrivate)}");
        context.Output.WriteLine(
            $"  Peak Working Set：搜索 {ProgressReporter.FormatBytes(searchPeakWorkingSet)}；" +
            $"含落盘 {ProgressReporter.FormatBytes(totalPeakWorkingSet)}");
        context.Output.WriteLine(
            $"  Managed 堆峰值：搜索 {ProgressReporter.FormatBytes(searchPeakManaged)}；" +
            $"含落盘 {ProgressReporter.FormatBytes(totalPeakManaged)}");
        context.Output.WriteLine(
            $"  GC：Gen0={gen0:N0} Gen1={gen1:N0} Gen2={gen2:N0}；" +
            $"暂停 {gcPause.TotalSeconds:F3}s");

        if (diagnostics is not null)
        {
            context.Output.WriteLine(
                $"  搜索阶段：角={diagnostics.CornerSearch.TotalSeconds:F2}s " +
                $"半边={diagnostics.HalfPrecompute.TotalSeconds:F2}s " +
                $"两半组合={diagnostics.HalfCombinationLoop.TotalSeconds:F2}s " +
                $"队列={diagnostics.QueueDrainLoop.TotalSeconds:F2}s " +
                $"合计={diagnostics.TotalSearch.TotalSeconds:F2}s");

            context.Output.WriteLine("  各集合估算占用（搜索结束时）：");

            long collectionTotal = 0;

            foreach (SearchCollectionSnapshot snapshot in diagnostics.Collections)
            {
                collectionTotal += snapshot.EstimatedBytes;

                string slots = snapshot.UsedSlots >= 0
                    ? $"已用 {snapshot.UsedSlots:N0}"
                    : "已用 -";

                context.Output.WriteLine(
                    $"    {snapshot.Name,-18} 元素 {snapshot.Count,14:N0}  " +
                    $"容量 {snapshot.Capacity,14:N0}  {slots,-18} " +
                    $"{ProgressReporter.FormatBytes(snapshot.EstimatedBytes)}");
            }

            context.Output.WriteLine(
                $"    合计：{ProgressReporter.FormatBytes(collectionTotal)}");
        }

        if (coreMessages.Count == 0)
            return;

        int start = -1;

        for (int index = coreMessages.Count - 1; index >= 0; index--)
        {
            if (coreMessages[index].Contains("搜索完成！", StringComparison.Ordinal))
            {
                start = index;
                break;
            }
        }

        if (start < 0)
            start = 0;

        context.Output.WriteLine("  搜索器结尾日志：");

        for (int index = start; index < coreMessages.Count; index++)
            context.Output.WriteLine($"    {coreMessages[index]}");
    }

    private static TimeSpan CurrentCpuTime()
    {
        using Process process = Process.GetCurrentProcess();

        return process.TotalProcessorTime;
    }

    private static void WriteSearchOutputs(
        string directory,
        SearchResult result,
        ShapeConfig config,
        CommandContext context)
    {
        Directory.CreateDirectory(directory);

        context.CancellationToken.ThrowIfCancellationRequested();

        WriteRaw(Path.Combine(directory, DataLayout.CornersRawFileName), result.Corners, context);
        WriteRaw(Path.Combine(directory, DataLayout.HalvesRawFileName), result.Halves, context);
        WriteRaw(Path.Combine(directory, DataLayout.ShapesRawFileName), result.UnswappableShapes, context);

        context.CancellationToken.ThrowIfCancellationRequested();

        WriteSortedBin(
            Path.Combine(directory, DataLayout.CornersBinFileName),
            result.Corners,
            config,
            context);

        WriteSortedBin(
            Path.Combine(directory, DataLayout.HalvesBinFileName),
            result.Halves,
            config,
            context);

        WriteSortedBin(
            Path.Combine(directory, DataLayout.UnswappableShapesBinFileName),
            result.UnswappableShapes,
            config,
            context);
    }

    private static void WriteRaw(string path, ShapeSet set, CommandContext context)
    {
        using (var writer = new RawShapeSetWriter(path))
        {
            writer.WriteRange(set.StreamItems());
        }

        ReportWritten(path, context);
    }

    private static void WriteSortedBin(
        string path,
        ShapeSet set,
        ShapeConfig config,
        CommandContext context)
    {
        /*
         * 旧语义：排序 + 去重，不做归一化。
         * flags 按文件名补齐（unswappable-shapes.bin 带 EquivalentNormalized | OnlyCrystal），
         * 这样输出与旧项目 grouped-sort 的文件逐字节一致。
         */
        using (var writer = new ShapeSetBinWriter(
                   path,
                   config,
                   DataLayout.SortedFlagsForOutput(path)))
        {
            writer.WriteRange(set.Sort().StreamItems());
        }

        ReportWritten(path, context);
    }

    private static void ReportWritten(string path, CommandContext context)
    {
        var info = new FileInfo(path);

        context.Output.WriteLine(
            $"  {Path.GetFileName(path)}：{info.Length:N0} 字节");
    }
}
