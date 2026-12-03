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
    /// 是否用分层位集（<see cref="ShapeEditor.Core.Collections.HierarchicalBitset"/>）
    /// 替换 <c>_shapes</c> 的 <see cref="ShapeEditor.Core.Collections.ULongHashSet"/>。
    ///
    /// 默认关闭：保证现有 4q4l 的 6 文件 SHA256 回归基线可逐字节复现。
    /// 打开后：
    /// - 键空间按 Part * Layer * 2 bit 自动确定（4q4l=32、4q5l=40、4q6l=48、4q8l=64）；
    /// - 内存约为哈希表的 1/3～1/4（4q5l 约 0.9 GB，见 docs/search-optimization-plan.md）；
    /// - 串行模式下会用一份「操作顺序日志」在结束时重放出与旧实现完全相同的
    ///   raw 输出顺序（只影响 <c>shapes-raw</c>；日志超出预算时退化为升序）。
    /// </summary>
    public bool UseBitset { get; init; }

    /// <summary>
    /// 分块位集的层数配置（从高位到低位每层消费多少 bit，总和必须等于键位数）。
    /// 为空时使用默认值：每层最多 8 bit（4q4l=[8,8,8,8]、4q5l=[8,8,8,8,8]）。
    ///
    /// 只在 <see cref="UseBitset"/> 打开时生效，用于内存/速度实验。
    /// </summary>
    public IReadOnlyList<int>? BitsetBitsPerLevel { get; init; }

    /// <summary>
    /// 串行位集模式保存多少个「插入/删除」操作，用于重放旧的哈希表 raw 顺序。
    ///
    /// 默认 8,000,000：4q4l（约 200 万插入）可以完整重放；
    /// 4q5l（约 2.5 亿插入）会超预算，此时不保存顺序日志，raw 输出按升序写出。
    /// 设为 0 表示完全不保存（内存最省，但 <c>shapes-raw</c> 顺序会变）。
    /// </summary>
    public int BitsetOrderLogCapacity { get; init; } = 8_000_000;

    /// <summary>
    /// 并行度（线程数）。默认 1 = 串行，保持现有语义与输出顺序。
    ///
    /// 大于 1 时自动启用位集（哈希表不是线程安全的），只支持 Part == 4；
    /// 两半组合的「生成」阶段按 i 分块并行，ProcessShape 按波并行；
    /// 输出集合与串行一致，但 <c>shapes-raw</c> 的写入顺序会变。
    /// </summary>
    public int Parallelism { get; init; } = 1;

    /// <summary>
    /// 采样上限：已访问图形数达到该值后提前停止（0 = 不限制）。
    ///
    /// 只用于 4q5l 这类超大配置的小样本内存/速度评估（例如 500 万条），
    /// 不参与生产语义；提前停止时结果集合是不完整的。
    /// </summary>
    public long MaxShapes { get; init; }

    /// <summary>
    /// 是否采集阶段性耗时 / 调用计数 / 集合占用 / GC 统计。
    ///
    /// 默认关闭：关闭时热路径只多一个分支，搜索结果不受影响。
    /// 打开后结果会写入 <see cref="SearchResult.Diagnostics"/>。
    /// 并行模式下内部调用计数会关闭（避免原子操作拖慢热路径），
    /// 阶段耗时仍然采集。
    /// </summary>
    public bool CollectDiagnostics { get; init; }

    /// <summary>
    /// 日志回调。
    /// 为空时不输出。
    /// App 层通常传 Console.WriteLine。
    /// </summary>
    public Action<string>? Logger { get; init; }
}