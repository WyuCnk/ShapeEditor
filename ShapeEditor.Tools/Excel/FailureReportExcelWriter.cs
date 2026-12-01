using OfficeOpenXml;
using ShapeEditor.Core.Config;

namespace ShapeEditor.Tools.Excel;

/// <summary>
/// 失败清单 → Excel 报告（新增，沿用旧项目 TmamReportExcelWriter 的做法）。
///
/// 一个 xlsx 里有两类 sheet：
///
/// 1. 「失败清单」
///    列固定为 index,hex,shortCode,cells,stage,reason,expected,actual，一行一个失败。
///
/// 2. 「竖式图」
///    按 <see cref="ExcelHelper.WriteMatricesToPackage"/> 的平铺规则排：
///    - 每行 10 个图形、每个 sheet 100 行（即 1000 个），超过自动新建
///      「竖式图2」「竖式图3」……
///    - 每个图形上方留一行标题（#序号 + 短代码），图形之间仍有 1 行 / 1 列空白；
///    - 单元格里就是「顶 / 图 / 晶」，晶体浅红背景，顶层在上（与旧项目一致）。
///
/// 这样失败清单负责机器可读，竖式图负责人工快速扫一眼。
/// </summary>
public sealed class FailureReportExcelWriter
{
    /// <summary>失败清单 sheet 名。</summary>
    public const string FailureListSheetName = "失败清单";

    /// <summary>竖式图 sheet 名（超过 1000 个时自动加数字后缀）。</summary>
    public const string ShapeSheetName = "竖式图";

    /// <summary>
    /// 「失败清单」的列顺序。
    /// </summary>
    public static readonly string[] Columns =
    [
        "index",
        "hex",
        "shortCode",
        "cells",
        "stage",
        "reason",
        "expected",
        "actual",
    ];

    /// <summary>
    /// 写一个失败报告 xlsx。
    /// </summary>
    public void Write(
        string filePath,
        ShapeConfig config,
        IReadOnlyList<FailureRecord> failures)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(failures);

        // 直接 new ExcelPackage 之前必须先设置 EPPlus 许可。
        ExcelHelper.EnsureLicense();

        using var package = new ExcelPackage();

        WriteFailureListSheet(package, failures);
        WriteShapeSheets(package, config, failures);

        ExcelHelper.SavePackage(package, filePath);
    }

    private static void WriteFailureListSheet(
        ExcelPackage package,
        IReadOnlyList<FailureRecord> failures)
    {
        var ws = package.Workbook.Worksheets.Add(FailureListSheetName);

        for (int column = 0; column < Columns.Length; column++)
        {
            ExcelHelper.WriteLabelToWorksheet(
                ws,
                Columns[column],
                1,
                column + 1);
        }

        // 列宽：短代码最长（4q4l 约 15 个字符），reason 可能较长。
        double[] widths = [8, 18, 44, 8, 16, 44, 14, 16];

        for (int column = 0; column < widths.Length; column++)
        {
            ws.Column(column + 1).Width = widths[column];
        }

        int row = 2;

        foreach (FailureRecord failure in failures)
        {
            ws.Cells[row, 1].Value = failure.Index;
            ws.Cells[row, 2].Value = failure.Hex;
            ws.Cells[row, 3].Value = failure.ShortCode;
            ws.Cells[row, 4].Value = failure.Cells;
            ws.Cells[row, 5].Value = failure.Stage;
            ws.Cells[row, 6].Value = failure.Reason;
            ws.Cells[row, 7].Value = failure.Expected;
            ws.Cells[row, 8].Value = failure.Actual;

            row++;
        }
    }

    private static void WriteShapeSheets(
        ExcelPackage package,
        ShapeConfig config,
        IReadOnlyList<FailureRecord> failures)
    {
        var matrices = new List<CellInfo[,]>(failures.Count);
        var titles = new List<string>(failures.Count);

        foreach (FailureRecord failure in failures)
        {
            matrices.Add(ShapeExcelConverter.ToCellInfo(failure.Value, config));

            // 标题行：#序号 + 短代码（与失败清单同一套编号）。
            titles.Add($"#{failure.Index} {failure.ShortCode}");
        }

        ExcelHelper.WriteMatricesToPackage(
            package,
            matrices,
            titles,
            ShapeSheetName);
    }
}
