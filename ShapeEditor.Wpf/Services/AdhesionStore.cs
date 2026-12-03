using System.IO;
using System.Text.Json;
using ShapeEditor.Presentation.Styling;

namespace ShapeEditor.Wpf.Services;

/// <summary>
/// WPF 的粘连组描边开关：分析页 / 编辑区共用一个（默认开），工作区单独一个（默认关）。
///
/// <para>
/// 存在现有数据目录（<see cref="StoragePaths.Root"/>）下的 <c>adhesion.json</c>；
/// 文件不存在或损坏时用 <see cref="AdhesionSettings"/> 的默认值，不影响启动。
/// </para>
/// </summary>
public static class AdhesionStore
{
    private const string FileName = "adhesion.json";

    private static readonly object Gate = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static AdhesionSettings _settings = Load();

    /// <summary>设置变化（任一开关切换后触发）。</summary>
    public static event EventHandler? Changed;

    /// <summary>分析页与编辑区是否画粘连组。</summary>
    public static bool Analysis
    {
        get
        {
            lock (Gate)
            {
                return _settings.Analysis;
            }
        }
    }

    /// <summary>工作区是否画粘连组。</summary>
    public static bool Workspace
    {
        get
        {
            lock (Gate)
            {
                return _settings.Workspace;
            }
        }
    }

    /// <summary>「粘连 开 / 粘连 关」按钮文字。</summary>
    public static string ButtonText(
        bool enabled) =>
        AdhesionSettings.ButtonText(enabled);

    /// <summary>切换分析页 / 编辑区的开关并持久化。</summary>
    public static void ToggleAnalysis()
    {
        Update(settings => settings.Analysis = !settings.Analysis);
    }

    /// <summary>切换工作区的开关并持久化。</summary>
    public static void ToggleWorkspace()
    {
        Update(settings => settings.Workspace = !settings.Workspace);
    }

    private static void Update(
        Action<AdhesionSettings> change)
    {
        lock (Gate)
        {
            change(_settings);

            Save(_settings);
        }

        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static string FilePath =>
        Path.Combine(StoragePaths.Root, FileName);

    private static AdhesionSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                AdhesionSettings? saved =
                    JsonSerializer.Deserialize<AdhesionSettings>(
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

        return new AdhesionSettings();
    }

    private static void Save(
        AdhesionSettings settings)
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
