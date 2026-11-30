using ShapeEditor.Core.Research.Sets;

namespace ShapeEditor.Core.Research.Compare;

/// <summary>
/// 两个 ShapeSet / 两条有序流的比较结果。
///
/// 两种来源：
/// - <see cref="ShapeSetComparer.Compare"/>：集合版，OnlyA / OnlyB 是实际差集；
/// - <see cref="ShapeSetComparer.MergeJoin"/>：有序双流归并版，只计数，
///   OnlyA / OnlyB 为 null（O(1) 内存，不建集合）。
///
/// 计数是精确值；<see cref="HasDifferenceSets"/> 表示差集是否已物化。
/// </summary>
public sealed class ComparisonResult
{
    /// <summary>
    /// 只在 A 中出现的值。MergeJoin 时为 null。
    /// </summary>
    public ShapeSet? OnlyA { get; init; }

    /// <summary>
    /// 只在 B 中出现的值。MergeJoin 时为 null。
    /// </summary>
    public ShapeSet? OnlyB { get; init; }

    public long OnlyACount { get; init; }

    public long OnlyBCount { get; init; }

    public long BothCount { get; init; }

    public long TotalA => OnlyACount + BothCount;

    public long TotalB => OnlyBCount + BothCount;

    /// <summary>
    /// 两个集合逐项相等（既没有 OnlyA，也没有 OnlyB）。
    /// </summary>
    public bool AreEqual => OnlyACount == 0 && OnlyBCount == 0;

    public bool HasDifferenceSets => OnlyA is not null && OnlyB is not null;

    public string Describe()
        => $"OnlyA={OnlyACount}, OnlyB={OnlyBCount}, Both={BothCount}";
}
