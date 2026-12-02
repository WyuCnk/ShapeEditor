namespace ShapeEditor.Core.Search;

/// <summary>
/// 搜索期单个集合的快照。
///
/// 只在 <see cref="SearchOptions.CollectDiagnostics"/> 打开时生成，
/// 用于性能/内存分析，不参与搜索算法，也不影响任何输出。
/// </summary>
/// <param name="Name">字段名，例如 _shapes。</param>
/// <param name="Count">有效元素数。</param>
/// <param name="Capacity">底层数组槽位数（哈希表含 tombstone）。</param>
/// <param name="EstimatedBytes">内部数组的估算字节数（不含对象头）。</param>
/// <param name="UsedSlots">哈希表实际占用的槽位数；非哈希集合为 -1。</param>
public readonly record struct SearchCollectionSnapshot(
    string Name,
    int Count,
    int Capacity,
    long EstimatedBytes,
    int UsedSlots = -1);

/// <summary>
/// 抽样得到的子阶段耗时估计。
///
/// 热路径按固定间隔（例如每 128 次 ProcessShape）开一次计时器，
/// 再用「样本均值 × 总次数」外推总耗时；只用于定位热点，不是精确计时。
/// </summary>
/// <param name="Name">子阶段名。</param>
/// <param name="EstimatedSeconds">外推后的总秒数。</param>
/// <param name="Share">占所属阶段的比例（0..1）。</param>
public readonly record struct SearchStageTiming(
    string Name,
    double EstimatedSeconds,
    double Share);

/// <summary>
/// 一次搜索的阶段性耗时、调用计数、集合占用与 GC 统计。
///
/// 设计约束：
/// - 默认关闭（<see cref="SearchOptions.CollectDiagnostics"/> = false），
///   关闭时热路径只多一个「未命中」的分支，不改变任何搜索结果；
/// - 本类只承载观测数据，搜索器不会读取它来做决策。
/// </summary>
public sealed class SearchDiagnostics
{
    /// <summary>角搜索（SearchCorners）耗时。</summary>
    public TimeSpan CornerSearch { get; init; }

    /// <summary>半边预计算（由角两两组合成半边）耗时。</summary>
    public TimeSpan HalfPrecompute { get; init; }

    /// <summary>主体 BFS 中「两半组合」分支累计耗时。</summary>
    public TimeSpan HalfCombinationLoop { get; init; }

    /// <summary>主体 BFS 中「队列出队」分支累计耗时。</summary>
    public TimeSpan QueueDrainLoop { get; init; }

    /// <summary>从 Run 开始到主循环结束的总耗时。</summary>
    public TimeSpan TotalSearch { get; init; }

    /// <summary>两半组合分支产生的候选对数量（每个 half × variant 记一次）。</summary>
    public long HalfPairCandidates { get; init; }

    /// <summary>ProcessShape 调用次数。</summary>
    public long ProcessShapeCalls { get; init; }

    /// <summary>由两半组合分支触发的 ProcessShape 次数。</summary>
    public long ProcessShapeFromHalfLoop { get; init; }

    /// <summary>由队列出队触发的 ProcessShape 次数。</summary>
    public long ProcessShapeFromQueue { get; init; }

    /// <summary>Enqueue 调用次数。</summary>
    public long EnqueueCalls { get; init; }

    /// <summary>Combinable 调用次数。</summary>
    public long CombinableCalls { get; init; }

    /// <summary>EquivalentShapeValue（canonical 化）调用次数。</summary>
    public long CanonicalizeCalls { get; init; }

    /// <summary>CutValue 调用次数。</summary>
    public long CutCalls { get; init; }

    /// <summary>PinValue 调用次数。</summary>
    public long PinCalls { get; init; }

    /// <summary>CrystallizeValue 调用次数。</summary>
    public long CrystallizeCalls { get; init; }

    /// <summary>QuickStackWithEmptyValue 调用次数。</summary>
    public long StackCalls { get; init; }

    /// <summary>Queue 出队次数。</summary>
    public long QueueDequeues { get; init; }

    /// <summary>单层积木堆叠结果等于源图形的次数（这些 Enqueue 可合并为一次）。</summary>
    public long StackSameValueCalls { get; init; }

    /// <summary>组合去重命中次数（跳过重复 ProcessShape）。</summary>
    public long DedupHits { get; init; }

    /// <summary>Enqueue 正缓存命中次数（省掉 Combinable）。</summary>
    public long CombinableCacheHits { get; init; }

    /// <summary>Enqueue 正缓存未命中次数。</summary>
    public long CombinableCacheMisses { get; init; }

    /// <summary>去重缓存是否已因达到容量上限而关闭。</summary>
    public bool DedupSaturated { get; init; }

    /// <summary>去重缓存元素数。</summary>
    public int DedupCount { get; init; }

    /// <summary>去重缓存容量。</summary>
    public int DedupCapacity { get; init; }

    /// <summary>去重缓存估算字节数。</summary>
    public long DedupEstimatedBytes { get; init; }

    /// <summary>Queue 长度峰值。</summary>
    public long QueueMaxCount { get; init; }

    /// <summary>_temp 集合长度峰值。</summary>
    public long TempMaxCount { get; init; }

    /// <summary>_halves 列表长度峰值。</summary>
    public long HalvesMaxCount { get; init; }

    /// <summary>_shapes 集合长度峰值。</summary>
    public long ShapesMaxCount { get; init; }

    /// <summary>GC 第 0 代回收次数。</summary>
    public int Gen0Collections { get; init; }

    /// <summary>GC 第 1 代回收次数。</summary>
    public int Gen1Collections { get; init; }

    /// <summary>GC 第 2 代回收次数。</summary>
    public int Gen2Collections { get; init; }

    /// <summary>GC 累计暂停时间。</summary>
    public TimeSpan GCTotalPause { get; init; }

    /// <summary>进程累计托管分配字节数（GC.GetTotalAllocatedBytes）。</summary>
    public long TotalAllocatedBytes { get; init; }

    /// <summary>搜索期各集合快照；顺序固定，便于报告。</summary>
    public IReadOnlyList<SearchCollectionSnapshot> Collections { get; init; } = [];

    /// <summary>抽样外推的子阶段耗时；只在诊断打开时生成。</summary>
    public IReadOnlyList<SearchStageTiming> SubStages { get; init; } = [];

    /// <summary>
    /// 每条已遍历记录的平均耗时（TotalSearch / TraversedCount）。
    /// TraversedCount 为 0 时返回 0。
    /// </summary>
    public TimeSpan PerTraversedRecord(long traversedCount)
    {
        if (traversedCount <= 0)
            return TimeSpan.Zero;

        return TimeSpan.FromTicks(TotalSearch.Ticks / traversedCount);
    }

    /// <summary>
    /// 每条不可交换图形的平均耗时（TotalSearch / shapeCount）。
    /// </summary>
    public TimeSpan PerShapeRecord(int shapeCount)
    {
        if (shapeCount <= 0)
            return TimeSpan.Zero;

        return TimeSpan.FromTicks(TotalSearch.Ticks / shapeCount);
    }
}
