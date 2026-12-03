using System.Globalization;

namespace ShapeEditor.Presentation.Localization;

/// <summary>
/// 展示语言：竖式图（<c>Diagram</c>）与导出图（<c>Export</c>）各自独立。
/// </summary>
public enum DisplayLanguage
{
    /// <summary>中文。</summary>
    Chinese,

    /// <summary>English。</summary>
    English
}

/// <summary>
/// 语言持久化用的短代码与键名，三端共用一份，避免各写各的字符串。
/// </summary>
public static class DisplayLanguageCodes
{
    /// <summary>中文语言代码，传给 shape-grid.js 的 <c>language</c> 字段。</summary>
    public const string Chinese = "zh";

    /// <summary>English 语言代码，传给 shape-grid.js 的 <c>language</c> 字段。</summary>
    public const string English = "en";

    /// <summary>Web localStorage：竖式图语言。</summary>
    public const string DiagramStorageKey = "shape.diagram-lang";

    /// <summary>Web localStorage：导出图语言。</summary>
    public const string ExportStorageKey = "shape.export-lang";

    /// <summary>转成持久化 / JS 使用的短代码。</summary>
    public static string ToCode(
        DisplayLanguage language)
    {
        return language == DisplayLanguage.English
            ? English
            : Chinese;
    }

    /// <summary>
    /// 解析短代码；无法识别时返回 false（调用方保留默认值）。
    /// </summary>
    public static bool TryParse(
        string? code,
        out DisplayLanguage language)
    {
        language = DisplayLanguage.Chinese;

        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        switch (code.Trim().ToLowerInvariant())
        {
            case Chinese:
            case "zh-cn":
            case "zh-hans":
                language = DisplayLanguage.Chinese;

                return true;

            case English:
            case "en-us":
            case "en-gb":
                language = DisplayLanguage.English;

                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// 按系统 / 浏览器界面语言给默认值：中文环境用中文，其它已知语言用 English，
    /// 无法判断时回退中文。
    /// </summary>
    public static DisplayLanguage FromCulture(
        CultureInfo? culture)
    {
        if (culture is null)
        {
            return DisplayLanguage.Chinese;
        }

        string name = culture.TwoLetterISOLanguageName;

        if (string.Equals(name, "zh", StringComparison.OrdinalIgnoreCase))
        {
            return DisplayLanguage.Chinese;
        }

        /*
         * invariant / 未知语言（iv、空串）无法判断，按需求回退中文。
         */
        if (string.IsNullOrWhiteSpace(name) ||
            string.Equals(name, "iv", StringComparison.OrdinalIgnoreCase))
        {
            return DisplayLanguage.Chinese;
        }

        return DisplayLanguage.English;
    }

    /// <summary>当前界面语言的默认值。</summary>
    public static DisplayLanguage FromCurrentCulture()
    {
        return FromCulture(CultureInfo.CurrentUICulture);
    }
}
