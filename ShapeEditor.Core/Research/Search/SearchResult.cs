using ShapeEditor.Core.Research.Sets;

namespace ShapeEditor.Core.Search;

/// <summary>
/// 搜索结果。
///
/// Core 层只返回数据集合和统计信息，不直接写文件。
/// App / Tools / CLI 层负责把这些集合写成 raw bin 或正式 bin。
///
/// 注意：
/// - 三个属性都是不可变 ShapeSet；Halves 保留搜索时插入顺序，Corners/Shapes
///   的枚举顺序与底层哈希表一致（搜索器调用 Run 后不再修改它们）。
/// - 服务层可以继续用 ShapeSet 做集合运算，不需要重新物化。
/// </summary>
public sealed class SearchResult
{
    public required ShapeSet Corners { get; init; }

    public required ShapeSet Halves { get; init; }

    public required ShapeSet UnswappableShapes { get; init; }

    public required SearchStatistics Statistics { get; init; }

    /// <summary>
    /// 可选的诊断信息；只有 <see cref="SearchOptions.CollectDiagnostics"/> 打开时才有值。
    /// 不参与任何结果语义。
    /// </summary>
    public SearchDiagnostics? Diagnostics { get; init; }
}
