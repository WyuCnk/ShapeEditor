using System.Text;
using ShapeEditor.Cli.Infrastructure;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Research.Compare;
using ShapeEditor.Core.Research.Sets;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Cli.Commands;

/// <summary>
/// compare：比较两个正式 ShapeSet bin。
///
/// 主路径用 <see cref="ShapeSetComparer.MergeJoin"/>：
/// - 要求两路都按 ulong 升序（正式 bin 的 Sorted flags 是前置条件）；
/// - 双指针归并，空间 O(1)，不建集合；
/// - 若检测到乱序（或文件没有 Sorted 标记），提示先执行 sort。
///
/// 只有显式 --out 需要差集内容时，才用集合版 Compare 把差集物化后写文本文件
/// （计数仍以 MergeJoin 为准；差集模式内存 O(|A| + |B|)，帮助里已注明）。
/// </summary>
public sealed class CompareCommand : ICommand
{
    private static readonly OptionDefinition[] OptionArray =
    [
        new("a", true, "A 路正式 bin（必须升序）；--verify-against 模式下为源目录", "PATH"),
        new("b", true, "B 路正式 bin（必须升序）", "PATH"),
        new("verify-against", true, "目录模式：--a 给源目录；对 6 个搜索输出逐一比较 SHA256", "DIR"),
        new("out", true, "可选：差集文本文件", "PATH"),
        new("progress", true, "可选：读取差集时每多少条打印一次进度（默认 1000000）", "N"),
    ];

    public string Name => "compare";

    public string Summary => "比较两个已排序 bin，输出 OnlyA / OnlyB / Both 计数";

    public string Usage =>
        "compare --a A.bin --b B.bin [--out diff.txt]\n" +
        "       compare --a <源目录> --verify-against <目标目录>";

    public IReadOnlyList<OptionDefinition> Options => OptionArray;

    public string? Notes =>
        """
        两个 bin 的常规模式：
        主比较使用 MergeJoin，要求两个文件都带 Sorted 标记且确实升序；
        未排序会报错并提示先执行 sort，而不是静默算错。
        --out 会额外物化两个集合并写差集文本（内存 O(|A| + |B|)）；
        只关心计数时不要传 --out。

        目录模式（--verify-against）：
        对 6 个搜索输出（3 个 raw + 3 个正式 bin）逐一算 SHA256，与目标目录同名文件比较；
        正式 bin 哈希不同时用 MergeJoin 给出 OnlyA / OnlyB / Both（O(1) 内存），
        可用于判断「集合相同、只是顺序/文件头不同」。
        """;

