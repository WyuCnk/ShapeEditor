using ShapeEditor.Core.Analysis.Tmam.G5;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Tests;

/// <summary>
/// TMAM-G5 实验框架（数据驱动、条件表可编辑、不做 ulong 化）的单元测试。
///
/// <para>覆盖四件事：</para>
/// <list type="number">
/// <item>conditions.json 的解析 / 自检 / 表规模；</item>
/// <item>I0（原图可交换）与 I1（逐层拆 + AC 校验）的判定，以及「改条件表就改结论」；</item>
/// <item>局部键的位（enable）与谓词库（位置 + 类型断言，AND）；</item>
/// <item>支撑标记严格按方案附录 D（左右 / 对角 / 悬挂晶体）。</item>
/// </list>
/// </summary>
internal static class G5Tests
{
    #region conditions.json

    /// <summary>内置 R1 基线：I0 一条规则、I1 五层空表、I2–I4 空，谓词 4 条。</summary>
    public static void BaselineTableParses()
    {
        G5ConditionSet set = G5ConditionSet.Baseline();

        Assert.Equal("G5-R1", set.Name);
        Assert.Equal("tmam-g5-v2", set.BaseVersion);
        Assert.Equal(4, set.PredicateOrder.Count, "C# 谓词库应有 4 条");
        Assert.Equal(1, set.RuleCount, "R1 只有 I0 一条规则");

        G5IterationPlan? i0 = set.Plan(G5Iteration.I0);

        Assert.True(i0 is not null, "I0 应存在");
        Assert.True(!i0!.IsBlank, "I0 不应是空表");

        G5LayerPlan whole = i0.LayerOrDefault(G5IterationPlan.WholeShapeLayer);

        Assert.Equal(1, whole.Rules.Count, "I0 应有一条整图规则");
        Assert.Equal(G5ActionKind.Keep, whole.Rules[0].Action.Kind);

        G5IterationPlan? i1 = set.Plan(G5Iteration.I1);

        Assert.True(i1 is not null, "I1 应存在");
        Assert.Equal(5, i1!.Layers.Count, "I1 应有 L4–L0 五层");
        Assert.Equal(0, i1.RuleCount, "I1 五层表全空");

        foreach (string layerKey in new[] { "L4", "L3", "L2", "L1", "L0" })
        {
            G5LayerPlan layer = i1.LayerOrDefault(layerKey);

            Assert.Equal(0, layer.Rules.Count, $"{layerKey} 应为空表");
            Assert.Equal(G5ActionKind.Keep, layer.Default.Kind, $"{layerKey} 默认应为 keep");
        }

        foreach (G5Iteration iteration in new[] { G5Iteration.I2, G5Iteration.I3, G5Iteration.I4 })
        {
            G5IterationPlan? plan = set.Plan(iteration);

            Assert.True(plan is null || plan.IsBlank, $"{iteration.Name()} 应为空（未实现）");
        }

        // 动作解析：4 位掩码的 bit q = 象限 q。
        Assert.Equal(0b0110, G5Action.Parse("strip:0110").Mask);
        // 掩码串第一位 = 象限 0：strip:0011 拆的是 q2/q3，所以掩码是 0b1100。
        Assert.Equal(0b1100, G5Action.Parse("strip:0011").Mask);
        Assert.Equal(0xF, G5Action.Parse("strip:0xF").Mask);
        Assert.Equal(1, G5Action.Parse("strip:0100").StrippedCount);
        Assert.Equal(G5ActionKind.Reject, G5Action.Parse("reject").Kind);
        Assert.Equal("strip:0110", G5Action.Strip(0b0110).Text);
    }

    /// <summary>条件表自检：引用不存在的谓词 / 非法动作 / I0 拆块 都要报出来。</summary>
    public static void TableValidationCatchesMistakes()
    {
        G5ConditionSet set = G5ConditionSet.Parse("""
{
  "name": "T",
  "predicates": {},
  "iteration": {
    "I0": { "layers": { "L*": { "rules": [ { "order": 1, "action": "strip:1111" } ] } } },
    "I1": {
      "layers": {
        "L4": { "rules": [ { "order": 1, "predicates": ["P99"], "action": "strip:0001" } ] },
        "L3": { "rules": [], "default": "keep" }
      }
    }
  }
}
""");

        IReadOnlyList<string> warnings = G5PredicateEvaluator.Validate(set);

        Assert.True(
            warnings.Any(warning => warning.Contains("P99", StringComparison.Ordinal)),
            "应报出引用不存在的谓词 P99：" + string.Join("；", warnings));

        Assert.True(
            warnings.Any(warning => warning.Contains("I0 不支持拆块", StringComparison.Ordinal)),
            "应报出 I0 不支持拆块：" + string.Join("；", warnings));

        Assert.Throws<FormatException>(() => G5Action.Parse("strip:9999"));
        Assert.Throws<FormatException>(() => G5Action.Parse("拆掉"));
    }

