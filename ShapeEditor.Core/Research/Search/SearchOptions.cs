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
    /// 每遍历多少等价图形打印一次日志。
    /// 小于等于 0 表示不打印进度日志。
    /// </summary>
    public long PerLogCount { get; init; } = 10_000_000;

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