namespace ShapeEditor.Core.Search;

/// <summary>
/// 搜索数据集维度。
///
/// 旧项目用命令名区分（grouped-search / simplified-search），
/// 新架构把它压成 SearchOptions 的一个参数（设计决策 3）。
/// </summary>
public enum SearchDataset
{
    /// <summary>带粘连组语义的坍落模型。</summary>
    Grouped = 0,

    /// <summary>只按地面传播支撑的坍落模型。</summary>
    Simplified = 1,
}

/// <summary>
/// 搜索阶段。
/// </summary>
public enum SearchPhase
{
    CornerSearch = 0,

    ShapeSearch = 1,

    Completed = 2,
}

/// <summary>
/// 搜索进度快照（只读值类型，便于通过 IProgress 传递）。
/// </summary>
public readonly record struct SearchProgress(
    SearchPhase Phase,
    long TraversedCount,
    int CornerCount,
    int HalfCount,
    int ShapeCount,
    int QueueCount,
    long ManagedMemoryBytes,
    TimeSpan Elapsed);
