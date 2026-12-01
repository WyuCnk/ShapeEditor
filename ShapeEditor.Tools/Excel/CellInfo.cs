namespace ShapeEditor.Tools.Excel;

/// <summary>
/// Excel 单元格展示信息（移植自旧项目 Shapez2.Tools/Excel/CellInfo.cs）。
///
/// Text:
/// - 单元格文字。
///
/// IsLightRed:
/// - 浅红背景，当前主要用于 Crystal（晶体「晶」）。
///
/// IsLightBlue:
/// - 浅蓝背景，主要用于 mask 命中、stack 标记等（旧项目用途）。
/// </summary>
public sealed class CellInfo
{
    public required string Text { get; init; }

    public bool IsLightRed { get; init; }

    public bool IsLightBlue { get; init; }
}
