namespace ShapeEditor.Core.Engine;

/// <summary>
/// 坍塌结果。
/// 
/// Value:
/// - 坍塌后的图形值。
/// 
/// ExistsFall:
/// - 本次坍塌过程中是否发生了下落。
/// - 搜索主流程通常只需要 Value。
/// - 调试或后续规则可能需要知道是否发生下落。
/// </summary>
public readonly record struct CollapseResult(
    ulong Value,
    bool ExistsFall);