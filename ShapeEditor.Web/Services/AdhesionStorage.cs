using Microsoft.JSInterop;
using ShapeEditor.Presentation.Styling;

namespace ShapeEditor.Web.Services;

/// <summary>
/// Web 端粘连组开关的 localStorage 读写。
///
/// <para>
/// 两个场景各存一个键：分析页与编辑区共用 <c>shape.adhesion-analysis</c>（默认开），
/// 工作区用 <c>shape.adhesion-workspace</c>（默认关）。
/// 键名来自 Presentation 的 <see cref="AdhesionSettings"/>，三端共用。
/// </para>
/// </summary>
public static class AdhesionStorage
{
    /// <summary>读取两个开关；没存过时用默认值（分析 / 编辑开，工作区关）。</summary>
    public static async Task<AdhesionSettings> LoadAsync(
        IJSRuntime js)
    {
        var settings = new AdhesionSettings();

        try
        {
            string? analysis = await js.InvokeAsync<string?>(
                "shapeStorage.load",
                AdhesionSettings.AnalysisStorageKey);

            if (TryParse(analysis, out bool analysisEnabled))
            {
                settings.Analysis = analysisEnabled;
            }

            string? workspace = await js.InvokeAsync<string?>(
                "shapeStorage.load",
                AdhesionSettings.WorkspaceStorageKey);

            if (TryParse(workspace, out bool workspaceEnabled))
            {
                settings.Workspace = workspaceEnabled;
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

    /// <summary>保存分析页 / 编辑区的开关。</summary>
    public static Task SaveAnalysisAsync(
        IJSRuntime js,
        bool enabled)
    {
        return SaveAsync(js, AdhesionSettings.AnalysisStorageKey, enabled);
    }

    /// <summary>保存工作区的开关。</summary>
    public static Task SaveWorkspaceAsync(
        IJSRuntime js,
        bool enabled)
    {
        return SaveAsync(js, AdhesionSettings.WorkspaceStorageKey, enabled);
    }

    /// <summary>解析 localStorage 里的布尔值：<c>1/0</c> 或 <c>on/off</c>。</summary>
    public static bool TryParse(
        string? value,
        out bool enabled)
    {
        enabled = false;

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        switch (value.Trim().ToLowerInvariant())
        {
            case "1":
            case "true":
            case "on":
                enabled = true;

                return true;

            case "0":
            case "false":
            case "off":
                enabled = false;

                return true;

            default:
                return false;
        }
    }

    private static async Task SaveAsync(
        IJSRuntime js,
        string key,
        bool enabled)
    {
        try
        {
            await js.InvokeVoidAsync(
                "shapeStorage.save",
                key,
                enabled ? "1" : "0");
        }
        catch
        {
            /* 持久化失败不影响当前页面切换。 */
        }
    }
}
