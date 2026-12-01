using OfficeOpenXml;
using OfficeOpenXml.Style;
using System.Drawing;

namespace ShapeEditor.Tools.Excel;

/// <summary>
/// Excel 写入辅助类（移植自旧项目 Shapez2.Tools/Excel/ExcelHelper.cs）。
///
/// 这里只负责低层写入和样式，不关心 Shape / TMAM 语义：
/// - WriteExcel：单个矩阵 → 一个文件；
/// - WriteMatrices：多个矩阵按旧项目的平铺规则排进一个文件；
/// - WriteMatrixToWorksheet：把矩阵画到已有 worksheet 的指定位置。
///
/// 平铺规则（与旧项目完全一致）：
/// - 每行最多 10 个矩阵；
/// - 每个 sheet 最多 100 行矩阵，即 1000 个图形，超过自动新建 sheet；
/// - 矩阵之间留 1 行 / 1 列空白；
/// - 单元格宽 3、高 18。
///
/// 可选标题行：
/// - 失败报告需要「短代码 + 序号」，此时每个矩阵上方多占 1 行标题，
///   其它间距规则不变（标题行下面的矩阵仍然按 1 行间距排列）。
/// </summary>
public static class ExcelHelper
{
    /// <summary>单元格列宽（旧项目常量）。</summary>
    public const double DefaultCellWidth = 3.0;

    /// <summary>单元格行高（旧项目常量）。</summary>
    public const double DefaultCellHeight = 18.0;

    /// <summary>每行最多放几个竖式图。</summary>
    public const int MaxMatrixCols = 10;

    /// <summary>每个 sheet 最多放几行竖式图（100 行 × 10 列 = 1000 个）。</summary>
    public const int MaxMatrixRows = 100;

    /// <summary>矩阵之间的空白行数。</summary>
    public const int RowSpacing = 1;

    /// <summary>矩阵之间的空白列数。</summary>
    public const int ColSpacing = 1;

    static ExcelHelper()
    {
        /*
         * EPPlus 8 使用 Polyform Noncommercial 许可。
         * 本仓库是非商业的个人项目，和旧项目 Shapez2.Tools 一样在这里声明；
         * 如果后续要商用，需要换成 EPPlus 商业许可或改用别的库。
         */
        ExcelPackage.License.SetNonCommercialPersonal("WyuCnk");
    }

    /// <summary>
    /// 显式确保 EPPlus 许可已经设置。
    ///
    /// 许可写在静态构造函数里；没有调用过 <see cref="ExcelHelper"/> 任何成员的代码
    /// （例如直接 new ExcelPackage 的报告写入器）应先调用本方法触发静态构造。
    /// </summary>
    public static void EnsureLicense()
    {
        // 方法体故意为空：调用即触发静态构造函数。
    }

    /// <summary>
    /// 写单个矩阵到一个 Excel 文件（旧项目 WriteExcel）。
    /// </summary>
    public static void WriteExcel(CellInfo[,] cells, string filePath)
    {
        ArgumentNullException.ThrowIfNull(cells);

        EnsureLicense();

        using var package = new ExcelPackage();
        var ws = package.Workbook.Worksheets.Add("Sheet1");

        WriteMatrixToWorksheet(ws, cells, 1, 1);

        SavePackage(package, filePath);
    }

    /// <summary>
    /// 将多个小矩阵平铺到多个 sheet 中（旧项目 WriteMatrices，无标题行）。
    /// </summary>
    public static void WriteMatrices(
        IReadOnlyList<CellInfo[,]> matrices,
        string filePath)
    {
        WriteMatrices(matrices, titles: null, filePath);
    }

    /// <summary>
    /// 将多个小矩阵平铺到多个 sheet 中，可选在每个矩阵上方写一行标题。
    ///
    /// titles 为 null 时与旧项目布局完全一致（sheet 名从 "1" 开始）；
    /// 给定 titles 时每个矩阵多占 1 行标题，sheet 名用 firstSheetName 派生。
    /// </summary>
    public static void WriteMatrices(
        IReadOnlyList<CellInfo[,]> matrices,
        IReadOnlyList<string>? titles,
        string filePath,
        string? firstSheetName = null)
    {
        EnsureLicense();

        using var package = new ExcelPackage();

        WriteMatricesToPackage(package, matrices, titles, firstSheetName);

        SavePackage(package, filePath);
    }

