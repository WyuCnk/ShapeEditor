namespace ShapeEditor.Core.Enums;

/// <summary>
/// 每个格子的结构类型。
/// 
/// 注意：
/// 这里的枚举值必须和 bit 编码保持一致：
/// 
/// 00 = Empty
/// 01 = Pin
/// 10 = Shape
/// 11 = Crystal
/// </summary>
public enum ShapeType : ulong
{
    /// <summary>
    /// 空。
    /// bit: 00
    /// </summary>
    Empty = 0,

    /// <summary>
    /// 顶针。
    /// bit: 01
    /// </summary>
    Pin = 1,

    /// <summary>
    /// 普通图形块。
    /// bit: 10
    /// </summary>
    Shape = 2,

    /// <summary>
    /// 晶体。
    /// bit: 11
    /// </summary>
    Crystal = 3
}