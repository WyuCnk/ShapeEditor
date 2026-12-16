using System.Globalization;
using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>G5 的结论类别。</summary>
public enum G5Outcome
{
    /// <summary>AC 类：拆完之后（或原图本身）两半可交换。</summary>
    AcHit,

    /// <summary>BC 类：需要 I2/I3 的填充 / 抬升路径（本轮未实现，不会出现）。</summary>
    BcHit,

    /// <summary>
    /// 当前条件表 / 固定链下判失败（5 层 × 4 象限时 I0–I5 都已跑完，属穷尽否定；
    /// 其它尺寸 I5 会跳过）。
    /// </summary>
    Failed,

    /// <summary>不在框架覆盖范围（G5 是 4 象限特化）。</summary>
    Unsupported,

    /// <summary>
    /// I0：<b>不含任何晶体</b>且稳定 ⇒ 可制作的简单图形（I0 直接结束，不进 I1–I5）。
    /// </summary>
    SimpleSolved,

    /// <summary>
    /// I0：<b>不含任何晶体</b>且不稳定（或空图）⇒ 不可做（I0 直接结束，不进 I1–I5）。
    /// </summary>
    Unsolvable
}

/// <summary>一次求解里单个 iteration 的结论（写进 verdict.Trace / run.log）。</summary>
public sealed class G5IterationResult
{
    public G5IterationResult(
        G5Iteration iteration,
        bool implemented,
        G5Outcome? outcome,
        string stage,
        int attempts,
        int width,
        int hitRulePosition,
        int hitLayer,
        string note,
        G5FailurePoint? failure,
        ShapeDocument? strippedShape = null,
        IReadOnlyList<G5SlotOutcome>? slots = null,
        int rank = 0,
        IReadOnlyList<G5KeyFacts>? layerTrail = null,
        IReadOnlyList<G5TraceStep>? trace = null)
    {
        Iteration = iteration;
        Implemented = implemented;
        Outcome = outcome;
        Stage = stage;
        Attempts = attempts;
        Width = width;
        HitRulePosition = hitRulePosition;
        HitLayer = hitLayer;
        Note = note;
        Failure = failure;
        StrippedShape = strippedShape;
        Slots = slots ?? Array.Empty<G5SlotOutcome>();
        Rank = rank;
        LayerTrail = layerTrail ?? Array.Empty<G5KeyFacts>();
        Trace = trace ?? Array.Empty<G5TraceStep>();
    }

    /// <summary>iteration。</summary>
    public G5Iteration Iteration { get; }

    /// <summary>求值器是否实现了这个 iteration。</summary>
    public bool Implemented { get; }

    /// <summary>结论（未实现时 null）。</summary>
    public G5Outcome? Outcome { get; }

    /// <summary>失败阶段（命中时为空串）。</summary>
    public string Stage { get; }

    /// <summary>尝试次数（本 iteration 查了多少条候选规则）。</summary>
    public int Attempts { get; }

    /// <summary>单步最大候选数（电路宽度指标）。</summary>
    public int Width { get; }

    /// <summary>命中位置（第几条规则，1 起；0 = 默认动作）。</summary>
    public int HitRulePosition { get; }

    /// <summary>命中的层（−1 = 整图伪层）。</summary>
    public int HitLayer { get; }

    /// <summary>说明。</summary>
    public string Note { get; }

    /// <summary>失败定位（命中时为 null）。</summary>
    public G5FailurePoint? Failure { get; }

    /// <summary>
    /// I2 传下来的「原图 − 已拆」图形（给 I3 / I4 当输入；没拆过就是原图）。
    /// 其它 iteration 为 null。
    /// </summary>
    public ShapeDocument? StrippedShape { get; }

    /// <summary>本 iteration 实际调用过的 S1 / S2 槽位钩子（没配置就是空）。</summary>
    public IReadOnlyList<G5SlotOutcome> Slots { get; }

    /// <summary>顶针次数 rank（I3 / I4 的管线给；其它 iteration 恒 0）。</summary>
    public int Rank { get; }

    /// <summary>I2 逐层查表经过的层事实（canonical 坐标，从上到下；给失败报告用）。</summary>
    public IReadOnlyList<G5KeyFacts> LayerTrail { get; }

    /// <summary>管线轨迹（I2 的逐层行 / I3、I4 每一步的图形）。</summary>
    public IReadOnlyList<G5TraceStep> Trace { get; }

    /// <summary>未实现。</summary>
    public static G5IterationResult NotImplemented(G5Iteration iteration, string note)
    {
        return new G5IterationResult(
            iteration,
            false,
            null,
            "not-implemented",
            0,
            0,
            0,
            -1,
            note,
            null);
    }

    /// <summary>
    /// 该 iteration 对本图形<b>不适用</b>（例如 I0 遇到含晶体图形）：
    /// 既不算失败，也不算未实现，直接交给下一个 iteration。
    /// </summary>
    public static G5IterationResult Skip(G5Iteration iteration, string note)
    {
        return new G5IterationResult(
            iteration,
            true,
            null,
            string.Empty,
            0,
            0,
            0,
            -1,
            note,
            null);
    }
}

/// <summary>
/// 失败定位：直接对应 failures.csv 的一行（去掉 index / hex / shortCode）。
/// </summary>
public sealed class G5FailurePoint
{
    public G5FailurePoint(
        G5Iteration iteration,
        string stage,
        int layer,
        string layerKey,
        string localKey,
        string predicateBits,
        string matchedRule,
        string candidateRules,
        int matchedPosition,
        int attempts,
        string note,
        G5KeyFacts? facts = null)
    {
        Iteration = iteration;
        Stage = stage;
        Layer = layer;
        LayerKey = layerKey;
        LocalKey = localKey;
        PredicateBits = predicateBits;
        MatchedRule = matchedRule;
        CandidateRules = candidateRules;
        MatchedPosition = matchedPosition;
        Attempts = attempts;
        Note = note;
        Facts = facts ?? G5KeyFacts.Pseudo;
    }

    /// <summary>失败发生在哪个 iteration。</summary>
    public G5Iteration Iteration { get; }

    /// <summary>
    /// 失败阶段：<c>no-strip</c>（整轮没拆过任何块）/ <c>ac-miss</c>（拆过但 AC 从未成立）
    /// / <c>reject</c>（命中 reject 规则）/ <c>i0-not-swappable</c> / <c>i0-reject</c>
    /// / <c>i0-invalid</c>。
    /// </summary>
    public string Stage { get; }

    /// <summary>层号（0 起）；−1 = 整图伪层。</summary>
    public int Layer { get; }

    /// <summary>层键（<c>L4</c> / <c>L*</c>）。</summary>
    public string LayerKey { get; }

    /// <summary>该层的局部键事实文本（类型 / enable / 支撑标记 / 主水晶塔位 / 顶层晶体）。</summary>
    public string LocalKey { get; }

    /// <summary>谓词库全部谓词的取值（0/1 串，位序见 run.log 的谓词表）。</summary>
    public string PredicateBits { get; }

    /// <summary>实际命中的规则号，或 <c>default</c>。</summary>
    public string MatchedRule { get; }

    /// <summary>反事实提示（谓词翻转会命中哪条规则 / 最近的规则差几位）。</summary>
    public string CandidateRules { get; }

    /// <summary>命中规则位置（1 起；0 = 默认动作）。</summary>
    public int MatchedPosition { get; }

    /// <summary>本 iteration 的尝试次数。</summary>
    public int Attempts { get; }

    /// <summary>附加说明（谓词求值错误等）。</summary>
    public string Note { get; }

    /// <summary>失败层的位事实（enable 等；I0 的整图伪层是空的 <see cref="G5KeyFacts.Pseudo"/>）。</summary>
    public G5KeyFacts Facts { get; }

    /// <summary>一行摘要。</summary>
    public string Describe()
    {
        return $"{Iteration.Name()} {Stage} 层 {LayerKey}；" +
               $"localKey[{LocalKey}] predicateBits[{PredicateBits}] " +
               $"matchedRule={MatchedRule} candidateRules[{CandidateRules}]";
    }
}

/// <summary>一层规则链的求值结果（<see cref="G5Evaluator.EvaluateLayerTable"/> 用）。</summary>
public sealed class G5ChainResult
{
    public G5ChainResult(
        G5Action action,
        int position,
        string matchedRule,
        string? group,
        IReadOnlyList<int> groupPositions,
        string groupNote,
        int consulted)
    {
        Action = action;
        Position = position;
        MatchedRule = matchedRule;
        Group = group;
        GroupPositions = groupPositions;
        GroupNote = groupNote;
        Consulted = consulted;
    }

    /// <summary>生效的动作（组命中时是掩码并集）。</summary>
    public G5Action Action { get; }

    /// <summary>命中的规则位置（组命中时是组内第一条的位置）。</summary>
    public int Position { get; }

    /// <summary>命中显示（规则号 / 组名 / <c>default</c>）。</summary>
    public string MatchedRule { get; }

    /// <summary>命中的组名（null = 单条规则 / 默认）。</summary>
    public string? Group { get; }

    /// <summary>组里命中的规则位置。</summary>
    public IReadOnlyList<int> GroupPositions { get; }