    /// <summary>
    /// 把平铺矩阵写进已经打开的 ExcelPackage（便于和「失败清单」等 sheet 合并成一个文件）。
    ///
    /// 返回新建的 sheet 数量。
    /// </summary>
    public static int WriteMatricesToPackage(
        ExcelPackage package,
        IReadOnlyList<CellInfo[,]> matrices,
        IReadOnlyList<string>? titles,
        string? firstSheetName = null,
        double cellWidth = DefaultCellWidth,
        double cellHeight = DefaultCellHeight)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(matrices);

        if (titles is not null && titles.Count != matrices.Count)
        {
            throw new ArgumentException(
                $"标题数量 {titles.Count} 与矩阵数量 {matrices.Count} 不一致。",
                nameof(titles));
        }

        // 空集合也要产出可打开的工作簿（旧项目同样会建一个 Sheet1）。
        if (matrices.Count == 0)
        {
            package.Workbook.Worksheets.Add(firstSheetName ?? "Sheet1");
            return 1;
        }

        int rowsPerMatrix = matrices[0].GetLength(0);
        int colsPerMatrix = matrices[0].GetLength(1);

        if (rowsPerMatrix <= 0 || colsPerMatrix <= 0)
        {
            throw new ArgumentException("矩阵尺寸必须大于 0。", nameof(matrices));
        }

        // 平铺布局要求所有矩阵尺寸一致，否则行/列间距会错位。
        for (int i = 1; i < matrices.Count; i++)
        {
            if (matrices[i].GetLength(0) != rowsPerMatrix ||
                matrices[i].GetLength(1) != colsPerMatrix)
            {
                throw new ArgumentException(
                    $"第 {i} 个矩阵尺寸 " +
                    $"{matrices[i].GetLength(0)}x{matrices[i].GetLength(1)} " +
                    $"与第 0 个 {rowsPerMatrix}x{colsPerMatrix} 不一致。",
                    nameof(matrices));
            }
        }

        bool hasTitles = titles is not null;

        // 有标题时每个矩阵多占 1 行。
        int tileRows = rowsPerMatrix + (hasTitles ? 1 : 0);

        int matricesPerSheet = MaxMatrixCols * MaxMatrixRows;
        int sheetCount = (matrices.Count + matricesPerSheet - 1) / matricesPerSheet;

        for (int sheetIdx = 0; sheetIdx < sheetCount; sheetIdx++)
        {
            var ws = package.Workbook.Worksheets.Add(
                BuildSheetName(firstSheetName, sheetIdx));

            int startMatrix = sheetIdx * matricesPerSheet;
            int endMatrix = Math.Min(matrices.Count, startMatrix + matricesPerSheet);

            int sheetMatrixCount = endMatrix - startMatrix;
            int matrixRows = (sheetMatrixCount + MaxMatrixCols - 1) / MaxMatrixCols;

            int sheetRows =
                matrixRows * tileRows + Math.Max(0, matrixRows - 1) * RowSpacing;
            int sheetCols =
                MaxMatrixCols * colsPerMatrix + (MaxMatrixCols - 1) * ColSpacing;

            for (int col = 1; col <= sheetCols; col++)
            {
                ws.Column(col).Width = cellWidth;
            }

            for (int row = 1; row <= sheetRows; row++)
            {
                ws.Row(row).Height = cellHeight;
            }

            for (int idx = startMatrix; idx < endMatrix; idx++)
            {
                int localIdx = idx - startMatrix;
                int matrixRow = localIdx / MaxMatrixCols;
                int matrixCol = localIdx % MaxMatrixCols;

                int startRow = matrixRow * (tileRows + RowSpacing) + 1;
                int startCol = matrixCol * (colsPerMatrix + ColSpacing) + 1;

                if (hasTitles)
                {
                    WriteLabelToWorksheet(
                        ws,
                        titles![idx],
                        startRow,
                        startCol,
                        bold: false);

                    startRow++;
                }

                WriteMatrixToWorksheet(
                    ws,
                    matrices[idx],
                    startRow,
                    startCol,
                    cellWidth,
                    cellHeight);
            }
        }

