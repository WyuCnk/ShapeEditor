using System.Windows;
using System.Windows.Media;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Theme;
using ShapeEditor.Presentation.Styling;
using PresentationPalette = ShapeEditor.Presentation.Styling.ShapePalette;

namespace ShapeEditor.Wpf.Rendering;

/// <summary>
/// 把 ShapeDocument 画成一张可复用的 DrawingGroup。
///
/// 每个单元格按基准尺寸绘制，缩放由调用方通过变换完成，
/// 因此平移和缩放不会触发重新构建。
/// </summary>
public static class ShapeGridDrawing
{
    /// <summary>
    /// 构建竖式图。
    ///
    /// <paramref name="language"/> 决定单元格字形：
    /// 中文「图 / 晶」或 English <c>S / c</c>；顶针不画字，统一白底黑条。
    /// 调用方按「竖式图」或「导出图」设置传入；默认中文与 Presentation 的默认一致。
    ///
    /// <paramref name="adhesion"/> 为 true 时叠加粘连组描边（只描边、不填充，
    /// 顶针格不描边）；颜色与组号来自 Presentation 的 <see cref="AdhesionGroups"/>。
    /// </summary>
    public static DrawingGroup Build(
        ShapeDocument document,
        double cellWidth,
        double cellHeight,
        int? selectedLayer = null,
        int? selectedPart = null,
        bool drawGrid = true,
        GlyphLanguage language = GlyphLanguage.Chinese,
        bool adhesion = false)
    {
        var group = new DrawingGroup();

        int[,]? labels = null;

        if (adhesion)
        {
            labels = AdhesionGroups.Label(document, out _);
        }

        using (DrawingContext context = group.Open())
        {
            var borderPen = new Pen(
                ShapeTheme.Instance.CellBorderPen.Brush,
                GridMetrics.GetCellBorderWidth(cellWidth, cellHeight));

            borderPen.Freeze();

            for (int visualRow = 0;
                 visualRow < document.LayerCount;
                 visualRow++)
            {
                /*
                 * 竖式图第一行是最高层，短代码从最低层开始写。
                 */
                int layer = document.LayerCount - 1 - visualRow;

                double y = visualRow * cellHeight;

                for (int part = 0;
                     part < document.PartCount;
                     part++)
                {
                    double x = part * cellWidth;

                    DrawCell(
                        context,
                        document[layer, part],
                        x,
                        y,
                        cellWidth,
                        cellHeight,
                        borderPen,
                        language);
                }
            }

            if (drawGrid)
            {
                DrawGrid(
                    context,
                    document.LayerCount,
                    document.PartCount,
                    cellWidth,
                    cellHeight);
            }

            if (labels is not null)
            {
                DrawAdhesion(
                    context,
                    document,
                    labels,
                    cellWidth,
                    cellHeight);
            }

            if (selectedLayer is int selectedLayerIndex &&
                selectedPart is int selectedPartIndex)
            {
                DrawSelection(
                    context,
                    document,
                    selectedLayerIndex,
                    selectedPartIndex,
                    cellWidth,
                    cellHeight);
            }
        }

        group.Freeze();

        return group;
    }

    /// <summary>
    /// 单元格在画布上的矩形，供命中测试与其他视图复用。
    /// </summary>
    public static Rect GetCellRect(
        ShapeDocument document,
        int layer,
        int part,
        double cellWidth,
        double cellHeight)
    {
        int visualRow = document.LayerCount - 1 - layer;

        return new Rect(
            part * cellWidth,
            visualRow * cellHeight,
            cellWidth,
            cellHeight);
    }

    private static void DrawCell(
        DrawingContext context,
        ShapeCell cell,
        double x,
        double y,
        double width,
        double height,
        Pen borderPen,
        GlyphLanguage language)
    {
        ShapeTheme theme = ShapeTheme.Instance;

        var rect = new Rect(x, y, width, height);

        if (cell.Type == CellType.Empty)
        {
            context.DrawRectangle(theme.EmptyBrush, null, rect);

            return;
        }

        if (cell.Type == CellType.Pin)
        {
            context.DrawRectangle(theme.EmptyBrush, null, rect);

            /*
             * 顶针：白底 + 居中的黑色竖条（宽 = 格宽 × 1/3、贯穿整格高度）。
             * 不画中文「顶」也不画 English「P」：顶针不参与中英文切换。
             */
            context.DrawRectangle(
                theme.PinBrush,
                null,
                ShapeTheme.GetPinBar(x, y, width, height));

            return;
        }

        if (cell.Type == CellType.Crystal)
        {
            SolidColorBrush[] bands = theme.GetCrystalBrushes(cell.ColorCode);

            double bandWidth = width / bands.Length;
            double bandX = x;

            for (int index = 0;
                 index < bands.Length;
                 index++)
            {
                /*
                 * 最后一段补齐到边界，避免浮点误差留下一条缝。
                 */
                double actualWidth = index == bands.Length - 1
                    ? x + width - bandX
                    : bandWidth;

                context.DrawRectangle(
                    bands[index],
                    null,
                    new Rect(bandX, y, actualWidth, height));

                bandX += bandWidth;
            }
        }
        else
        {
            context.DrawRectangle(
                theme.GetShapeBrush(cell.ColorCode),
                null,
                rect);
        }

        double inset = GridMetrics.GetCellBorderInset(width, height);

        context.DrawRectangle(
            null,
            borderPen,
            new Rect(
                x + inset,
                y + inset,
                Math.Max(0, width - inset * 2),
                Math.Max(0, height - inset * 2)));

        if (!ShapeTheme.HasText(cell.Type, language))
        {
            return;
        }

        double fontSize = GridMetrics.GetFontSize(width, height);

        string glyph = ShapeTheme.GetCellText(cell.Type, language);

        FormattedText text = theme.GetText(
            glyph,
            PresentationPalette.NeedsLightText(cell.ColorCode),
            fontSize);

        context.DrawText(
            text,
            new Point(
                x + (width - text.Width) / 2,
                y + (height - text.Height) / 2));
    }

