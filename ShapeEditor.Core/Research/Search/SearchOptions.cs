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

    /// <summary>
    /// 已不再使用：入队标记并入 _shapes 的槽位状态后，
    /// 搜索器不再维护独立的 queueSet。保留该属性只为兼容旧调用方。
    /// </summary>
    public int QueueSetInitialCapacity { get; init; } = 1_000_000;
    public int TempInitialCapacity { get; init; } = 1024;

    /// <summary>
    /// 两半组合去重缓存的容量上限（元素数）；0 表示关闭。
    ///
    /// 默认关闭：4q3l 实测「同一 canonical 组合值跨批次重复」命中为 0，
    /// 说明 _temp 的批内去重已经足够，全局缓存只会白占内存。
    /// 该开关保留用于其它配置的实验；打开后遍历计数会按缓存值补回，
    /// 结果集合与顺序不变，内存占用有确定上界。
    /// </summary>
    public int CombinedDedupCapacity { get; init; }

    /// <summary>
    /// Enqueue 路径「已确认可交换」正缓存的位数；0 表示关闭。
    ///
    /// Combinable 只会从 false 变成 true（half 集合只增不减），
    /// 因此只缓存 true 是永远安全的；命中时省掉一次完整的半边判定。
    /// 默认 20 位（约 8MB）。
    /// </summary>
    public int CombinableCacheBits { get; init; } = 20;

    /// <summary>
    /// 是否采集阶段性耗时 / 调用计数 / 集合占用 / GC 统计。
    ///
    /// 默认关闭：关闭时热路径只多一个分支，搜索结果不受影响。
    /// 打开后结果会写入 <see cref="SearchResult.Diagnostics"/>。
    /// </summary>
    public bool CollectDiagnostics { get; init; }

    /// <summary>
    /// 日志回调。
    /// 为空时不输出。
    /// App 层通常传 Console.WriteLine。
    /// </summary>
    public Action<string>? Logger { get; init; }
}