    /// <summary>组并集说明（<c>C00: R1+R2 ⇒ strip:0110</c>）。</summary>
    public string GroupNote { get; }

    /// <summary>本次咨询了几条候选规则。</summary>
    public int Consulted { get; }
}

/// <summary>I2 某层实际执行的决策（局部键 + strip mask），给离线决策统计采样用。</summary>
public sealed record G5LayerDecision(int Layer, G5KeyFacts Facts, int Mask);

/// <summary>G5 的求解结论。</summary>
public sealed class G5Verdict
{
    public G5Verdict(
        G5Outcome outcome,
        G5Iteration? hitIteration,
        int hitRulePosition,
        int hitLayer,
        int attempts,
        int width,
        string reason,
        IReadOnlyList<string>? notes,
        IReadOnlyList<G5IterationResult>? iterations,
        G5FailurePoint? failure,
        G5Precompute? pre,
        int rank = 0,
        int rotation = 0)
    {
        Outcome = outcome;
        HitIteration = hitIteration;
        HitRulePosition = hitRulePosition;
        HitLayer = hitLayer;
        Attempts = attempts;
        Width = width;
        Reason = reason;
        Notes = notes ?? Array.Empty<string>();
        Iterations = iterations ?? Array.Empty<G5IterationResult>();
        Failure = failure;
        Pre = pre;
        Rank = rank;
        Rotation = rotation;
    }

    /// <summary>结论。</summary>
    public G5Outcome Outcome { get; }

    /// <summary>命中的 iteration（失败时 null）。</summary>
    public G5Iteration? HitIteration { get; }

    /// <summary>命中位置（第几条规则，1 起）。</summary>
    public int HitRulePosition { get; }

    /// <summary>命中的层（−1 = 整图伪层）。</summary>
    public int HitLayer { get; }

    /// <summary>总尝试次数。</summary>
    public int Attempts { get; }

    /// <summary>单步最大候选数。</summary>
    public int Width { get; }

    /// <summary>判定说明。</summary>
    public string Reason { get; }

    /// <summary>备注（各 iteration 的失败阶段）。</summary>
    public IReadOnlyList<string> Notes { get; }

    /// <summary>每个 iteration 的结论。</summary>
    public IReadOnlyList<G5IterationResult> Iterations { get; }

    /// <summary>失败定位（成功时为 null）。</summary>
    public G5FailurePoint? Failure { get; }

    /// <summary>预计算（诊断用）。</summary>
    public G5Precompute? Pre { get; }

    /// <summary>顶针次数 rank（I3 / I4 命中时由管线给出；现在恒 0）。</summary>
    public int Rank { get; }

    /// <summary>
    /// 规范化旋转角：原图 → canonical 的旋转量（0..3）。
    /// 日志里的 hex / shortCode 仍是原图；局部键 / 谓词位是 canonical 坐标。
    /// </summary>
    public int Rotation { get; }

    /// <summary>把 canonical 图形旋回原方向（输出用）。</summary>
    public ShapeDocument ToOriginalOrientation(ShapeDocument canonical)
    {
        return G5Normalize.FromCanonical(canonical, Rotation);
    }

    /// <summary>是否命中（AC / BC / 无晶体的简单图形）。</summary>
    public bool IsHit =>
        Outcome is G5Outcome.AcHit or G5Outcome.BcHit or G5Outcome.SimpleSolved;
}

/// <summary>
/// G5 求值器（理论卷 V 相变地图 + 方案 §3 的 iteration 路由）。
///
/// <code>
/// Solve(doc, set)
///   I0 简单图形（无晶体，固定判据）：稳定 ⇒ 可做 / 不稳定 ⇒ 不可做；
///      两个结论都直接结束，不进层表、不算支撑标记、不进 I1–I5
///   I1 初始可交换（固定判据）：原图两半直接可交换 ⇒ 可做
///   I2 拆 hybrid（表驱动）：层初始化 → 预计算 → 从上到下逐层查表 → AC 校验
///   I3/I4 管线（填充 / 抬升 / 顶针 / 堆叠）
///   I5 特殊集固定链（G5Special；只对 5 层 × 4 象限生效）
/// </code>
///
/// <para><b>范围</b>：G5 只讨论「含晶体且含间隙」的图形；无晶体的简单图形
/// 由 I0 直接给结论（见 <see cref="G5Outcome.SimpleSolved"/> /
/// <see cref="G5Outcome.Unsolvable"/>）。</para>
///
/// <para><b>不做 ulong 化</b>：全程只用 <see cref="ShapeDocument"/> 与对象模型。</para>
///
/// <para>线程安全：<see cref="Shared"/> 无状态，所有中间状态都是 Solve 的局部量。</para>
/// </summary>
public sealed class G5Evaluator
{
    /// <summary>无状态单例。</summary>
    public static G5Evaluator Shared { get; } = new();

    /// <summary>
    /// 试验用：外部 I2 剥离掩码（按层返回 4 位掩码，可由 0xF 表示整层）。
    /// 非 null 时，I2 的逐层查表被这份掩码取代（其余流程仍走本引擎：AC 校验、
    /// I3/I4 管线、I5 特殊链）。用于「以推理方 v2 网表的剥离决策驱动我们的验收」。
    /// </summary>
    public static Func<ShapeDocument, int[]>? ExternalStripMasks;

    /// <summary>试验用：外部 I4 抬升表（按 canonical 图形返回）。null = 用条件表里的。</summary>
    public static Func<ShapeDocument, G5LiftPlan?>? ExternalLiftPlan;

    /// <summary>
    /// 试验用：外部 M8 分支（推理方完整 v2）。参数 = (原图, canonical, rotation)；
    /// 返回非 null 表示该图形由 M8 分支接管（回放验收结果），null 表示继续走本引擎。
    /// </summary>
    public static Func<ShapeDocument, ShapeDocument, int, G5Verdict?>? ExternalM8Check;

    /// <summary>
    /// 试验用：外部 I4 前态（已按推理方网表完成搬运的 kept 图形）。
    /// 非 null 时跳过引擎自身的 lift 阶段，直接对这个前态跑 fill → halves → pin-stack。
    /// </summary>
    public static Func<ShapeDocument, ShapeDocument?>? ExternalI4PreState;

    private static readonly G5Pipeline I4NoLiftPipeline = new(
        new G5FillCrystalsStage(),
        new G5HalvesStage(),
        new G5PinStackStage());

    /// <summary>
    /// I2 的空层表：列条件表模式下如果没有给层表，driver 仍需要一个 plan 来取
    /// <c>denyRules</c> / <c>default</c> / S1/S2（这里全空，等价于「没有 deny」）。
    /// </summary>
    private static readonly G5IterationPlan EmptyI2Plan = new(
        G5Iteration.I2,
        null,
        null,
        "列条件表模式：层表只提供 denyRules / default");

