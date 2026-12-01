using System.Text;
using ShapeEditor.Cli.Infrastructure;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Storage;
using ShapeEditor.Tools.Excel;

namespace ShapeEditor.Cli.Commands;

/// <summary>
/// export：把 ShapeSet bin 或失败清单 CSV 导出成 CSV / TXT / XLSX。
///
/// 两条数据路径：
/// - csv / txt：bin → 短代码 + 层/象限/晶体属性（零依赖，UTF-8 无 BOM）；
/// - xlsx：走 ShapeEditor.Tools（EPPlus 只在那个项目里）：
///   * 输入是 .csv（失败清单）：失败清单 + 竖式图两个 sheet；
///   * 输入是 bin：所有图形按 10 个/行、100 行/sheet 平铺成竖式图。
///
/// CSV / TXT 仍然不依赖任何第三方包。
/// </summary>
public sealed class ExportCommand : ICommand
{
    private static readonly OptionDefinition[] OptionArray =
    [
        new("input", true, "输入正式 bin，或失败清单 CSV（--format xlsx 时）", "PATH"),
        new("out", true, "输出 CSV / TXT / XLSX 文件", "PATH"),
        new("limit", true, "只导出前 N 条（0 或不传 = 全量）", "N"),
        new("format", true, "输出格式：csv（默认）、txt 或 xlsx", "NAME"),
        new("layer", true, "可选：层数（bin 用文件头校验；失败清单 CSV 必填）", "N"),
        new("part", true, "可选：象限数（bin 用文件头校验；失败清单 CSV 必填）", "N"),
        new("progress", true, "每处理多少条打印一次进度（默认 1000000）", "N"),
    ];

    public string Name => "export";

    public string Summary => "把 bin 或失败清单导出成短代码 CSV / TXT，或竖式图 XLSX";

    public string Usage =>
        "export --input data/p4_l4/grouped/unswappable-shapes.bin " +
        "--out report.csv [--limit N] [--format csv|txt|xlsx] " +
        "[--layer 4 --part 4]";

    public IReadOnlyList<OptionDefinition> Options => OptionArray;

    public string? Notes =>
        """
        csv / txt 列：index、hex、shortCode、nonEmptyLayers、topLayer、
                      quadrants、filledCells、shapeCells、pinCells、
                      crystalCells、hasCrystal（UTF-8 无 BOM，零第三方依赖）。
        xlsx（--format xlsx）：
          - 输入 .csv（失败清单）→ 一个 xlsx：「失败清单」+「竖式图」两个 sheet；
          - 输入 .bin → 所有图形按 10 个/行、100 行/sheet 平铺成竖式图；
          - 失败清单 CSV 的表头支持 index,hex,shortCode,cells,stage,reason,expected,actual，
            也兼容本命令自己导出的 csv（缺的列会按默认值补）；
          - 失败清单 CSV 不含尺寸，必须用 --layer / --part 给出（例如 --layer 4 --part 4）。
        xlsx 由 ShapeEditor.Tools 生成（EPPlus 8，Polyform Noncommercial）。
        """;

