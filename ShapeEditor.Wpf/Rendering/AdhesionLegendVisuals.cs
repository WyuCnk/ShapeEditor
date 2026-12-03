using System.Windows.Media;
using ShapeEditor.Presentation.Styling;

namespace ShapeEditor.Wpf.Rendering;

/// <summary>
/// 图例里的一行：颜色小方块 + 组号文字。
/// </summary>
public sealed record AdhesionLegendRow(
    Brush Brush,
    string Label);

/// <summary>
/// 把 <see cref="AdhesionGroups"/> 的组数投影成 WPF 图例行。
/// 颜色与画布描边使用同一份调色板，不会出现「图例和线不是一个颜色」。
/// </summary>
public static class AdhesionLegendVisuals
{
    /// <summary>按组数生成图例行；0 组时返回空列表。</summary>
    public static IReadOnlyList<AdhesionLegendRow> Create(
        int groupCount)
    {
        IReadOnlyList<AdhesionLegendItem> items =
            AdhesionLegendItem.Create(groupCount);

        var rows = new List<AdhesionLegendRow>(items.Count);

        foreach (AdhesionLegendItem item in items)
        {
            rows.Add(
                new AdhesionLegendRow(
                    ShapeTheme.CreateBrush(item.Color),
                    item.Label));
        }

        return rows;
    }
}
