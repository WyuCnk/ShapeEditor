using ShapeEditor.Core.Models;
using ShapeEditor.Maui.Services;
using ShapeEditor.Presentation.Styling;
using GraphicsFont = Microsoft.Maui.Graphics.Font;

namespace ShapeEditor.Maui;

/// <summary>
/// 节点卡片里的竖式图预览：固定 30×30 单元格，按实际尺寸绘制，不压缩、不滚动。
///
/// 字母表示类型：c 晶体 / S 形状；顶针统一画白底 + 居中黑条（不画字）；
/// 空位只画格线。可选叠加粘连组描边（只描边、不填充，顶针格不描边）。
/// </summary>
public sealed class WorkspaceCellDrawable : IDrawable
{
    private static readonly Color GridLine = Color.FromArgb("#E6E2F2");

    private readonly ShapeDocument _document;

    private readonly bool _adhesion;

    public WorkspaceCellDrawable(
        ShapeDocument document,
        bool? adhesion = null)
    {
        _document = document;

        // 不显式传入时跟随工作区的设置（默认关）。
        _adhesion = adhesion ?? AdhesionStore.Workspace;
    }

    public void Draw(
        ICanvas canvas,
        RectF dirtyRect)
    {
        DrawDocument(
            canvas,
            _document,
            0,
            0,
            (float)WorkspaceLayout.CellSize,
            _adhesion);
    }

    /// <summary>
    /// 在画布指定位置按给定单元格边长画一张竖式图。
    ///
    /// 分析页的顶部预览（等比缩小）和制作路径节点（固定 30）都调用这里，
    /// 保证字形（c / S）、顶针黑条、颜色与格线几处完全一致。
    /// </summary>
    public static void DrawDocument(
        ICanvas canvas,
        ShapeDocument document,
        float originX,
        float originY,
        float cell,
        bool adhesion = false)
    {
        int layers = document.LayerCount;

        int parts = document.PartCount;

        if (layers <= 0 || parts <= 0 || cell <= 0)
        {
            return;
        }

        // 调用方可能刚画过粗体标题，预览里的字母统一用常规字重。
        canvas.Font = GraphicsFont.Default;

        // 缩小时线宽、内缩与字号一起按比例收，避免小尺寸预览糊成一片。
        float inset = Math.Max(0.5f, cell * 0.033f);

        float fontSize = Math.Clamp(cell * 0.53f, 4f, 16f);

        // 顶部预览可能缩得很小，格子不足 7 时字母会溢出，干脆只保留颜色。
        bool showLetter = cell >= 7f;

        float stroke = Math.Max(0.4f, cell * 0.02f);

        int[,]? labels = null;

        if (adhesion)
        {
            labels = AdhesionGroups.Label(document, out _);
        }

        for (int visualRow = 0; visualRow < layers; visualRow++)
        {
            // 最高层画在最上面，和编辑器竖式图一致
            int layer = layers - 1 - visualRow;

            for (int part = 0; part < parts; part++)
            {
                float x = originX + part * cell;

                float y = originY + visualRow * cell;

                ShapeCell shape = document[layer, part];

                if (shape.Type == CellType.Pin)
                {
                    // 顶针：白底 + 居中黑条（宽 = 格宽 / 3，贯穿整格高度）。
                    canvas.FillColor = Colors.White;

                    canvas.FillRectangle(x, y, cell, cell);

                    float barWidth = cell / 3f;

                    canvas.FillColor = Colors.Black;

                    canvas.FillRectangle(
                        x + (cell - barWidth) / 2f,
                        y,
                        barWidth,
                        cell);
                }
                else if (shape.Type != CellType.Empty)
                {
                    canvas.FillColor = ColorFor(shape);

                    canvas.FillRectangle(
                        x + inset,
                        y + inset,
                        cell - inset * 2,
                        cell - inset * 2);

                    canvas.FontColor = Colors.White;
                    canvas.FontSize = fontSize;

                    if (showLetter)
                    {
                        canvas.DrawString(
                            LetterOf(shape),
                            x,
                            y,
                            cell,
                            cell,
                            HorizontalAlignment.Center,
                            VerticalAlignment.Center);
                    }
                }

                canvas.StrokeColor = GridLine;
                canvas.StrokeSize = stroke;

                canvas.DrawRectangle(x, y, cell, cell);
            }
        }

        if (labels is not null)
        {
            DrawAdhesion(
                canvas,
                document,
                labels,
                originX,
                originY,
                cell);
        }
    }

    /// <summary>
    /// 粘连组描边：每个非空、非顶针格只画「组边界」的边；组内部不画、不填充。
    /// </summary>
    private static void DrawAdhesion(
        ICanvas canvas,
        ShapeDocument document,
        int[,] labels,
        float originX,
        float originY,
        float cell)
    {
        float thickness = Math.Max(
            1.5f,
            Math.Min(3f, cell * 0.025f));

        float half = thickness / 2f;

        for (int layer = 0; layer < document.LayerCount; layer++)
        {
            int visualRow = document.LayerCount - 1 - layer;

            for (int part = 0; part < document.PartCount; part++)
            {
                int group = labels[layer, part];

                if (group <= 0)
                {
                    continue;
                }

                float x = originX + part * cell;

                float y = originY + visualRow * cell;

                int leftPart = part == 0
                    ? document.PartCount - 1
                    : part - 1;

                int rightPart = (part + 1) % document.PartCount;

                canvas.StrokeColor = Color.FromUint(
                    AdhesionGroups.ColorOf(group));

                canvas.StrokeSize = thickness;

                if (IsBoundary(document, labels, layer, leftPart, group))
                {
                    canvas.DrawLine(
                        x + half,
                        y,
                        x + half,
                        y + cell);
                }

                if (IsBoundary(document, labels, layer, rightPart, group))
                {
                    canvas.DrawLine(
                        x + cell - half,
                        y,
                        x + cell - half,
                        y + cell);
                }

                if (IsBoundary(document, labels, layer + 1, part, group))
                {
                    canvas.DrawLine(
                        x,
                        y + half,
                        x + cell,
                        y + half);
                }

                if (IsBoundary(document, labels, layer - 1, part, group))
                {
                    canvas.DrawLine(
                        x,
                        y + cell - half,
                        x + cell,
                        y + cell - half);
                }
            }
        }
    }

    private static bool IsBoundary(
        ShapeDocument document,
        int[,] labels,
        int layer,
        int part,
        int group)
    {
        if (layer < 0 ||
            layer >= document.LayerCount ||
            part < 0 ||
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

    private static string LetterOf(
        ShapeCell shape)
    {
        return CellGlyph.For(
            shape.Type,
            DisplayLanguageStore.DiagramGlyphs);
    }

    private static Color ColorFor(
        ShapeCell shape)
    {
        if (shape.HasColor && shape.ColorCode is char code)
        {
            return Color.FromUint(ShapePalette.Argb(code));
        }

        return Color.FromArgb("#9E9E9E");
    }
}