        return sheetCount;
    }

    /// <summary>
    /// 将一个 CellInfo 矩阵写入指定 worksheet 的指定位置。
    /// </summary>
    public static void WriteMatrixToWorksheet(
        ExcelWorksheet ws,
        CellInfo[,] cells,
        int startRow,
        int startCol,
        double cellWidth = DefaultCellWidth,
        double cellHeight = DefaultCellHeight)
    {
        ArgumentNullException.ThrowIfNull(ws);
        ArgumentNullException.ThrowIfNull(cells);

        int rows = cells.GetLength(0);
        int cols = cells.GetLength(1);

        for (int col = startCol; col < startCol + cols; col++)
        {
            ws.Column(col).Width = cellWidth;
        }

        for (int row = startRow; row < startRow + rows; row++)
        {
            ws.Row(row).Height = cellHeight;
        }

        for (int i = 0; i < rows; i++)
        {
            for (int j = 0; j < cols; j++)
            {
                var cell = ws.Cells[startRow + i, startCol + j];
                ApplyCellInfo(cell, cells[i, j]);
            }
        }
    }

    /// <summary>
    /// 在指定单元格写一行标签（旧项目 WriteLabelToWorksheet）。
    /// </summary>
    public static void WriteLabelToWorksheet(
        ExcelWorksheet ws,
        string text,
        int row,
        int col,
        bool bold = true)
    {
        ArgumentNullException.ThrowIfNull(ws);

        var cell = ws.Cells[row, col];

        cell.Value = text;
        cell.Style.Font.Bold = bold;
    }

    /// <summary>
    /// 从指定位置开始逐行写文本（旧项目 WriteTextLinesToWorksheet）。
    /// </summary>
    public static void WriteTextLinesToWorksheet(
        ExcelWorksheet ws,
        IEnumerable<string> lines,
        int startRow,
        int startCol)
    {
        ArgumentNullException.ThrowIfNull(ws);
        ArgumentNullException.ThrowIfNull(lines);

        int row = startRow;

        foreach (string line in lines)
        {
            ws.Cells[row, startCol].Value = line;
            row++;
        }
    }

    /// <summary>
    /// 保存工作簿；目录不存在时自动创建。
    /// </summary>
    public static void SavePackage(ExcelPackage package, string filePath)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string fullPath = Path.GetFullPath(filePath);
        string? directory = Path.GetDirectoryName(fullPath);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        package.SaveAs(new FileInfo(fullPath));
    }

    private static string BuildSheetName(string? firstSheetName, int sheetIdx)
    {
        string name;

        if (string.IsNullOrWhiteSpace(firstSheetName))
        {
            // 旧项目就是 "1" / "2" / ...
            name = (sheetIdx + 1).ToString();
        }
        else
        {
            name = sheetIdx == 0
                ? firstSheetName
                : $"{firstSheetName}{sheetIdx + 1}";
        }

        // Excel 工作表名最长 31 个字符。
        return name.Length <= 31 ? name : name[..31];
    }

    private static void ApplyCellInfo(ExcelRange cell, CellInfo cellInfo)
    {
        cell.Value = cellInfo.Text;

        cell.Style.Border.Top.Style = ExcelBorderStyle.Thin;
        cell.Style.Border.Bottom.Style = ExcelBorderStyle.Thin;
        cell.Style.Border.Left.Style = ExcelBorderStyle.Thin;
        cell.Style.Border.Right.Style = ExcelBorderStyle.Thin;

        if (cellInfo.IsLightRed)
        {
            cell.Style.Fill.PatternType = ExcelFillStyle.Solid;
            cell.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(255, 180, 180));
        }
        else if (cellInfo.IsLightBlue)
        {
            cell.Style.Fill.PatternType = ExcelFillStyle.Solid;
            cell.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(180, 200, 255));
        }
    }
}