    /// <summary>按 I0 → I5 依次尝试，命中即返回（I0 的两个结论都直接结束）。</summary>
    public G5Verdict Solve(
        ShapeDocument document,
        G5ConditionSet set,
        HalfWhitelist? halves = null,
        bool diagnostics = true,
        G5FillMode fillMode = G5FillMode.Old,
        Action<int, G5Rule>? ruleHit = null,
        Action<G5LayerDecision>? layerDecision = null,
        bool fillTrace = false,
        G5RuleStats? ruleStats = null,
        G5ActionObservation? actionObservation = null,
        G5ColumnTableSet? columnTable = null,
        G5ColumnStats? columnStats = null)
    {
        if (document.PartCount != 4)
        {
            return new G5Verdict(
                G5Outcome.Unsupported,
                null,
                0,
                -1,
                0,
                0,
                $"G5 是 4 象限特化框架，当前图 {document.PartCount} 象限，超出覆盖范围。",
                null,
                null,
                null,
                null);
        }

        /*
         * 规范化：把「最高晶体所在象限」旋到 q0，分析全程在 canonical 上做。
         * 不规范化的话，同一个图案旋转 90° 会得到不同的局部键，条件表会膨胀约 4 倍。
         * 注意：日志里的 hex / shortCode 仍是原图；需要展示的图形用
         * G5Verdict.ToOriginalOrientation 旋回去。
         */
        int rotation = G5Normalize.ComputeRotation(document);

        ShapeDocument canonical = rotation == 0
            ? document
            : ShapeOps.Rotate(document, rotation);

        // 试验：外部 M8 分支（完整 v2）——用我们的半形/物理回放来验收。
        if (ExternalM8Check is not null)
        {
            G5Verdict? externalM8 = ExternalM8Check(document, canonical, rotation);

            if (externalM8 is not null)
            {
                return externalM8;
            }
        }

        var predicates = new G5PredicateEvaluator(set);
        var results = new List<G5IterationResult>();

        G5FailurePoint? failure = null;
        G5Precompute? pre = null;
        ShapeDocument? strippedShape = null;

        int totalAttempts = 0;
        int width = 0;

        foreach (G5Iteration iteration in G5Iterations.All)
        {
            G5IterationPlan? plan = set.Plan(iteration);

            G5IterationResult result;

            switch (iteration)
            {
                case G5Iteration.I0:
                    result = EvaluateSimple(canonical);
                    break;

                case G5Iteration.I1:
                    result = EvaluateInitialSwap(canonical);
                    break;

                case G5Iteration.I2:
                    /*
                     * 两种后端：
                     *   层表（默认）：plan 里必须真有 I2 的层表；
                     *   列条件表：plan 只提供 denyRules / S1 / S2 / default，层扫描走列表。
                     */
                    if (columnTable is null && (plan is null || plan.IsBlank))
                    {
                        results.Add(G5IterationResult.NotImplemented(
                            iteration,
                            "条件表里没有 I2 的层表（空表 ⇒ 未配置）"));

                        continue;
                    }

                    if (pre is null)
                    {
                        pre = G5Precompute.Compute(canonical);
                    }

                    result = EvaluateStripHybrid(
                        canonical,
                        plan ?? EmptyI2Plan,
                        predicates,
                        pre,
                        halves,
                        diagnostics,
                        ruleHit,
                        layerDecision,
                        ruleStats,
                        actionObservation,
                        columnTable,
                        columnStats);

                    // 把「已拆集合」传给 I3 / I4（没拆过就是原图）。
                    strippedShape = result.StrippedShape ?? strippedShape;

                    break;

                case G5Iteration.I3:
                    result = EvaluatePipeline(
                        G5Iteration.I3,
                        G5Pipeline.I3,
                        canonical,
                        strippedShape ?? canonical,
                        pre,
                        plan,
                        halves,
                        fillMode,
                        fillTrace,
                        0,
                        ruleStats,
                        actionObservation);

                    break;

                case G5Iteration.I4:
                {
                    G5IterationPlan? i4Plan = plan;
                    G5Pipeline i4Pipeline = G5Pipeline.I4;
                    ShapeDocument i4Current = strippedShape ?? canonical;

                    if (ExternalLiftPlan is not null)
                    {
                        G5LiftPlan? extLift = ExternalLiftPlan(canonical);

                        i4Plan = new G5IterationPlan(
                            G5Iteration.I4,
                            plan?.Layers,
                            plan?.Slots,
                            plan?.Note,
                            extLift);
                    }

                    if (ExternalI4PreState is not null)
                    {
                        ShapeDocument? externalPre = ExternalI4PreState(canonical);

                        if (externalPre is not null)
                        {
                            i4Current = externalPre;
                            i4Pipeline = I4NoLiftPipeline;
                        }
                    }

                    result = EvaluatePipeline(
                        G5Iteration.I4,
                        i4Pipeline,
                        canonical,
                        i4Current,
                        pre,
                        i4Plan,
                        halves,
                        fillMode,
                        fillTrace,
                        1,
                        ruleStats,
                        actionObservation);

                    break;
                }

                case G5Iteration.I5:
                    // I5：4,872 特殊集的固定链；复用外层 canonical 输入。
                    result = EvaluateSpecial(canonical);

                    break;

                default:
                    results.Add(G5IterationResult.NotImplemented(
                        iteration,
                        plan is not null && !plan.IsBlank
                            ? $"求值器还没实现 {iteration.Name()}（条件表有内容也不会执行）"
                            : "条件表里没有这个 iteration（空表 ⇒ 未实现）"));

                    continue;
            }

            results.Add(result);

            totalAttempts += result.Attempts;
            width = Math.Max(width, result.Width);

            if (result.Outcome is G5Outcome.SimpleSolved or G5Outcome.Unsolvable)
            {
                // I0 的正向 / 负向两个结论都直接结束，不进 I1–I5。
                return new G5Verdict(
                    result.Outcome.Value,
                    result.Outcome == G5Outcome.SimpleSolved ? G5Iteration.I0 : (G5Iteration?)null,
                    result.HitRulePosition,
                    result.HitLayer,
                    totalAttempts,
                    width,
                    result.Note,
                    diagnostics ? BuildNotes(results) : Array.Empty<string>(),
                    diagnostics ? results : Array.Empty<G5IterationResult>(),
                    null,
                    null,
                    result.Rank,
                    rotation);
            }

            if (result.Outcome is null)
            {
                // 该 iteration 对本图形不适用（I0 遇到含晶体图形）。
                continue;
            }

            if (result.Outcome is G5Outcome.AcHit or G5Outcome.BcHit)
            {
                return new G5Verdict(
                    result.Outcome.Value,
                    iteration,
                    result.HitRulePosition,
                    result.HitLayer,
                    totalAttempts,
                    width,
                    result.Note,
                    diagnostics ? BuildNotes(results) : Array.Empty<string>(),
                    diagnostics ? results : Array.Empty<G5IterationResult>(),
                    null,
                    diagnostics ? pre : null,
                    result.Rank,
                    rotation);
            }

            if (result.Failure is not null)
            {
                failure = result.Failure;
            }
        }

        pre ??= G5Precompute.Compute(canonical);

        string reason;

        if (failure is not null)
        {
            reason =
                $"全部 iteration 未命中：{failure.Iteration.Name()} 停在 {failure.Stage}" +
                $"（层 {failure.LayerKey}）。I5 是特殊集固定链（只对 5 层 × 4 象限生效）。";
        }
        else
        {
            reason =
                "全部 iteration 未命中：I0–I5 已跑完；" +
                "I5 是特殊集固定链（只对 5 层 × 4 象限生效，其它尺寸跳过）。";
        }

        if (pre.IsEmpty)
        {
            reason = "图形为空（没有任何非空层）。";
        }

        return new G5Verdict(
            G5Outcome.Failed,
            null,
            0,
            -1,
            totalAttempts,
            width,
            reason,
            diagnostics ? BuildNotes(results) : Array.Empty<string>(),
            diagnostics ? results : Array.Empty<G5IterationResult>(),
            failure,
            diagnostics ? pre : null,
            0,
            rotation);
    }

    private static IReadOnlyList<string> BuildNotes(IReadOnlyList<G5IterationResult> results)
    {
        var notes = new List<string>();

        foreach (G5IterationResult result in results)
        {
            if (!result.Implemented)
            {
                notes.Add($"{result.Iteration.Name()} 未实现：{result.Note}");
            }
            else if (result.Outcome is null && result.Stage.Length > 0)
            {
                notes.Add($"{result.Iteration.Name()} 停在 {result.Stage}：{result.Note}");
            }
            else if (result.Stage.Length > 0)
            {
                notes.Add($"{result.Iteration.Name()} 失败阶段 {result.Stage}：{result.Note}");
            }

            foreach (G5SlotOutcome slot in result.Slots)
            {
                notes.Add($"{result.Iteration.Name()} 走了 {slot.Slot}：{slot.Note}");
            }
        }

        return notes;
    }

    #region I0 / I1（固定判据：不看条件表）

    /// <summary>
    /// I0：简单图形（无晶体）。
    ///
    /// <para>依据（理论卷 V 相变地图）：n ≤ 4 任意 H 时 Swap 失稳不可能（全 K），
    /// Stack 产物恒稳定，所以无晶体 + 不稳定只能靠 Stack/Swap ⇒ 产物必稳定 ⇒ 不可做。</para>
    ///
    /// <list type="bullet">
    /// <item>无晶体 + 稳定 ⇒ <see cref="G5Outcome.SimpleSolved"/>（可做）；</item>
    /// <item>无晶体 + 不稳定（含空图）⇒ <see cref="G5Outcome.Unsolvable"/>（不可做）；</item>
    /// <item>含晶体 ⇒ 不适用（<see cref="G5IterationResult.Skip"/>），交给 I1。</item>
    /// </list>
    ///
    /// <para>I0 <b>不进层表、不算支撑标记</b>；正向 / 负向两个结论都直接结束，不进 I1–I5。</para>
    /// </summary>
    private static G5IterationResult EvaluateSimple(ShapeDocument document)
    {
        if (HasCrystal(document))
        {
            return G5IterationResult.Skip(
                G5Iteration.I0,
                "I0：含晶体，不属于简单图形，交给 I1。");
        }

        if (G5Judge.IsEmpty(document))
        {
            return new G5IterationResult(
                G5Iteration.I0,
                true,
                G5Outcome.Unsolvable,
                "i0-unsolvable",
                0,
                0,
                0,
                -1,
                "simple：空图（无晶体）⇒ 不可做（I0 直接结束）。",
                null);
        }

        bool stable = ShapeOps.IsStable(document);

        return new G5IterationResult(
            G5Iteration.I0,
            true,
            stable ? G5Outcome.SimpleSolved : G5Outcome.Unsolvable,
            stable ? string.Empty : "i0-unsolvable",
            0,
            0,
            0,
            -1,
            stable
                ? "simple：无晶体且稳定 ⇒ 可做的简单图形（I0 直接结束）。"
                : "simple：无晶体且不稳定 ⇒ 不可做（I0 直接结束）。",
            null);
    }

