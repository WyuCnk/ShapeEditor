using ShapeEditor.Cli.Infrastructure;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Research.Verify;
using ShapeEditor.Core.Storage;
using ShapeEditor.Tools.Excel;

namespace ShapeEditor.Cli.Commands;

/// <summary>
/// verify：流式校验一个正式 ShapeSet bin。
///
/// 数据路径（任务书要求）：
///   ShapeSetStore.OpenBatches 流式读
///   → VerifyService 逐条 ShapeBridge.ToDocument 转 ShapeDocument
///   → ExperimentRegistry.CreateDocumentCheck 生成的判据
///
/// CLI 里不 new 任何规则：实验名只做查表，规则快照/描述都来自注册表。
///
/// --xlsx：全量校验（不是 stop-on-first-failure）结束后，把保留的失败样本
/// 交给 ShapeEditor.Tools 写成「失败清单 + 竖式图」xlsx。
/// </summary>
public sealed class VerifyCommand : ICommand
{
    /// <summary>
    /// VerifyService 的黑箱入口固定最多保留 1024 个失败样本（P1 的默认上限）。
    /// </summary>
    private const int MaxRetainedFailureSamples = 1024;

    private static readonly OptionDefinition[] OptionArray =
    [
        new("file", true, "要校验的正式 bin", "PATH"),
        new("experiment", true, "ExperimentRegistry 中的实验名（默认 canonical）", "NAME"),
        new("layer", true, "可选：层数；省略时取文件头", "N"),
        new("part", true, "可选：象限数；省略时取文件头", "N"),
        new("dataset", true, "稳定/坍落判据使用的数据集：grouped（默认）或 simplified", "NAME"),
        new("limit", true, "只处理前 N 条（0 或不传 = 全量）", "N"),
        new("samples", true, "打印前 N 个失败样本短代码（默认 10，最多保留 1024）", "N"),
        new("xlsx", true, "把失败图形写成 xlsx（失败清单 + 竖式图，走 ShapeEditor.Tools）", "PATH"),
        new("progress", true, "每处理多少条打印一次进度（默认 1000000）", "N"),
        new("cancel", false, "诊断用：触发取消路径（同 Ctrl+C）"),
        new("cancel-after", true, "配合 --cancel：处理 N 条后取消（默认 0）", "N"),
    ];

    public string Name => "verify";

    public string Summary => "按 ExperimentRegistry 的规则流式校验 bin，输出通过 / 失败统计";

    public string Usage =>
        "verify --file data/p4_l4/grouped/unswappable-shapes.bin " +
        "--experiment canonical [--layer 4 --part 4] [--limit N] [--xlsx failures.xlsx]";

    public IReadOnlyList<OptionDefinition> Options => OptionArray;

    public string? Notes =>
        """
        实验与规则来自 Core 的 ExperimentRegistry（例如 canonical / stable / crystal-free / in-range）；
        CLI 只按名字取实验，不 new 规则。
        长任务支持 Ctrl+C：取消后打印已处理数量并以退出码 1 结束。
        --cancel / --cancel-after 是让取消路径可自动验证的诊断开关，行为与 Ctrl+C 相同。
        --xlsx 用全量校验的保留样本（最多 1024 个）生成「失败清单 + 竖式图」xlsx；
        失败数超过保留上限时，xlsx 只包含样本，命令会打印提示。
        """;

    public int Execute(CommandContext context)
    {
        OptionSet options = context.Options;

        string filePath = CommandArguments.RequireExistingFile(
            options.GetRequired("file"),
            "file");

        string experimentName = options.Get("experiment") ?? "canonical";

        ExperimentDefinition definition;

        try
        {
            definition = ExperimentRegistry.Get(experimentName);
        }
        catch (ArgumentException exception)
        {
            throw new CommandLineException(exception.Message);
        }

        using ShapeSetBatchStream stream = OpenBatches(filePath);

        ShapeConfig config = ResolveConfig(options, stream, filePath);

        long fileCount = stream.Header.Count;
        long limit = options.GetLong("limit", 0);

        if (limit < 0)
            throw new CommandLineException("参数 --limit 不能为负数。");

        long effectiveLimit = limit == 0 ? fileCount : Math.Min(limit, fileCount);

        long sampleRequest = options.GetLong("samples", 10);

        if (sampleRequest < 0)
            throw new CommandLineException("参数 --samples 不能为负数。");

        int displaySamples = (int)Math.Min(sampleRequest, MaxRetainedFailureSamples);

        long progressInterval = CommandArguments.RequirePositive(
            options,
            "progress",
            fallback: 1_000_000);

        bool cancelRequested = options.Has("cancel");
        long cancelAfter = options.GetLong("cancel-after", 0);

        if (cancelRequested && cancelAfter < 0)
            throw new CommandLineException("参数 --cancel-after 不能为负数。");

        if (!cancelRequested && options.Has("cancel-after"))
            throw new CommandLineException("--cancel-after 必须与 --cancel 一起使用。");

        using var linkedCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);

