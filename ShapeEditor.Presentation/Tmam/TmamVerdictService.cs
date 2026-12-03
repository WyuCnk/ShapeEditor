using System.Diagnostics;
using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Presentation.Tmam;

/// <summary>
/// 严格版 TMAM 判定的服务层封装：把 <see cref="Solver4.Solve"/> 的结论投影成
/// 页面可用的 <see cref="TmamVerdictView"/>。
///
/// <para><b>严格版口径</b>：只用默认 <see cref="Solver4Options"/>，即</para>
/// <list type="bullet">
/// <item>不传 <see cref="Solver4Options.Halves"/>（<c>halves.bin</c> 白名单），
/// 半形可造性靠「规则 A + 整半稳定」与真实通用构造，不查表；</item>
/// <item><see cref="Solver4Options.SelfVerify"/> 保持默认（关闭），
/// 但本服务在外层对每条 <c>Solved</c> 配方再跑一次
/// <see cref="Replay.Verify"/>（与 <c>docs/solver4-report.md</c> 的「外层回放兜底」一致），
/// 回放不通过就报「回放失败」，绝不谎报可做；</item>
/// <item>不改 <see cref="Solver4"/> / <see cref="ShapePhysics"/> 的任何判定语义。</item>
/// </list>
///
/// <para><b>覆盖范围</b>：Solver4 只覆盖 4 象限。
/// 其它象限数直接给出「不支持」的结论，不抛异常（也不调用求解器）。</para>
/// </summary>
public static class TmamVerdictService
{
    /// <summary>求解器覆盖的象限数（= <see cref="Solver4.SupportedPartCount"/>）。</summary>
    public const int SupportedPartCount = Solver4.SupportedPartCount;

    /// <summary>求解失败 / 异常时用的结论文案：既不能证明可做也不能证明不可做。</summary>
    public const string UnknownOutcomeText = "未证明";

    /// <summary>
    /// 对一个图形跑严格版 TMAM 判定。任何情况下都返回视图，不抛异常。
    /// </summary>
    public static TmamVerdictView Evaluate(
        ShapeDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var stopwatch = Stopwatch.StartNew();

        // 4 象限以外：Solver4 没有覆盖，直接给「仅支持 4 象限」，不进入求解。
        if (document.PartCount != SupportedPartCount)
        {
            stopwatch.Stop();

            return new TmamVerdictView(
                "不支持",
                false,
                0,
                0,
                null,
                $"仅支持 4 象限（当前 {document.PartCount} 象限）。",
                Array.Empty<string>(),
                stopwatch.Elapsed.TotalMilliseconds)
            {
                Tone = TmamVerdictView.ToneMuted,
                IsSupported = false
            };
        }

        Solver4Verdict verdict;

        try
        {
            // 严格版：默认选项（无白名单、SelfVerify 关闭）。
            verdict = Solver4.Solve(document);
        }
        catch (Exception exception)
        {
            /*
             * 判定层不应该抛异常；万一抛出也要显示成「未证明」而不是让整页分析失败。
             * 这里不吞掉信息：异常消息原样进 Reason。
             */
            stopwatch.Stop();

            return new TmamVerdictView(
                UnknownOutcomeText,
                false,
                0,
                0,
                null,
                "求解异常：" + exception.Message,
                Array.Empty<string>(),
                stopwatch.Elapsed.TotalMilliseconds)
            {
                Tone = TmamVerdictView.ToneUnproven
            };
        }

        (string outcomeText, string tone) = Describe(verdict.Outcome);

        string reason = verdict.Reason;

        int pinBound;

        try
        {
            pinBound = Solver4.PinBound(document);
        }
        catch
        {
            pinBound = 0;
        }

        /*
         * 外层真实物理回放兜底（SelfVerify 默认关闭，所以这里补一次）：
         * 配方必须从交换起点逐格重算并等于目标，否则降级为「回放失败」。
         */
        if (verdict.Outcome == Solver4Outcome.Solved &&
            verdict.Recipe is not null)
        {
            try
            {
                if (!Replay.Verify(
                        verdict.Recipe,
                        document,
                        out IReadOnlyList<string> errors))
                {
                    outcomeText = "回放失败";
                    tone = TmamVerdictView.ToneUnsolvable;
                    reason = "配方真实物理回放失败：" +
                             string.Join("；", errors);
                }
            }
            catch (Exception exception)
            {
                outcomeText = "回放失败";
                tone = TmamVerdictView.ToneUnsolvable;
                reason = "配方真实物理回放抛出异常：" + exception.Message;
            }
        }

        bool isSolved =
            verdict.Outcome == Solver4Outcome.Solved &&
            outcomeText == "可做";

        stopwatch.Stop();

        return new TmamVerdictView(
            outcomeText,
            isSolved,
            verdict.Rank,
            pinBound,
            DescribeStage(verdict.FailStage),
            reason,
            // 只有真正可做时才展开配方步骤；回放失败时配方不可信，不展示。
            isSolved
                ? DescribeRecipe(verdict.Recipe)
                : Array.Empty<string>(),
            stopwatch.Elapsed.TotalMilliseconds)
        {
            Tone = tone,
            IsSupported = verdict.Outcome != Solver4Outcome.Unsupported,
            Steps = isSolved
                ? DescribeSteps(verdict.Recipe)
                : Array.Empty<TmamRecipeStepView>()
        };
    }

