using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Engine;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Research.Sets;
using ShapeEditor.Core.Search;

namespace ShapeEditor.Core.Research.Verify;

/// <summary>
/// 批量黑箱校验服务。
///
/// 三个入口：
/// - Run(IEnumerable&lt;ulong[]&gt;, Func&lt;ShapeDocument,bool&gt;, ...)：
///   最通用的流式入口，适合“能不能被 solver 处理”这类黑箱判据；
/// - Run(IEnumerable&lt;ulong[]&gt;, VerifyOptions, ...)：
///   规则来自 ExperimentRegistry（设计决策 4），服务不 new 规则；
/// - Run(ShapeSet, ...)：集合版便捷入口，内部仍走批次流，不 ToArray。
///
/// 内存模型：
/// - 校验是流式的：只保留计数 + 最多 FailedShapeSampleLimit 个失败样本；
/// - 不会把输入批次全部攒回一个集合。
/// </summary>
public sealed class VerifyService
{
    /// <summary>
    /// 流式黑箱校验。
    ///
    /// 每个 ulong 先转成 ShapeDocument 再调用 check；
    /// 适合 solver / 复杂判据。批次数由调用方控制。
    /// </summary>
    public VerifyReport Run(
        IEnumerable<ulong[]> batches,
        ShapeConfig config,
        Func<ShapeDocument, bool> check,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batches);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(check);

