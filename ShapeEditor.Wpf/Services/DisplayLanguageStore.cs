using System.IO;
using System.Text.Json;
using ShapeEditor.Presentation.Localization;
using ShapeEditor.Presentation.Styling;

namespace ShapeEditor.Wpf.Services;

/// <summary>
/// WPF 的两个语言设置：竖式图（Diagram）与导出图（Export）互相独立。
///
/// <para>
/// 存在现有数据目录（<see cref="StoragePaths.Root"/>）下的
/// <c>display-language.json</c>；文件不存在或损坏时按系统语言给默认值，
/// 无法判断时中文。
/// </para>
/// </summary>
public static class DisplayLanguageStore
{
    private const string FileName = "display-language.json";

    private static readonly object Gate = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static DisplayLanguageSettings _settings = Load();

    /// <summary>设置变化（任一开关切换后触发）。</summary>
    public static event EventHandler? Changed;

    /// <summary>当前两个设置（只读快照，避免调用方改到内部状态）。</summary>
    public static DisplayLanguageSettings Settings
    {
        get
        {
            lock (Gate)
            {
                return new DisplayLanguageSettings
                {
                    Diagram = _settings.Diagram,
                    Export = _settings.Export
                };
            }
        }
    }

    /// <summary>竖式图语言。</summary>
    public static DisplayLanguage Diagram
    {
        get
        {
            lock (Gate)
            {
                return _settings.Diagram;
            }
        }
    }

    /// <summary>导出图语言。</summary>
    public static DisplayLanguage Export
    {
        get
        {
            lock (Gate)
            {
                return _settings.Export;
            }
        }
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

    /// <summary>切换竖式图语言并持久化。</summary>
    public static void ToggleDiagram()
    {
        Update(
            settings => settings.Diagram = Flip(settings.Diagram));
    }

    /// <summary>切换导出图语言并持久化。</summary>
    public static void ToggleExport()
    {
        Update(
            settings => settings.Export = Flip(settings.Export));
    }

    /// <summary>只更新语言值并保存，不影响另一个开关。</summary>
    public static void Set(
        DisplayLanguage? diagram = null,
        DisplayLanguage? export = null)
    {
        Update(settings =>
        {
            if (diagram is DisplayLanguage diagramLanguage)
            {
                settings.Diagram = diagramLanguage;
            }

            if (export is DisplayLanguage exportLanguage)
            {
                settings.Export = exportLanguage;
            }
        });
    }

    private static void Update(
        Action<DisplayLanguageSettings> change)
    {
        lock (Gate)
        {
            change(_settings);

            Save(_settings);
        }

        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static DisplayLanguage Flip(
        DisplayLanguage language) =>
        language == DisplayLanguage.Chinese
            ? DisplayLanguage.English
            : DisplayLanguage.Chinese;

    private static string ButtonText(
        string label,
        DisplayLanguage language) =>
        $"{label}：{(language == DisplayLanguage.English ? "EN" : "中")}";

    private static string FilePath =>
        Path.Combine(StoragePaths.Root, FileName);

    private static DisplayLanguageSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                DisplayLanguageSettings? saved =
                    JsonSerializer.Deserialize<DisplayLanguageSettings>(
                        File.ReadAllText(FilePath));

                if (saved is not null)
                {
                    return saved;
                }
            }
        }
        catch
        {
            /* 设置文件损坏时回退默认值，不影响启动。 */
        }

        return DisplayLanguageSettings.CreateDefault();
    }

    private static void Save(
        DisplayLanguageSettings settings)
    {
        try
        {
            Directory.CreateDirectory(StoragePaths.Root);

            File.WriteAllText(
                FilePath,
                JsonSerializer.Serialize(settings, JsonOptions));
        }
        catch
        {
            /* 持久化失败只影响下次启动的默认值，不打断当前操作。 */
        }
    }
}