    /// <summary>
    /// I1：初始可交换 —— 原图两半直接可交换 ⇒ 可做（复用现有可交换判据）。
    ///
    /// <para>固定判据：不看条件表、不拆任何东西、不算支撑标记。</para>
    /// </summary>
    private static G5IterationResult EvaluateInitialSwap(ShapeDocument document)
    {
        if (G5Judge.IsAc(document))
        {
            return new G5IterationResult(
                G5Iteration.I1,
                true,
                G5Outcome.AcHit,
                string.Empty,
                0,
                0,
                0,
                -1,
                "I1：原图两半直接可交换 ⇒ AC 类。",
                null);
        }

        return new G5IterationResult(
            G5Iteration.I1,
            true,
            G5Outcome.Failed,
            "i1-not-swappable",
            0,
            0,
            0,
            -1,
            "I1：原图两半不可交换，进入 I2（拆 hybrid）。",
            null);
    }

    #endregion

    #region I3 / I4（管线骨架）

    /// <summary>
    /// strip 循环结束后执行表驱动 deny：每层按 denyRules 顺序判定，第一条命中即执行并停。
    /// 命中后把 action mask 的每个象限从 hybrid 移出（还回前态）。
    /// </summary>
    internal static int ApplyDenyRules(
        G5IterationPlan plan,
        ShapeDocument document,
        G5Precompute pre,
        G5Hybrid hybrid,
        List<G5TraceStep>? trace,
        G5PredicateEvaluator? predicates = null,
        G5SupportFlags[,]? supportsOverride = null)
    {
        int denied = 0;

        for (int layer = document.LayerCount - 1; layer >= 0; layer--)
        {
            G5LayerPlan layerPlan = plan.LayerOrDefault(LayerKey(layer));

            if (layerPlan.DenyRules.Count == 0)
            {
                continue;
            }

            var enable = new bool[document.PartCount];

            Array.Fill(enable, true);

            var context = new G5EvalContext(
                document, pre, layer, enable, hybrid, predicates, supportsOverride);

            foreach (G5Rule rule in layerPlan.DenyRules)
            {
                bool hold = true;

                foreach (G5InlinePredicate condition in rule.InlinePredicates)
                {
                    if (!condition.Holds(context))
                    {
                        hold = false;
                        break;
                    }
                }

                if (!hold)
                {
                    continue;
                }

                int before = hybrid.Count;
                int cascaded = 0;

                for (int part = 0; part < document.PartCount; part++)
                {
                    if ((rule.Action.Mask & (1 << part)) == 0 ||
                        !hybrid.Remove(layer, part))
                    {
                        continue;
                    }

                    denied++;

                    // strip 链的 enable 是逐层向下传的：上层这个 q 被 deny 后，
                    // 下层同 q 的已拆块已失去前提，一并还回，否则 stack 里会留下
                    // 依赖已撤销 strip 的「多拆」块。
                    for (int lower = layer - 1; lower >= 0; lower--)
                    {
                        if (hybrid.Remove(lower, part))
                        {
                            denied++;
                            cascaded++;
                        }
                    }
                }

                string group = string.IsNullOrEmpty(rule.Group) ? "deny" : rule.Group;

                trace?.Add(new G5TraceStep(
                    $"L{layer} 表命中 {group} {rule.Action.Text}",
                    $"hybrid {before} → {hybrid.Count} 格" +
                    (cascaded > 0 ? $"（含下层同 q 依赖 {cascaded} 格）" : string.Empty) +
                    (string.IsNullOrEmpty(rule.Note) ? string.Empty : $"；{rule.Note}")));

                break;
            }
        }

        return denied;
    }

    /// <summary>
    /// I3 / I4：把 I2 传下来的「原图 − 已拆」喂给管线
    /// （I3：填充 → 顶针/堆叠 → 比对；I4：抬升 → 填充 → 顶针/堆叠 → 比对）。
    ///
    /// <list type="bullet">
    /// <item>管线跑完且与目标逐格一致 ⇒ <see cref="G5Outcome.BcHit"/>（BC 类），
    ///   同时带回 <c>rank</c>（顶针次数）；</item>
    /// <item>停在某个阶段（未实现 / 不一致）⇒ 记下<b>阶段名</b>（写进结论与 run.log），
    ///   结论留空：既不算命中，也不算不可做。</item>
    /// </list>
    /// </summary>
    private static G5IterationResult EvaluatePipeline(
        G5Iteration iteration,
        G5Pipeline pipeline,
        ShapeDocument target,
        ShapeDocument current,
        G5Precompute? pre,
        G5IterationPlan? plan,
        HalfWhitelist? halves,
        G5FillMode fillMode,
        bool fillTrace,
        int fillTraceNumber,
        G5RuleStats? ruleStats = null,
        G5ActionObservation? actionObservation = null)
    {
        var context = new G5PipelineContext(
            iteration,
            target,
            current,
            pre,
            pre?.Stack,
            plan?.LiftPlan)
        {
            Halves = halves,
            FillMode = fillMode,
            FillTrace = fillTrace,
            FillTraceNumber = fillTraceNumber,
            RuleStats = ruleStats,
            Actions = actionObservation
        };

        G5PipelineResult result = pipeline.Run(context);



        if (result.Success)
        {
            // 恒等构造不算 BC 证书：既没填晶体、也没堆层、也没用顶针，
            // 说明前态本来就是目标（那是 I2 该给的 AC 结论）。
            if (context.FilledCount == 0 && context.StackedLayers == 0 && result.Rank == 0)
            {
                return G5IterationResult.Skip(
                    iteration,
                    $"{iteration.Name()} 没有做任何构造（填充 0 格、堆叠 0 层、rank 0），" +
                    "前态 = 目标 ⇒ 不当作 BC 证书。");
            }

            return new G5IterationResult(
                iteration,
                true,
                G5Outcome.BcHit,
                string.Empty,
                0,
                0,
                0,
                -1,
                $"{iteration.Name()}：{result.Note}" +
                (context.Notes.Count > 0
                    ? "（" + string.Join("；", context.Notes) + "）"
                    : string.Empty),
                null,
                rank: result.Rank,
                trace: context.Trace);
        }

        return new G5IterationResult(
            iteration,
            true,
            null,
            result.Stage,
            0,
            0,
            0,
            -1,
            result.Note,
            null,
            rank: result.Rank,
            trace: context.Trace);
    }

    #endregion

    #region I5（特殊集固定链）

    /// <summary>
    /// I5：4,872 个特殊图形的固定链（<see cref="G5Special"/>）。
    ///
    /// <para><b>输入</b>：复用外层 <see cref="Solve"/> 已经算好的 canonical 图
    /// （最高晶体已旋到 q0），所以 I5 内部不再重复规范化；结论里的 rotation
    /// 仍由外层 <see cref="G5Verdict.Rotation"/> 负责旋回原方向。</para>
    ///
    /// <para><b>范围</b>：只对 5 层 × 4 象限生效；其它尺寸直接跳过并记录原因。</para>
    ///
    /// <para><b>结论</b>：可做 ⇒ <see cref="G5Outcome.AcHit"/>（iteration = I5，
    /// 原因写「特殊集固定链」）；失败 ⇒ 阶段 <c>i5-pin</c> / <c>i5-stack</c> /
    /// <c>i5-compare</c>，带上真实物理原语跑出来的各阶段竖式图。</para>
    /// </summary>
    private static G5IterationResult EvaluateSpecial(ShapeDocument canonical)
    {
        if (canonical.LayerCount != G5Special.LayerCount ||
            canonical.PartCount != G5Special.PartCount)
        {
            return G5IterationResult.Skip(
                G5Iteration.I5,
                $"I5：特殊集固定链只处理 {G5Special.LayerCount} 层 × " +
                $"{G5Special.PartCount} 象限（当前 {canonical.LayerCount} × " +
                $"{canonical.PartCount}），跳过。");
        }

        G5SpecialVerdict special = G5Special.Solve(canonical);

        IReadOnlyList<G5TraceStep> trace = BuildSpecialTrace(special);

        if (special.Solvable)
        {
            return new G5IterationResult(
                G5Iteration.I5,
                true,
                G5Outcome.AcHit,
                string.Empty,
                0,
                0,
                0,
                -1,
                $"特殊集固定链：{special.Note}",
                null,
                rank: special.Rank,
                trace: trace);
        }

        string stage = "i5-" + special.StageKey;

        string note = $"特殊集固定链：{special.Note}" +
                      (special.Diff.Length > 0 ? "；差异 " + special.Diff : string.Empty);

        var failure = new G5FailurePoint(
            G5Iteration.I5,
            stage,
            -1,
            "-",
            $"L4q2={special.L4Q2Hit}；hybrid={special.Hybrid.Count}格",
            "-",
            "G5-S",
            "-",
            0,
            0,
            note);

        return new G5IterationResult(
            G5Iteration.I5,
            true,
            G5Outcome.Failed,
            stage,
            0,
            0,
            0,
            -1,
            note,
            failure,
            rank: special.Rank,
            trace: trace);
    }

