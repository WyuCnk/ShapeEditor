using ShapeEditor.Core.Models;
using ShapeEditor.Core.Theme;
using ShapeEditor.Presentation.Localization;
using ShapeEditor.Presentation.Styling;

namespace ShapeEditor.Presentation.Export;

/// <summary>
/// 传给 shape-grid.js 的绘制数据（页面预览与导出图共用同一份快照）。
///
/// <para>
/// 属性会按 camelCase 序列化，需与 shape-grid.js 中的字段名保持一致；
/// 类型从 Web 迁到 Presentation 只换了命名空间，属性名与顺序不变，
/// 因此 Web 端 JSON 与迁移前逐字相同。
/// </para>
/// </summary>
public sealed class ShapeCanvasState
{
    public int Rows { get; init; }

    public int Columns { get; init; }

    public int? SelectedLayer { get; init; }

    public int? SelectedPart { get; init; }

    public float Zoom { get; init; } = 1;

    public float PanX { get; init; }

    public float PanY { get; init; }

    /// <summary>
    /// 单元格字形语言：<c>zh</c>（图 / 晶）或 <c>en</c>（S / c）。
    /// 顶针不参与语言切换，统一画白底黑条。
    /// 与 <see cref="DisplayLanguageCodes"/> 保持一致，shape-grid.js 直接读这个字段。
    /// </summary>
    public string Language { get; init; } = DisplayLanguageCodes.Chinese;

    /// <summary>
    /// 是否绘制粘连组描边（只描边、不填充）。
    /// 为 false 时 <see cref="ShapeCanvasCell.Group"/> 全为 0，JS 不画描边。
    /// </summary>
    public bool Adhesion { get; init; }

    /// <summary>粘连组数量（0 表示没有分组的格子）；图例显示「粘连组：N」。</summary>
    public int GroupCount { get; init; }

    /// <summary>
    /// 调色板与尺寸常量，来自 ShapeEditor.Core。
    /// </summary>
    public ShapeThemeData Theme { get; init; } = ShapeThemeData.Default;

    public List<ShapeCanvasCell> Cells { get; init; } = new();

    /// <summary>
    /// 竖式图的第一行是最高层，因此行号需要反向映射。
    /// 字形默认中文（与 <see cref="DisplayLanguageSettings"/> 的默认值一致）。
    /// </summary>
    public static ShapeCanvasState Create(
        ShapeDocument document)
    {
        return Create(document, GlyphLanguage.Chinese);
    }

    /// <summary>
    /// 按指定字形语言创建快照；页面与导出图各自传自己的语言。
    /// </summary>
    public static ShapeCanvasState Create(
        ShapeDocument document,
        GlyphLanguage language)
    {
        return Create(document, language, adhesion: false);
    }

    /// <summary>
    /// 按指定字形语言与粘连开关创建快照。
    /// 开关打开时才计算组号；关闭时逐格组号为 0，渲染端不会画任何描边。
    /// </summary>
    public static ShapeCanvasState Create(
        ShapeDocument document,
        GlyphLanguage language,
        bool adhesion)
    {
        int[,]? labels = null;

        int groupCount = 0;

        if (adhesion)
        {
            labels = AdhesionGroups.Label(document, out groupCount);
        }

        var state = new ShapeCanvasState
        {
            Rows = document.LayerCount,
            Columns = document.PartCount,
            Language = DisplayLanguageCodes.ToCode(
                language == GlyphLanguage.Chinese
                    ? DisplayLanguage.Chinese
                    : DisplayLanguage.English),
            Adhesion = adhesion,
            GroupCount = groupCount
        };

        for (int visualRow = 0;
             visualRow < document.LayerCount;
             visualRow++)
        {
            int layer =
                document.LayerCount - 1 - visualRow;

            for (int part = 0;
                 part < document.PartCount;
                 part++)
            {
                ShapeCell cell =
                    document[layer, part];

                state.Cells.Add(
                    new ShapeCanvasCell
                    {
                        Type = CellGlyph.KindName(cell.Type),
                        ColorCode = cell.ColorCode,
                        // 顶针不画字（CellGlyph.For 对顶针返回空）。
                        Text = CellGlyph.For(cell.Type, language),
                        Group = labels is null ? 0 : labels[layer, part]
                    });
            }
        }

        return state;
    }
}

/// <summary>绘制数据里的一个单元格。</summary>
public sealed class ShapeCanvasCell
{
    public string Type { get; init; } = "empty";

    public char? ColorCode { get; init; }

    public string Text { get; init; } = "";

    /// <summary>粘连组号：0 = 空 / 顶针（不描边），1..N = 组号。</summary>
    public int Group { get; init; }
}
