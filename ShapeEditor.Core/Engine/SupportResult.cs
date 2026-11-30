namespace ShapeEditor.Core.Engine;

/// <summary>
/// 支撑方向分析结果。
/// 
/// 这组数据主要服务 TMAM / Hybrid 分析。
/// 
/// 每个字段都是 mask：
/// - 命中的格子对应 2 bit 为 11
/// - 未命中的格子对应 2 bit 为 00
/// </summary>
public sealed class SupportResult
{
    /// <summary>
    /// 左侧支撑标记。
    /// </summary>
    public ulong Left { get; init; }

    /// <summary>
    /// 右侧支撑标记。
    /// </summary>
    public ulong Right { get; init; }

    /// <summary>
    /// 对侧左支撑标记。
    /// </summary>
    public ulong OppositeLeft { get; init; }

    /// <summary>
    /// 对侧右支撑标记。
    /// </summary>
    public ulong OppositeRight { get; init; }
}