    /// <summary>I5 的竖式图轨迹：目标 / 拆后 / 下移后 / 填充后 / 顶针后 / 堆回后。</summary>
    private static IReadOnlyList<G5TraceStep> BuildSpecialTrace(G5SpecialVerdict special)
    {
        var trace = new List<G5TraceStep>
        {
            new("目标 T（canonical）", "I5 特殊集固定链", special.Target),
            new("拆后 R", $"L4q2 命中 {special.L4Q2Hit}", special.Remainder),
            new("下移后", $"rank {special.Rank}", special.Shifted),
            new("填充后", "q2 晶体 + q1/q3 补形", special.Filled)
        };

        if (special.Pinned is not null)
        {
            trace.Add(new G5TraceStep("顶针后", $"真实 Pin ×{special.Rank}", special.Pinned));
        }
        else
        {
            trace.Add(new G5TraceStep("顶针后", "真实 Pin 失败"));
        }

        if (special.Stacked is not null)
        {
            trace.Add(new G5TraceStep(
                "堆回后",
                special.Stage == G5SpecialStage.Ok ? "与目标逐格一致" : special.Note,
                special.Stacked));
        }
        else
        {
            trace.Add(new G5TraceStep("堆回后", "堆回失败 / 未执行"));
        }

        return trace;
    }

    #endregion

    #region I2

    /// <summary>
    /// I2：层初始化（hybrid / swapOnly）→ 预计算 → 从上到下逐层查表 → AC 校验。
    ///
    /// <para>流程细节：</para>
    /// <list type="number">
    /// <item>enable 初始全 true（累积：上层可拆是下层可拆的前提），
    ///   每层结束后 <c>enable &amp;= 本层拆掉的掩码</c>；</item>
    /// <item>动作 <c>reject</c> 立刻判本图形不可做；</item>
    /// <item>动作 <c>strip:掩码</c> 把掩码里的象限置空（允许强制连带），
    /// 然后做一次 AC 校验：<c>原图 − 已拆的块</c> 可交换 ⇒ AC 类，停止；</item>
    /// <item>整轮都没拆过任何块（R1 的空表）=&gt; 失败阶段 <c>no-strip</c>，
    /// 定位在<b>第一个</b>查表的层（也就是「该加第一条 strip 规则」的那一层）；</item>
    /// <item>拆过但 AC 从未成立 =&gt; 失败阶段 <c>ac-miss</c>，定位在最后一次拆块的层。</item>
    /// </list>
    ///
    /// <para>规则循环从 swapOnly 顶层一直下探到 L0（含 L0）。</para>
    /// </summary>
    private G5IterationResult EvaluateStripHybrid(
        ShapeDocument document,
        G5IterationPlan plan,
        G5PredicateEvaluator predicates,
        G5Precompute pre,
        HalfWhitelist? halves,
        bool diagnostics,
        Action<int, G5Rule>? ruleHit,
        Action<G5LayerDecision>? layerDecision,
        G5RuleStats? ruleStats = null,
        G5ActionObservation? actionObservation = null,
        G5ColumnTableSet? columnTable = null,
        G5ColumnStats? columnStats = null)
    {
        int parts = document.PartCount;

        // 实验开关（环境变量 G5_OPT_V2=1）：按推理方 OPT_TAIL-v2 的口径执行拆层循环——
        // 逐层从 L4 到 L0 都查表（空层也查）、open 直接赋值（不做累积 AND / 不提前剪枝）、
        // 事实读 swapOnly（层初始化后的图）。只为核对他们的表在我们引擎里的表现。
        bool optV2 = Environment.GetEnvironmentVariable("G5_OPT_V2") == "1";

        // 外部 I2 掩码（推理方 v2 网表决策，用于我们的验收流程）。
        int[]? extMasks = ExternalStripMasks?.Invoke(document);

        // hybrid 是「会增长的块集合」：strip 进来的块并入，deny 的块移出。
        G5Hybrid hybrid = pre.Hybrid;

        var enable = new bool[] { true, true, true, true };

        int attempts = 0;
        int width = 0;

        LayerProbe? top = null;
        LayerProbe? lastStrip = null;

        var trail = diagnostics ? new List<G5KeyFacts>() : null;
        var trace = diagnostics ? new List<G5TraceStep>() : null;

        string stopReason = string.Empty;
        int stopLayer = -1;

        G5SupportFlags[,]? supportOverride = null;

        /*
         * 层初始化之后先校验一次：hybrid 初值 = 顶部连续无晶体层，
         * 「原图 − 初始 hybrid」就是层初始化后的 swapOnly。
         * 拆 0 层也算一次拆 —— 这里成立就直接 AC，不需要任何打表条件。
         */
        ShapeDocument initialSwapOnly = pre.BuildSwapOnly();

        G5AcResult initialAc = G5AcCheck.Check(document, pre, halves, diagnostics);

        if (initialAc.Ac)
        {
            trace?.Add(new G5TraceStep(
                "层初始化（拆 0 层）",
                $"hybrid {hybrid.Count} 格 → {initialAc.Detail}"));

            return new G5IterationResult(
                G5Iteration.I2,
                true,
                G5Outcome.AcHit,
                string.Empty,
                0,
                0,
                0,
                -1,
                "I2：层初始化后（拆 0 层）两半可交换 ⇒ AC 类。",
                null,
                trace: trace);
        }

        // hybrid 层（层初始化就拆掉的）不再查表：从 swapOnly 的顶层开始，一直下探到 L0。
        // optV2 试验模式：从 L4 开始（空层也查表，open 由 peel 直接传递）。
        int startLayer = optV2 ? document.LayerCount - 1 : pre.SwapOnlyTop;
        ShapeDocument factsShape = optV2 ? initialSwapOnly : document;

        for (int layer = startLayer; layer >= 0; layer--)
        {
            if (!optV2 && document.IsLayerEmpty(layer))
            {
                continue;
            }

            /*
             * 前置剪枝：只看 q1/q2/q3 —— 它们上方全都没被拆，
             * 再往下一层也没有可拆前提，直接停止拆层（走 S1/S2 → I3）。
             */
            if (extMasks is null && !optV2 && (EnableMask(enable) & 0b1110) == 0)
            {
                stopReason = "enable-zero";
                stopLayer = layer;
                break;
            }

            G5LayerPlan layerPlan = plan.LayerOrDefault(LayerKey(layer));

            var enableSnapshot = (bool[])enable.Clone();

            var context = new G5EvalContext(
                factsShape, pre, layer, enableSnapshot, hybrid, predicates, supportOverride);

            G5KeyFacts facts = BuildFacts(pre, factsShape, layer, enableSnapshot, supportOverride);

            ChainHit chain;
            if (extMasks is not null)
            {
                int extMask = layer >= 0 && layer < extMasks.Length ? extMasks[layer] : 0;
                chain = new ChainHit(
                    Array.Empty<(int Position, G5Rule)>(),
                    extMask != 0 ? G5Action.Strip(extMask) : G5Action.Keep,
                    1,
                    false);
            }
            else
            {
                chain = columnTable is not null
                    ? columnTable.Evaluate(layer, context, columnStats)
                    : EvaluateChain(layerPlan, facts, context, predicates, null, audit: true, stats: ruleStats);
            }

            layerDecision?.Invoke(new G5LayerDecision(
                layer,
                facts,
                chain.Action.Kind == G5ActionKind.Strip ? chain.Action.Mask : 0));

            if (ruleHit is not null)
            {
                foreach ((int position, G5Rule hitRule) in chain.Hits)
                {
                    _ = position;

                    ruleHit(layer, hitRule);
                }
            }

            attempts += chain.Consulted;
            width = Math.Max(width, chain.Consulted);

            var probe = new LayerProbe(layer, facts, chain, layerPlan, enableSnapshot, context);

            trail?.Add(facts);

            top ??= probe;

            if (chain.Action.Kind == G5ActionKind.Reject)
            {
                string note =
                    "命中 reject 规则：本图形在当前条件表下不可做。" +
                    (chain.GroupNote.Length > 0 ? "（" + chain.GroupNote + "）" : string.Empty);

                trace?.Add(new G5TraceStep($"L{layer} 表命中 {chain.Text}", "reject"));

                G5FailurePoint failure = BuildFailure(
                    G5Iteration.I2,
                    "reject",
                    probe,
                    predicates,
                    attempts,
                    note);

                return new G5IterationResult(
                    G5Iteration.I2,
                    true,
                    G5Outcome.Failed,
                    "reject",
                    attempts,
                    width,
                    0,
                    probe.Layer,
                    note,
                    failure,
                    layerTrail: trail,
                    trace: trace);
            }

            int mask = chain.Action.Kind == G5ActionKind.Strip ? chain.Action.Mask : 0;

            if (mask != 0)
            {
                int removedMask = 0;

                for (int quadrant = 0; quadrant < parts; quadrant++)
                {
                    if ((mask & (1 << quadrant)) != 0 &&
                        document[layer, quadrant].Type != CellType.Empty &&
                        hybrid.Add(layer, quadrant))
                    {
                        // 拆掉的块并入 hybrid（只记非空格）。
                        removedMask |= 1 << quadrant;
                    }
                }

                // 观测：这一层真正拆掉的象限（不是规则点名的掩码）。
                actionObservation?.RecordStrip(layer, removedMask);

                lastStrip = probe;

                // 逐层校验：每拆完一层立刻判一次「原图 − 当前 hybrid」是否可交换，
                // 成立就立即停止返回（不是拆到底才校验）。
                G5AcResult ac = G5AcCheck.Check(document, pre, halves, diagnostics);

                trace?.Add(new G5TraceStep(
                    $"L{layer} 表命中 {chain.Text}",
                    $"{DescribeAction(chain)} → hybrid {hybrid.Count} 格 → AC {(ac.Ac ? "是" : "否")}" +
                    (ac.Ac ? string.Empty : "（" + ac.Detail + "）")));

                if (ac.Stacked is not null)
                {
                    trace?.Add(new G5TraceStep(
                        "堆回 hybrid",
                        ac.Detail,
                        ac.Stacked));
                }

                if (ac.Ac)
                {
                    return new G5IterationResult(
                        G5Iteration.I2,
                        true,
                        G5Outcome.AcHit,
                        string.Empty,
                        attempts,
                        width,
                        chain.Position,
                        layer,
                        $"I2：拆到 L{layer}（{DescribeAction(chain)}）后，原图剩余部分两半可交换 ⇒ AC 类（逐层校验，提前停止）。",
                        null,
                        layerTrail: trail,
                        trace: trace);
                }
            }
            else
            {
                trace?.Add(new G5TraceStep(
                    $"L{layer} 表命中 {chain.Text}",
                    $"{DescribeAction(chain)} → hybrid {hybrid.Count} 格 → 不拆"));
            }

            // L4 落地后，只对 L3q0 做一次定向重算（标记1/标记2），其它标记不动。
            if (layer == document.LayerCount - 1 &&
                document.LayerCount > 3 && parts > 0)
            {
                ShapeDocument current = pre.BuildSwapOnly();
                G5SupportFlags before = pre.Support(3, 0);

                if (current[3, 0].Type == CellType.Crystal &&
                    current[2, 0].Type == CellType.Empty &&
                    !before.Left && !before.Right)
                {
                    G5SupportFlags[,] fresh = G5Precompute.ComputeSupports(current);
                    var merged = new G5SupportFlags[document.LayerCount, parts];

                    for (int row = 0; row < document.LayerCount; row++)
                    {
                        for (int column = 0; column < parts; column++)
                        {
                            merged[row, column] = pre.Support(row, column);
                        }
                    }

                    merged[3, 0] = fresh[3, 0];
                    supportOverride = merged;

                    trace?.Add(new G5TraceStep(
                        "L3q0 支撑定向重算（L4 后）",
                        $"L3q0 晶体 / L2q0 空 / 原图 L3q0 标记1、2 都为假" +
                        $" ⇒ 标记1={fresh[3, 0].Left} 标记2={fresh[3, 0].Right}"));
                }
            }

            // 累积：上层可拆是下层可拆的前提。optV2 试验模式：open = peeled（直接赋值）。
            for (int quadrant = 0; quadrant < enable.Length && quadrant < parts; quadrant++)
            {
                if (optV2)
                {
                    enable[quadrant] = (mask & (1 << quadrant)) != 0;
                }
                else
                {
                    enable[quadrant] &= (mask & (1 << quadrant)) != 0;
                }
            }
        }

        // strip 循环全部结束后，再按层跑 denyRules（把多拆的块还回去）。
        // deny 复用 L4 后的定向重算结果；不再整图重算。
        ApplyDenyRules(plan, document, pre, hybrid, trace, predicates, supportOverride);

        if (stopReason == "enable-zero")
        {
            // 前置剪枝命中：先走 S1/S2（如有），再把已拆集合传给 I3。
            // 失败定位放在「最后查过表的那一层」（有信息可读）；剪枝的层只写进说明。
            LayerProbe probe = lastStrip ?? top ?? new LayerProbe(
                stopLayer,
                BuildFacts(pre, document, stopLayer, enable, supportOverride),
                ChainHit.Default(G5Action.Keep),
                plan.LayerOrDefault(LayerKey(stopLayer)),
                enable,
                new G5EvalContext(
                    document, pre, stopLayer, enable, hybrid, predicates, supportOverride));

            ShapeDocument current = pre.BuildSwapOnly();

            var slotNotes = new List<string>();

            IReadOnlyList<G5SlotOutcome> slots = G5SlotHooks.Apply(plan.Slots, hybrid, slotNotes);

            string slotText = slots.Count == 0
                ? "S1/S2 未配置"
                : string.Join("、", slots.Select(slot => slot.Slot)) +
                  "（未实现，已拆集合不变）";

            string note =
                (lastStrip is null
                    ? "整轮还没拆过任何块；"
                    : $"拆到 L{lastStrip.Layer} 后，") +
                $"进入 L{stopLayer} 时 enable 全 0（q1-q3 上方都没拆）⇒ 停止拆层；" +
                $"先走 {slotText}；已拆集合传给 I3。";

            trace?.Add(new G5TraceStep(
                $"进入 L{stopLayer} 前剪枝",
                $"enable 全 0（q1-q3）⇒ 停止拆层；hybrid {hybrid.Count} 格"));

            G5FailurePoint failure = BuildFailure(
                G5Iteration.I2,
                "enable-zero",
                probe,
                predicates,
                attempts,
                note);

            return new G5IterationResult(
                G5Iteration.I2,
                true,
                G5Outcome.Failed,
                "enable-zero",
                attempts,
                width,
                0,
                probe.Layer,
                note,
                failure,
                current,
                slots,
                layerTrail: trail,
                trace: trace);
        }

        if (lastStrip is null)
        {
            int fallbackLayer = Math.Max(pre.SwapOnlyTop, 0);

            LayerProbe probe = top ?? new LayerProbe(
                fallbackLayer,
                BuildFacts(pre, document, fallbackLayer, enable, supportOverride),
                ChainHit.Default(G5Action.Keep),
                plan.LayerOrDefault(LayerKey(fallbackLayer)),
                enable,
                new G5EvalContext(
                    document, pre, fallbackLayer, enable, hybrid, predicates, supportOverride));

            ShapeDocument current = pre.BuildSwapOnly();

            var slotNotes = new List<string>();

            IReadOnlyList<G5SlotOutcome> slots = G5SlotHooks.Apply(plan.Slots, hybrid, slotNotes);

            string slotText = slots.Count == 0
                ? "S1/S2 未配置"
                : string.Join("、", slots.Select(slot => slot.Slot)) +
                  "（未实现，已拆集合不变）";

            string note =
                "整轮没有拆过任何块（规则表全空 / 全是 keep）：需要在本层加第一条 strip 规则；" +
                $"先走 {slotText}；已拆集合原样传给 I3。";

            G5FailurePoint failure = BuildFailure(
                G5Iteration.I2,
                "no-strip",
                probe,
                predicates,
                attempts,
                note);

            return new G5IterationResult(
                G5Iteration.I2,
                true,
                G5Outcome.Failed,
                "no-strip",
                attempts,
                width,
                0,
                probe.Layer,
                note,
                failure,
                current,
                slots,
                layerTrail: trail,
                trace: trace);
        }

        {
            ShapeDocument current = pre.BuildSwapOnly();

            var slotNotes = new List<string>();

            IReadOnlyList<G5SlotOutcome> slots = G5SlotHooks.Apply(plan.Slots, hybrid, slotNotes);

            string slotText = slots.Count == 0
                ? "S1/S2 未配置"
                : string.Join("、", slots.Select(slot => slot.Slot)) +
                  "（未实现，已拆集合不变）";

            string note =
                $"拆到 L{lastStrip.Layer} 后 AC 校验仍未通过：先走 {slotText}，" +
                "再把已拆集合传给 I3。";

            G5FailurePoint failure = BuildFailure(
                G5Iteration.I2,
                "ac-miss",
                lastStrip,
                predicates,
                attempts,
                note);

            return new G5IterationResult(
                G5Iteration.I2,
                true,
                G5Outcome.Failed,
                "ac-miss",
                attempts,
                width,
                0,
                lastStrip.Layer,
                note,
                failure,
                current,
                slots,
                layerTrail: trail,
                trace: trace);
        }
    }

