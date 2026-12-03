using Microsoft.JSInterop;
using ShapeEditor.Core.Models;
using ShapeEditor.Presentation.Localization;
using ShapeEditor.Presentation.Styling;

namespace ShapeEditor.Web.Services;

/// <summary>
/// Web 端两个语言设置的 localStorage 读写。
///
/// <para>
/// key 与 Presentation 里的 <see cref="DisplayLanguageCodes"/> 共用：
/// <c>shape.diagram-lang</c> / <c>shape.export-lang</c>。
/// 没存过时按浏览器界面语言给默认值；无法判断时中文。
/// </para>
/// </summary>
public static class DisplayLanguageStorage
{
    /// <summary>读取两个设置；任一 key 缺失时用浏览器界面语言。</summary>
    public static async Task<DisplayLanguageSettings> LoadAsync(
        IJSRuntime js)
    {
        DisplayLanguage fallback = DisplayLanguageCodes.FromCurrentCulture();

        var settings = new DisplayLanguageSettings
        {
            Diagram = fallback,
            Export = fallback
        };

        try
        {
            string? diagram = await js.InvokeAsync<string?>(
                "shapeStorage.load",
                DisplayLanguageCodes.DiagramStorageKey);

            if (DisplayLanguageCodes.TryParse(diagram, out DisplayLanguage diagramLanguage))
            {
                settings.Diagram = diagramLanguage;
            }

            string? export = await js.InvokeAsync<string?>(
                "shapeStorage.load",
                DisplayLanguageCodes.ExportStorageKey);

            if (DisplayLanguageCodes.TryParse(export, out DisplayLanguage exportLanguage))
            {
                settings.Export = exportLanguage;
            }
        }
        catch
        {
            /*
             * localStorage 不可用（隐私模式 / 首次渲染）时保持默认值，
             * 页面仍然可以正常显示。
             */
        }

        return settings;
    }

    /// <summary>保存竖式图语言。</summary>
    public static async Task SaveDiagramAsync(
        IJSRuntime js,
        DisplayLanguage language)
    {
        await SaveAsync(js, DisplayLanguageCodes.DiagramStorageKey, language);
    }

    /// <summary>保存导出图语言。</summary>
    public static async Task SaveExportAsync(
        IJSRuntime js,
        DisplayLanguage language)
    {
        await SaveAsync(js, DisplayLanguageCodes.ExportStorageKey, language);
    }

    private static async Task SaveAsync(
        IJSRuntime js,
        string key,
        DisplayLanguage language)
    {
        try
        {
            await js.InvokeVoidAsync(
                "shapeStorage.save",
                key,
                DisplayLanguageCodes.ToCode(language));
        }
        catch
        {
            /* 持久化失败不影响当前页面切换。 */
        }
    }
}

/// <summary>
/// 竖式图 / 导出图相关的中英文案：图例、尺寸说明与按钮文字。
/// </summary>
public static class DisplayLanguageText
{
    /// <summary>切换按钮上的状态：<c>图：中</c> / <c>图：EN</c>。</summary>
    public static string ButtonText(
        string label,
        DisplayLanguage language)
    {
        return $"{label}：{(language == DisplayLanguage.English ? "EN" : "中")}";
    }

    /// <summary>图例里的字形。</summary>
    public static string Glyph(
        CellType type,
        GlyphLanguage language)
    {
        return CellGlyph.For(type, language);
    }

    /// <summary>图例里的种类名。</summary>
    public static string GlyphName(
        CellType type,
        GlyphLanguage language)
    {
        return CellGlyph.DisplayName(type, language);
    }

    /// <summary>竖式图下面的尺寸说明。</summary>
    public static string Dimension(
        int layers,
        int parts,
        GlyphLanguage language)
    {
        return language == GlyphLanguage.English
            ? $"{layers} layers × {parts} parts"
            : $"{layers} 层 × {parts} 象限";
    }
}
