using Microsoft.Maui.Storage;
using ShapeEditor.Presentation.Localization;
using ShapeEditor.Presentation.Styling;

namespace ShapeEditor.Maui.Services;

/// <summary>
/// MAUI 的两个语言设置：竖式图（Diagram）与导出图（Export）互相独立。
///
/// <para>
/// 使用 <see cref="Preferences"/> 持久化，key 与 Web / Presentation 共用：
/// <c>shape.diagram-lang</c> / <c>shape.export-lang</c>。
/// 没存过时按系统语言给默认值，无法判断时中文。
/// </para>
/// </summary>
public static class DisplayLanguageStore
{
    private static readonly object Gate = new();

    /// <summary>竖式图语言。</summary>
    public static DisplayLanguage Diagram
    {
        get => Load(DisplayLanguageCodes.DiagramStorageKey);
        set => Save(DisplayLanguageCodes.DiagramStorageKey, value);
    }

    /// <summary>导出图语言。</summary>
    public static DisplayLanguage Export
    {
        get => Load(DisplayLanguageCodes.ExportStorageKey);
        set => Save(DisplayLanguageCodes.ExportStorageKey, value);
    }

    /// <summary>竖式图字形语言。</summary>
    public static GlyphLanguage DiagramGlyphs =>
        DisplayLanguageSettings.ToGlyphs(Diagram);

    /// <summary>导出图字形语言。</summary>
    public static GlyphLanguage ExportGlyphs =>
        DisplayLanguageSettings.ToGlyphs(Export);

    /// <summary>「图：中 / 图：EN」。</summary>
    public static string DiagramButtonText =>
        ButtonText("图", Diagram);

    /// <summary>「导出：中 / 导出：EN」。</summary>
    public static string ExportButtonText =>
        ButtonText("导出", Export);

    /// <summary>切换竖式图语言；不影响导出图。</summary>
    public static void ToggleDiagram()
    {
        Diagram = Diagram == DisplayLanguage.Chinese
            ? DisplayLanguage.English
            : DisplayLanguage.Chinese;
    }

    /// <summary>切换导出图语言；不影响竖式图。</summary>
    public static void ToggleExport()
    {
        Export = Export == DisplayLanguage.Chinese
            ? DisplayLanguage.English
            : DisplayLanguage.Chinese;
    }

    private static DisplayLanguage Load(
        string key)
    {
        lock (Gate)
        {
            string fallback =
                DisplayLanguageCodes.ToCode(
                    DisplayLanguageCodes.FromCurrentCulture());

            string saved = Preferences.Default.Get(key, fallback);

            return DisplayLanguageCodes.TryParse(saved, out DisplayLanguage language)
                ? language
                : DisplayLanguageCodes.TryParse(fallback, out DisplayLanguage fallbackLanguage)
                    ? fallbackLanguage
                    : DisplayLanguage.Chinese;
        }
    }

    private static void Save(
        string key,
        DisplayLanguage language)
    {
        lock (Gate)
        {
            Preferences.Default.Set(
                key,
                DisplayLanguageCodes.ToCode(language));
        }
    }

    private static string ButtonText(
        string label,
        DisplayLanguage language) =>
        $"{label}：{(language == DisplayLanguage.English ? "EN" : "中")}";
}