    /// <summary>一次查表的现场（层表 + 事实 + 命中 + enable 快照 + 上下文）。</summary>
    private sealed class LayerProbe
    {
        public LayerProbe(
            int layer,
            G5KeyFacts facts,
            ChainHit chain,
            G5LayerPlan plan,
            bool[] enable,
            G5EvalContext context)
        {
            Layer = layer;
            Facts = facts;
            Chain = chain;
            Plan = plan;
            Enable = enable;
            Context = context;
        }

        public int Layer { get; }

        public G5KeyFacts Facts { get; }

        public ChainHit Chain { get; }

        public G5LayerPlan Plan { get; }

        public bool[] Enable { get; }

        public G5EvalContext Context { get; }
    }

    #endregion

    #region 查表

    /// <summary>
    /// 一次规则链查询的结果。
    ///
    /// <para>求值顺序：按数组顺序看规则；命中的规则把 strip 掩码按位或进本层掩码，
    /// 命中后<b>默认停止</b>（第一条生效）；规则带 <c>"continue": true</c> 时继续看后面的规则。
    /// 连续的同名 <c>group</c> 规则算一组：组内全部求值、掩码并集，组是否继续看组内命中规则。</para>
    ///
    /// <para><c>reject</c> 仍然立即生效。</para>
    ///
    /// <para><b>列条件表</b>：<see cref="G5ColumnTableSet.Evaluate"/> 返回同一类型，
    /// 所以 driver（enable 链 / 剪枝 / 逐层 AC / deny）对两种表完全共用。</para>
    /// </summary>
    internal sealed class ChainHit
    {
        public ChainHit(
            IReadOnlyList<(int Position, G5Rule Rule)> hits,
            G5Action action,
            int consulted,
            bool isReject)
        {
            Hits = hits;
            Action = action;
            Consulted = consulted;
            IsReject = isReject;
        }

