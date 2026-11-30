namespace ShapeEditor.Core.Enums;

/// <summary>
/// 图形颜色。
/// 
/// 当前搜索、模拟、TMAM 主要只关注结构，不关注颜色。
/// 颜色主要用于文本编解码、展示、Excel、调试。
/// </summary>
public enum ColorEnum
{
    None = 0,
    Red,
    Green,
    Blue,
    Yellow,
    Cyan,
    Magenta,
    White
}