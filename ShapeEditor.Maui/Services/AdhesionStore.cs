using Microsoft.Maui.Storage;
using ShapeEditor.Presentation.Styling;

namespace ShapeEditor.Maui.Services;

/// <summary>
/// MAUI 的粘连组描边开关：分析页 / 编辑区共用一个（默认开），工作区单独一个（默认关）。
///
/// <para>
/// 使用 <see cref="Preferences"/> 持久化，key 与 Web / WPF 共用：
/// <c>shape.adhesion-analysis</c> / <c>shape.adhesion-workspace</c>。
/// </para>
/// </summary>
public static class AdhesionStore
{
    /// <summary>分析页与编辑区是否画粘连组。</summary>
    public static bool Analysis
    {
        get => Preferences.Default.Get(
            AdhesionSettings.AnalysisStorageKey,
            true);

        set => Preferences.Default.Set(
            AdhesionSettings.AnalysisStorageKey,
            value);
    }

    /// <summary>工作区是否画粘连组（默认关）。</summary>
    public static bool Workspace
    {
        get => Preferences.Default.Get(
            AdhesionSettings.WorkspaceStorageKey,
            false);

        set => Preferences.Default.Set(
            AdhesionSettings.WorkspaceStorageKey,
            value);
    }

    /// <summary>切换分析页 / 编辑区的开关。</summary>
    public static void ToggleAnalysis()
    {
        Analysis = !Analysis;
    }

    /// <summary>切换工作区的开关。</summary>
    public static void ToggleWorkspace()
    {
        Workspace = !Workspace;
    }

    /// <summary>「粘连 开 / 粘连 关」按钮文字。</summary>
    public static string ButtonText(
        bool enabled) =>
        AdhesionSettings.ButtonText(enabled);
}
