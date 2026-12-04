using System.Globalization;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>G5 的结论类别。</summary>
public enum G5Outcome
{
    /// <summary>AC 类：拆完之后（或原图本身）两半可交换。</summary>
    AcHit,

    /// <summary>BC 类：需要 I2/I3 的填充 / 抬升路径（本轮未实现，不会出现）。</summary>
    BcHit,

    /// <summary>当前条件表下判失败（注意：I2–I4 未实现时这不是穷尽否定）。</summary>
    Failed,

    /// <summary>不在框架覆盖范围（G5 是 4 象限特化）。</summary>
    Unsupported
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
        G5FailurePoint? failure)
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
        G5Precompute? pre)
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

    /// <summary>是否命中（AC / BC）。</summary>
    public bool IsHit => Outcome is G5Outcome.AcHit or G5Outcome.BcHit;
}

/// <summary>
/// G5 求值器（方案 §3 的 iteration 路由 + §1 的 I1 主流程）。
///
/// <code>
/// Solve(doc, set)
///   I0：不拆任何东西，直接判「原图两半可交换」（复用 Swappable.Test）
///   I1：层初始化 → 预计算 → 从上到下逐层查表 → AC 校验 → 结论
///   I2/I3/I4：未实现（空壳，路由保留）
/// </code>
///
/// <para><b>不做 ulong 化</b>：全程只用 <see cref="ShapeDocument"/> 与对象模型。</para>
///
/// <para>线程安全：<see cref="Shared"/> 无状态，所有中间状态都是 Solve 的局部量。</para>
/// </summary>
public sealed class G5Evaluator
{
    /// <summary>无状态单例。</summary>
    public static G5Evaluator Shared { get; } = new();

    /// <summary>按 I0 → I4 依次尝试，命中即返回。</summary>
    public G5Verdict Solve(ShapeDocument document, G5ConditionSet set)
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

        var predicates = new G5PredicateEvaluator(set);

        var results = new List<G5IterationResult>();

        G5FailurePoint? failure = null;
        G5Precompute? pre = null;

        int totalAttempts = 0;
        int width = 0;