        /// <summary>命中的规则（按顺序；空 = 走了默认动作）。</summary>
        public IReadOnlyList<(int Position, G5Rule Rule)> Hits { get; }

        /// <summary>生效的动作（可能是多条规则掩码的并集）。</summary>
        public G5Action Action { get; }

        /// <summary>本次查表咨询了多少条候选规则（尝试次数）。</summary>
        public int Consulted { get; }

        /// <summary>是否命中 reject。</summary>
        public bool IsReject { get; }

        /// <summary>默认命中。</summary>
        public static ChainHit Default(G5Action action)
        {
            return new ChainHit(Array.Empty<(int, G5Rule)>(), action, 0, false);
        }

        /// <summary>第一条命中规则的位置（0 = 默认）。</summary>
        public int Position => Hits.Count == 0 ? 0 : Hits[0].Position;

        /// <summary>
        /// 命中规则的显示：单条 = 规则号；同组 = 组名；多条 = 用 <c>+</c> 连接
        /// （例如 <c>C00+C01a</c>）。
        /// </summary>
        public string Text
        {
            get
            {
                if (Hits.Count == 0)
                {
                    return "default";
                }

                var labels = new List<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);

                foreach ((int position, G5Rule rule) in Hits)
                {
                    string label = rule.Group ??
                                   position.ToString(CultureInfo.InvariantCulture);

                    if (seen.Add(label))
                    {
                        labels.Add(label);
                    }
                }

                return string.Join("+", labels);
            }
        }