    /// <summary>
    /// 粘连组描边：每个非空、非顶针的格子只画「组边界」的边，组内部不画、不填充。
    /// 左右相邻按 q3 ↔ q0 环绕处理；越界、空、顶针、不同组都算边界。
    /// </summary>
    private static void DrawAdhesion(
        DrawingContext context,
        ShapeDocument document,
        int[,] labels,
        double cellWidth,
        double cellHeight)
    {
        double thickness = Math.Max(
            2,
            Math.Min(
                3.5,
                Math.Min(cellWidth, cellHeight) * 0.025));

        double half = thickness / 2;

        var pens = new Dictionary<int, Pen>();

        for (int layer = 0;
             layer < document.LayerCount;
             layer++)
        {
            int visualRow =
                document.LayerCount - 1 - layer;

            for (int part = 0;
                 part < document.PartCount;
                 part++)
            {
                int group = labels[layer, part];

                if (group <= 0)
                {
                    continue;
                }

                if (!pens.TryGetValue(group, out Pen? pen))
                {
                    pen = ShapeTheme.CreatePen(
                        ShapePaletteHex.ToColor(AdhesionGroups.ColorOf(group)),
                        thickness);

                    pens[group] = pen;
                }

                double x = part * cellWidth;
                double y = visualRow * cellHeight;

                // 左右邻居按环绕处理：列 0 的左边是最后一列。
                int leftPart = part == 0
                    ? document.PartCount - 1
                    : part - 1;

                int rightPart = (part + 1) % document.PartCount;

                if (IsAdhesionBoundary(document, labels, layer, leftPart, group))
                {
                    context.DrawLine(
                        pen,
                        new Point(x + half, y),
                        new Point(x + half, y + cellHeight));
                }

                if (IsAdhesionBoundary(document, labels, layer, rightPart, group))
                {
                    context.DrawLine(
                        pen,
                        new Point(x + cellWidth - half, y),
                        new Point(x + cellWidth - half, y + cellHeight));
                }

                if (IsAdhesionBoundary(document, labels, layer + 1, part, group))
                {
                    context.DrawLine(
                        pen,
                        new Point(x, y + half),
                        new Point(x + cellWidth, y + half));
                }

                if (IsAdhesionBoundary(document, labels, layer - 1, part, group))
                {
                    context.DrawLine(
                        pen,
                        new Point(x, y + cellHeight - half),
                        new Point(x + cellWidth, y + cellHeight - half));
                }
            }
        }
    }

    private static bool IsAdhesionBoundary(
        ShapeDocument document,
        int[,] labels,
        int layer,
        int part,
        int group)
    {
        if (layer < 0 ||
            layer >= document.LayerCount)
        {
            return true;
        }

        if (part < 0 ||
            part >= document.PartCount)
        {
            return true;
        }

        ShapeCell neighbour = document[layer, part];

        if (neighbour.Type is CellType.Empty or CellType.Pin)
        {
            return true;
        }

        return labels[layer, part] != group;
    }

    private static void DrawGrid(
        DrawingContext context,
        int rows,
        int columns,
        double cellWidth,
        double cellHeight)
    {
        double width = columns * cellWidth;
        double height = rows * cellHeight;

        /*
         * 外边框向内缩半个像素，避免线条落在边界上被裁掉。
         */
        const double half = 0.5;

        double right = Math.Max(half, width - half);
        double bottom = Math.Max(half, height - half);

        Pen pen = ShapeTheme.Instance.GridPen;

        for (int column = 0;
             column <= columns;
             column++)
        {
            double x = column == columns
                ? right
                : column * cellWidth;

            context.DrawLine(
                pen,
                new Point(x, half),
                new Point(x, bottom));
        }

        for (int row = 0;
             row <= rows;
             row++)
        {
            double y = row == rows
                ? bottom
                : row * cellHeight;

            context.DrawLine(
                pen,
                new Point(half, y),
                new Point(right, y));
        }
    }

    private static void DrawSelection(
        DrawingContext context,
        ShapeDocument document,
        int layer,
        int part,
        double cellWidth,
        double cellHeight)
    {
        int visualRow = document.LayerCount - 1 - layer;

        double inset = GridMetrics.GetSelectionInset(cellWidth, cellHeight);

        var pen = new Pen(
            ShapeTheme.CreateBrush(GridMetrics.SelectionColor),
            GridMetrics.GetSelectionWidth(cellWidth, cellHeight));

        pen.Freeze();

        context.DrawRectangle(
            null,
            pen,
            new Rect(
                part * cellWidth + inset,
                visualRow * cellHeight + inset,
                Math.Max(0, cellWidth - inset * 2),
                Math.Max(0, cellHeight - inset * 2)));
    }
}
