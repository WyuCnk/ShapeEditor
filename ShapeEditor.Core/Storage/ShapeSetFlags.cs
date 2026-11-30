namespace ShapeEditor.Core.Storage;

/// <summary>
/// ShapeSet 正式 bin 文件的元信息标记。
/// 
/// 这些 flags 不强制改变文件读取方式，
/// 但用于说明文件中的数据具有什么性质。
/// </summary>
[Flags]
public enum ShapeSetFlags
{
    None = 0,

    /// <summary>
    /// 数据已按 ulong 升序排序。
    /// </summary>
    Sorted = 1 << 0,

    /// <summary>
    /// 数据已去重。
    /// </summary>
    Unique = 1 << 1,

    /// <summary>
    /// 集合中只保留含 Crystal 的图形。
    /// </summary>
    OnlyCrystal = 1 << 2,

    /// <summary>
    /// 图形已做等价类归一化。
    /// </summary>
    EquivalentNormalized = 1 << 3,
}