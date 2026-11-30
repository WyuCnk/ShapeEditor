namespace ShapeEditor.Core.Search;

/// <summary>
/// 不可交换图形搜索选项。
/// 
/// 这些参数主要用于控制初始容量和日志步长。
/// 默认值沿用旧项目的 memory-safe searcher。
/// </summary>
public sealed class SearchOptions
{
    /// <summary>
    /// 搜索层数。
    ///
    /// P0 的 UnswappableShapeSearcher 只把这项当作数据，不参与算法；
    /// P1 的 UnswappableSearchService 用它构造 ShapeConfig。
    /// </summary>
    public int Layer { get; init; } = 4;

    /// <summary>
    /// 每层象限数（必须为正偶数）。
    /// </summary>
    public int Part { get; init; } = 4;

    /// <summary>
    /// 数据集维度：Grouped / Simplified。
    /// 对应旧项目的 grouped-search / simplified-search。
    /// </summary>
    public SearchDataset Dataset { get; init; } = SearchDataset.Grouped;

    /// <summary>
    /// 每遍历多少等价图形打印一次日志并上报进度。
    /// 小于等于 0 表示不打印日志，也不按数量上报进度。
    /// </summary>
    public long PerLogCount { get; init; } = 10_000_000;

    /// <summary>
    /// 进度回调。为空时不上报。
    /// 搜索是单线程的，回调也在搜索线程上执行，不会并发。
    /// </summary>
    public IProgress<SearchProgress>? Progress { get; init; }

    public int ShapeSetInitialCapacity { get; init; } = 1_000_000;

    public int HalfIndexInitialCapacity { get; init; } = 100_000;

    public int QuarterSetInitialCapacity { get; init; } = 1024;

    public int QueueInitialCapacity { get; init; } = 1_000_000;

    public int QueueSetInitialCapacity { get; init; } = 1_000_000;

    public int TempInitialCapacity { get; init; } = 1024;

    /// <summary>
    /// 日志回调。
    /// 为空时不输出。
    /// App 层通常传 Console.WriteLine。
    /// </summary>
    public Action<string>? Logger { get; init; }
}