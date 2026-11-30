namespace ShapeEditor.Core.Config;

/// <summary>
/// Shapez2 图形配置。
/// 
/// 当前核心使用 ulong 存储图形结构：
/// - 每个格子占 2 bit
/// - 所以最多支持 32 个格子
/// - 即 Layer * Part <= 32
/// 
/// Part 表示每层分成几个象限/扇区，必须为正偶数。
/// Layer 表示层数。
/// </summary>
public sealed record ShapeConfig
{
    /// <summary>
    /// 层数。
    /// </summary>
    public int Layer { get; }

    /// <summary>
    /// 每层象限/分区数。
    /// </summary>
    public int Part { get; }

    /// <summary>
    /// 总格子数。
    /// </summary>
    public int CellCount => Layer * Part;

    /// <summary>
    /// 总 bit 数。
    /// 每格 2 bit。
    /// </summary>
    public int BitCount => CellCount * 2;

    public ShapeConfig(int layer, int part)
    {
        if (layer <= 0)
            throw new ArgumentOutOfRangeException(nameof(layer), "Layer must be > 0.");

        if (part <= 0 || part % 2 != 0)
            throw new ArgumentOutOfRangeException(nameof(part), "Part must be a positive even number.");

        if (layer * part > 32)
            throw new ArgumentOutOfRangeException(nameof(layer), "For ulong-based core, layer * part must be <= 32.");

        Layer = layer;
        Part = part;
    }

    public override string ToString() => $"{Layer}x{Part}";
}