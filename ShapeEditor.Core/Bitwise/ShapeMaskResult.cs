namespace ShapeEditor.Core.Bitwise;

/// <summary>
/// 一次性拆出来的四类格子 mask。
/// 
/// 每个 mask 命中的格子，都会把该格子的 2 bit 全置为 1。
/// 例如某格命中 Shape，则 Shape mask 对应位置为 11。
/// 
/// 这样后续可以直接用 &、|、~ 做集合运算。
/// </summary>
public readonly struct ShapeMaskResult
{
    public ulong Crystal { get; init; }

    public ulong Shape { get; init; }

    public ulong Pin { get; init; }

    public ulong Empty { get; init; }
}