    #endregion

    #region I0 / I1

    /// <summary>I0：原图两半可交换 ⇒ AC 类，不进入 I1。</summary>
    public static void I0HitsSwappableOriginal()
    {
        // 三层实心：两半都可获得 ⇒ 可交换（rank 0）。
        ShapeDocument document = FromTopDown(
            "--------",
            "TTTT",
            "TTTT",
            "TTTT");

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, G5ConditionSet.Baseline());

        Assert.Equal(G5Outcome.AcHit, verdict.Outcome, verdict.Reason);
        Assert.Equal<G5Iteration?>(G5Iteration.I0, verdict.HitIteration, "应命中 I0");
        Assert.True(verdict.IsHit, "应判命中");
        Assert.True(verdict.Failure is null, "命中时不应有失败定位");

        Console.WriteLine("        （I0 命中：" + verdict.Reason + "）");
    }

    /// <summary>
    /// I1 空表：整轮一条都不拆 ⇒ 失败阶段 no-strip，定位在<b>第一个</b>查表的层
    /// （也就是「该加第一条 strip 规则」的那一层）。
    /// </summary>
    public static void I1EmptyTableStopsAtTopLayer()
    {
        // 顶到 L2：z2 = P... / z1 = TTT. / z0 = P...
        ShapeDocument document = FromTopDown(
            "....",
            "....",
            "P...",
            "TTT.",
            "P...");

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, G5ConditionSet.Baseline());

        Assert.Equal(G5Outcome.Failed, verdict.Outcome, verdict.Reason);

        G5FailurePoint? failure = verdict.Failure;

        Assert.True(failure is not null, "失败时必须有失败定位");
        Assert.Equal(G5Iteration.I1, failure!.Iteration);
        Assert.Equal("no-strip", failure.Stage);
        Assert.Equal(2, failure.Layer, "应定位在最高非空层 L2");
        Assert.Equal("L2", failure.LayerKey);
        Assert.Equal("default", failure.MatchedRule, "空表应走默认 keep");

        Assert.True(
            failure.CandidateRules.Contains("需要新增 strip 规则", StringComparison.Ordinal),
            "空表应提示新增 strip 规则：" + failure.CandidateRules);

        Assert.True(
            failure.LocalKey.Contains("types=", StringComparison.Ordinal),
            "localKey 应是事实文本：" + failure.LocalKey);

        Assert.Equal(4, failure.PredicateBits.Length, "R1 谓词 4 条 ⇒ predicateBits 4 位");

        // L2 上方（L3/L4）全空：P01（至少一象限为空）= 1、P02（全空）= 1；
        // P03（本层含主水晶塔象限块）、P04（左支撑标记）都为 0。
        Assert.Equal("1100", failure.PredicateBits, "R1 谓词在本例上的取值");

        Console.WriteLine($"        （失败定位：{failure.Describe()}）");
    }

    /// <summary>
    /// 数据驱动：同一张图，空表 → 失败；给 L1 加一条 strip 规则 → AC 命中。
    /// 这是「改 conditions.json 就能改行为」的最小证据。
    /// </summary>
    public static void StripRuleChangesOutcome()
    {
        // 两层：z1 = TTT. / z0 = P...（拆掉 L1 后只剩一根底针，两半可交换）。
        ShapeDocument document = FromTopDown("TTT.", "P...");

        G5Verdict baseline = G5Evaluator.Shared.Solve(document, G5ConditionSet.Baseline());

        Assert.Equal(G5Outcome.Failed, baseline.Outcome, "R1 空表应判失败");

        G5ConditionSet withStrip = Set("""
"L1": {
  "rules": [
    { "order": 1, "key": {}, "predicates": [], "action": "strip:1111", "note": "示例：L1 整层拆掉" }
  ],
  "default": "keep"
}
""");

        G5Verdict stripped = G5Evaluator.Shared.Solve(document, withStrip);

        Assert.Equal(G5Outcome.AcHit, stripped.Outcome, stripped.Reason);
        Assert.Equal<G5Iteration?>(G5Iteration.I1, stripped.HitIteration);
        Assert.Equal(1, stripped.HitLayer, "应在 L1 拆完之后命中 AC");
        Assert.Equal(1, stripped.HitRulePosition, "命中的是第 1 条规则");

        Console.WriteLine($"        （加一条 strip 规则后：{stripped.Reason}）");
    }

    /// <summary>
    /// 局部键的 enable 位：上层拆过才允许下层拆（累积）。
    /// L1 的规则写 enable=1111 会命中，写 enable=0000 不会命中。
    /// </summary>
    public static void EnableBitGatesTheLowerLayer()
    {
        ShapeDocument document = FromTopDown("TTT.", "P...");

        G5ConditionSet gated = Set("""
"L1": {
  "rules": [
    { "order": 1, "key": { "enable": "1111" }, "predicates": [], "action": "strip:1111" }
  ],
  "default": "keep"
}
""");

        G5Verdict hit = G5Evaluator.Shared.Solve(document, gated);

        Assert.Equal(G5Outcome.AcHit, hit.Outcome, hit.Reason);

        G5ConditionSet blocked = Set("""
"L1": {
  "rules": [
    { "order": 1, "key": { "enable": "0000" }, "predicates": [], "action": "strip:1111" }
  ],
  "default": "keep"
}
""");

        G5Verdict miss = G5Evaluator.Shared.Solve(document, blocked);

        Assert.Equal(G5Outcome.Failed, miss.Outcome, "enable=0000 的规则不应命中");
        Assert.Equal("no-strip", miss.Failure!.Stage);
        Assert.Equal("default", miss.Failure!.MatchedRule);
    }

    /// <summary>I2–I4 未实现，但路由保留：结论里能看出「不是穷尽否定」。</summary>
    public static void UnimplementedIterationsAreRouted()
    {
        ShapeDocument document = FromTopDown("....", "....", "P...", "TTT.", "P...");

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, G5ConditionSet.Baseline());

        Assert.Equal(5, verdict.Iterations.Count, "I0–I4 都应留下结论");

        Assert.True(verdict.Iterations[0].Implemented, "I0 已实现");
        Assert.True(verdict.Iterations[1].Implemented, "I1 已实现");

        foreach (G5IterationResult result in verdict.Iterations.Skip(2))
        {
            Assert.False(result.Implemented, result.Iteration.Name() + " 尚未实现");
            Assert.Equal("not-implemented", result.Stage);
        }

        Assert.True(
            verdict.Reason.Contains("未实现", StringComparison.Ordinal),
            "失败原因应说明 I2–I4 未实现：" + verdict.Reason);
    }

    #endregion

    #region 谓词

    /// <summary>谓词库：位置 + 类型断言（cellType / stripped / support / tower / swappable）。</summary>
    public static void PredicatesReadPositionTypeAndState()
    {
        // z4 = c...（顶层晶体，保证 hybrid 为空）
        // z3 = T..T
        // z2 = ..T.
        // z1 = Tc.T
        // z0 = .T.P
        ShapeDocument document = FromTopDown("c...", "T.TT", "..T.", "Tc.T", ".T.P");

        G5Precompute pre = G5Precompute.Compute(document);

        var evaluator = new G5PredicateEvaluator(G5ConditionSet.Parse("""
{
  "name": "P",
  "predicates": {
    "P01": { "kind": "cellType", "args": { "at": "L+1:q0", "value": "empty" } },
    "P02": { "kind": "cellType", "args": { "at": "L:q0", "value": "shape" } },
    "P03": { "kind": "stripped", "args": { "at": "L:q0", "value": "true" } },
    "P04": { "kind": "support", "args": { "at": "L:*", "flag": "left", "value": "true" } },
    "P05": { "kind": "tower", "args": { "at": "L:*", "value": "mainCrystal" } },
    "P06": { "kind": "swappable", "args": { "value": "swappable" } },
    "P07": { "kind": "cellType", "args": { "at": "L+1:*", "value": "empty", "quant": "all" } }
  },
  "iteration": {}
}
"""));

        var stripped = new bool[document.LayerCount, document.PartCount];

        G5EvalContext context = new(
            document,
            pre,
            1,
            new[] { true, true, true, true },
            stripped);

        Assert.True(Eval(evaluator, "P01", context), "z2 的 q0 是空 ⇒ P01 应为 true");
        Assert.True(Eval(evaluator, "P02", context), "z1 的 q0 是普通块 ⇒ P02 应为 true");
        Assert.False(Eval(evaluator, "P03", context), "还没拆 ⇒ P03 应为 false");

        stripped[1, 0] = true;

        Assert.True(Eval(evaluator, "P03", context), "标记为已拆后 ⇒ P03 应为 true");

        Assert.True(Eval(evaluator, "P04", context), "z1 q0 带左支撑标记 ⇒ P04 应为 true");
        Assert.False(Eval(evaluator, "P05", context), "z1 没有主水晶塔象限的块 ⇒ P05 应为 false");

        G5EvalContext layer3 = new(
            document,
            pre,
            3,
            new[] { true, true, true, true },
            stripped);

        Assert.True(
            Eval(evaluator, "P05", layer3),
            "z3 的 q2 是主水晶塔象限的块（顶晶在 q0）⇒ P05 应为 true");

        Assert.False(
            Eval(evaluator, "P07", layer3),
            "z3 上方（z4）不全是空 ⇒ quant=all 的 P07 应为 false");

        // swappable 谓词：整图换一张已知可交换的图来验证接线。
        ShapeDocument swappable = FromTopDown("--------", "TTTT", "TTTT", "TTTT");

        G5EvalContext whole = G5EvalContext.WholeShape(swappable);

        Assert.True(Eval(evaluator, "P06", whole), "三层实心应判可交换");
        Assert.False(
            Eval(evaluator, "P06", G5EvalContext.WholeShape(document)),
            "本例图形不应判可交换");
    }

    /// <summary>
    /// 反事实提示：命中的规则不是想要的，翻转某个谓词就能命中另一条 ⇒ candidateRules 要写出来。
    /// </summary>
    public static void CandidateRulesReportPredicateFlips()
    {
        ShapeDocument document = FromTopDown("TTT.", "P...");

        G5ConditionSet set = Set(
            """
"L1": {
  "rules": [
    { "order": 1, "key": {}, "predicates": ["P01"], "action": "strip:1111" },
    { "order": 2, "key": {}, "predicates": [], "action": "keep" }
  ],
  "default": "keep"
}
""",
            """
{
  "P01": { "kind": "cellType", "args": { "at": "L+1:q0", "value": "crystal" }, "note": "上方是晶体" }
}
""");

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, set);

        Assert.Equal(G5Outcome.Failed, verdict.Outcome, verdict.Reason);

        G5FailurePoint failure = verdict.Failure!;

        Assert.Equal("2", failure.MatchedRule, "第 1 条被谓词挡住，应命中第 2 条");
        Assert.Equal("0", failure.PredicateBits, "P01 在上方（越界层 = 空）应为 false");

        Assert.True(
            failure.CandidateRules.Contains("P01翻转", StringComparison.Ordinal),
            "应给出谓词翻转提示：" + failure.CandidateRules);

        Console.WriteLine($"        （反事实提示：{failure.CandidateRules}）");
    }

    #endregion

    #region 支撑标记（附录 D）

    /// <summary>
    /// 附录 D 的标记 1/2/3/4：左右支撑、对角支撑、接地层与顶针不参与。
    /// </summary>
    public static void SupportFlagsFollowAppendixD()
    {
        // z4 = c...（顶层晶体，保证 hybrid 为空 ⇒ swapOnly = 原图）
        // z3 = T..T   （q0 测标记 3；q3 的下面为空、左邻是 q2 的 T）
        // z2 = ..T.
        // z1 = Tc.T   （q0 测标记 1/2；q3 = 普通，下方是针）
        // z0 = .T.P
        ShapeDocument document = FromTopDown("c...", "T.TT", "..T.", "Tc.T", ".T.P");

        G5Precompute pre = G5Precompute.Compute(document);

        // 接地层：四个标记一律 false（附录 D.1）。
        foreach (int part in Enumerable.Range(0, 4))
        {
            Assert.False(
                pre.Support(0, part).Any,
                $"z0 q{part} 接地，不应带任何标记");
        }

        // 标记 1/2：下方为空 + 左/右邻是晶体或普通且其下方非空。
        G5SupportFlags leftRight = pre.Support(1, 0);

        Assert.True(leftRight.Left, "z1 q0 左邻 q3 是普通块、下方是针 ⇒ 标记 1");
        Assert.True(leftRight.Right, "z1 q0 右邻 q1 是晶体、下方是普通 ⇒ 标记 2");
        Assert.False(leftRight.DiagonalLeft, "z1 q0 左侧下方非空 ⇒ 标记 3 不成立");
        Assert.False(leftRight.DiagonalRight, "z1 q0 右侧下方非空 ⇒ 标记 4 不成立");

        // 标记 3：普通块 + 下方空 + 对角是晶体/普通且其下方非空 + 左邻是普通且下方为空。
        G5SupportFlags diagonal = pre.Support(3, 0);

        Assert.True(diagonal.DiagonalLeft, "z3 q0 应命中标记 3（对角 q2 下方非空、左邻 q3 下方为空）");
        Assert.False(diagonal.Left, "z3 q0 左邻下方为空 ⇒ 标记 1 不成立");
        Assert.False(diagonal.Right, "z3 q0 右邻 q1 是空 ⇒ 标记 2 不成立");

        // 顶针不参与：z0 q3 是针。
        Assert.False(pre.Support(0, 3).Any, "顶针不计算任何标记");
    }

    /// <summary>附录 D 的标记 4（对角右）：与标记 3 左右对称的一张图。</summary>
    public static void SupportFlagFourIsMirrored()
    {
        // z2 = c...（顶层晶体）；z1 = TTT.；z0 = .T.T
        ShapeDocument document = FromTopDown("c...", "TTT.", "..TT");

        G5Precompute pre = G5Precompute.Compute(document);

        G5SupportFlags flags = pre.Support(1, 0);

        Assert.True(
            flags.DiagonalRight,
            "z1 q0 的右邻 q1 是普通块且下方为空、对角 q2 下方非空 ⇒ 标记 4");

        Assert.False(flags.DiagonalLeft, "左邻 q3 是空 ⇒ 标记 3 不成立");
        Assert.False(flags.Left, "左邻不是晶体/普通 ⇒ 标记 1 不成立");
        Assert.False(flags.Right, "右邻下方为空 ⇒ 标记 2 不成立");
    }

    /// <summary>
    /// 附录 D.4 悬挂晶体：上方晶体把下方晶体视为空后重算标记 1/2；
    /// 下方晶体的标记 1/2 一律 false。
    /// </summary>
    public static void HangingCrystalFollowsAppendixD()
    {
        // z2 = ..Tc  （q3 = 上方晶体、q2 = 普通）
        // z1 = T.Pc  （q3 = 下方晶体、q2 = 顶针、q0 = 普通）
        // z0 = T...  （q0 非空，让下方晶体的右邻「下方非空」；q3 为空，让晶体对悬空）
        ShapeDocument document = FromTopDown("..Tc", "T.Pc", "T...");

        G5Precompute pre = G5Precompute.Compute(document);

        G5SupportFlags upper = pre.Support(2, 3);

        Assert.True(
            upper.Left,
            "上方晶体：下方晶体视为空 ⇒ 前提成立；左邻 q2 是普通、其下方是针 ⇒ 标记 1");

        Assert.False(upper.Right, "上方晶体的右邻 q0 是空 ⇒ 标记 2 不成立");

        G5SupportFlags lower = pre.Support(1, 3);

        Assert.False(
            lower.Right,
            "下方晶体：标记 1/2 一律 false（即使右邻 q0 是普通、其下方非空）");

        Assert.False(lower.Any, "下方晶体四个标记都应为 false");
    }

    #endregion

    #region 工具

    /// <summary>按「顶层在前」的逐层文本造图（'.' 空 / 'P' 针 / 'c' 晶体 / 其它字母 = 普通块）。</summary>
    private static ShapeDocument FromTopDown(params string[] rows)
    {
        var document = new ShapeDocument(rows.Length, 4);

        for (int index = 0; index < rows.Length; index++)
        {
            int layer = rows.Length - 1 - index;
            string row = rows[index];

            for (int part = 0; part < 4; part++)
            {
                document[layer, part] = row[part] switch
                {
                    '.' => ShapeCell.Empty(),
                    'P' => ShapeCell.Pin(),
                    'c' => ShapeCell.Crystal('r'),
                    _ => ShapeCell.Shape('C', 'u')
                };
            }
        }

        return document;
    }

    /// <summary>造一张测试条件表：I0 一条 keep 规则，I1 的层表由参数给出。</summary>
    private static G5ConditionSet Set(string i1Layers, string predicates = "{}")
    {
        string json = $$"""
{
  "name": "T",
  "predicates": {{predicates}},
  "iteration": {
    "I0": {
      "layers": {
        "L*": { "rules": [ { "order": 1, "key": {}, "action": "keep" } ], "default": "keep" }
      }
    },
    "I1": { "layers": { {{i1Layers}} } }
  }
}
""";

        return G5ConditionSet.Parse(json);
    }

    private static bool Eval(
        G5PredicateEvaluator evaluator,
        string id,
        G5EvalContext context)
    {
        bool ok = evaluator.Evaluate(id, context, out bool value, out string error);

        Assert.True(ok, $"谓词 {id} 求值失败：{error}");

        return value;
    }

    #endregion
}
