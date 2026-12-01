using ShapeEditor.Cli.Infrastructure;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Research.Sets;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Cli.Commands;

/// <summary>
/// sort：读取 raw ulong 流，排序 + 去重后写正式 ShapeSet bin。
///
/// 旧项目 ShapeSetSorter 的语义就是「排序 + 去重」，不做任何归一化；
/// 归一化在搜索入集合前由 ShapeValueOps.EquivalentShapeValue 完成。
/// 这里保持同一语义：ShapeSet.Sort() → ShapeSetBinWriter。
/// </summary>
public sealed class SortCommand : ICommand
{
    private static readonly OptionDefinition[] OptionArray =
    [
        new("raw", true, "输入 raw bin（纯 ulong 流，无 header）", "PATH"),
        new("out", true, "输出正式 bin", "PATH"),
        new("layer", true, "层数（默认 4）", "N"),
        new("part", true, "每层象限数（默认 4）", "N"),
        new("flags", true, "可选：覆盖 header flags（逗号分隔）", "LIST"),
        new("progress", true, "每处理多少条打印一次进度（默认 1000000）", "N"),
    ];

    public string Name => "sort";

    public string Summary => "读取 raw bin，排序 + 去重后写正式 bin（不做归一化）";

    public string Usage =>
        "sort --raw data/p4_l4/grouped/shapes-raw.bin " +
        "--out data/p4_l4/grouped/unswappable-shapes.bin --layer 4 --part 4";

    public IReadOnlyList<OptionDefinition> Options => OptionArray;

    public string? Notes =>
        """
        flags 默认按输出文件名推断：
          unswappable-shapes.bin → Sorted | Unique | EquivalentNormalized | OnlyCrystal
          其他                    → Sorted | Unique
        可用 --flags 覆盖，名称：sorted、unique、only-crystal、equivalent-normalized、none。
        """;

    public int Execute(CommandContext context)
    {
        OptionSet options = context.Options;

        string rawPath = CommandArguments.RequireExistingFile(
            options.GetRequired("raw"),
            "raw");

        string outputPath = options.GetRequired("out");
        int layer = options.GetInt("layer", 4);
        int part = options.GetInt("part", 4);

        ShapeConfig config = CommandArguments.CreateConfig(layer, part);
        ShapeSetFlags flags = ParseFlags(options.Get("flags"), outputPath);

        long progressInterval = CommandArguments.RequirePositive(
            options,
            "progress",
            fallback: 1_000_000);

        using var reporter = new ProgressReporter(
            context.Output,
            "sort",
            progressInterval);

        reporter.Start($"读取 {Path.GetFileName(rawPath)}");

        long readCount = 0;
        long writtenCount = 0;

        try
        {
            var values = new List<ulong>();

            using (var reader = new RawShapeSetReader(rawPath))
            {
                foreach (ulong value in reader.ReadAll())
                {
                    values.Add(value);
                    readCount++;

                    if ((readCount & 0xFFFFF) == 0)
                    {
                        context.CancellationToken.ThrowIfCancellationRequested();
                        reporter.Report(readCount, 0, "读取 raw");
                    }
                }
            }

            context.CancellationToken.ThrowIfCancellationRequested();

            var rawSet = new ShapeSet(values);
            ShapeSet sorted = rawSet.Sort();

            context.Output.WriteLine(
                $"读取 {readCount:N0} 条；去重后 {rawSet.Count:N0} 条；排序后 {sorted.Count:N0} 条。");

            using (var writer = new ShapeSetBinWriter(outputPath, config, flags))
            {
                foreach (ulong[] batch in sorted.Stream())
                {
                    context.CancellationToken.ThrowIfCancellationRequested();

                    writer.WriteRange(batch);
                    writtenCount += batch.Length;

                    reporter.Report(writtenCount, sorted.Count, "写入 bin");
                }
            }
        }
        catch (OperationCanceledException)
        {
            context.Output.WriteLine(
                $"sort 已取消：已读取 {readCount:N0} 条，已写入 {writtenCount:N0} 条；" +
                "输出文件可能不完整。");
            return ExitCodes.Failure;
        }

        var outputInfo = new FileInfo(outputPath);

        context.Output.WriteLine("sort 完成：");
        context.Output.WriteLine($"  输入：{rawPath}");
        context.Output.WriteLine($"  输出：{outputPath}");
        context.Output.WriteLine($"  条数：{writtenCount:N0}（排序 + 去重后）");
        context.Output.WriteLine($"  flags：{flags}");
        context.Output.WriteLine($"  文件大小：{outputInfo.Length:N0} 字节");

        reporter.Finish(writtenCount, detail: "排序 + 去重 + 写 bin 完成");

        return ExitCodes.Success;
    }

    private static ShapeSetFlags ParseFlags(string? text, string outputPath)
    {
        // 不传 --flags 时按旧项目文件名约定推断。
        if (text is null)
            return DataLayout.SortedFlagsForOutput(outputPath);

        ShapeSetFlags flags = ShapeSetFlags.None;

        foreach (string item in text.Split(
                     ',',
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            flags |= item.ToLowerInvariant() switch
            {
                "none" => ShapeSetFlags.None,
                "sorted" => ShapeSetFlags.Sorted,
                "unique" => ShapeSetFlags.Unique,
                "only-crystal" => ShapeSetFlags.OnlyCrystal,
                "equivalent-normalized" => ShapeSetFlags.EquivalentNormalized,
                _ => throw new CommandLineException(
                    $"未知的 --flags 名称“{item}”；" +
                    "可用：sorted、unique、only-crystal、equivalent-normalized、none。"),
            };
        }

        return flags;
    }
}