        using var reporter = new ProgressReporter(
            context.Output,
            "verify",
            progressInterval);

        reporter.Start(
            $"实验 {definition.Name} / {Path.GetFileName(filePath)}");

        Func<ShapeDocument, bool> check = ExperimentRegistry.CreateDocumentCheck(
            experimentName,
            config,
            CommandArguments.ParseDataset(options.Get("dataset")));

        IEnumerable<ulong[]> batches = TrackBatches(
            stream.Batches,
            effectiveLimit,
            cancelRequested,
            cancelAfter,
            linkedCancellation,
            reporter);

        VerifyReport report;

        try
        {
            report = new VerifyService().Run(
                batches,
                config,
                check,
                linkedCancellation.Token);
        }
        catch (OperationCanceledException)
        {
            context.Output.WriteLine(
                $"verify 已取消：已处理 {reporter.LastProcessed:N0} 条（最后进度）；" +
                "未完成全部校验。");
            return ExitCodes.Failure;
        }

        context.Output.WriteLine($"verify 完成（实验：{definition.Name}）：");
        context.Output.WriteLine($"  说明：{definition.Description}");
        context.Output.WriteLine($"  文件：{filePath}");
        context.Output.WriteLine(
            $"  总数：{fileCount:N0}（文件头）；本次处理上限：{effectiveLimit:N0}");
        context.Output.WriteLine($"  已处理：{report.ProcessedCount:N0}");
        context.Output.WriteLine($"  通过：{report.PassedCount:N0}");
        context.Output.WriteLine($"  失败：{report.FailedCount:N0}");
        context.Output.WriteLine($"  耗时：{report.Elapsed}");
        context.Output.WriteLine(
            $"  峰值内存：{ProgressReporter.FormatBytes(reporter.PeakPrivateBytes)}" +
            $"（工作集 {ProgressReporter.FormatBytes(reporter.PeakWorkingSetBytes)}，" +
            $"托管 {ProgressReporter.FormatBytes(reporter.PeakManagedBytes)}）");

        context.Output.WriteLine("  规则：");

        foreach (string line in definition.GetRuleSnapshot())
            context.Output.WriteLine($"    {line}");

        WriteFailedSamples(report, config, displaySamples, context);

        if (options.Has("xlsx"))
        {
            WriteFailureWorkbook(
                options.GetRequired("xlsx"),
                definition.Name,
                report,
                config,
                context);
        }

        reporter.Finish(
            report.ProcessedCount,
            detail: report.AllPassed ? "全部通过" : $"失败 {report.FailedCount:N0} 条");

