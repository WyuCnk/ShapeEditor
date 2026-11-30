namespace ShapeEditor.Core.Search;

/// <summary>
/// 搜索统计信息。
/// </summary>
public sealed class SearchStatistics
{
    /// <summary>
    /// 遍历图形数量。
    /// 注意这里按等价类数量累计。
    /// </summary>
    public long TraversedCount { get; init; }

    public int CornerCount { get; init; }

    public int HalfCount { get; init; }

    public int UnswappableShapeCount { get; init; }

    public TimeSpan Elapsed { get; init; }
}