    /// <summary>结论 → 中文文案 + 配色档。</summary>
    public static (string Text, string Tone) Describe(
        Solver4Outcome outcome) =>
        outcome switch
        {
            Solver4Outcome.Solved => ("可做", TmamVerdictView.ToneSolved),
            Solver4Outcome.Unsolvable => ("不可做", TmamVerdictView.ToneUnsolvable),
            Solver4Outcome.HalfUnproven => (UnknownOutcomeText, TmamVerdictView.ToneUnproven),
            Solver4Outcome.Unsupported => ("不支持", TmamVerdictView.ToneMuted),
            Solver4Outcome.ReplayFailed => ("回放失败", TmamVerdictView.ToneUnsolvable),
            _ => ("未知", TmamVerdictView.ToneMuted)
        };

    /// <summary>
    /// 失败阶段 → 中文文案；<see cref="Solver4Stage.None"/> 返回 null（页面不显示这一行）。
    /// 与导出 CSV 的 <c>stage</c> 列一一对应。
    /// </summary>
    public static string? DescribeStage(
        Solver4Stage stage) =>
        stage switch
        {
            Solver4Stage.RuleA => "规则 A",
            Solver4Stage.Support => "含针稳态类 K",
            Solver4Stage.Start => "交换起点",
            Solver4Stage.Tail => "尾部逆推",
            Solver4Stage.Replay => "真实物理回放",
            Solver4Stage.TemplateMissing => "半形模板缺失",
            _ => null
        };

    /// <summary>
    /// 配方 → 真实回放顺序的步骤标题列表（复用
    /// <see cref="Replay.Flatten"/>，与探针 / 报告里的顺序完全一致）。
    /// </summary>
    public static IReadOnlyList<string> DescribeRecipe(
        Recipe? recipe)
    {
        if (recipe is null)
        {
            return Array.Empty<string>();
        }

        IReadOnlyList<RecipeStep> steps = Replay.Flatten(recipe);

        var lines = new List<string>(steps.Count);

        foreach (RecipeStep step in steps)
        {
            lines.Add(step.Title);
        }

        return lines;
    }

    /// <summary>
    /// 配方 → 带前态 / 产物的步骤视图（复用
    /// <see cref="Replay.FlattenDetailed"/>，按配方节点实例去重）。
    ///
    /// <para>
    /// 与 <see cref="DescribeRecipe"/> 的顺序、条数完全一致；区别只是多带了
    /// 前态缩略图、工序类型与「见第 n 步」引用信息。
    /// </para>
    /// </summary>
    public static IReadOnlyList<TmamRecipeStepView> DescribeSteps(
        Recipe? recipe)
    {
        if (recipe is null)
        {
            return Array.Empty<TmamRecipeStepView>();
        }

        IReadOnlyList<RecipeStepInfo> steps = Replay.FlattenDetailed(recipe);

        var views = new List<TmamRecipeStepView>(steps.Count);

        for (int index = 0; index < steps.Count; index++)
        {
            RecipeStepInfo step = steps[index];

            views.Add(
                new TmamRecipeStepView(
                    index + 1,
                    step.Title,
                    TmamRecipeStepView.KindName(step.Kind, step.IsWaste),
                    step.Input,
                    step.Shape,
                    step.IsWaste,
                    step.SeeStep,
                    step.Block));
        }

        return views;
    }
}