    public int Execute(CommandContext context)
    {
        OptionSet options = context.Options;

        string inputPath = CommandArguments.RequireExistingFile(
            options.GetRequired("input"),
            "input");

        string outputPath = options.GetRequired("out");

        string format = (options.Get("format") ?? "csv").Trim().ToLowerInvariant();

        if (format is not ("csv" or "txt" or "xlsx"))
        {
            throw new CommandLineException(
                $"未知的 --format“{format}”；可用值：csv、txt、xlsx。");
        }

        long limit = options.GetLong("limit", 0);

        if (limit < 0)
            throw new CommandLineException("参数 --limit 不能为负数。");

        if (format == "xlsx")
        {
            return ExecuteXlsx(context, inputPath, outputPath, options, limit);
        }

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

    #region xlsx（走 ShapeEditor.Tools）

    /// <summary>
    /// --format xlsx：按扩展名分两条路径。
    /// .csv → 失败清单（失败清单 + 竖式图 两个 sheet）；
    /// 其它 → 正式 bin（全部图形平铺成竖式图）。
    /// </summary>
    private static int ExecuteXlsx(
        CommandContext context,
        string inputPath,
        string outputPath,
        OptionSet options,
        long limit)
    {
        bool isFailureCsv = string.Equals(
            Path.GetExtension(inputPath),
            ".csv",
            StringComparison.OrdinalIgnoreCase);

        return isFailureCsv
            ? ExportFailureCsvToXlsx(context, inputPath, outputPath, options, limit)
            : ExportBinToXlsx(context, inputPath, outputPath, options, limit);
    }

    /// <summary>
    /// 失败清单 CSV → xlsx（失败清单 sheet + 竖式图 sheet）。
    /// </summary>
    private static int ExportFailureCsvToXlsx(
        CommandContext context,
        string inputPath,
        string outputPath,
        OptionSet options,
        long limit)
    {
        ShapeConfig config = RequireCsvConfig(options, inputPath);

        IReadOnlyList<FailureRecord> failures;

        try
        {
            failures = FailureListCsv.Read(inputPath, config);
        }
        catch (InvalidDataException exception)
        {
            throw new CommandLineException(
                $"无法读取失败清单 CSV：{exception.Message}");
        }

        if (limit > 0 && failures.Count > limit)
        {
            failures = failures.Take((int)limit).ToList();

            context.Output.WriteLine(
                $"按 --limit {limit} 只导出前 {failures.Count:N0} 条失败。");
        }

        new FailureReportExcelWriter().Write(outputPath, config, failures);

        var info = new FileInfo(outputPath);

        context.Output.WriteLine("export 完成（xlsx / 失败清单）：");
        context.Output.WriteLine($"  输入：{inputPath}");
        context.Output.WriteLine($"  输出：{outputPath}（xlsx）");
        context.Output.WriteLine(
            $"  尺寸：{config.Layer}x{config.Part}（{config.CellCount} 格）");
        context.Output.WriteLine($"  失败：{failures.Count:N0} 条");
        context.Output.WriteLine(
            $"  sheet：{FailureReportExcelWriter.FailureListSheetName}" +
            $"（{failures.Count:N0} 行）、" +
            $"{FailureReportExcelWriter.ShapeSheetName}" +
            $"（{CountShapeSheets(failures.Count)} 个）");
        context.Output.WriteLine($"  文件大小：{info.Length:N0} 字节");

        return ExitCodes.Success;
    }

    /// <summary>
    /// 正式 bin → xlsx（全部图形平铺成竖式图）。
    /// </summary>
    private static int ExportBinToXlsx(
        CommandContext context,
        string inputPath,
        string outputPath,
        OptionSet options,
        long limit)
    {
        using ShapeSetBatchStream stream = OpenBatches(inputPath);

        ShapeConfig config = ResolveBinConfig(options, stream, inputPath);

        long fileCount = stream.Header.Count;
        long effectiveLimit = limit == 0 ? fileCount : Math.Min(limit, fileCount);

        var values = new List<ulong>(
            (int)Math.Min(effectiveLimit, 1 << 20));

        foreach (ulong[] batch in stream.Batches)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            foreach (ulong value in batch)
            {
                if (values.Count >= effectiveLimit)
                    break;

                values.Add(value);
            }

            if (values.Count >= effectiveLimit)
                break;
        }

        ShapeExcelExporter.ExportValuesToExcel(values, config, outputPath);

        var info = new FileInfo(outputPath);

        context.Output.WriteLine("export 完成（xlsx / 竖式图）：");
        context.Output.WriteLine($"  输入：{inputPath}");
        context.Output.WriteLine($"  输出：{outputPath}（xlsx）");
        context.Output.WriteLine(
            $"  尺寸：{config.Layer}x{config.Part}（{config.CellCount} 格）");
        context.Output.WriteLine($"  导出：{values.Count:N0} 个图形");
        context.Output.WriteLine(
            $"  sheet：{CountShapeSheets(values.Count)} 个" +
            $"（{ExcelHelper.MaxMatrixCols} 个/行 × {ExcelHelper.MaxMatrixRows} 行 = " +
            $"{ExcelHelper.MaxMatrixCols * ExcelHelper.MaxMatrixRows:N0} 个/sheet）");
        context.Output.WriteLine($"  文件大小：{info.Length:N0} 字节");

        if (effectiveLimit > 200_000)
        {
            context.Output.WriteLine(
                "  提示：xlsx 需要把图形全部载入内存；超大集合建议用 --limit 分批导出。");
        }

        return ExitCodes.Success;
    }

    private static int CountShapeSheets(int matrixCount)
    {
        int perSheet = ExcelHelper.MaxMatrixCols * ExcelHelper.MaxMatrixRows;

        return Math.Max(1, (matrixCount + perSheet - 1) / perSheet);
    }

    /// <summary>
    /// xlsx 且输入是失败清单 CSV 时，尺寸必须由命令行给出（CSV 本身不带尺寸）。
    /// </summary>
    private static ShapeConfig RequireCsvConfig(OptionSet options, string path)
    {
        if (!options.Has("layer") || !options.Has("part"))
        {
            throw new CommandLineException(
                "--format xlsx 且输入是失败清单 CSV 时必须同时给出 " +
                $"--layer 与 --part（例如 --layer 4 --part 4）：{path}");
        }

        return CommandArguments.CreateConfig(
            options.GetInt("layer", 0),
            options.GetInt("part", 0));
    }

    /// <summary>
    /// bin 的尺寸：优先用文件头；给了 --layer/--part 时只做一致性校验。
    /// </summary>
    private static ShapeConfig ResolveBinConfig(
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

        ShapeConfig config = CommandArguments.CreateConfig(
            options.GetInt("layer", 0),
            options.GetInt("part", 0));

        if (config.Layer != stream.Header.Layer || config.Part != stream.Header.Part)
        {
            throw new CommandLineException(
                $"命令行尺寸 {config.Layer}x{config.Part} 与文件头 " +
                $"{stream.Header.Layer}x{stream.Header.Part} 不一致：{path}");
        }

        return config;
    }

    #endregion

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
