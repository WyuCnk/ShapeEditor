using ShapeEditor.Core.Research.Sets;

namespace ShapeEditor.Core.Research.Verify;

/// <summary>
/// 批量校验报告。
///
/// 流式校验时 TotalCount 等于已处理数量（输入流没有 header 时无法预先知道总数）；
/// 集合版会填真实总数。
///
/// FailedShapes 是“失败样本”，最多 FailedShapeSampleLimit 个；
/// FailedCount 始终是精确失败数。这样全量校验 2.5 亿项时不会因为保存所有失败而爆内存。
/// </summary>
public sealed class VerifyReport
{
    public required string ExperimentName { get; init; }

    public required string ExperimentDescription { get; init; }

    public required long TotalCount { get; init; }

    public required long ProcessedCount { get; init; }

    public required long PassedCount { get; init; }

    public required long FailedCount { get; init; }

    /// <summary>
    /// 失败样本集合（可能只是前 N 个）。
    /// </summary>
    public required ShapeSet FailedShapes { get; init; }

    public required IReadOnlyDictionary<string, long> RuleFailureCounts { get; init; }

    public required IReadOnlyList<string> RuleSnapshot { get; init; }

    public string? FirstFailureCode { get; init; }

    public IReadOnlyList<string> FirstFailureRuleIds { get; init; } = [];

    public long FailedShapeSampleLimit { get; init; }

    /// <summary>
    /// FailedShapes 是否因为采样上限而少于真实失败数。
    /// </summary>
    public bool FailedShapesAreSampled => FailedCount > FailedShapes.Count;

    public TimeSpan Elapsed { get; init; }

    public bool AllPassed => FailedCount == 0;

    public string Describe()
        => $"{ExperimentName}: {PassedCount}/{ProcessedCount} 通过，" +
           $"{FailedCount} 失败，用时 {Elapsed}";
}