    public int Execute(CommandContext context)
    {
        OptionSet options = context.Options;

        string? verifyAgainst = options.Get("verify-against");

        if (verifyAgainst is not null)
        {
            if (options.Has("b"))
            {
                throw new CommandLineException(
                    "--verify-against 是目录比较模式，不使用 --b；" +
                    "用法：compare --a <源目录> --verify-against <目标目录>。");
            }

            string sourceDirectory = CommandArguments.RequireExistingDirectory(
                options.GetRequired("a"),
                "a");

            string targetDirectory = CommandArguments.RequireExistingDirectory(
                verifyAgainst,
                "verify-against");

            return SearchOutputVerifier.Run(
                sourceDirectory,
                targetDirectory,
                context.Output,
                context.CancellationToken)
                ? ExitCodes.Success
                : ExitCodes.Failure;
        }

        string pathA = CommandArguments.RequireExistingFile(
            options.GetRequired("a"),
            "a");

        string pathB = CommandArguments.RequireExistingFile(
            options.GetRequired("b"),
            "b");

        string? diffPath = options.Get("out");

        using ShapeSetBatchStream streamA = OpenBatches(pathA);
        using ShapeSetBatchStream streamB = OpenBatches(pathB);

        EnsureComparable(streamA, pathA, "A");
        EnsureComparable(streamB, pathB, "B");

        ShapeConfig config = streamA.Config;
        long countA = streamA.Header.Count;
        long countB = streamB.Header.Count;

        context.CancellationToken.ThrowIfCancellationRequested();

        ComparisonResult comparison;

        try
        {
            comparison = ShapeSetComparer.MergeJoin(
                streamA.Batches,
                streamB.Batches);
        }
        catch (InvalidOperationException exception)
        {
            throw new CommandLineException(
                $"{exception.Message} 请先用 sort 生成升序的正式 bin。");
        }

        context.Output.WriteLine("compare 完成：");
        context.Output.WriteLine($"  A：{pathA}（{countA:N0} 条）");
        context.Output.WriteLine($"  B：{pathB}（{countB:N0} 条）");
        context.Output.WriteLine($"  OnlyA = {comparison.OnlyACount:N0}");
        context.Output.WriteLine($"  OnlyB = {comparison.OnlyBCount:N0}");
        context.Output.WriteLine($"  Both  = {comparison.BothCount:N0}");
        context.Output.WriteLine(
            comparison.AreEqual
                ? "  结论：两个集合完全相等"
                : "  结论：两个集合存在差异");

        if (comparison.TotalA != countA || comparison.TotalB != countB)
        {
            context.Output.WriteLine(
                "  注意：MergeJoin 按集合语义去重，计数与文件条数不同（文件内有重复值）。");
        }

        if (diffPath is null)
            return ExitCodes.Success;

        long progressInterval = CommandArguments.RequirePositive(
            options,
            "progress",
            fallback: 1_000_000);

        using var reporter = new ProgressReporter(
            context.Output,
            "compare",
            progressInterval);

        try
        {
            reporter.Start($"读取 {Path.GetFileName(pathA)} / {Path.GetFileName(pathB)}");

            ShapeSet setA = ReadShapeSet(pathA, context, reporter, "读取 A");
            ShapeSet setB = ReadShapeSet(pathB, context, reporter, "读取 B");

            long totalRead = setA.Count + setB.Count;

            reporter.Report(totalRead, totalRead, "读取完成");

            ComparisonResult difference = ShapeSetComparer.Compare(setA, setB);

            /*
             * 两套算法必须给出相同计数；不一致说明文件在两次读取之间被改动，
             * 或 MergeJoin/Compare 语义漂移，属于内部错误。
             */
            if (difference.OnlyACount != comparison.OnlyACount
                || difference.OnlyBCount != comparison.OnlyBCount
                || difference.BothCount != comparison.BothCount)
            {
                throw new InvalidOperationException(
                    "MergeJoin 与集合版 Compare 的计数不一致：" +
                    $"MergeJoin={comparison.Describe()}，" +
                    $"Compare={difference.Describe()}");
            }

            WriteDifferenceFile(
                diffPath,
                pathA,
                pathB,
                difference,
                config,
                context);

            reporter.Finish(
                totalRead,
                detail: "差集写入完成");

            context.Output.WriteLine($"差集文件：{Path.GetFullPath(diffPath)}");
        }
        catch (OperationCanceledException)
        {
            context.Output.WriteLine(
                $"compare 已取消：已读取 {reporter.LastProcessed:N0} 条；差集文件可能不完整。");
            return ExitCodes.Failure;
        }

        return ExitCodes.Success;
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

    private static void EnsureComparable(
        ShapeSetBatchStream stream,
        string path,
        string side)
    {
        if ((stream.Header.Flags & ShapeSetFlags.Sorted) == 0)
        {
            throw new CommandLineException(
                $"{side} 路文件没有 Sorted 标记：{path}。" +
                "MergeJoin 要求两路升序，请先用 sort 生成正式 bin。");
        }
    }

    private static ShapeSet ReadShapeSet(
        string path,
        CommandContext context,
        ProgressReporter reporter,
        string detail)
    {
        using var reader = new ShapeSetBinReader(path);

        int capacity = reader.Header.Count <= int.MaxValue
            ? (int)reader.Header.Count
            : 0;

        var values = new List<ulong>(capacity);
        long count = 0;

        foreach (ulong value in reader.ReadAll())
        {
            values.Add(value);
            count++;

            if ((count & 0xFFFFF) == 0)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                reporter.Report(count, reader.Header.Count, detail);
            }
        }

        return new ShapeSet(values);
    }

    private static void WriteDifferenceFile(
        string path,
        string pathA,
        string pathB,
        ComparisonResult difference,
        ShapeConfig config,
        CommandContext context)
    {
        string? directory = Path.GetDirectoryName(path);

        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        using var writer = new StreamWriter(
            path,
            append: false,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            bufferSize: 1 << 16);

        writer.WriteLine("# ShapeEditor.Cli compare 差集");
        writer.WriteLine($"# A = {pathA}");
        writer.WriteLine($"# B = {pathB}");
        writer.WriteLine(
            $"# OnlyA = {difference.OnlyACount:N0}；" +
            $"OnlyB = {difference.OnlyBCount:N0}；" +
            $"Both = {difference.BothCount:N0}");
        writer.WriteLine("# 每行：方向<TAB>16 进制<TAB>短代码");

        WriteDirection(writer, "OnlyA", difference.OnlyA, config, context);
        WriteDirection(writer, "OnlyB", difference.OnlyB, config, context);
    }

    private static void WriteDirection(
        TextWriter writer,
        string direction,
        ShapeSet? values,
        ShapeConfig config,
        CommandContext context)
    {
        writer.WriteLine($"[{direction}]");

        if (values is null || values.Count == 0)
            return;

        long written = 0;

        foreach (ulong value in values.Sort().StreamItems())
        {
            writer.WriteLine(
                $"{direction}\t{value:X16}\t{ShapeBridge.ToShortCode(value, config)}");

            written++;

            if ((written & 0xFFFF) == 0)
                context.CancellationToken.ThrowIfCancellationRequested();
        }
    }
}
