using ShapeEditor.Core.Search;

namespace ShapeEditor.Core.Research.Verify;

/// <summary>
/// 批量校验选项。
/// </summary>
public sealed class VerifyOptions
{
    /// <summary>
    /// 实验名，必须存在于 ExperimentRegistry。
    /// </summary>
    public string Experiment { get; init; } = "canonical";

    /// <summary>
    /// 坍落稳定判据使用的数据集维度。
    /// </summary>
    public SearchDataset Dataset { get; init; } = SearchDataset.Grouped;

    /// <summary>
    /// 发现首个失败后是否立即停止。
    /// 研究实验通常开启；完整统计时关闭。
    /// </summary>
    public bool StopOnFirstFailure { get; init; }

    /// <summary>
    /// 每处理多少个图形上报一次进度；&lt;= 0 表示不按数量上报。
    /// </summary>
    public long ProgressInterval { get; init; } = 1_000_000;

    public IProgress<VerifyProgress>? Progress { get; init; }

    /// <summary>
    /// 最多保留多少个失败样本到 VerifyReport.FailedShapes。
    /// 0 表示不保留样本（只保留计数）；默认 1024，保证流式校验内存有界。
    /// </summary>
    public int FailedShapeSampleLimit { get; init; } = 1024;
}

/// <summary>
/// 校验进度快照。
/// </summary>
public readonly record struct VerifyProgress(
    long ProcessedCount,
    long TotalCount,
    long PassedCount,
    long FailedCount,
    long ManagedMemoryBytes,
    TimeSpan Elapsed);
