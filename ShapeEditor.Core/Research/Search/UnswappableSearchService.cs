using ShapeEditor.Core.Config;
using ShapeEditor.Core.Engine;
using ShapeEditor.Core.Search;

namespace ShapeEditor.Core.Research.Search;

/// <summary>
/// 不可交换图形搜索服务（P1 服务层）。
///
/// 职责：
/// - 接收纯内存的 SearchOptions（layer / part / dataset + 容量 + 进度）；
/// - 选择 Grouped / Simplified 引擎；
/// - 调用 P0 已迁移的 UnswappableShapeSearcher 执行 BFS 闭包；
/// - 返回 SearchResult（三个 ShapeSet + 统计）。
///
/// 明确不做：
/// - 不读写任何文件（raw / sorted bin 由调用方用 Storage 落盘）；
/// - 不解析命令行参数；
/// - 不重新实现搜索算法。
///
/// 约束提醒：4 象限 5 层（4q5l）峰值约 11 GB，只能在明确允许的机器上跑。
/// 本服务不提供“自动选择 4q4l”的隐式行为，调用方必须显式传 Layer/Part。
/// </summary>
public sealed class UnswappableSearchService
{
    /// <summary>
    /// 执行一次完整的不可交换图形搜索。
    /// </summary>
    /// <param name="options">搜索参数；为 null 时使用默认值（4 象限 4 层 / Grouped）。</param>
    /// <param name="cancellationToken">取消令牌；搜索会在角搜索和主循环里检查。</param>
    public SearchResult Run(
        SearchOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new SearchOptions();

        if (options.Layer <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Layer 必须大于 0。");

        if (options.Part <= 0 || options.Part % 2 != 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Part 必须为正偶数。");

        var config = new ShapeConfig(options.Layer, options.Part);

        ShapeEngine engine = options.Dataset switch
        {
            SearchDataset.Grouped => ShapeEngine.Grouped(config),
            SearchDataset.Simplified => ShapeEngine.Simplified(config),
            _ => throw new ArgumentOutOfRangeException(
                nameof(options),
                options.Dataset,
                "未知的 SearchDataset。"),
        };

        cancellationToken.ThrowIfCancellationRequested();

        var searcher = new UnswappableShapeSearcher(
            engine,
            options,
            cancellationToken);

        return searcher.Run();
    }
}
