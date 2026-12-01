using System.IO;
using System.IO.Compression;
using System.Text;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Tools.Excel;

namespace ShapeEditor.Tests;

/// <summary>
/// ShapeEditor.Tools（Excel 竖式图导出）的测试。
///
/// 这里只验证不依赖 EPPlus API 的部分：
/// - 单元格文字 / 颜色 / 方向；
/// - 失败清单 CSV 的读取；
/// - 生成的 xlsx 里确实有两个 sheet（直接看 zip 里的 workbook.xml）。
///
/// xlsx 的逐格内容由验收脚本用 openpyxl 复核（见 docs/migration-tools-report.md）。
/// </summary>
internal static class ToolsTests
{
    private static readonly ShapeConfig Config = new(4, 4);

    /// <summary>
    /// 空 / 针 / 晶 / 图 的展示规则，以及「顶层在上」。
    /// </summary>
    public static void ConverterMapsCellTypes()
    {
        // 只有最底层有内容：针、晶、图、空各一个。
        ulong value = ShapeBridge.FromShortCode(
            "P-crCu--:--------:--------:--------",
            Config);

        CellInfo[,] cells = ShapeExcelConverter.ToCellInfo(value, Config);

        Assert.Equal(4, cells.GetLength(0), "行数应等于层数");
        Assert.Equal(4, cells.GetLength(1), "列数应等于象限数");

        // 顶层在上：最底层画在最后一行。
        Assert.Equal("顶", cells[3, 0].Text, "Pin 应显示「顶」");
        Assert.Equal("晶", cells[3, 1].Text, "Crystal 应显示「晶」");
        Assert.Equal("图", cells[3, 2].Text, "Shape 应显示「图」");
        Assert.Equal(string.Empty, cells[3, 3].Text, "Empty 应为空白");

        Assert.True(cells[3, 1].IsLightRed, "晶体应带浅红背景");
        Assert.False(cells[3, 0].IsLightRed, "顶针不应带浅红背景");
        Assert.False(cells[3, 2].IsLightRed, "普通图形不应带浅红背景");

        Assert.Equal(string.Empty, cells[0, 0].Text, "顶层为空时第一行应为空白");

        Assert.Equal(
            3,
            FailureRecord.CountFilled(value, Config),
            "非空格子数 = 针 + 晶 + 图");
    }

    /// <summary>
    /// 失败清单 CSV：hex 优先、shortCode 兜底、缺列补默认值。
    /// </summary>
    public static void FailureCsvReadsHexAndShortCode()
    {
        string directory = CreateTempDirectory(nameof(FailureCsvReadsHexAndShortCode));

        try
        {
            string path = Path.Combine(directory, "failures.csv");

            File.WriteAllText(
                path,
                """
                index,hex,shortCode,cells,stage,reason,expected,actual
                1,0000000000000001,P-------:--------:--------:--------,1,canonical,规则未通过,通过,失败
                2,,cr------:--------:--------:--------,,canonical,只有短代码,通过,失败
                """,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            IReadOnlyList<FailureRecord> records = FailureListCsv.Read(path, Config);

            Assert.Equal(2, records.Count, "应读出 2 行");

            Assert.Equal(1, records[0].Index);
            Assert.Equal(1UL, records[0].Value);
            Assert.Equal("0000000000000001", records[0].Hex);
            Assert.Equal(1, records[0].Cells);
            Assert.Equal("canonical", records[0].Stage);
            Assert.Equal("规则未通过", records[0].Reason);

            // 第二行只有 shortCode：晶体 bit = 11，所以 value = 3，cells 缺列时现算。
            Assert.Equal(2, records[1].Index);
            Assert.Equal(3UL, records[1].Value);
            Assert.Equal(1, records[1].Cells);
            Assert.Equal(
                "cr------:--------:--------:--------",
                records[1].ShortCode);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    /// <summary>
    /// 失败报告 xlsx：一个「失败清单」sheet + 一个「竖式图」sheet。
    /// </summary>
    public static void FailureReportWorkbookHasTwoSheets()
    {
        string directory = CreateTempDirectory(nameof(FailureReportWorkbookHasTwoSheets));

        try
        {
            string path = Path.Combine(directory, "failures.xlsx");

            ulong pin = ShapeBridge.FromShortCode("P-", Config);
            ulong crystal = ShapeBridge.FromShortCode("cr", Config);
            ulong shape = ShapeBridge.FromShortCode("Cu", Config);

            var failures = new List<FailureRecord>
            {
                FailureRecord.Describe(pin, Config, 1, "canonical", "针", "通过", "失败"),
                FailureRecord.Describe(crystal, Config, 2, "canonical", "晶", "通过", "失败"),
                FailureRecord.Describe(shape, Config, 3, "canonical", "图", "通过", "失败"),
            };

            new FailureReportExcelWriter().Write(path, Config, failures);

            Assert.True(File.Exists(path), "xlsx 应已生成");

            using ZipArchive archive = ZipFile.OpenRead(path);

            string workbook = ReadAllText(archive, "xl/workbook.xml");

            Assert.True(
                workbook.Contains(FailureReportExcelWriter.FailureListSheetName, StringComparison.Ordinal),
                "workbook.xml 应包含「失败清单」sheet");

            Assert.True(
                workbook.Contains(FailureReportExcelWriter.ShapeSheetName, StringComparison.Ordinal),
                "workbook.xml 应包含「竖式图」sheet");

            // 竖式图里的单元格文字（EPPlus 存在 sharedStrings.xml，这里不假设具体文件）。
            string text = ReadAllTextEntries(archive);

            Assert.True(text.Contains("顶", StringComparison.Ordinal), "应写入「顶」");
            Assert.True(text.Contains("晶", StringComparison.Ordinal), "应写入「晶」");
            Assert.True(text.Contains("图", StringComparison.Ordinal), "应写入「图」");

            Assert.True(text.Contains("#1", StringComparison.Ordinal), "应有 #1 标题");
            Assert.True(text.Contains("#3", StringComparison.Ordinal), "应有 #3 标题");
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    private static string ReadAllText(ZipArchive archive, string entryName)
    {
        ZipArchiveEntry? entry = archive.GetEntry(entryName);

        if (entry is null)
            return string.Empty;

        using Stream stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);

        return reader.ReadToEnd();
    }

    private static string ReadAllTextEntries(ZipArchive archive)
    {
        var builder = new StringBuilder();

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            // 只读 XML 部分（xlsx 里没有其它会误命中中文的文件）。
            if (!entry.FullName.EndsWith(".xml", StringComparison.Ordinal))
                continue;

            builder.Append(ReadAllText(archive, entry.FullName));
        }

        return builder.ToString();
    }

    private static string CreateTempDirectory(string name)
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            "shapeeditor-tools-tests",
            $"{name}-{Guid.NewGuid():N}");

        Directory.CreateDirectory(path);

        return path;
    }

    private static void DeleteTempDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响测试结论。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }
}
