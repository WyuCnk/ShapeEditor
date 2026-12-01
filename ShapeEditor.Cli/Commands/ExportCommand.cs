using System.Text;
using ShapeEditor.Cli.Infrastructure;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Cli.Commands;

/// <summary>
/// export：把 ShapeSet bin 导出成 CSV / TXT（短代码 + 层/象限/晶体等属性）。
///
/// 不引入任何第三方包：Excel 导出以后做成独立可选包，
/// 当前只提供 UTF-8（无 BOM）的 CSV / TXT，便于程序消费与人工查看。
/// </summary>
public sealed class ExportCommand : ICommand
{
    private static readonly OptionDefinition[] OptionArray =
    [
        new("input", true, "输入正式 bin", "PATH"),
        new("out", true, "输出 CSV / TXT 文件", "PATH"),
        new("limit", true, "只导出前 N 条（0 或不传 = 全量）", "N"),
        new("format", true, "输出格式：csv（默认）或 txt", "NAME"),
        new("progress", true, "每处理多少条打印一次进度（默认 1000000）", "N"),
    ];

    public string Name => "export";

    public string Summary => "把 bin 导出成短代码 + 层/象限/晶体属性的 CSV 或 TXT";

    public string Usage =>
        "export --input data/p4_l4/grouped/unswappable-shapes.bin " +
        "--out report.csv [--limit N] [--format csv|txt]";

    public IReadOnlyList<OptionDefinition> Options => OptionArray;

    public string? Notes =>
        """
        列：index、hex、shortCode、nonEmptyLayers、topLayer、
            quadrants（每层占用象限数，用 | 分隔）、filledCells、
            shapeCells、pinCells、crystalCells、hasCrystal。
        文件是 UTF-8 无 BOM；不依赖任何第三方包。
        """;

