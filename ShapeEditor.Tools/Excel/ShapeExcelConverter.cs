using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Tools.Excel;

/// <summary>
/// Shape → Excel 单元格矩阵（竖式图）转换器。
///
/// 移植自旧项目 Shapez2.Tools/Excel/ShapeExcelConverter.cs，展示规则不变：
/// - Empty：空白；
/// - Pin：顶；
/// - Shape：图；
/// - Crystal：晶，浅红背景；
/// - 矩阵方向：顶层在上、底层在下（所以写 Excel 时 row 要翻转）。
///
/// 输入改成新项目的两种表示：
/// - <see cref="ShapeDocument"/>：编辑器 / 物理使用的对象模型；
/// - ulong + <see cref="ShapeConfig"/>：搜索 / 存储使用的位编码，经 <see cref="ShapeBridge"/> 转换。
/// </summary>
public static class ShapeExcelConverter
{
    /// <summary>
    /// 将 ShapeDocument 转成 Excel 单元格矩阵。
    /// </summary>
    public static CellInfo[,] ToCellInfo(ShapeDocument shape)
    {
        return ToCellInfo(shape, stackMask: 0UL);
    }

    /// <summary>
    /// 将 ShapeDocument 转成 Excel 单元格矩阵。
    ///
    /// stackMask 命中的位置会额外标浅蓝（旧项目用途：标记 stack 相关格子）。
    /// 每格占 2 bit，index = layer * Part + part，与 ulong 位编码一致。
    /// </summary>
    public static CellInfo[,] ToCellInfo(ShapeDocument shape, ulong stackMask)
    {
        ArgumentNullException.ThrowIfNull(shape);

        int layers = shape.LayerCount;
        int parts = shape.PartCount;

        var cells = new CellInfo[layers, parts];

        for (int layer = 0; layer < layers; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                CellType type = shape[layer, part].Type;

                string text = type switch
                {
                    CellType.Pin => "顶",
                    CellType.Shape => "图",
                    CellType.Crystal => "晶",
                    _ => string.Empty,
                };

                bool isLightRed = type == CellType.Crystal;

                int index = layer * parts + part;

                // 只有 32 格以内才有对应的 stackMask 位（ulong 最多 32 × 2 bit）。
                bool stackHit =
                    stackMask != 0 &&
                    index * 2 < 64 &&
                    ((stackMask >> (index * 2)) & 3UL) != 0;

                // Excel 中顶层显示在上方，所以 row 要翻转。
                cells[layers - 1 - layer, part] = new CellInfo
                {
                    Text = text,
                    IsLightRed = isLightRed,
                    IsLightBlue = stackHit,
                };
            }
        }

        return cells;
    }

    /// <summary>
    /// 将 ulong 位编码转成 Excel 单元格矩阵（尺寸 = config）。
    /// </summary>
    public static CellInfo[,] ToCellInfo(ulong value, ShapeConfig config)
    {
        return ToCellInfo(value, config, stackMask: 0UL);
    }

    /// <summary>
    /// 将 ulong 位编码转成 Excel 单元格矩阵，并叠加 stackMask 浅蓝标记。
    /// </summary>
    public static CellInfo[,] ToCellInfo(
        ulong value,
        ShapeConfig config,
        ulong stackMask)
    {
        ArgumentNullException.ThrowIfNull(config);

        ShapeDocument document = ShapeBridge.ToDocument(value, config);

        return ToCellInfo(document, stackMask);
    }

    /// <summary>
    /// 批量：ulong 序列 → 矩阵列表。
    /// </summary>
    public static List<CellInfo[,]> ToMatrices(
        IEnumerable<ulong> values,
        ShapeConfig config)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(config);

        var list = new List<CellInfo[,]>();

        foreach (ulong value in values)
        {
            list.Add(ToCellInfo(value, config));
        }

        return list;
    }

    /// <summary>
    /// 批量：ShapeDocument 序列 → 矩阵列表。
    /// </summary>
    public static List<CellInfo[,]> ToMatrices(IEnumerable<ShapeDocument> documents)
    {
        ArgumentNullException.ThrowIfNull(documents);

        var list = new List<CellInfo[,]>();

        foreach (ShapeDocument document in documents)
        {
            list.Add(ToCellInfo(document));
        }

        return list;
    }
}
