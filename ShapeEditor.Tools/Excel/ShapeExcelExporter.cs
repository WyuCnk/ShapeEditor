using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Tools.Excel;

/// <summary>
/// Shape 集合 → Excel 竖式图导出器。
///
/// 移植自旧项目 Shapez2.Tools/Excel/ShapeExcelExporter.cs：
/// - bin → Excel（全部图形）；
/// - ulong 序列 → Excel；
/// - ShapeDocument 序列 → Excel。
///
/// 布局完全交给 <see cref="ExcelHelper.WriteMatrices"/>（10 个/行、100 行/sheet）。
///
/// 注意：Excel 本身不适合超大数据；调用方应先用 limit 控制数量。
/// </summary>
public static class ShapeExcelExporter
{
    /// <summary>
    /// 正式 bin → Excel。limit &lt;= 0 表示全量。
    /// </summary>
    public static void ExportBinToExcel(
        string inputBinPath,
        string outputExcelPath,
        long limit = 0)
    {
        using ShapeSetBatchStream stream = ShapeSetStore.OpenBatches(inputBinPath);

        ExportBatchesToExcel(
            stream.Batches,
            stream.Config,
            outputExcelPath,
            limit);
    }

    /// <summary>
    /// 批次流 → Excel（CLI 用这个自己控 limit 与取消）。
    /// </summary>
    public static void ExportBatchesToExcel(
        IEnumerable<ulong[]> batches,
        ShapeConfig config,
        string outputExcelPath,
        long limit = 0)
    {
        ArgumentNullException.ThrowIfNull(batches);
        ArgumentNullException.ThrowIfNull(config);

        var values = new List<ulong>();

        foreach (ulong[] batch in batches)
        {
            foreach (ulong value in batch)
            {
                if (limit > 0 && values.Count >= limit)
                    break;

                values.Add(value);
            }

            if (limit > 0 && values.Count >= limit)
                break;
        }

        ExportValuesToExcel(values, config, outputExcelPath);
    }

    /// <summary>
    /// ulong 序列 → Excel。
    /// </summary>
    public static void ExportValuesToExcel(
        IEnumerable<ulong> values,
        ShapeConfig config,
        string outputExcelPath)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(config);

        List<CellInfo[,]> matrices = ShapeExcelConverter.ToMatrices(values, config);

        ExcelHelper.WriteMatrices(matrices, outputExcelPath);
    }

    /// <summary>
    /// ShapeDocument 序列 → Excel。
    /// </summary>
    public static void ExportDocumentsToExcel(
        IEnumerable<ShapeDocument> documents,
        string outputExcelPath)
    {
        ArgumentNullException.ThrowIfNull(documents);

        List<CellInfo[,]> matrices = ShapeExcelConverter.ToMatrices(documents);

        ExcelHelper.WriteMatrices(matrices, outputExcelPath);
    }
}