    public int Execute(CommandContext context)
    {
        OptionSet options = context.Options;

        string inputPath = CommandArguments.RequireExistingFile(
            options.GetRequired("input"),
            "input");

        string outputPath = options.GetRequired("out");

        string format = (options.Get("format") ?? "csv").Trim().ToLowerInvariant();

        if (format is not ("csv" or "txt"))
        {
            throw new CommandLineException(
                $"未知的 --format“{format}”；可用值：csv、txt。");
        }

        long limit = options.GetLong("limit", 0);

        if (limit < 0)
            throw new CommandLineException("参数 --limit 不能为负数。");

        long progressInterval = CommandArguments.RequirePositive(
            options,
            "progress",
            fallback: 1_000_000);

        using ShapeSetBatchStream stream = OpenBatches(inputPath);

        ShapeConfig config = stream.Config;
        long fileCount = stream.Header.Count;
        long effectiveLimit = limit == 0 ? fileCount : Math.Min(limit, fileCount);

        string? directory = Path.GetDirectoryName(outputPath);

        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        using var reporter = new ProgressReporter(
            context.Output,
            "export",
            progressInterval);

        reporter.Start(
            $"{Path.GetFileName(inputPath)} → {Path.GetFileName(outputPath)}（{format}）");

        long written = 0;

        try
        {
            using var writer = new StreamWriter(
                outputPath,
                append: false,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                bufferSize: 1 << 16);

            if (format == "csv")
                writer.WriteLine(CsvHeader);
            else
                WriteTextHeader(writer, inputPath, effectiveLimit, config);

            foreach (ulong[] batch in stream.Batches)
            {
                context.CancellationToken.ThrowIfCancellationRequested();

                foreach (ulong value in batch)
                {
                    if (written >= effectiveLimit)
                        break;

                    ShapeRow row = Describe(value, config, written);

                    if (format == "csv")
                        WriteCsvRow(writer, row);
                    else
                        WriteTextRow(writer, row, config);

                    written++;
                }

                reporter.Report(written, effectiveLimit);

                if (written >= effectiveLimit)
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            context.Output.WriteLine(
                $"export 已取消：已导出 {written:N0} 条；输出文件可能不完整。");
            return ExitCodes.Failure;
        }

        var info = new FileInfo(outputPath);

        context.Output.WriteLine("export 完成：");
        context.Output.WriteLine($"  输入：{inputPath}");
        context.Output.WriteLine($"  输出：{outputPath}（{format}）");
        context.Output.WriteLine($"  导出：{written:N0} 条");
        context.Output.WriteLine($"  文件大小：{info.Length:N0} 字节");

        reporter.Finish(written, detail: "导出完成");

        return ExitCodes.Success;
    }

    #region 文件头 / 行格式

    private const string CsvHeader =
        "index,hex,shortCode,nonEmptyLayers,topLayer,quadrants," +
        "filledCells,shapeCells,pinCells,crystalCells,hasCrystal";

    private static void WriteTextHeader(
        TextWriter writer,
        string inputPath,
        long count,
        ShapeConfig config)
    {
        writer.WriteLine("# ShapeEditor.Cli export");
        writer.WriteLine($"# input = {inputPath}");
        writer.WriteLine($"# config = {config.Layer}x{config.Part}；limit = {count:N0}");
        writer.WriteLine("# quadrants = 每层占用象限数（| 分隔）");
        writer.WriteLine();

        writer.WriteLine(TextRow(
            "index",
            "hex",
            "shortCode",
            "layers",
            "top",
            "quadrants",
            "filled",
            "shape",
            "pin",
            "crystal",
            "hasCrystal",
            config));

        writer.WriteLine(TextRow(
            new string('-', 5),
            new string('-', 16),
            new string('-', config.Layer * (config.Part * 2 + 1)),
            new string('-', 6),
            new string('-', 3),
            new string('-', config.Layer * 3),
            new string('-', 6),
            new string('-', 5),
            new string('-', 3),
            new string('-', 7),
            new string('-', 10),
            config));
    }

    private static void WriteCsvRow(TextWriter writer, ShapeRow row)
    {
        writer.WriteLine(
            $"{row.Index}," +
            $"{row.Value:X16}," +
            $"{EscapeCsv(row.ShortCode)}," +
            $"{row.NonEmptyLayers}," +
            $"{row.TopLayer}," +
            $"{row.Quadrants}," +
            $"{row.FilledCells}," +
            $"{row.ShapeCells}," +
            $"{row.PinCells}," +
            $"{row.CrystalCells}," +
            $"{(row.HasCrystal ? "true" : "false")}");
    }

    private static void WriteTextRow(TextWriter writer, ShapeRow row, ShapeConfig config)
    {
        writer.WriteLine(TextRow(
            row.Index.ToString("N0"),
            row.Value.ToString("X16"),
            row.ShortCode,
            row.NonEmptyLayers.ToString(),
            row.TopLayer.ToString(),
            row.Quadrants,
            row.FilledCells.ToString(),
            row.ShapeCells.ToString(),
            row.PinCells.ToString(),
            row.CrystalCells.ToString(),
            row.HasCrystal ? "true" : "false",
            config));
    }

    private static string TextRow(
        string index,
        string hex,
        string shortCode,
        string layers,
        string top,
        string quadrants,
        string filled,
        string shape,
        string pin,
        string crystal,
        string hasCrystal,
        ShapeConfig config)
    {
        int shortCodeWidth = config.Layer * (config.Part * 2 + 1);
        int quadrantWidth = config.Layer * 3;

        return
            $"{index,5} {hex,16} {shortCode.PadRight(shortCodeWidth)} " +
            $"{layers,6} {top,3} {quadrants.PadRight(quadrantWidth)} " +
            $"{filled,6} {shape,5} {pin,3} {crystal,7} {hasCrystal,10}";
    }

    private static string EscapeCsv(string value)
    {
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0)
            return value;

        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    #endregion

    #region 图形属性

    private static ShapeRow Describe(ulong value, ShapeConfig config, long index)
    {
        int nonEmptyLayers = 0;
        int topLayer = 0;
        int filled = 0;
        int shapeCells = 0;
        int pinCells = 0;
        int crystalCells = 0;

        var quadrants = new StringBuilder(config.Layer * 2);

        for (int layer = 0; layer < config.Layer; layer++)
        {
            int layerCount = 0;

            for (int part = 0; part < config.Part; part++)
            {
                int cellIndex = layer * config.Part + part;
                int type = (int)((value >> (cellIndex * 2)) & 3UL);

                switch (type)
                {
                    case 1:
                        pinCells++;
                        layerCount++;
                        break;

                    case 2:
                        shapeCells++;
                        layerCount++;
                        break;

                    case 3:
                        crystalCells++;
                        layerCount++;
                        break;
                }
            }

            if (layerCount > 0)
            {
                nonEmptyLayers++;
                topLayer = layer + 1;
            }

            if (layer > 0)
                quadrants.Append('|');

            quadrants.Append(layerCount);
        }

        filled = shapeCells + pinCells + crystalCells;

        return new ShapeRow(
            index,
            value,
            ShapeBridge.ToShortCode(value, config),
            nonEmptyLayers,
            topLayer,
            quadrants.ToString(),
            filled,
            shapeCells,
            pinCells,
            crystalCells,
            crystalCells > 0);
    }

    private readonly record struct ShapeRow(
        long Index,
        ulong Value,
        string ShortCode,
        int NonEmptyLayers,
        int TopLayer,
        string Quadrants,
        int FilledCells,
        int ShapeCells,
        int PinCells,
        int CrystalCells,
        bool HasCrystal);

    #endregion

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
}