        foreach (G5Iteration iteration in G5Iterations.All)
        {
            G5IterationPlan? plan = set.Plan(iteration);

            if (plan is null || plan.IsBlank)
            {
                results.Add(G5IterationResult.NotImplemented(
                    iteration,
                    "条件表里没有这个 iteration（空表 ⇒ 未实现）"));

                continue;
            }

            if (!iteration.IsImplemented())
            {
                results.Add(G5IterationResult.NotImplemented(
                    iteration,
                    $"求值器还没实现 {iteration.Name()}（条件表有内容也不会执行）"));

                continue;
            }

            G5IterationResult result = iteration switch
            {
                G5Iteration.I0 => EvaluateI0(document, plan, predicates),
                _ => EvaluateI1(document, plan, predicates, pre ??= G5Precompute.Compute(document))
            };

            results.Add(result);

            totalAttempts += result.Attempts;
            width = Math.Max(width, result.Width);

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
                    BuildNotes(results),
                    results,
                    null,
                    pre);
            }

            if (result.Failure is not null)
            {
                failure = result.Failure;
            }
        }

        pre ??= G5Precompute.Compute(document);

        string reason;

        if (failure is not null)
        {
            reason =
                $"全部 iteration 未命中：{failure.Iteration.Name()} 停在 {failure.Stage}" +
                $"（层 {failure.LayerKey}）。I2–I4 本轮未实现，所以这不是穷尽否定。";
        }
        else
        {
            reason = "全部 iteration 未命中；I2–I4 本轮未实现，所以这不是穷尽否定。";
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
            BuildNotes(results),
            results,
            failure,
            pre);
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
            else if (result.Stage.Length > 0)
            {
                notes.Add($"{result.Iteration.Name()} 失败阶段 {result.Stage}：{result.Note}");
            }
        }

        return notes;
    }

    #region I0

    /// <summary>
    /// I0：不拆任何东西，直接判「原图两半可交换」。
    ///
    /// <para>条件表里 I0 只允许一层整图伪层 <c>L*</c>：它的规则链负责「是否启用 I0 /
    /// 是否直接判不可做」，真正的判据固定在求值器里（复用现有可交换判据），
    /// 这样 I0 不会因为条件表写法而改变语义。</para>
    /// </summary>
    private G5IterationResult EvaluateI0(
        ShapeDocument document,
        G5IterationPlan plan,
        G5PredicateEvaluator predicates)
    {
        G5LayerPlan layerPlan = plan.LayerOrDefault(G5IterationPlan.WholeShapeLayer);

        G5EvalContext context = G5EvalContext.WholeShape(document);

        ChainHit chain = EvaluateChain(
            layerPlan,
            G5KeyFacts.Pseudo,
            context,
            predicates,
            null);

        if (chain.Action.Kind == G5ActionKind.Reject)
        {
            return Failed(
                G5Iteration.I0,
                "i0-reject",
                layerPlan,
                G5IterationPlan.WholeShapeLayer,
                "(整图)",
                G5KeyFacts.Pseudo,
                chain,
                context,
                predicates,
                "I0 规则链命中 reject：该图形直接判不可做。");
        }

        if (chain.Action.StripsAnything)
        {
            return Failed(
                G5Iteration.I0,
                "i0-invalid",
                layerPlan,
                G5IterationPlan.WholeShapeLayer,
                "(整图)",
                G5KeyFacts.Pseudo,
                chain,
                context,
                predicates,
                $"I0 不支持拆块（动作 {chain.Action.Text}）；I0 只判「原图两半可交换」。");
        }

        if (G5Judge.IsAc(document))
        {
            return new G5IterationResult(
                G5Iteration.I0,
                true,
                G5Outcome.AcHit,
                string.Empty,
                chain.Consulted,
                chain.Consulted,
                chain.Position,
                -1,
                "I0：原图两半可交换 ⇒ AC 类（不拆任何东西）。",
                null);
        }

        return Failed(
            G5Iteration.I0,
            "i0-not-swappable",
            layerPlan,
            G5IterationPlan.WholeShapeLayer,
            "(整图)",
            G5KeyFacts.Pseudo,
            chain,
            context,
            predicates,
            "I0：原图两半不可交换，进入 I1。");
    }

    #endregion

    #region I1

    /// <summary>
    /// I1：层初始化（hybrid / swapOnly）→ 预计算 → 从上到下逐层查表 → AC 校验。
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
    /// <para>底层 L0 留给预留槽位 S1，规则循环到倒数第二层为止（方案 §1）。</para>
    /// </summary>
    private G5IterationResult EvaluateI1(
        ShapeDocument document,
        G5IterationPlan plan,
        G5PredicateEvaluator predicates,
        G5Precompute pre)
    {
        int parts = document.PartCount;

        var stripped = new bool[document.LayerCount, parts];

        var enable = new bool[] { true, true, true, true };

        int attempts = 0;
        int width = 0;

        LayerProbe? top = null;
        LayerProbe? lastStrip = null;

        for (int layer = pre.TopLayer; layer >= 1; layer--)
        {
            if (document.IsLayerEmpty(layer))
            {
                continue;
            }

            G5LayerPlan layerPlan = plan.LayerOrDefault(LayerKey(layer));

            var enableSnapshot = (bool[])enable.Clone();

            var context = new G5EvalContext(document, pre, layer, enableSnapshot, stripped);

            G5KeyFacts facts = BuildFacts(pre, document, layer, enableSnapshot);

            ChainHit chain = EvaluateChain(layerPlan, facts, context, predicates, null);

            attempts += chain.Consulted;
            width = Math.Max(width, chain.Consulted);

            var probe = new LayerProbe(layer, facts, chain, layerPlan, enableSnapshot, context);

            top ??= probe;

            if (chain.Action.Kind == G5ActionKind.Reject)
            {
                string note = "命中 reject 规则：本图形在当前条件表下不可做。";

                G5FailurePoint failure = BuildFailure(
                    G5Iteration.I1,
                    "reject",
                    probe,
                    predicates,
                    attempts,
                    note);

                return new G5IterationResult(
                    G5Iteration.I1,
                    true,
                    G5Outcome.Failed,
                    "reject",
                    attempts,
                    width,
                    0,
                    probe.Layer,
                    note,
                    failure);
            }

            int mask = chain.Action.Kind == G5ActionKind.Strip ? chain.Action.Mask : 0;

            if (mask != 0)
            {
                for (int quadrant = 0; quadrant < parts; quadrant++)
                {
                    if ((mask & (1 << quadrant)) != 0)
                    {
                        stripped[layer, quadrant] = true;
                    }
                }

                lastStrip = probe;

                ShapeDocument current = G5Judge.ApplyStrip(document, stripped);

                if (G5Judge.IsAc(current))
                {
                    return new G5IterationResult(
                        G5Iteration.I1,
                        true,
                        G5Outcome.AcHit,
                        string.Empty,
                        attempts,
                        width,
                        chain.Position,
                        layer,
                        $"I1：拆到 L{layer}（{chain.Action.Text}）后，原图剩余部分两半可交换 ⇒ AC 类。",
                        null);
                }
            }

            // 累积：上层可拆是下层可拆的前提。
            for (int quadrant = 0; quadrant < enable.Length && quadrant < parts; quadrant++)
            {
                enable[quadrant] &= (mask & (1 << quadrant)) != 0;
            }
        }

        if (lastStrip is null)
        {
            int fallbackLayer = Math.Max(pre.TopLayer, 0);

            LayerProbe probe = top ?? new LayerProbe(
                fallbackLayer,
                BuildFacts(pre, document, fallbackLayer, enable),
                ChainHit.Default(G5Action.Keep),
                plan.LayerOrDefault(LayerKey(fallbackLayer)),
                enable,
                new G5EvalContext(document, pre, fallbackLayer, enable, stripped));

            const string note =
                "整轮没有拆过任何块（规则表全空 / 全是 keep）：需要在本层加第一条 strip 规则。";

            G5FailurePoint failure = BuildFailure(
                G5Iteration.I1,
                "no-strip",
                probe,
                predicates,
                attempts,
                note);

            return new G5IterationResult(
                G5Iteration.I1,
                true,
                G5Outcome.Failed,
                "no-strip",
                attempts,
                width,
                0,
                probe.Layer,
                note,
                failure);
        }

        {
            string note =
                $"拆到 L{lastStrip.Layer} 后 AC 校验仍未通过：需要继续往下拆（或改这一层的条件）。";

            G5FailurePoint failure = BuildFailure(
                G5Iteration.I1,
                "ac-miss",
                lastStrip,
                predicates,
                attempts,
                note);

            return new G5IterationResult(
                G5Iteration.I1,
                true,
                G5Outcome.Failed,
                "ac-miss",
                attempts,
                width,
                0,
                lastStrip.Layer,
                note,
                failure);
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

    /// <summary>一次规则链查询的结果。</summary>
    private sealed class ChainHit
    {
        public ChainHit(G5Rule? rule, G5Action action, int position, int consulted)
        {
            Rule = rule;
            Action = action;
            Position = position;
            Consulted = consulted;
        }

        /// <summary>命中的规则（null = 走了默认动作）。</summary>
        public G5Rule? Rule { get; }

        /// <summary>生效的动作。</summary>
        public G5Action Action { get; }

        /// <summary>位置（第几条规则，1 起；0 = 默认）。</summary>
        public int Position { get; }

        /// <summary>本次查表咨询了多少条候选规则（尝试次数）。</summary>
        public int Consulted { get; }

        /// <summary>默认命中。</summary>
        public static ChainHit Default(G5Action action)
        {
            return new ChainHit(null, action, 0, 0);
        }

        /// <summary>命中规则的显示（<c>1</c> / <c>default</c>）。</summary>
        public string Text =>
            Position > 0
                ? Position.ToString(CultureInfo.InvariantCulture)
                : "default";
    }

    /// <summary>
    /// 规则链求值：按数组顺序，第一条「键命中 + 谓词全部为真」的规则生效；
    /// 都不命中则用默认动作。
    ///
    /// <para><paramref name="overrides"/> 只给反事实提示用（强制某些谓词取指定值），
    /// 正常求解永远传 null。</para>
    /// </summary>
    private static ChainHit EvaluateChain(
        G5LayerPlan plan,
        G5KeyFacts facts,
        G5EvalContext context,
        G5PredicateEvaluator predicates,
        IReadOnlyDictionary<string, bool>? overrides)
    {
        int consulted = 0;

        for (int index = 0; index < plan.Rules.Count; index++)
        {
            G5Rule rule = plan.Rules[index];

            consulted++;

            if (!rule.Key.Matches(facts))
            {
                continue;
            }

            if (!PredicatesHold(rule, context, predicates, overrides))
            {
                continue;
            }

            return new ChainHit(rule, rule.Action, index + 1, consulted);
        }

        return new ChainHit(null, plan.Default, 0, consulted);
    }

    /// <summary>规则的谓词是否全部为真（AND）。谓词求值出错按「不命中」处理。</summary>
    private static bool PredicatesHold(
        G5Rule rule,
        G5EvalContext context,
        G5PredicateEvaluator predicates,
        IReadOnlyDictionary<string, bool>? overrides)
    {
        bool hold = true;

        foreach (string id in rule.Predicates)
        {
            if (overrides is not null && overrides.TryGetValue(id, out bool forced))
            {
                hold &= forced;
                continue;
            }

            if (!predicates.Evaluate(id, context, out bool value, out _))
            {
                hold = false;
                continue;
            }

            hold &= value;
        }

        return hold;
    }

    #endregion

    #region 事实与失败记录

    /// <summary>层键：<c>L4</c> …</summary>
    public static string LayerKey(int layer)
    {
        return "L" + layer.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>算一层的查表事实。</summary>
    private static G5KeyFacts BuildFacts(
        G5Precompute pre,
        ShapeDocument document,
        int layer,
        bool[] enable)
    {
        int parts = document.PartCount;

        var types = new CellType[parts];

        // 支撑标记：按**标记种类**汇总本层的存在性（左 / 右 / 对角左 / 对角右），
        // 与局部键的 supports 四位一一对应；「哪个象限带标记」交给 support 谓词。
        var supports = new bool[4];

        for (int quadrant = 0; quadrant < parts; quadrant++)
        {
            types[quadrant] = document[layer, quadrant].Type;

            G5SupportFlags flags = pre.Support(layer, quadrant);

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
