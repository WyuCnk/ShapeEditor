namespace ShapeEditor.Core.Search;

/// <summary>
/// 搜索结果。
/// 
/// Core 层只返回数据集合和统计信息，不直接写文件。
/// App / Tools 层负责把这些集合写成 raw bin。
/// 
/// 注意：
/// 这些 IEnumerable 通常背后是搜索器内部集合，
/// 应在搜索器对象仍存活时消费。
/// </summary>
public sealed class SearchResult
{
    public required IEnumerable<ulong> Corners { get; init; }

    public required IEnumerable<ulong> Halves { get; init; }

    public required IEnumerable<ulong> UnswappableShapes { get; init; }

    public required SearchStatistics Statistics { get; init; }
}