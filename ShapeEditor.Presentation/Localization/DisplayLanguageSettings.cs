using ShapeEditor.Presentation.Styling;

namespace ShapeEditor.Presentation.Localization;

/// <summary>
/// 两个互相独立的语言设置：
/// <see cref="Diagram"/> 控制竖式图、图例与说明文字；
/// <see cref="Export"/> 控制导出图片。
///
/// <para>
/// 允许「中文界面 + English 导出图」和「English 界面 + 中文导出图」，
/// 因此这里刻意不做成单一语言开关。
/// </para>
/// <para>
/// 默认中文；Web / WPF / MAUI 的持久化由各端自己负责，
/// 这个类型只保存两端的当前值。
/// </para>
/// </summary>
public sealed class DisplayLanguageSettings
{
    /// <summary>竖式图（含图例与说明文字）的语言。</summary>
    public DisplayLanguage Diagram { get; set; } = DisplayLanguage.Chinese;

    /// <summary>导出图片的语言。</summary>
    public DisplayLanguage Export { get; set; } = DisplayLanguage.Chinese;

    /// <summary>默认值：两个设置都是中文。</summary>
    public static DisplayLanguageSettings Default => new();

    /// <summary>默认语言（中文）。</summary>
    public static DisplayLanguage DefaultLanguage => DisplayLanguage.Chinese;

    /// <summary>竖式图对应的字形语言。</summary>
    public GlyphLanguage DiagramGlyphs => ToGlyphs(Diagram);

    /// <summary>导出图对应的字形语言。</summary>
    public GlyphLanguage ExportGlyphs => ToGlyphs(Export);

    /// <summary>把展示语言转成字形语言。</summary>
    public static GlyphLanguage ToGlyphs(
        DisplayLanguage language)
    {
        return language == DisplayLanguage.Chinese
            ? GlyphLanguage.Chinese
            : GlyphLanguage.English;
    }

    /// <summary>
    /// 按系统 / 浏览器语言创建默认设置；无法判断时中文。
    /// 两个设置使用同一个默认值，之后互不影响。
    /// </summary>
    public static DisplayLanguageSettings CreateDefault()
    {
        DisplayLanguage language = DisplayLanguageCodes.FromCurrentCulture();

        return new DisplayLanguageSettings
        {
            Diagram = language,
            Export = language
        };
    }
}
