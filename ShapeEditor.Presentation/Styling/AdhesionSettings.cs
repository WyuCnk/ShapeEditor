namespace ShapeEditor.Presentation.Styling;

/// <summary>
/// 粘连组描边的开关与持久化键。
///
/// <para>
/// 两个场景各自记住开关：分析页与编辑区共用 <see cref="Analysis"/>（默认开），
/// 工作区用 <see cref="Workspace"/>（默认关）。
/// Web 用 localStorage，WPF / MAUI 用各自设置；键名三端共用，避免各写各的字符串。
/// </para>
/// </summary>
public sealed class AdhesionSettings
{
    /// <summary>Web localStorage：分析页 / 编辑区。</summary>
    public const string AnalysisStorageKey = "shape.adhesion-analysis";

    /// <summary>Web localStorage：工作区。</summary>
    public const string WorkspaceStorageKey = "shape.adhesion-workspace";

    /// <summary>分析页与编辑区是否画粘连组（默认开）。</summary>
    public bool Analysis { get; set; } = true;

    /// <summary>工作区是否画粘连组（默认关）。</summary>
    public bool Workspace { get; set; }

    /// <summary>默认值：分析 / 编辑开，工作区关。</summary>
    public static AdhesionSettings Default => new();

    /// <summary>「粘连 开 / 粘连 关」按钮文字。</summary>
    public static string ButtonText(
        bool enabled)
    {
        return enabled ? "粘连 开" : "粘连 关";
    }
}

/// <summary>
/// 图例里的一个颜色小方块：组号 + 颜色 + 文案。
/// 三端共用同一份数据，保证图例与画布颜色一致。
/// </summary>
public sealed record AdhesionLegendItem(
    int Group,
    uint Color,
    string Label)
{
    /// <summary>按组数生成图例项（颜色来自 <see cref="AdhesionGroups.Palette"/>）。</summary>
    public static IReadOnlyList<AdhesionLegendItem> Create(
        int groupCount)
    {
        if (groupCount <= 0)
        {
            return Array.Empty<AdhesionLegendItem>();
        }

        var items = new List<AdhesionLegendItem>(groupCount);

        for (int group = 1; group <= groupCount; group++)
        {
            items.Add(
                new AdhesionLegendItem(
                    group,
                    AdhesionGroups.ColorOf(group),
                    $"组 {group}"));
        }

        return items;
    }
}
