using ShapeEditor.Core.Models;

namespace ShapeEditor.Presentation.Styling;

/// <summary>
/// 竖式图单元格的字形与种类名。
///
/// <para>
/// 「图 / 顶 / 晶」与 <c>S / P / c</c> 以前在 WPF 的 <c>ShapeTheme</c>、MAUI 的
/// <c>ShapeGridDrawable</c> / <c>ShapeImageExporter</c>、Web 的页面里各写一份；
/// 单元格种类名（empty / pin / crystal / shape）也重复出现在 Web 的绘制数据里。
/// 这里统一成三端共用的一份。
/// </para>
/// <para>
/// 字形随 <see cref="GlyphLanguage"/> 切换：中文用汉字，English 用短代码字母。
/// 空格两种模式都不画字，<see cref="For(CellType, GlyphLanguage)"/> 返回空字符串；
/// 调用方需要判断「是否有字」时用 <see cref="HasText(CellType, GlyphLanguage)"/>。
/// </para>
/// </summary>
public static class CellGlyph
{
    /// <summary>中文形状单元格的字形。</summary>
    public const string ShapeText = "图";

    /// <summary>中文晶体单元格的字形。</summary>
    public const string CrystalText = "晶";

    /// <summary>中文顶针单元格的字形。</summary>
    public const string PinText = "顶";

    /// <summary>English 形状单元格的字形。</summary>
    public const string EnglishShapeText = "S";

    /// <summary>English 晶体单元格的字形（小写，与短代码一致）。</summary>
    public const string EnglishCrystalText = "c";

    /// <summary>English 顶针单元格的字形。</summary>
    public const string EnglishPinText = "P";

    /// <summary>
    /// 单元格类型对应的字形（默认 English 字母，保留给旧调用方）。
    /// </summary>
    public static string For(
        CellType type)
    {
        return For(type, GlyphLanguage.English);
    }

    /// <summary>
    /// 指定语言下单元格类型对应的字形：
    /// 中文「图 / 顶 / 晶」、English <c>S / P / c</c>；空格返回空字符串。
    /// </summary>
    public static string For(
        CellType type,
        GlyphLanguage language)
    {
        if (language == GlyphLanguage.Chinese)
        {
            return type switch
            {
                CellType.Shape => ShapeText,
                CellType.Pin => PinText,
                CellType.Crystal => CrystalText,
                _ => ""
            };
        }

        return type switch
        {
            CellType.Shape => EnglishShapeText,
            CellType.Pin => EnglishPinText,
            CellType.Crystal => EnglishCrystalText,
            _ => ""
        };
    }

    /// <summary>
    /// 单元格是否有文字（默认 English 字母，保留给旧调用方）。
    /// </summary>
    public static bool HasText(
        CellType type)
    {
        return HasText(type, GlyphLanguage.English);
    }

    /// <summary>
    /// 指定语言下是否需要画字：形状、顶针、晶体需要；空格不需要。
    /// 两种语言的规则相同。
    /// </summary>
    public static bool HasText(
        CellType type,
        GlyphLanguage language)
    {
        _ = language;

        return type is CellType.Shape or CellType.Pin or CellType.Crystal;
    }

    /// <summary>
    /// 图例里的种类名：中文「普通形状 / 顶针 / 晶体 / 空位」，
    /// English <c>Shape / Pin / Crystal / Empty</c>。
    /// </summary>
    public static string DisplayName(
        CellType type,
        GlyphLanguage language)
    {
        if (language == GlyphLanguage.Chinese)
        {
            return type switch
            {
                CellType.Shape => "普通形状",
                CellType.Pin => "顶针",
                CellType.Crystal => "晶体",
                _ => "空位"
            };
        }

        return type switch
        {
            CellType.Shape => "Shape",
            CellType.Pin => "Pin",
            CellType.Crystal => "Crystal",
            _ => "Empty"
        };
    }

    /// <summary>
    /// 传给 Web 端 shape-grid.js 的单元格种类名，需与 JS 里的分支保持一致。
    /// </summary>
    public static string KindName(
        CellType type)
    {
        return type switch
        {
            CellType.Empty => "empty",
            CellType.Pin => "pin",
            CellType.Crystal => "crystal",
            CellType.Shape => "shape",
            _ => "empty"
        };
    }
}
