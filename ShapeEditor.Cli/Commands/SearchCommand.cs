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
/// 只做三件事：
/// - 校验尺寸（只允许 4q4l；4q5l 需要 11 GB 内存，直接拒绝）；
/// - 调 UnswappableSearchService（不碰搜索算法）；
/// - 用 Core 的 Storage 落盘（RawShapeSetWriter / ShapeSetBinWriter）。
///
/// 输出目录 = &lt;--out&gt;/&lt;dataset&gt;，与旧项目 data/p4_l4/grouped 的布局一致。
/// </summary>
public sealed class SearchCommand : ICommand
{
    private static readonly OptionDefinition[] OptionArray =
    [
        new("layer", true, "层数；只允许 4（与 --part 组成 4q4l）", "N"),
        new("part", true, "每层象限数；只允许 4", "N"),
        new("dataset", true, "数据集：grouped（默认）或 simplified", "NAME"),
        new("out", true, "输出根目录；实际写入 <out>/<dataset>/", "DIR"),
        new("progress", true, "每处理多少条打印一次进度（默认 10000000）", "N"),
        new("allow-huge", false, "允许非 4q4l 配置（4q5l 仍然会被拒绝）"),
    ];

    public string Name => "search";

    public string Summary => "运行不可交换图形搜索，写出 6 个与旧项目兼容的 bin";

    public string Usage =>
        "search --layer 4 --part 4 --dataset grouped --out data/p4_l4";

    public IReadOnlyList<OptionDefinition> Options => OptionArray;

    public string? Notes =>
        """
        输出到 <out>/<dataset>/，文件名为：
          corners-raw.bin / halves-raw.bin / shapes-raw.bin
          corners.bin / halves.bin / unswappable-shapes.bin
        只允许 4q4l（--layer 4 --part 4）。4q5l 峰值内存约 11 GB，始终拒绝。
        """;

    public int Execute(CommandContext context)
    {
        OptionSet options = context.Options;

        int layer = options.GetInt("layer", 4);
        int part = options.GetInt("part", 4);
        bool allowHuge = options.Has("allow-huge");

        /*
         * 运行约束（设计文档 §5.5）：
         * - 4q5l 峰值 11 GB，任何情况下都不允许跑；
         * - 其他非 4q4l 配置必须显式 --allow-huge，避免手误。
         */
        if (layer == 4 && part == 5)
        {
            throw new CommandLineException(
                "4q5l 需 11 GB 内存，禁止执行；本 CLI 只允许 4q4l（--layer 4 --part 4）。");
        }

        if ((layer != 4 || part != 4) && !allowHuge)
        {
            throw new CommandLineException(
                $"只允许 4q4l（--layer 4 --part 4）；当前为 {layer}q{part}l，" +
                "若确实要跑其他尺寸请显式加 --allow-huge（4q5l 永远不会被放行）。");
        }

        ShapeConfig config = CommandArguments.CreateConfig(layer, part);
        SearchDataset dataset = CommandArguments.ParseDataset(options.Get("dataset"));
        string outputRoot = options.GetRequired("out");
        long progressInterval = CommandArguments.RequirePositive(
            options,
            "progress",
            fallback: 10_000_000);

        using var reporter = new ProgressReporter(
            context.Output,
            "search",
            progressInterval);

        reporter.Start($"配置 {layer}q{part}l / {DataLayout.DatasetDirectoryName(dataset)}");

        var progress = new ActionProgress<SearchProgress>(snapshot =>
        {
            reporter.Report(
                snapshot.TraversedCount,
                total: 0,
                detail:
                    $"遍历={snapshot.TraversedCount:N0}；" +
                    $"corners={snapshot.CornerCount:N0}；" +
                    $"halves={snapshot.HalfCount:N0}；" +
                    $"shapes={snapshot.ShapeCount:N0}；" +
                    $"队列={snapshot.QueueCount:N0}");
        });

        SearchResult result;

        try
        {
            /*
             * 服务层只返回内存集合，不写文件：
             * PerLogCount 与 CLI 的进度间隔一致；进度回调在搜索线程上同步执行。
             */
            result = new UnswappableSearchService().Run(
                new SearchOptions
                {
                    Layer = layer,
                    Part = part,
                    Dataset = dataset,
                    PerLogCount = progressInterval,
                    Progress = progress,
                    Logger = null,
                },
                context.CancellationToken);
        }
        catch (OperationCanceledException)
        {
            context.Output.WriteLine(
                $"search 已取消：遍历 {reporter.LastProcessed:N0} 条；未写出任何文件。");
            return ExitCodes.Failure;
        }

        SearchStatistics statistics = result.Statistics;

        context.Output.WriteLine("search 完成：");
        context.Output.WriteLine($"  配置：{layer}q{part}l / {DataLayout.DatasetDirectoryName(dataset)}");
        context.Output.WriteLine($"  遍历：{statistics.TraversedCount:N0}");
        context.Output.WriteLine($"  corners：{statistics.CornerCount:N0}");
        context.Output.WriteLine($"  halves：{statistics.HalfCount:N0}");
        context.Output.WriteLine($"  shapes：{statistics.UnswappableShapeCount:N0}");
        context.Output.WriteLine($"  搜索耗时：{statistics.Elapsed}");

        string outputDirectory = DataLayout.SearchOutputDirectory(outputRoot, dataset);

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

        reporter.Finish(
            statistics.TraversedCount,
            detail: "搜索 + 落盘完成");

        context.Output.WriteLine($"输出目录：{Path.GetFullPath(outputDirectory)}");

        return ExitCodes.Success;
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