        var ruleFailureCounts = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["check"] = 0,
        };

        List<string>? Evaluate(ulong value)
        {
            ShapeDocument document = ShapeBridge.ToDocument(value, config);

            if (check(document))
                return null;

            ruleFailureCounts["check"]++;
            return ["check"];
        }

        return RunCore(
            batches,
            config,
            experimentName: "custom",
            experimentDescription: "调用方提供的 Func<ShapeDocument,bool> 黑箱判据。",
            ruleSnapshot:
            [
                "Experiment=custom",
                "Target=ShapeDocument",
                "Check=caller-provided Func<ShapeDocument,bool>",
            ],
            Evaluate,
            ruleFailureCounts,
            knownTotal: null,
            options: null,
            cancellationToken);
    }

    /// <summary>
    /// 规则流式校验：规则按名字从 ExperimentRegistry 取。
    /// </summary>
    public VerifyReport Run(
        IEnumerable<ulong[]> batches,
        ShapeConfig config,
        VerifyOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batches);
        ArgumentNullException.ThrowIfNull(config);

        return RunRuleBatches(
            batches,
            config,
            options,
            knownTotal: null,
            cancellationToken);
    }

    /// <summary>
    /// 集合版规则校验；内部调用 set.Stream()，不会 ToArray。
    /// </summary>
    public VerifyReport Run(
        ShapeSet set,
        ShapeConfig config,
        VerifyOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(config);

        return RunRuleBatches(
            set.Stream(),
            config,
            options,
            knownTotal: set.Count,
            cancellationToken);
    }

    /// <summary>
    /// 集合版黑箱校验（逐条走 ShapeDocument）。
    /// </summary>
    public VerifyReport Run(
        ShapeSet set,
        ShapeConfig config,
        Func<ShapeDocument, bool> check,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(set);

        return Run(
            set.Stream(),
            config,
            check,
            cancellationToken);
    }

    private VerifyReport RunRuleBatches(
        IEnumerable<ulong[]> batches,
        ShapeConfig config,
        VerifyOptions? options,
        long? knownTotal,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        options ??= new VerifyOptions();

        ExperimentDefinition experiment = ExperimentRegistry.Get(options.Experiment);

        ShapeEngine engine = options.Dataset switch
        {
            SearchDataset.Grouped => ShapeEngine.Grouped(config),
            SearchDataset.Simplified => ShapeEngine.Simplified(config),
            _ => throw new ArgumentOutOfRangeException(
                nameof(options),
                options.Dataset,
                "未知的 SearchDataset。"),
        };

        var context = new ShapeRuleContext(config, engine);
        IReadOnlyList<IShapeSetRule> rules = experiment.Rules;

        var ruleFailureCounts = new Dictionary<string, long>(
            rules.Count,
            StringComparer.Ordinal);

        foreach (IShapeSetRule rule in rules)
            ruleFailureCounts[rule.Id] = 0;

        List<string>? Evaluate(ulong value)
        {
            List<string>? failedRuleIds = null;

            foreach (IShapeSetRule rule in rules)
            {
                if (rule.IsSatisfied(value, context))
                    continue;

                ruleFailureCounts[rule.Id]++;

                failedRuleIds ??= new List<string>();
                failedRuleIds.Add(rule.Id);
            }

            return failedRuleIds;
        }

        return RunCore(
            batches,
            config,
            experiment.Name,
            experiment.Description,
            experiment.GetRuleSnapshot(),
            Evaluate,
            ruleFailureCounts,
            knownTotal,
            options,
            cancellationToken);
    }

    private static VerifyReport RunCore(
        IEnumerable<ulong[]> batches,
        ShapeConfig config,
        string experimentName,
        string experimentDescription,
        IReadOnlyList<string> ruleSnapshot,
        Func<ulong, List<string>?> evaluate,
        Dictionary<string, long> ruleFailureCounts,
        long? knownTotal,
        VerifyOptions? options,
        CancellationToken cancellationToken)
    {
        int sampleLimit = options?.FailedShapeSampleLimit ?? 1024;

        if (sampleLimit < 0)
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "FailedShapeSampleLimit 不能为负数。");

        var failedSamples = new List<ulong>(Math.Min(sampleLimit, 1024));

        long processed = 0;
        long passed = 0;
        long failed = 0;
        long nextProgress = options is { ProgressInterval: > 0 }
            ? options.ProgressInterval
            : long.MaxValue;

        string? firstFailureCode = null;
        IReadOnlyList<string> firstFailureRules = [];
        bool stopRequested = false;

        DateTime begin = DateTime.Now;

        ReportProgress(options?.Progress, processed, 0, passed, failed, begin);

        foreach (ulong[] batch in batches)
        {
            if (batch is null)
                throw new InvalidOperationException("批次流包含 null 批次。");

            foreach (ulong value in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();

                processed++;

                List<string>? failedRuleIds = evaluate(value);

                if (failedRuleIds is null)
                {
                    passed++;
                }
                else
                {
                    failed++;

                    if (failedSamples.Count < sampleLimit)
                        failedSamples.Add(value);

                    if (firstFailureCode is null)
                    {
                        firstFailureCode = ShapeBridge.ToShortCode(value, config);
                        firstFailureRules = failedRuleIds;
                    }

                    if (options is { StopOnFirstFailure: true })
                    {
                        stopRequested = true;
                        break;
                    }
                }

                if (processed >= nextProgress)
                {
                    nextProgress += options!.ProgressInterval;

                    ReportProgress(
                        options.Progress,
                        processed,
                        knownTotal ?? 0,
                        passed,
                        failed,
                        begin);
                }
            }

            if (stopRequested)
                break;
        }

        DateTime end = DateTime.Now;

        ReportProgress(
            options?.Progress,
            processed,
            knownTotal ?? processed,
            passed,
            failed,
            begin);

        return new VerifyReport
        {
            ExperimentName = experimentName,
            ExperimentDescription = experimentDescription,
            TotalCount = knownTotal ?? processed,
            ProcessedCount = processed,
            PassedCount = passed,
            FailedCount = failed,
            FailedShapes = new ShapeSet(failedSamples),
            RuleFailureCounts = ruleFailureCounts,
            RuleSnapshot = ruleSnapshot,
            FirstFailureCode = firstFailureCode,
            FirstFailureRuleIds = firstFailureRules,
            FailedShapeSampleLimit = sampleLimit,
            Elapsed = end - begin,
        };
    }

    private static void ReportProgress(
        IProgress<VerifyProgress>? progress,
        long processed,
        long total,
        long passed,
        long failed,
        DateTime begin)
    {
        progress?.Report(
            new VerifyProgress(
                processed,
                total,
                passed,
                failed,
                GC.GetTotalMemory(forceFullCollection: false),
                DateTime.Now - begin));
    }
}