        /// <summary>
        /// 命中说明（写进日志）：每条命中规则的来源 + 并集结果，
        /// 例如 <c>C00: R1+R2 ⇒ strip:0010；C01a: R7 ⇒ strip:0111；合计 strip:0111</c>。
        /// </summary>
        public string GroupNote
        {
            get
            {
                if (Hits.Count == 0)
                {
                    return string.Empty;
                }

                var parts = new List<string>();

                foreach ((int position, G5Rule rule) in Hits)
                {
                    string label = rule.Group ??
                                   position.ToString(CultureInfo.InvariantCulture);

                    string action = rule.Action.Kind == G5ActionKind.Strip
                        ? rule.Action.Text
                        : rule.Action.Kind.ToString().ToLowerInvariant();

                    parts.Add($"{label}: R{position} ⇒ {action}");
                }

                return string.Join("；", parts) + "；合计 " + Action.Text;
            }
        }
    }

    /// <summary>
    /// 规则链求值：按数组顺序看规则，命中就把 strip 掩码或进本层掩码；
    /// 命中后默认停止，带 <c>"continue": true</c> 的规则继续；
    /// 连续同名 group 组内全部求值、掩码并集。
    ///
    /// <para><paramref name="overrides"/> 只给反事实提示用（强制某些谓词取指定值），
    /// 正常求解永远传 null。</para>
    /// </summary>
    private static ChainHit EvaluateChain(
        G5LayerPlan plan,
        G5KeyFacts facts,
        G5EvalContext context,
        G5PredicateEvaluator predicates,
        IReadOnlyDictionary<string, bool>? overrides,
        bool audit = false,
        G5RuleStats? stats = null)
    {
        int consulted = 0;
        int visitedGroups = 0;
        int mask = 0;
        var hits = new List<(int Position, G5Rule Rule)>();
        int index = 0;

        stats?.Ensure(plan.LayerKey, plan.Rules.Count);

        // prefix-redundancy 复用同一轮求值：逐项取值放这块栈缓冲（谓词数很少）。
        Span<bool> termValues = stackalloc bool[32];

        while (index < plan.Rules.Count)
        {
            G5Rule rule = plan.Rules[index];

            consulted++;
            visitedGroups++;

            bool keyMatches = rule.Key.Matches(facts);
            bool hit;

            if (keyMatches && stats is { CollectPrefix: true } &&
                !rule.ContinueAfterHit && rule.Terms.Count > 0)
            {
                int termCount = rule.Terms.Count;
                Span<bool> values = termCount <= termValues.Length
                    ? termValues[..termCount]
                    : new bool[termCount];

                bool all = true;

                for (int term = 0; term < termCount; term++)
                {
                    values[term] = EvaluateTerm(
                        rule.Terms[term], context, predicates, overrides);
                    all &= values[term];
                }

                hit = all;

                // 走到这里 ⇒ 前缀（前面的非 continue 规则）都没命中，且本规则键成立；
                // 对每个不成立的顶层谓词，检查「其它项全成立」⇒ 删掉它就改命中。
                stats!.RecordPrefixWouldChange(
                    plan.LayerKey, index + 1, values, ruleReached: true);
            }
            else
            {
                hit = keyMatches &&
                      PredicatesHold(rule, context, predicates, overrides);
            }

            if (hit)
            {
                hits.Add((index + 1, rule));

                if (rule.Action.Kind == G5ActionKind.Reject)
                {
                    // reject 立即生效，也算一次命中。
                    stats?.Record(plan.LayerKey, index + 1, hit: true, covered: false);

                    return new ChainHit(hits, G5Action.Reject, consulted, true);
                }

                bool redundantMask = false;

                if (rule.Action.Kind == G5ActionKind.Strip)
                {
                    // 掩码已被前面 continue 规则并满 ⇒ 这条 continue 规则命中但没有增量。
                    // 非 continue 规则命中后会停止后续求值，仍算生效，不算 covered。
                    redundantMask = rule.Action.Mask != 0 &&
                                    (rule.Action.Mask & ~mask) == 0;

                    mask |= rule.Action.Mask;
                }

                // group 不再参与求值：命中后只有显式 continue 才继续。
                if (!rule.ContinueAfterHit)
                {
                    stats?.Record(plan.LayerKey, index + 1, hit: true, covered: false);

                    break;
                }

                stats?.Record(
                    plan.LayerKey,
                    index + 1,
                    hit: true,
                    covered: redundantMask);
            }
            else
            {
                stats?.Record(plan.LayerKey, index + 1, hit: false, covered: false);
            }

            index++;
        }

        G5Action action = mask != 0 ? G5Action.Strip(mask) : plan.Default;
        var result = new ChainHit(hits, action, consulted, false);

        if (audit && G5ChainAudit.Enabled)
        {
            AuditChain(plan, facts, context, predicates, overrides, visitedGroups);
        }

        return result;
    }

    private static void AuditChain(
        G5LayerPlan plan,
        G5KeyFacts facts,
        G5EvalContext context,
        G5PredicateEvaluator predicates,
        IReadOnlyDictionary<string, bool>? overrides,
        int visitedGroups)
    {
        int totalGroups = 0;
        int nonContinueHits = 0;
        var labels = new List<string>();
        int index = 0;

        while (index < plan.Rules.Count)
        {
            G5Rule first = plan.Rules[index];
            int end = index + 1;
            string label;

            if (first.Group is null)
            {
                label = $"R{index + 1}";
            }
            else
            {
                label = first.Group;

                while (end < plan.Rules.Count &&
                       string.Equals(plan.Rules[end].Group, first.Group, StringComparison.Ordinal))
                {
                    end++;
                }
            }

            totalGroups++;

            bool hit = false;
            bool continues = false;
            var positions = new List<int>();

            for (int memberIndex = index; memberIndex < end; memberIndex++)
            {
                G5Rule member = plan.Rules[memberIndex];

                if (member.Key.Matches(facts) &&
                    PredicatesHold(member, context, predicates, overrides))
                {
                    hit = true;
                    positions.Add(memberIndex + 1);

                    if (member.ContinueAfterHit)
                    {
                        continues = true;
                    }
                }
            }

            if (hit && !continues)
            {
                nonContinueHits++;
                labels.Add($"{label}(R{string.Join(",R", positions)})");
            }

            index = end;
        }

        G5ChainAudit.Record(
            context.Layer,
            totalGroups,
            visitedGroups,
            nonContinueHits,
            labels,
            context.Shape);
    }
    /// <summary>
    /// 规则的顶层谓词是否全部为真（AND，按 JSON 原顺序）。谓词求值出错按「不命中」处理。
    /// </summary>
    private static bool PredicatesHold(
        G5Rule rule,
        G5EvalContext context,
        G5PredicateEvaluator predicates,
        IReadOnlyDictionary<string, bool>? overrides)
    {
        bool hold = true;

        foreach (G5RuleTerm term in rule.Terms)
        {
            hold &= EvaluateTerm(term, context, predicates, overrides);
        }

        return hold;
    }

    /// <summary>
    /// 求一个顶层谓词项的值：字符串谓词走谓词库（可被 <paramref name="overrides"/> 覆盖），
    /// 内联条件（at/value/any/all）整体判定。prefix-redundancy 也复用这一个入口。
    /// </summary>
    private static bool EvaluateTerm(
        G5RuleTerm term,
        G5EvalContext context,
        G5PredicateEvaluator predicates,
        IReadOnlyDictionary<string, bool>? overrides)
    {
        if (term.IsInline)
        {
            return term.Inline!.Holds(context);
        }

        string id = term.Id ?? string.Empty;

        if (overrides is not null && overrides.TryGetValue(id, out bool forced))
        {
            return forced;
        }

        return predicates.Evaluate(id, context, out bool value, out _) && value;
    }

    #endregion

    #region 事实与失败记录

    /// <summary>
    /// 直接跑一层的规则链（给测试 / 工具看组的并集结果用）。
    /// </summary>
    public static G5ChainResult EvaluateLayerTable(
        G5LayerPlan plan,
        G5KeyFacts facts,
        G5EvalContext context,
        G5PredicateEvaluator predicates)
    {
        ChainHit hit = EvaluateChain(plan, facts, context, predicates, null);

        var positions = new int[hit.Hits.Count];

        for (int index = 0; index < positions.Length; index++)
        {
            positions[index] = hit.Hits[index].Position;
        }

        return new G5ChainResult(
            hit.Action,
            hit.Position,
            hit.Text,
            hit.Hits.Count > 0 ? hit.Hits[0].Rule.Group : null,
            positions,
            hit.GroupNote,
            hit.Consulted);
    }

    /// <summary>enable 四位压成掩码（bit q = 象限 q）。</summary>
    private static int EnableMask(IReadOnlyList<bool> enable)
    {
        int mask = 0;

        for (int quadrant = 0; quadrant < enable.Count && quadrant < 4; quadrant++)
        {
            if (enable[quadrant])
            {
                mask |= 1 << quadrant;
            }
        }

        return mask;
    }

    /// <summary>动作说明：组命中写并集（<c>C00: R1+R2 ⇒ strip:0110</c>），单条规则写动作。</summary>
    private static string DescribeAction(ChainHit chain)
    {
        return chain.GroupNote.Length > 0 ? chain.GroupNote : chain.Action.Text;
    }

    /// <summary>层键：<c>L4</c> …</summary>
    public static string LayerKey(int layer)
    {
        return "L" + layer.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>图形里是否至少有一个晶体格（快速通道的判据：无晶体 ⇒ 不参与 G5）。</summary>
    public static bool HasCrystal(ShapeDocument document)
    {
        for (int layer = 0; layer < document.LayerCount; layer++)
        {
            for (int part = 0; part < document.PartCount; part++)
            {
                if (document[layer, part].Type == CellType.Crystal)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>算一层的查表事实。</summary>
    private static G5KeyFacts BuildFacts(
        G5Precompute pre,
        ShapeDocument document,
        int layer,
        bool[] enable,
        G5SupportFlags[,]? supportsOverride = null)
    {
        int parts = document.PartCount;

        var types = new CellType[parts];

        // 支撑标记：按**标记种类**汇总本层的存在性（左 / 右 / 对角左 / 对角右），
        // 与局部键的 supports 四位一一对应；「哪个象限带标记」交给 support 谓词。
        var supports = new bool[4];

        for (int quadrant = 0; quadrant < parts; quadrant++)
        {
            types[quadrant] = document[layer, quadrant].Type;

            G5SupportFlags flags = supportsOverride is not null &&
                                   layer >= 0 && layer < supportsOverride.GetLength(0) &&
                                   quadrant < supportsOverride.GetLength(1)
                ? supportsOverride[layer, quadrant]
                : pre.Support(layer, quadrant);

            for (int flag = 0; flag < supports.Length; flag++)
            {
                supports[flag] |= flags[flag];
            }
        }

        var towers = new bool[2];

        if (layer >= 0 && layer < document.LayerCount)
        {
            for (int quadrant = 0; quadrant < parts; quadrant++)
            {
                if (document[layer, quadrant].Type == CellType.Empty)
                {
                    continue;
                }

                if (pre.MainCrystalTowerPart == quadrant)
                {
                    towers[0] = true;
                }

                if (pre.MainPart == quadrant)
                {
                    towers[1] = true;
                }
            }
        }

        bool[]? topCrystal = null;

        if (layer == pre.TopLayer)
        {
            topCrystal = new bool[parts];

            for (int quadrant = 0; quadrant < parts; quadrant++)
            {
                topCrystal[quadrant] = document[layer, quadrant].Type == CellType.Crystal;
            }
        }

        return new G5KeyFacts(layer, types, enable, supports, towers, topCrystal);
    }

    private G5IterationResult Failed(
        G5Iteration iteration,
        string stage,
        G5LayerPlan layerPlan,
        string layerKey,
        string localKey,
        G5KeyFacts facts,
        ChainHit chain,
        G5EvalContext context,
        G5PredicateEvaluator predicates,
        string note)
    {
        G5FailurePoint failure = BuildFailure(
            iteration,
            stage,
            layerPlan,
            layerKey,
            localKey,
            facts,
            chain,
            context,
            predicates,
            chain.Consulted,
            note);

        return new G5IterationResult(
            iteration,
            true,
            G5Outcome.Failed,
            stage,
            chain.Consulted,
            chain.Consulted,
            0,
            facts.Layer,
            note,
            failure);
    }

    /// <summary>
    /// 失败记录：局部键 + predicateBits + 命中规则 + 反事实提示。
    /// </summary>
    private G5FailurePoint BuildFailure(
        G5Iteration iteration,
        string stage,
        LayerProbe probe,
        G5PredicateEvaluator predicates,
        int attempts,
        string note)
    {
        return BuildFailure(
            iteration,
            stage,
            probe.Plan,
            LayerKey(probe.Layer),
            probe.Facts.Text,
            probe.Facts,
            probe.Chain,
            probe.Context,
            predicates,
            attempts,
            note);
    }

    private G5FailurePoint BuildFailure(
        G5Iteration iteration,
        string stage,
        G5LayerPlan layerPlan,
        string layerKey,
        string localKey,
        G5KeyFacts facts,
        ChainHit chain,
        G5EvalContext context,
        G5PredicateEvaluator predicates,
        int attempts,
        string note)
    {
        string bits = predicates.BitString(context, null, out IReadOnlyList<string> errors);

        string candidates = BuildCandidates(layerPlan, facts, context, chain, predicates);

        string fullNote = errors.Count > 0
            ? note + "；谓词求值错误：" + string.Join("；", errors)
            : note;

        return new G5FailurePoint(
            iteration,
            stage,
            facts.Layer,
            layerKey,
            localKey,
            bits,
            chain.Text,
            candidates,
            chain.Position,
            attempts,
            fullNote,
            facts);
    }

    /// <summary>
    /// 反事实提示（方案附录 C.1）：<c>candidateRules</c>。
    ///
    /// <list type="number">
    /// <item><b>谓词翻转</b>：把某个谓词取反后重新走一遍规则链，命中了别的规则就写
    ///   <c>P03翻转(1→0)→R2</c>——直接指向「该加 / 该改哪条谓词」；</item>
    /// <item><b>最近规则</b>：键距 ≤ 2 的规则写 <c>R4键差1位</c>——指向「该改哪条键」。</item>
    /// </list>
    /// </summary>
    private static string BuildCandidates(
        G5LayerPlan layerPlan,
        G5KeyFacts facts,
        G5EvalContext context,
        ChainHit matched,
        G5PredicateEvaluator predicates)
    {
        if (layerPlan.Rules.Count == 0)
        {
            return "层表为空（default keep）：本层需要新增 strip 规则";
        }

        var hints = new List<string>();

        // ① 谓词翻转
        foreach (G5PredicateDef definition in predicates.Definitions)
        {
            if (!predicates.Evaluate(definition.Id, context, out bool current, out _))
            {
                continue;
            }

            var overrides = new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                [definition.Id] = !current
            };

            ChainHit flipped = EvaluateChain(
                layerPlan,
                facts,
                context,
                predicates,
                overrides);

            if (flipped.Position > 0 && flipped.Position != matched.Position)
            {
                hints.Add(
                    $"{definition.Id}翻转({(current ? 1 : 0)}→{(current ? 0 : 1)})→R{flipped.Position}");
            }

            if (hints.Count >= 4)
            {
                break;
            }
        }

        // ② 最近的规则（键距 ≤ 2）
        for (int index = 0; index < layerPlan.Rules.Count; index++)
        {
            if (index + 1 == matched.Position)
            {
                continue;
            }

            int distance = layerPlan.Rules[index].Key.Distance(facts);

            if (distance <= 2)
            {
                hints.Add($"R{index + 1}键差{distance}位");
            }

            if (hints.Count >= 6)
            {
                break;
            }
        }

        return hints.Count == 0
            ? "无（没有更近的规则；需要新增条件）"
            : string.Join("; ", hints);
    }

    #endregion
}