        return report.AllPassed ? ExitCodes.Success : ExitCodes.Failure;
    }

    private static ShapeSetBatchStream OpenBatches(string path)
    {
        try
        {
            return ShapeSetStore.OpenBatches(path);
        }
        catch (InvalidDataException exception)
        {
            throw new CommandLineException(
                $"无法读取 {path}：不是有效的 ShapeSet bin（{exception.Message}）。");
        }
    }

    private static ShapeConfig ResolveConfig(
        OptionSet options,
        ShapeSetBatchStream stream,
        string path)
    {
        bool hasLayer = options.Has("layer");
        bool hasPart = options.Has("part");

        if (hasLayer != hasPart)
        {
            throw new CommandLineException(
                "--layer 与 --part 必须同时给出，或同时省略（省略时取文件头）。");
        }

        if (!hasLayer)
            return stream.Config;

        int layer = options.GetInt("layer", 0);
        int part = options.GetInt("part", 0);

        ShapeConfig config = CommandArguments.CreateConfig(layer, part);

        if (config.Layer != stream.Header.Layer || config.Part != stream.Header.Part)
        {
            throw new CommandLineException(
                $"命令行尺寸 {config.Layer}x{config.Part} 与文件头 " +
                $"{stream.Header.Layer}x{stream.Header.Part} 不一致：{path}");
        }

        return config;
    }

    /// <summary>
    /// 包一层批次迭代器：
    /// - 按 --limit 截断；
    /// - 每批向 ProgressReporter 汇报（黑箱 VerifyService 入口没有 IProgress）；
    /// - --cancel 时在处理 N 条后取消，让 VerifyService 在下一个值观察到取消，
    ///   从而与真实 Ctrl+C 走同一条路径。
    /// </summary>
    private static IEnumerable<ulong[]> TrackBatches(
        IEnumerable<ulong[]> source,
        long limit,
        bool cancel,
        long cancelAfter,
        CancellationTokenSource cancellation,
        ProgressReporter reporter)
    {
        long seen = 0;

        foreach (ulong[] batch in source)
        {
            int offset = 0;

            while (offset < batch.Length && seen < limit)
            {
                if (cancel && seen >= cancelAfter)
                {
                    /*
                     * 先取消，再把剩余数据交出去：VerifyService 在读取下一个值前
                     * 会检查令牌并抛 OperationCanceledException。
                     * 这样"已处理"正好等于 cancelAfter，可用于验证取消路径。
                     */
                    cancellation.Cancel();

                    int rest = (int)Math.Min(batch.Length - offset, limit - seen);

                    if (rest > 0)
                        yield return Slice(batch, offset, rest);

                    yield break;
                }

                long remaining = limit - seen;
                int take = (int)Math.Min(batch.Length - offset, remaining);

                if (cancel && seen + take > cancelAfter)
                    take = (int)(cancelAfter - seen);

                if (take <= 0)
                    break;

                ulong[] slice = Slice(batch, offset, take);

                seen += take;
                offset += take;

                reporter.Report(seen, limit);

                yield return slice;
            }

            if (seen >= limit)
                yield break;
        }
    }

    private static ulong[] Slice(ulong[] batch, int offset, int length)
    {
        if (offset == 0 && length == batch.Length)
            return batch;

        var slice = new ulong[length];
        Array.Copy(batch, offset, slice, 0, length);

        return slice;
    }

    /// <summary>
    /// 把失败样本写成 xlsx（--xlsx）：
    /// - 「失败清单」一行一个失败；
    /// - 「竖式图」按 10 个/行、100 行/sheet 平铺，每个图形带 #序号 + 短代码标题。
    ///
    /// 失败样本来自 VerifyReport.FailedShapes（最多 1024 个），所以失败数更多时
    /// 只写保留的样本，并打印提示；真实失败数仍以 FailedCount 为准。
    /// </summary>
    private static void WriteFailureWorkbook(
        string path,
        string stageName,
        VerifyReport report,
        ShapeConfig config,
        CommandContext context)
    {
        var failures = new List<FailureRecord>(report.FailedShapes.Count);

        int index = 0;

        string reason = $"未通过实验「{stageName}」的规则";

        foreach (ulong value in report.FailedShapes.Sort().StreamItems())
        {
            index++;

            failures.Add(new FailureRecord
            {
                Index = index,
                Value = value,
                ShortCode = ShapeBridge.ToShortCode(value, config),
                Cells = FailureRecord.CountFilled(value, config),
                Stage = stageName,
                Reason = reason,
                Expected = "通过",
                Actual = "失败",
            });
        }

        new FailureReportExcelWriter().Write(path, config, failures);

        var info = new FileInfo(path);

        context.Output.WriteLine(
            $"  失败 xlsx：{path}（{failures.Count:N0} 行清单 + " +
            $"{failures.Count:N0} 个竖式图）");
        context.Output.WriteLine($"  失败 xlsx 大小：{info.Length:N0} 字节");

        if (report.FailedShapesAreSampled)
        {
            context.Output.WriteLine(
                $"  注意：失败 {report.FailedCount:N0} 条，xlsx 只包含保留的 " +
                $"{report.FailedShapes.Count:N0} 个样本。");
        }
    }

    private static void WriteFailedSamples(
        VerifyReport report,
        ShapeConfig config,
        int displaySamples,
        CommandContext context)
    {
        if (report.FailedCount == 0)
        {
            context.Output.WriteLine("  失败样本：无");
            return;
        }

        if (displaySamples == 0)
        {
            context.Output.WriteLine("  失败样本：已按 --samples 0 关闭");
        }
        else
        {
            context.Output.WriteLine($"  失败样本（短代码，前 {displaySamples} 个）：");

            int index = 0;

            foreach (ulong value in report.FailedShapes.Sort().StreamItems())
            {
                if (index >= displaySamples)
                    break;

                index++;

                context.Output.WriteLine(
                    $"    [{index}] {value:X16}  {ShapeBridge.ToShortCode(value, config)}");
            }
        }

        if (report.FailedCount > report.FailedShapes.Count)
        {
            context.Output.WriteLine(
                $"    注意：报告最多保留 {MaxRetainedFailureSamples:N0} 个失败样本" +
                $"（实际失败 {report.FailedCount:N0} 条）。");
        }
    }
}
