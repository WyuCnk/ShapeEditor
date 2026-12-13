using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Analysis.Tmam.G5;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Tests;

/// <summary>
/// TMAM-G5 实验框架（数据驱动、条件表可编辑、不做 ulong 化）的单元测试。
///
/// <para>覆盖五件事：</para>
/// <list type="number">
/// <item>conditions.json 的解析 / 自检 / 表规模；</item>
/// <item>I0 简单图形（无晶体 ⇒ 可做 / 不可做，直接结束）；</item>
/// <item>I1 初始可交换 与 I2（逐层拆 + AC 校验）的判定，以及「改条件表就改结论」；</item>
/// <item>局部键的位（enable）与谓词库（位置 + 类型断言，AND）；</item>
/// <item>支撑标记严格按方案附录 D（左右 / 对角 / 悬挂晶体）。</item>
/// </list>
/// </summary>
internal static class G5Tests
{
    #region conditions.json

    /// <summary>
    /// 内置 R1 基线：I0 / I1 是固定判据（无层表），I2 五层空表，I3–I5 空，谓词 4 条。
    /// </summary>
    public static void BaselineTableParses()
    {
        G5ConditionSet set = G5ConditionSet.Baseline();

        Assert.Equal("G5-R1", set.Name);
        Assert.Equal("tmam-g5-v2", set.BaseVersion);
        Assert.Equal(4, set.PredicateOrder.Count, "R1 谓词库应有 4 条");
        Assert.Equal(0, set.RuleCount, "R1 没有任何层规则（I0/I1 是固定判据）");

        // I0 / I1：固定判据，没有层表。
        foreach (G5Iteration iteration in new[] { G5Iteration.I0, G5Iteration.I1 })
        {
            G5IterationPlan? plan = set.Plan(iteration);

            Assert.True(plan is null || plan.IsBlank, iteration.Name() + " 不应有层表");
            Assert.True(iteration.IsFixed(), iteration.Name() + " 应是固定判据");
            Assert.True(iteration.IsImplemented(), iteration.Name() + " 应已实现");
        }

        // I2：表驱动，五层表全空（default keep）。
        G5IterationPlan? i2 = set.Plan(G5Iteration.I2);

        Assert.True(i2 is not null, "I2 应存在");
        Assert.Equal(5, i2!.Layers.Count, "I2 应有 L4–L0 五层");
        Assert.Equal(0, i2.RuleCount, "I2 五层表全空");

        foreach (string layerKey in new[] { "L4", "L3", "L2", "L1", "L0" })
        {
            G5LayerPlan layer = i2.LayerOrDefault(layerKey);

            Assert.Equal(0, layer.Rules.Count, $"{layerKey} 应为空表");
            Assert.Equal(G5ActionKind.Keep, layer.Default.Kind, $"{layerKey} 默认应为 keep");
        }

        // I3–I5：管线 / 特殊集固定链都已实现（R7 起；I5 只对 5 层 × 4 象限生效）。
        foreach (G5Iteration iteration in new[] { G5Iteration.I3, G5Iteration.I4 })
        {
            G5IterationPlan? plan = set.Plan(iteration);

            Assert.True(plan is null || plan.IsBlank, $"{iteration.Name()} 应为空（R1 基线没有管线配置）");
            Assert.True(iteration.IsImplemented(), iteration.Name() + " 应已实现");
        }

        Assert.True(G5Iteration.I5.IsImplemented(), "I5 特殊集固定链应已实现");
        Assert.True(G5Iteration.I5.IsFixed(), "I5 是固定链（无层表）");

        Assert.Equal(6, G5Iterations.All.Length, "iteration 应为 I0–I5 六个");

        // 动作解析：4 位掩码的 bit q = 象限 q。
        Assert.Equal(0b0110, G5Action.Parse("strip:0110").Mask);
        // 掩码串第一位 = 象限 0：strip:0011 拆的是 q2/q3，所以掩码是 0b1100。
        Assert.Equal(0b1100, G5Action.Parse("strip:0011").Mask);
        Assert.Equal(0xF, G5Action.Parse("strip:0xF").Mask);
        Assert.Equal(1, G5Action.Parse("strip:0100").StrippedCount);
        Assert.Equal(G5ActionKind.Reject, G5Action.Parse("reject").Kind);
        Assert.Equal("strip:0110", G5Action.Strip(0b0110).Text);
    }

    /// <summary>条件表自检：不存在的谓词 / 给固定判据写层表 / 给未实现 iteration 写内容。</summary>
    public static void TableValidationCatchesMistakes()
    {
        G5ConditionSet set = G5ConditionSet.Parse("""
{
  "name": "T",
  "predicates": {},
  "iteration": {
    "I0": { "layers": { "L1": { "rules": [ { "order": 1, "action": "strip:1111" } ] } } },
    "I2": {
      "layers": {
        "L4": { "rules": [ { "order": 1, "predicates": ["P99"], "action": "strip:0001" } ] },
        "L3": { "rules": [], "default": "keep" }
      }
    },
    "I5": { "layers": { "L2": { "rules": [ { "order": 1, "action": "keep" } ] } } }
  }
}
""");

        IReadOnlyList<string> warnings = G5PredicateEvaluator.Validate(set);

        Assert.True(
            warnings.Any(warning => warning.Contains("P99", StringComparison.Ordinal)),
            "应报出引用不存在的谓词 P99：" + string.Join("；", warnings));

        Assert.True(
            warnings.Any(warning => warning.Contains("固定判据", StringComparison.Ordinal)),
            "应报出给 I0 写了层表：" + string.Join("；", warnings));

        Assert.True(
            warnings.Any(warning => warning.Contains("I5", StringComparison.Ordinal) &&
                                    warning.Contains("固定判据", StringComparison.Ordinal)),
            "应报出 I5 是固定链却有层表：" + string.Join("；", warnings));

        Assert.Throws<FormatException>(() => G5Action.Parse("strip:9999"));
        Assert.Throws<FormatException>(() => G5Action.Parse("拆掉"));
    }

    #endregion

    #region I0 简单图形（无晶体）

    /// <summary>
    /// I0 正向：完全不含晶体且稳定 ⇒ 可制作的简单图形，命中 I0 后直接结束。
    ///
    /// <para>为了证明「真的没走层表」，条件表把 I2 的 L1 写成 reject：
    /// 如果 I0 没有直接结束，结论会变成 i2 的 reject 失败。</para>
    /// </summary>
    public static void SimpleShapeWithoutCrystalsIsSolved()
    {
        ShapeDocument document = FromTopDown("--------", "TTTT", "TTTT", "TTTT");

        G5ConditionSet set = G5ConditionSet.Parse("""
{
  "name": "reject-all",
  "predicates": {},
  "iteration": {
    "I2": { "layers": { "L1": { "rules": [ { "order": 1, "key": {}, "action": "reject" } ] } } }
  }
}
""");

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, set);

        Assert.Equal(G5Outcome.SimpleSolved, verdict.Outcome, verdict.Reason);
        Assert.True(verdict.IsHit, "简单图形应算「可做」");
        Assert.Equal<G5Iteration?>(G5Iteration.I0, verdict.HitIteration, "应命中 I0");
        Assert.Equal(1, verdict.Iterations.Count, "I0 命中后直接结束，只剩 I0 一条结论");
        Assert.Equal(G5Iteration.I0, verdict.Iterations[0].Iteration);
        Assert.True(verdict.Pre is null, "I0 不做 hybrid / 支撑标记预计算");
        Assert.True(verdict.Failure is null, "I0 没有失败定位");
        Assert.True(
            verdict.Reason.Contains("simple", StringComparison.Ordinal),
            "结论应注明 simple：" + verdict.Reason);
        Assert.True(
            verdict.Reason.Contains("稳定", StringComparison.Ordinal),
            "结论应注明稳定：" + verdict.Reason);

        Console.WriteLine("        （I0 可做：" + verdict.Reason + "）");
    }

    /// <summary>I0 负向：无晶体但不稳定 ⇒ 不可做，同样直接结束。</summary>
    public static void UnstableShapeWithoutCrystalsIsUnsolvable()
    {
        // z2 的普通块悬空（下方全空、四周无邻），一次下落后掉到地面 ⇒ 不稳定。
        ShapeDocument document = FromTopDown("T...", "....", "....");

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, G5ConditionSet.Baseline());

        Assert.Equal(G5Outcome.Unsolvable, verdict.Outcome, verdict.Reason);
        Assert.False(verdict.IsHit, "不可做不算命中");
        Assert.True(verdict.HitIteration is null, "不可做没有命中 iteration");
        Assert.Equal(1, verdict.Iterations.Count, "I0 直接结束后只剩 I0 一条结论");
        Assert.Equal("i0-unsolvable", verdict.Iterations[0].Stage);
        Assert.True(verdict.Failure is null, "I0 没有条件表失败定位");
        Assert.True(
            verdict.Reason.Contains("simple", StringComparison.Ordinal),
            "结论应注明 simple：" + verdict.Reason);
        Assert.True(
            verdict.Reason.Contains("不稳定", StringComparison.Ordinal),
            "结论应注明不稳定：" + verdict.Reason);
    }

    /// <summary>含晶体的图形跳过 I0，走 I1–I5（I0 结论是「不适用」）。</summary>
    public static void CrystalShapeSkipsSimpleIteration()
    {
        ShapeDocument document = FromTopDown("c...", "T.TT", "..T.", "Tc.T", ".T.P");

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, G5ConditionSet.Baseline());

        Assert.Equal(G5Outcome.Failed, verdict.Outcome, verdict.Reason);
        Assert.Equal(6, verdict.Iterations.Count, "含晶体 ⇒ I0–I5 都留下结论");

        G5IterationResult simple = verdict.Iterations[0];

        Assert.Equal(G5Iteration.I0, simple.Iteration);
        Assert.True(simple.Outcome is null, "I0 对含晶体图形不适用（Skip）");

        Assert.True(verdict.Iterations[1].Implemented, "I1 应被执行");
        Assert.True(verdict.Iterations[2].Implemented, "I2 应被执行");
        Assert.True(verdict.Pre is not null, "含晶体 ⇒ 走 hybrid / 支撑标记预计算");

        // I5 现在接上了，最终结论可能由 I5 给出；这里只钉住 I2 自己的失败定位。
        G5IterationResult i2 = verdict.Iterations.First(result => result.Iteration == G5Iteration.I2);

        Assert.True(i2.Failure is not null, "I2 空表应留下失败定位");
        Assert.Equal(G5Iteration.I2, i2.Failure!.Iteration);
        Assert.Equal("enable-zero", i2.Failure.Stage);
    }

    #endregion

    #region I1 / I2

    /// <summary>I1：原图两半直接可交换 ⇒ AC 类，不进入 I2。</summary>
    public static void I1HitsSwappableOriginal()
    {
        // docs/tmam-4q5l-algorithm-cn.md 算例 4 的 rank 0 目标（含晶体，两半都可获得）。
        // 逐层（顶层在前）：z4/z2/z0 全普通，z3/z1 的 q0 是晶体。
        ShapeDocument document = FromTopDown(
            "TTTT",
            "cTTT",
            "TTTT",
            "cTTT",
            "TTTT");

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, G5ConditionSet.Baseline());

        Assert.Equal(G5Outcome.AcHit, verdict.Outcome, verdict.Reason);
        Assert.Equal<G5Iteration?>(G5Iteration.I1, verdict.HitIteration, "应命中 I1");
        Assert.True(verdict.IsHit, "应判命中");
        Assert.True(verdict.Failure is null, "命中时不应有失败定位");

        Console.WriteLine("        （I1 命中：" + verdict.Reason + "）");
    }

    /// <summary>
    /// I2 空表：第一层 keep 之后 enable 变成 0，进入下一层前就被剪枝停住
    /// ⇒ 失败阶段 <c>enable-zero</c>，定位在没用到的下一层。
    /// </summary>
    public static void I2EmptyTableStopsAtEnableZero()
    {
        // 顶到 L2：z2 = c...（含晶体，才走 I1–I5）/ z1 = TTT. / z0 = P...
        ShapeDocument document = FromTopDown(
            "....",
            "....",
            "c...",
            "TTT.",
            "P...");

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, G5ConditionSet.Baseline());

        // I5 接上后最终结论可能由 I5 给出；本用例只钉 I2 空表的剪枝。
        G5IterationResult i2 = verdict.Iterations.First(result => result.Iteration == G5Iteration.I2);

        G5FailurePoint? failure = i2.Failure;

        Assert.True(failure is not null, "I2 空表必须有失败定位");
        Assert.Equal(G5Iteration.I2, failure!.Iteration);
        Assert.Equal("enable-zero", failure.Stage);
        Assert.Equal(2, failure.Layer, "失败定位放在最后查过表的 L2");
        Assert.Equal("L2", failure.LayerKey);
        Assert.Equal("default", failure.MatchedRule, "空表应走默认 keep");
        Assert.True(
            failure.Note.Contains("enable 全 0", StringComparison.Ordinal),
            "失败说明应写明 enable 全 0：" + failure.Note);

        Assert.True(
            failure.CandidateRules.Contains("需要新增 strip 规则", StringComparison.Ordinal),
            "空表应提示新增 strip 规则：" + failure.CandidateRules);

        Assert.True(
            failure.LocalKey.Contains("types=", StringComparison.Ordinal),
            "localKey 应是事实文本：" + failure.LocalKey);

        Assert.Equal(4, failure.PredicateBits.Length, "R1 谓词 4 条 ⇒ predicateBits 4 位");

        Console.WriteLine($"        （失败定位：{failure.Describe()}）");
    }

    /// <summary>
    /// 数据驱动：同一张图，空表 → 失败；给 L1 加一条 strip 规则 → AC 命中。
    /// 这是「改 conditions.json 就能改行为」的最小证据。
    /// </summary>
    public static void StripRuleChangesOutcome()
    {
        // z3 = ...c（顶晶在顶层 ⇒ hybrid 初值为空）/ 下面三层：拆掉 L3 后可交换。
        ShapeDocument document = FromTopDown("...c", "TTT.", "TTTT", "TTTT");

        G5Verdict baseline = G5Evaluator.Shared.Solve(document, G5ConditionSet.Baseline());

        Assert.Equal(G5Outcome.Failed, baseline.Outcome, "R1 空表应判失败");

        G5ConditionSet withStrip = Set("""
"L3": {
  "rules": [
    { "order": 1, "key": {}, "predicates": [], "action": "strip:1111", "note": "示例：L3 整层拆掉" }
  ],
  "default": "keep"
}
""");

        G5Verdict stripped = G5Evaluator.Shared.Solve(document, withStrip);

        Assert.Equal(G5Outcome.AcHit, stripped.Outcome, stripped.Reason);
        Assert.Equal<G5Iteration?>(G5Iteration.I2, stripped.HitIteration);
        Assert.Equal(3, stripped.HitLayer, "应在 L3 拆完之后命中 AC");
        Assert.Equal(1, stripped.HitRulePosition, "命中的是第 1 条规则");

        Console.WriteLine($"        （加一条 strip 规则后：{stripped.Reason}）");
    }

    /// <summary>
    /// 局部键的 enable 位：上层拆过才允许下层拆（累积）。
    /// L3 的规则写 enable=1111 会命中，写 enable=0000 不会命中。
    ///
    /// <para>图形用「顶晶在顶层」的那张（hybrid 初值为空），避免层初始化直接 AC。</para>
    /// </summary>
    public static void EnableBitGatesTheLowerLayer()
    {
        ShapeDocument document = FromTopDown("...c", "TTT.", "TTTT", "TTTT");

        G5ConditionSet gated = Set("""
"L3": {
  "rules": [
    { "order": 1, "key": { "enable": "1111" }, "predicates": [], "action": "strip:1111" }
  ],
  "default": "keep"
}
""");

        G5Verdict hit = G5Evaluator.Shared.Solve(document, gated);

        Assert.Equal(G5Outcome.AcHit, hit.Outcome, hit.Reason);

        G5ConditionSet blocked = Set("""
"L3": {
  "rules": [
    { "order": 1, "key": { "enable": "0000" }, "predicates": [], "action": "strip:1111" }
  ],
  "default": "keep"
}
""");

        G5Verdict miss = G5Evaluator.Shared.Solve(document, blocked);

        G5IterationResult missI2 = miss.Iterations.First(result => result.Iteration == G5Iteration.I2);

        Assert.Equal("enable-zero", missI2.Stage, "enable=0000 的规则不应命中（下一层被剪枝）");
        Assert.Equal("default", missI2.Failure!.MatchedRule);
    }

    /// <summary>
    /// enable 前置剪枝：进入某层时若 q1–q3 的上方全都没拆（enable &amp; 0b1110 == 0），
    /// 立刻停止拆层，不再查后面的层，并记下 <c>enable-zero</c> 阶段。
    /// </summary>
    public static void EnableZeroStopsBeforeNextLayer()
    {
        // z3 = ...c（顶晶在顶层 ⇒ hybrid 初值为空；整图不可交换）/ 下面三层实心。
        ShapeDocument document = FromTopDown("...c", "TTT.", "TTTT", "TTTT");

        G5ConditionSet set = Set("""
"L3": { "rules": [ { "order": 1, "key": {}, "action": "keep" } ], "default": "keep" },
"L2": { "rules": [ { "order": 1, "key": {}, "action": "reject" } ], "default": "keep" }
""");

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, set);

        G5IterationResult i2 = verdict.Iterations.First(result => result.Iteration == G5Iteration.I2);

        Assert.Equal("enable-zero", i2.Stage, "I2 应停在 enable-zero：" + i2.Note);
        Assert.True(
            i2.Note.Contains("enable 全 0", StringComparison.Ordinal),
            "说明里应写 enable 全 0：" + i2.Note);
        Assert.Equal("L3", i2.Failure!.LayerKey, "失败定位在最后查过表的 L3");
        Assert.True(
            i2.Failure!.Note.Contains("L2", StringComparison.Ordinal),
            "说明里应指出是在进入 L2 时被剪枝：" + i2.Failure!.Note);

        // L1 的 reject 没有被走到。
        Assert.NotEqual("reject", i2.Stage);
    }

    /// <summary>I3–I5 都已路由：I3/I4 管线骨架，I5 特殊集固定链。</summary>
    public static void UnimplementedIterationsAreRouted()
    {
        ShapeDocument document = FromTopDown("....", "c...", "P...", "TTT.", "P...");

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, G5ConditionSet.Baseline());

        Assert.Equal(6, verdict.Iterations.Count, "I0–I5 都应留下结论");

        Assert.True(verdict.Iterations[0].Implemented, "I0 已实现");
        Assert.True(verdict.Iterations[1].Implemented, "I1 已实现");
        Assert.True(verdict.Iterations[2].Implemented, "I2 已实现");

        // I3 / I4 是管线骨架：能跑、能记阶段名。
        G5IterationResult i3 = verdict.Iterations[3];
        G5IterationResult i4 = verdict.Iterations[4];

        Assert.Equal(G5Iteration.I3, i3.Iteration);
        Assert.True(i3.Implemented, "I3 管线骨架应能跑");
        Assert.True(i3.Outcome is null, "I3 停在未完成阶段，不给结论");
        Assert.True(
            i3.Stage is "halves" or "fill" or "lift",
            "I3 应说清停在哪个阶段（pin-stack / stack@zN / compare）：" + i3.Stage);

        Assert.Equal(G5Iteration.I4, i4.Iteration);
        Assert.True(i4.Implemented, "I4 管线骨架应能跑");
        Assert.True(i4.Outcome is null, "I4 停在未完成阶段，不给结论");
        Assert.Equal("lift", i4.Stage, "I4 应停在 lift");

        // I5 特殊集固定链：5 层 × 4 象限 ⇒ 一定给出结论（可做或失败）。
        G5IterationResult i5 = verdict.Iterations[5];

        Assert.Equal(G5Iteration.I5, i5.Iteration);
        Assert.True(i5.Implemented, "I5 特殊集固定链应已实现");
        Assert.True(
            i5.Outcome is G5Outcome.AcHit or G5Outcome.Failed,
            "I5 应给出可做 / 失败结论，而不是继续空转：" + i5.Outcome);
        Assert.True(
            verdict.Reason.Contains("特殊集固定链", StringComparison.Ordinal),
            "结论原因应写明 I5 特殊集固定链：" + verdict.Reason);
    }

    /// <summary>
    /// I5 接上后的主链样例：4,872 特殊集里的
    /// <c>--P-P---:--P-Cu--:Cucr----:cr----Cu:CuCuCuP-</c>（index 2844，canonical）
    /// 走完 I0–I4 后在 I5 判可做。
    /// </summary>
    public static void SpecialChainIsReachedAndSolvesSample()
    {
        var config = new ShapeConfig(G5Special.LayerCount, G5Special.PartCount);

        ShapeDocument document = ShapeBridge.ToDocument(
            ShapeBridge.FromShortCode(
                "--P-P---:--P-Cu--:Cucr----:cr----Cu:CuCuCuP-",
                config),
            config);

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, G5ConditionSet.Baseline());

        Assert.Equal(G5Outcome.AcHit, verdict.Outcome, verdict.Reason);
        Assert.Equal<G5Iteration?>(G5Iteration.I5, verdict.HitIteration, "应由 I5 命中");
        Assert.True(
            verdict.Reason.Contains("特殊集固定链", StringComparison.Ordinal),
            "原因应写「特殊集固定链」：" + verdict.Reason);

        G5IterationResult i5 = verdict.Iterations[5];

        Assert.Equal(G5Iteration.I5, i5.Iteration);
        Assert.True(i5.Implemented, "I5 应已实现");
        Assert.Equal(G5Outcome.AcHit, i5.Outcome);
        Assert.Equal(1, i5.Rank);
        Assert.True(i5.Trace.Count >= 5, "I5 应记录目标 / 拆后 / 下移 / 填充 / 顶针 / 堆回轨迹");
    }

    /// <summary>I5 只对 5 层 × 4 象限生效：4 层图形走 I5 时跳过并记录原因。</summary>
    public static void SpecialChainSkipsNonFiveLayerShapes()
    {
        ShapeDocument document = FromTopDown("c...", "TTT.", "P...", "....");

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, G5ConditionSet.Baseline());

        G5IterationResult i5 = verdict.Iterations[5];

        Assert.Equal(G5Iteration.I5, i5.Iteration);
        Assert.True(i5.Implemented, "I5 路由应已实现");
        Assert.True(i5.Outcome is null, "非 5 层图形 I5 应跳过，不给结论");
        Assert.True(
            i5.Note.Contains("5 层", StringComparison.Ordinal) &&
            i5.Note.Contains("跳过", StringComparison.Ordinal),
            "I5 跳过原因应写清 5 层限制：" + i5.Note);
    }

    /// <summary>
    /// 层初始化后即可交换 ⇒ I2 在「拆 0 层」就命中，不进打表。
    ///
    /// <para>`cr------:CuCuCu--`（z1 = TTT. 是顶部无晶体层）：层初始化去掉它以后只剩 c...，
    /// 两半可交换，所以不需要任何打线条件。</para>
    /// </summary>
    public static void LayerInitAcHitsWithoutTable()
    {
        ShapeDocument document = FromTopDown("TTT.", "c...");

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, G5ConditionSet.Baseline());

        Assert.Equal(G5Outcome.AcHit, verdict.Outcome, verdict.Reason);
        Assert.Equal<G5Iteration?>(G5Iteration.I2, verdict.HitIteration, "应命中 I2");
        Assert.Equal(-1, verdict.HitLayer, "拆 0 层（层初始化）");
        Assert.Equal(0, verdict.Attempts, "层初始化命中 ⇒ 没有进打表");

        G5IterationResult i2 = verdict.Iterations.First(result => result.Iteration == G5Iteration.I2);

        Assert.True(
            i2.Note.Contains("拆 0 层", StringComparison.Ordinal),
            "I2 结论应写明拆 0 层：" + i2.Note);

        Console.WriteLine("        （层初始化 AC：" + verdict.Reason + "）");
    }

    /// <summary>
    /// I2 逐层校验：拆完一层立刻判 AC，成立就提前停止。
    ///
    /// <para>图形 z3 = <c>...c</c>（晶体悬在 z2 的洞上，整图因此不可交换，且含晶体 ⇒ 走 I1–I5）；
    /// 拆掉 L3 后剩余部分可交换。而下一层 L2 配了一条 reject —— 如果继续往下走
    /// 就会命中 reject 失败。对照组（不拆 L3）确实命中 reject，证明「提前停止」是真的。</para>
    /// </summary>
    public static void I2VerifiesAfterEveryStripAndStopsEarly()
    {
        // z3 = ...c（待拆）/ z2 = TTT. / z1..z0 = TTTT。
        ShapeDocument document = FromTopDown(
            "...c",
            "TTT.",
            "TTTT",
            "TTTT");

        G5ConditionSet earlyStop = Set("""
"L3": { "rules": [ { "order": 1, "key": {}, "action": "strip:1111" } ], "default": "keep" },
"L2": { "rules": [ { "order": 1, "key": {}, "action": "reject" } ], "default": "keep" }
""");

        G5Verdict hit = G5Evaluator.Shared.Solve(document, earlyStop);

        Assert.Equal(G5Outcome.AcHit, hit.Outcome, hit.Reason);
        Assert.Equal<G5Iteration?>(G5Iteration.I2, hit.HitIteration);
        Assert.Equal(3, hit.HitLayer, "应在 L3 拆完后立刻命中（没走到 L2）");

        // 对照：L3 不拆、直接 reject ⇒ 说明「拆完立刻返回」确实跳过了同层后续规则。
        G5ConditionSet rejectOnly = Set("""
"L3": { "rules": [ { "order": 1, "key": {}, "action": "reject" } ], "default": "keep" },
"L2": { "rules": [ { "order": 1, "key": {}, "action": "reject" } ], "default": "keep" }
""");

        G5Verdict rejected = G5Evaluator.Shared.Solve(document, rejectOnly);

        Assert.Equal(G5Outcome.Failed, rejected.Outcome, rejected.Reason);
        Assert.Equal("reject", rejected.Failure!.Stage);

        Console.WriteLine("        （逐层校验：L3 拆完即 AC，L2 的 reject 没被走到）");
    }

    /// <summary>I3 管线：填充已实现 → 顶针/堆叠仍 TODO，所以当前停在 pin-stack。</summary>
    public static void I3PipelineStopsAtPinStack()
    {
        ShapeDocument document = FromTopDown("P...", "TTT.", "c...");

        // 填充晶体要用主水晶塔象限 / 顶层，所以带上预计算。
        G5Precompute pre = G5Precompute.Compute(document);

        var context = new G5PipelineContext(G5Iteration.I3, document, document.Clone(), pre);

        G5PipelineResult result = G5Pipeline.I3.Run(context);

        // 填充 + 半边白名单：管线至少跑过 fill；没有白名单时停在 halves。
        Assert.True(
            context.Notes.Any(note => note.Contains("fill", StringComparison.Ordinal)),
            "管线日志应记录填充晶体这一步：" + string.Join("；", context.Notes));

        Assert.True(
            result.Stage is "halves" or "fill",
            "I3 应说清停在哪个阶段：" + result.Stage);

        Console.WriteLine("        （I3 管线：" + result.Note + "）");
    }

    /// <summary>
    /// 堆叠必须真实调用 Stack：这一层放不住（料被塌到别处）⇒ Stack 成功后由
    /// compare 判失败，不允许"直接把格子摆上去"式假成功。
    /// </summary>
    public static void StackFailureIsReported()
    {
        // 前态 z0 = TTT.；stack 有 (z1, q3) 这一块，但 z0 q3 是空的 ⇒ 这块放不住。
        ShapeDocument target = FromTopDown("...T", "TTT.");
        ShapeDocument current = FromTopDown("TTT.");

        var stack = new G5Hybrid(2, 4);
        stack.Add(1, 3);

        var context = new G5PipelineContext(G5Iteration.I3, target, current, null, stack);

        var stage = new G5PinStackStage();
        G5StageResult result = stage.Execute(context);

        Assert.False(result.Success, "放不住的层不能被当成构造成功");
        Assert.Equal("compare", result.Stage, "物理 Stack 成功后应由 compare 判失败");
        Assert.True(
            result.Note.Contains("不一致", StringComparison.Ordinal) ||
            result.Note.Contains("期望", StringComparison.Ordinal),
            "说明里应写明与目标的差异：" + result.Note);

        Console.WriteLine("        （堆叠失败用例：" + result.Stage + "）");
    }

    /// <summary>
    /// hybrid 会增长也会缩回：strip 后 hybrid 变大、swapOnly 变小；
    /// deny 后 hybrid 变小、块回到前态；stack = hybrid − deny；swapOnly = 目标 − stack。
    /// </summary>
    public static void HybridGrowsOnStripAndShrinksOnDeny()
    {
        // z3 = ...c（整图不可交换；拆掉 L3 后可交换）。顶晶在 q3 ⇒ rotation=1，
        // hybrid / swapOnly 等预计算都在 canonical 坐标里（晶体被旋到 q0）。
        ShapeDocument target = FromTopDown("...c", "TTT.", "TTTT", "TTTT");

        G5ConditionSet set = Set("""
"L3": { "rules": [ { "order": 1, "key": {}, "action": "strip:1111" } ], "default": "keep" }
""");

        G5Verdict verdict = G5Evaluator.Shared.Solve(target, set);

        Assert.Equal(G5Outcome.AcHit, verdict.Outcome, verdict.Reason);

        G5Precompute pre = verdict.Pre!;

        // strip 后：hybrid 增长（L3 的晶体并入），swapOnly 缩小。
        Assert.Equal(1, verdict.Rotation, "顶晶在 q3 ⇒ 应旋 1 格到 q0");
        Assert.Equal(1, pre.Hybrid.Count, "L3 只有 q0 一个块，strip 后 hybrid 应有 1 格");
        Assert.True(pre.Hybrid.Contains(3, 0), "strip 掉的块应并入 hybrid（canonical 的 q0）");

        ShapeDocument swapOnly = pre.BuildSwapOnly();

        Assert.Equal(CellType.Empty, swapOnly[3, 0].Type, "swapOnly = 目标 − stack，该块应被清掉");
        Assert.Equal(CellType.Shape, swapOnly[2, 2].Type, "没被拆的块应留在 swapOnly 里（canonical）");

        // stack = hybrid − deny：还没 deny 时 stack 就是 hybrid。
        Assert.Equal(pre.Hybrid.Count, pre.Stack.Count, "stack = hybrid − deny（deny 为空时相等）");

        // deny：把块从 hybrid 移出 ⇒ hybrid 缩小，块回到前态。
        var notes = new List<string>();
        var slot = new G5SlotContext(pre.Hybrid, notes);

        Assert.True(slot.Deny(3, 0, "测试 deny"), "deny 应真的移出块");
        Assert.Equal(0, pre.Hybrid.Count, "deny 后 hybrid 应缩小");
        Assert.Equal(1, slot.Denied.Count);

        ShapeDocument restored = pre.BuildSwapOnly();

        Assert.Equal(CellType.Crystal, restored[3, 0].Type, "deny 后块应回到 swapOnly（前态）");
        ShapeDocument canonicalTarget = G5Normalize.ToCanonical(target, out _);

        Assert.True(
            G5Judge.SameStructure(restored, canonicalTarget),
            "全部 deny 掉以后 swapOnly 应等于目标图形（canonical）");

        Console.WriteLine("        （hybrid：strip 增长 / deny 缩回）");
    }

    /// <summary>I4 管线：抬升 → 填充 → 顶针/堆叠 → 比对，抬升仍是 TODO，停在 lift。</summary>
    public static void I4PipelineSkeletonStopsAtLift()
    {
        ShapeDocument document = FromTopDown("P...", "TTT.", "c...");

        G5Precompute pre = G5Precompute.Compute(document);

        var context = new G5PipelineContext(G5Iteration.I4, document, document.Clone(), pre);

        G5PipelineResult result = G5Pipeline.I4.Run(context);

        Assert.False(result.Success);
        Assert.Equal("lift", result.Stage, "I4 应停在 lift");
        Assert.True(
            result.Note.Contains("抬升", StringComparison.Ordinal),
            "阶段说明应提到抬升：" + result.Note);
    }

    /// <summary>
    /// R31 前态（canonical）：静态标记 + BFS 的逐格结果。
    ///
    /// <para>fillable 在输入上算一次；BFS 沿 4 邻接走，q1 可以填，q0 在 L1 由
    /// q1 横向连通填上；L0 永不填。</para>
    /// </summary>
    public static void CrystalFillR31KeepsQ1AndBlocksQ0()
    {
        ShapeDocument input = FromTopDown(
            "c...",
            "TT.T",
            "...P",
            "..Pc",
            "TPPP");

        G5CrystalFillResult filled = G5CrystalFill.Fill(input, part: 2);

        Assert.True(filled.Success, filled.Error);

        ShapeDocument expected = FromTopDown(
            "..c.",
            "c.c.",
            "TTcT",
            "cccP",
            ".cPc");

        Assert.True(
            G5Judge.SameStructure(filled.Shape, expected),
            "R31 前态填充应与期望逐格一致，实际：" +
            Solver4Text.DescribeTopDown(filled.Shape));

        // q1/q2 连通填到 L1；L0 q0 是原图的普通块，永不填。
        Assert.Equal(CellType.Crystal, filled.Shape[1, 1].Type, "z1q1 应可填");
        Assert.Equal(CellType.Crystal, filled.Shape[0, 1].Type, "z0q1 应可填");
        Assert.Equal(CellType.Crystal, filled.Shape[1, 0].Type, "z1q0 由 q1 横向连通填上");
        Assert.Equal(CellType.Empty, filled.Shape[0, 0].Type, "L0 永不填");
        Assert.Equal(7, filled.FilledCount, "共填 7 颗（含下移后新顶层那颗）");

        Console.WriteLine("        （R31 填充：" + Solver4Text.DescribeTopDown(filled.Shape) + "）");
    }

    /// <summary>
    /// 填充晶体（用户确认版）示例 1：未抬升；输入 / 输出逐格一致。
    /// </summary>
    public static void CrystalFillMatchesExampleOne()
    {
        ShapeDocument input = FromTopDown(
            "....",
            "cT..",
            ".P..",
            "TP.T",
            ".PPP");

        G5CrystalFillResult filled = G5CrystalFill.Fill(input, part: 2);

        Assert.True(filled.Success, filled.Error);

        ShapeDocument expected = FromTopDown(
            "..c.",
            "..c.",
            "cTc.",
            ".Pcc",
            "TPcT");

        Assert.True(
            G5Judge.SameStructure(filled.Shape, expected),
            "填充结果应与示例 1 逐格一致，实际：" +
            Solver4Text.DescribeTopDown(filled.Shape));

        Console.WriteLine($"        （示例1填充：{filled.Note}）");
    }

    /// <summary>顶针禁填传播命中：X 下方第一个非空格是顶针，且顶针下方是普通/晶体。</summary>
    public static void CrystalFillPinPropagationBlocks()
    {
        var shape = new ShapeDocument(5, 4);

        shape[0, 0] = ShapeCell.Shape('C', 'u'); // L0q0 普通
        shape[1, 0] = ShapeCell.Pin();           // L1q0 顶针

        // L3q0 下方：L2q0 空、L1q0 顶针、L0q0 普通 ⇒ 按顶针传播应禁填。
        Assert.False(
            G5CrystalFill.CanFill(shape, 3, 0),
            "顶针下方是普通 ⇒ 顶针上方应禁填");
    }

    /// <summary>顶针传播不命中：顶针下方是空（不是普通 / 晶体），不传播。</summary>
    public static void CrystalFillPinPropagationAllowsWhenBelowEmpty()
    {
        var shape = new ShapeDocument(5, 4);

        shape[1, 0] = ShapeCell.Pin(); // L1q0 顶针，L0q0 空

        Assert.True(
            G5CrystalFill.CanFill(shape, 3, 0),
            "顶针下方是空 ⇒ 不触发顶针传播禁填");
    }

    /// <summary>后处理命中：#52589079 前态，L1q1/L3q1 都是本次填充、L2q1 空 ⇒ 撤销 L3q1。</summary>
    public static void CrystalFillPostProcessUndoesL3()
    {
        ShapeDocument input = FromTopDown(
            "cT..",
            "T...",
            "c..T",
            "P...",
            "PPP.");

        G5CrystalFillResult filled = G5CrystalFill.Fill(input, part: 2);

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(7, filled.FilledCount, "撤销后应剩 7 格");
        Assert.True(
            filled.Note.Contains("后处理撤销 1 颗", StringComparison.Ordinal),
            "Note 应注明撤销：" + filled.Note);

        // 原 L3q1 撤销后下移到最终 L2q1。
        Assert.Equal(CellType.Empty, filled.Shape[2, 1].Type, "最终 L2q1 应被撤销");

        ShapeDocument expected = FromTopDown(
            "..c.",
            "cTc.",
            "T.cc",
            "c.cT",
            "Pcc.");

        Assert.True(
            G5Judge.SameStructure(filled.Shape, expected),
            "后处理结果应与期望逐格一致，实际：" +
            Solver4Text.DescribeTopDown(filled.Shape));
    }

    /// <summary>后处理不命中：示例 1 的 L3q? 不满足 L1/L3 同时为本次填充。</summary>
    public static void CrystalFillPostProcessKeepsWhenNotMatched()
    {
        ShapeDocument input = FromTopDown(
            "....",
            "cT..",
            ".P..",
            "TP.T",
            ".PPP");

        G5CrystalFillResult filled = G5CrystalFill.Fill(input, part: 2);

        Assert.True(filled.Success, filled.Error);
        Assert.False(
            filled.Note.Contains("后处理撤销", StringComparison.Ordinal),
            "示例 1 不应触发后处理：" + filled.Note);
        Assert.Equal(6, filled.FilledCount);
    }

    /// <summary>FastFill q0 的 L1 命中：L0q0 顶针、L2q0=普通（新前提）、左右无晶体。</summary>
    public static void FastFillSideL1AtQ0()
    {
        var shape = new ShapeDocument(5, 4);

        shape[0, 0] = ShapeCell.Pin();
        shape[0, 1] = ShapeCell.Pin();
        shape[0, 2] = ShapeCell.Pin();
        shape[2, 0] = ShapeCell.Shape('C', 'u');

        G5CrystalFillResult filled = G5CrystalFill.FastFill(shape);

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Crystal, filled.Shape[0, 0].Type);
    }

    /// <summary>FastFill q0 的 L2 命中：L1 先填，L2 由 filledQ 接上；L3q0=T 是新前提。</summary>
    public static void FastFillQ0L2WithPrereq()
    {
        var shape = new ShapeDocument(5, 4);

        shape[0, 0] = ShapeCell.Pin();
        shape[0, 1] = ShapeCell.Pin();
        shape[0, 2] = ShapeCell.Pin();
        shape[3, 0] = ShapeCell.Shape('C', 'u');

        G5CrystalFillResult filled = G5CrystalFill.FastFill(shape);

        Assert.True(filled.Success, filled.Error);

        // 原 L1/L2q0 填后下移到 L0/L1q0。
        Assert.Equal(CellType.Crystal, filled.Shape[0, 0].Type);
        Assert.Equal(CellType.Crystal, filled.Shape[1, 0].Type);
    }

    /// <summary>q0 L1 缺少 L2q0/L3q0=普通前提 ⇒ 不填。</summary>
    public static void FastFillQ0L1RequiresPrereq()
    {
        var shape = new ShapeDocument(5, 4);

        BlockQ2(shape);
        shape[0, 0] = ShapeCell.Pin();

        G5CrystalFillResult filled = G5CrystalFill.FastFill(shape);

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Empty, filled.Shape[0, 0].Type);
    }

    /// <summary>q2 填完后，L1q2 空 ∧ L0q2=P ⇒ 补充填 L1q2。</summary>
    public static void FastFillQ2L1SupplementAfterQ2()
    {
        var shape = new ShapeDocument(5, 4);

        BlockQ2(shape);
        shape[0, 2] = ShapeCell.Pin();

        G5CrystalFillResult filled = G5CrystalFill.FastFill(shape);

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Crystal, filled.Shape[0, 2].Type);
    }

    /// <summary>FastFill q1 的 L2 命中：L1q1 先被填，L2q1 由 filledQ 接上。</summary>
    public static void FastFillSideL2AtQ1()
    {
        var shape = new ShapeDocument(5, 4);

        shape[0, 1] = ShapeCell.Pin();
        shape[0, 2] = ShapeCell.Pin();

        G5CrystalFillResult filled = G5CrystalFill.FastFill(shape);

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Crystal, filled.Shape[0, 1].Type);
        Assert.Equal(CellType.Crystal, filled.Shape[1, 1].Type);
    }

    /// <summary>FastFill q3 的 L3 命中：L1/L2 由 filledQ 接上，L3q3 继续填。</summary>
    public static void FastFillSideL3AtQ3()
    {
        var shape = new ShapeDocument(5, 4);

        shape[0, 3] = ShapeCell.Pin();
        shape[0, 2] = ShapeCell.Pin();

        G5CrystalFillResult filled = G5CrystalFill.FastFill(shape);

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Crystal, filled.Shape[0, 3].Type);
        Assert.Equal(CellType.Crystal, filled.Shape[1, 3].Type);
        Assert.Equal(CellType.Crystal, filled.Shape[2, 3].Type);
    }

    /// <summary>q1 有填充但 q2 同层都没有填充 ⇒ 连通检查撤掉 q1 的 L1/L2/L3。</summary>
    public static void FastFillDisconnectedQ1IsUndone()
    {
        var shape = new ShapeDocument(5, 4);

        BlockQ2(shape);
        shape[0, 1] = ShapeCell.Pin();

        G5CrystalFillResult filled = G5CrystalFill.FastFill(shape);

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Empty, filled.Shape[0, 1].Type);
        Assert.Equal(CellType.Empty, filled.Shape[1, 1].Type);
        Assert.True(
            filled.Note.Contains("连通检查撤销", StringComparison.Ordinal),
            "Note 应记录连通撤销：" + filled.Note);
    }

    /// <summary>q1 与 q2 在同层都有填充 ⇒ 连通检查保留。</summary>
    public static void FastFillConnectedQ1IsKept()
    {
        var shape = new ShapeDocument(5, 4);

        shape[0, 1] = ShapeCell.Pin();
        shape[0, 2] = ShapeCell.Pin();

        G5CrystalFillResult filled = G5CrystalFill.FastFill(shape);

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Crystal, filled.Shape[0, 1].Type);
        Assert.Equal(CellType.Crystal, filled.Shape[1, 1].Type);
    }

    /// <summary>q3 与 q2/q0 都不连通 ⇒ 撤销 q3。</summary>
    public static void FastFillDisconnectedQ3IsUndone()
    {
        var shape = new ShapeDocument(5, 4);

        BlockQ2(shape);
        shape[0, 3] = ShapeCell.Pin();

        G5CrystalFillResult filled = G5CrystalFill.FastFill(shape);

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Empty, filled.Shape[0, 3].Type);
        Assert.Equal(CellType.Empty, filled.Shape[1, 3].Type);
    }

    /// <summary>q1/q3 同时断开 ⇒ 两条规则各撤各的。</summary>
    public static void FastFillDisconnectedQ1AndQ3AreUndone()
    {
        var shape = new ShapeDocument(5, 4);

        BlockQ2(shape);
        shape[0, 1] = ShapeCell.Pin();
        shape[0, 3] = ShapeCell.Pin();

        G5CrystalFillResult filled = G5CrystalFill.FastFill(shape);

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Empty, filled.Shape[0, 1].Type);
        Assert.Equal(CellType.Empty, filled.Shape[0, 3].Type);
    }

    /// <summary>规则④：!c01 ∧ !c32 ⇒ 撤销 q0 和 q3。</summary>
    public static void FastFillRule4RevokesQ0AndQ3()
    {
        var shape = new ShapeDocument(5, 4);

        BlockQ2(shape);
        shape[0, 0] = ShapeCell.Pin();
        shape[3, 0] = ShapeCell.Shape('C', 'u');
        shape[0, 3] = ShapeCell.Pin();

        G5CrystalFillResult filled = G5CrystalFill.FastFill(shape);

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Empty, filled.Shape[0, 0].Type);
        Assert.Equal(CellType.Empty, filled.Shape[0, 3].Type);
    }

    /// <summary>规则⑤：!c03 ∧ !c12 ⇒ 撤销 q0 和 q1。</summary>
    public static void FastFillRule5RevokesQ0AndQ1()
    {
        var shape = new ShapeDocument(5, 4);

        BlockQ2(shape);
        shape[0, 0] = ShapeCell.Pin();
        shape[3, 0] = ShapeCell.Shape('C', 'u');
        shape[0, 1] = ShapeCell.Pin();

        G5CrystalFillResult filled = G5CrystalFill.FastFill(shape);

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Empty, filled.Shape[0, 0].Type);
        Assert.Equal(CellType.Empty, filled.Shape[0, 1].Type);
    }

    /// <summary>q0 有填充但 q1/q3 都没有填充 ⇒ 连通检查撤掉 q0。</summary>
    public static void FastFillDisconnectedQ0IsUndone()
    {
        var shape = new ShapeDocument(5, 4);

        shape[0, 0] = ShapeCell.Pin();
        shape[3, 0] = ShapeCell.Shape('C', 'u');

        G5CrystalFillResult filled = G5CrystalFill.FastFill(shape);

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Empty, filled.Shape[0, 0].Type);
        Assert.Equal(CellType.Empty, filled.Shape[1, 0].Type);
    }

    /// <summary>FastFill q2 的 L4 命中：L4q2 空、左右 q1/q3 不是晶体。</summary>
    public static void FastFillQ2L4()
    {
        G5CrystalFillResult filled = G5CrystalFill.FastFill(new ShapeDocument(5, 4));

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Crystal, filled.Shape[3, 2].Type);
        Assert.Equal(CellType.Crystal, filled.Shape[4, 2].Type);
        Assert.Equal(5, filled.FilledCount);
    }

    /// <summary>FastFill q2 的 L3 命中：L4q2 是本次填充，L3q2 继续下填；下移后落在 L2。</summary>
    public static void FastFillQ2L3()
    {
        G5CrystalFillResult filled = G5CrystalFill.FastFill(new ShapeDocument(5, 4));

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Crystal, filled.Shape[2, 2].Type);
    }

    /// <summary>FastFill q2 的 L2 命中：L3q2 是本次填充，L2q2 继续下填；下移后落在 L1。</summary>
    public static void FastFillQ2L2()
    {
        G5CrystalFillResult filled = G5CrystalFill.FastFill(new ShapeDocument(5, 4));

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Crystal, filled.Shape[1, 2].Type);
    }

    /// <summary>FastFill q2 的 L1 命中：L2q2 是本次填充，L1q2 继续下填；下移后落在 L0。</summary>
    public static void FastFillQ2L1()
    {
        G5CrystalFillResult filled = G5CrystalFill.FastFill(new ShapeDocument(5, 4));

        Assert.True(filled.Success, filled.Error);
        Assert.Equal(CellType.Crystal, filled.Shape[0, 2].Type);
    }

    /// <summary>阻断 q2 的 L4 起点，避免 q2 列干扰侧列断言。</summary>
    private static void BlockQ2(ShapeDocument shape)
    {
        shape[4, 1] = ShapeCell.Crystal('r');
    }

    /// <summary>FastFill L3 新支撑：L0=P、L1 原生 c、L2=T ⇒ L3 填。</summary>
    public static void FastFillQ0HasNoL3Rule()
    {
        var shape = new ShapeDocument(5, 4);

        shape[0, 0] = ShapeCell.Pin();
        shape[1, 0] = ShapeCell.Crystal('r');
        shape[2, 0] = ShapeCell.Shape('C', 'u');

        G5CrystalFillResult filled = G5CrystalFill.FastFill(shape);

        Assert.True(filled.Success, filled.Error);

        // q0 不再有 L3 规则；原 L3q0 不填，下移后最终 L2q0 仍为空。
        Assert.Equal(CellType.Empty, filled.Shape[2, 0].Type);
    }

    /// <summary>
    /// 禁填 ⑤/⑥ 的位置偏移：晶体在下方两格、中间为空 ⇒ 目标格（上方）不能填。
    /// 前态 L1q3 是原生晶体、L2q3 是空 ⇒ 下移后的 L2q3（原 L3q3）不应被填。
    /// </summary>
    public static void CrystalFillRuleFiveBlocksAboveGap()
    {
        ShapeDocument input = FromTopDown(
            "cT..",
            "P...",
            "PTT.",
            "PP.c",
            "PP.P");

        G5CrystalFillResult filled = G5CrystalFill.Fill(input, part: 2);

        Assert.True(filled.Success, filled.Error);

        // 下移后 L2 = 原 L3；原 L3q3 在「原生晶体 L1q3 + L2q3 空」的禁填范围内。
        Assert.Equal(
            CellType.Empty,
            filled.Shape[2, 3].Type,
            "原 L3q3（最终 L2q3）应被 ⑤ 禁填，实际：" +
            Solver4Text.DescribeTopDown(filled.Shape));

        Console.WriteLine("        （⑤ 禁填：" + Solver4Text.DescribeTopDown(filled.Shape) + "）");
    }

    /// <summary>
    /// 环邻接禁填：q3 与 q0 是相邻的（象限环），
    /// 所以 R11 前态的 q3 不能被填（旁边 q0 是原生晶体）。
    /// </summary>
    public static void CrystalFillRespectsRingAdjacency()
    {
        ShapeDocument input = FromTopDown(
            "....",
            "c...",
            "TT.T",
            ".c..",
            ".PP.");

        G5CrystalFillResult filled = G5CrystalFill.Fill(input, part: 2);

        Assert.True(filled.Success, filled.Error);

        ShapeDocument expected = FromTopDown(
            "..c.",
            "..c.",
            "c.c.",
            "TTcT",
            ".c..");

        Assert.True(
            G5Judge.SameStructure(filled.Shape, expected),
            "环邻接禁填后应与期望逐格一致，实际：" +
            Solver4Text.DescribeTopDown(filled.Shape));

        // q3 与 q0 相邻：z2 的 q0 是晶体 ⇒ 同层 q3 不能填（结果里 c.c. 的 q3 是空的）。
        Assert.Equal(CellType.Empty, filled.Shape[2, 3].Type, "q0 是晶体 ⇒ 同层 q3 不能填");

        // 统一四邻口径后，z1q2 的左邻 z1q1 是原生晶体 ⇒ 也不能填。
        Assert.Equal(CellType.Empty, filled.Shape[0, 2].Type, "z1q1 是原生晶体 ⇒ 同层 z1q2 不能填");

        Console.WriteLine("        （环邻接禁填：" + Solver4Text.DescribeTopDown(filled.Shape) + "）");
    }

    /// <summary>填充晶体示例 2：抬升后；输入 / 输出逐格一致。</summary>
    public static void CrystalFillMatchesExampleTwo()
    {
        ShapeDocument input = FromTopDown(
            "....",
            "cT..",
            "TP.T",
            ".P..",
            ".PPP");

        G5CrystalFillResult filled = G5CrystalFill.Fill(input, part: 2);

        Assert.True(filled.Success, filled.Error);

        ShapeDocument expected = FromTopDown(
            "..c.",
            "..c.",
            "cTc.",
            "TPcT",
            ".Pcc");

        Assert.True(
            G5Judge.SameStructure(filled.Shape, expected),
            "填充结果应与示例 2 逐格一致，实际：" +
            Solver4Text.DescribeTopDown(filled.Shape));
    }

    /// <summary>
    /// 填充晶体：非主列（q3）填上以后也要按规则 1 继续往下蔓延。
    ///
    /// <para>前态 z2 的 q3 被同层连通填上，z1 的 q3 正上方就是这颗新晶体 ⇒ 也要填。
    /// 旧实现只对 q2 列做竖直蔓延，所以漏了 z1q3。</para>
    /// </summary>
    public static void CrystalFillSpreadsDownFromNonMainPart()
    {
        ShapeDocument input = FromTopDown(
            "....",
            "c..T",
            "TT..",
            ".cP.",
            ".PPP");

        G5CrystalFillResult filled = G5CrystalFill.Fill(input, part: 2);

        Assert.True(filled.Success, filled.Error);

        ShapeDocument expected = FromTopDown(
            "..c.",
            "..c.",
            "c.cT",
            "TTcc",
            ".cPc");

        Assert.True(
            G5Judge.SameStructure(filled.Shape, expected),
            "非主列填上后应继续向下蔓延，实际：" +
            Solver4Text.DescribeTopDown(filled.Shape));

        // z1 的 q3：正上方 z2q3 是本次填的晶体 ⇒ 按规则 1 必须填。
        Assert.Equal(CellType.Crystal, filled.Shape[1, 3].Type, "z1q3 应被竖直蔓延填上");
        Assert.Equal(6, filled.FilledCount, "共填 6 颗（含下移后新顶层那颗）");

        Console.WriteLine($"        （非主列竖直蔓延：{filled.Note}）");
    }

    /// <summary>
    /// 同层横向蔓延两侧都走：主列 q2 填上后向 q1 / q3 两个方向扩散；
    /// q1 填上后继续竖直向下（z2q1 → z1q1）。
    /// </summary>
    public static void CrystalFillSpreadsBothSides()
    {
        // R19 I4 抬升后的前态（canonical，顶层在前）。
        ShapeDocument input = FromTopDown(
            "....",
            "cT.T",
            "T..P",
            "...P",
            ".PPP");

        G5CrystalFillResult filled = G5CrystalFill.Fill(input, part: 2);

        Assert.True(filled.Success, filled.Error);

        ShapeDocument expected = FromTopDown(
            "..c.",
            "..c.",
            "cTcT",
            "TccP",
            ".ccP");

        Assert.True(
            G5Judge.SameStructure(filled.Shape, expected),
            "两侧横向蔓延后应与期望逐格一致，实际：" +
            Solver4Text.DescribeTopDown(filled.Shape));

        // 前态 z2q1、z1q1 都填上了；z1q1 是竖直从（下移后的）z2q1 下来的。
        Assert.Equal(CellType.Crystal, filled.Shape[1, 1].Type, "前态 z2q1 应被横向填上");
        Assert.Equal(CellType.Crystal, filled.Shape[0, 1].Type, "前态 z1q1 应由竖直蔓延填上");
        Assert.Equal(7, filled.FilledCount, "共填 7 颗（含下移后新顶层那颗）");

        Console.WriteLine($"        （两侧横向蔓延：{filled.Note}）");
    }

    /// <summary>
    /// AC 的堆回验证：hybrid 用真实 Stack 堆得回去（且与目标一致）才成立；
    /// 悬空晶体堆不回去 ⇒ 不能算 AC。
    /// </summary>
    public static void AcStackBackUsesRealStacking()
    {
        // 正向：晶体正下方是块 ⇒ 堆得回去。
        ShapeDocument supported = FromTopDown("c...", "TTT.", "TTTT", "TTTT");

        G5Precompute supportedPre = G5Precompute.Compute(supported);

        Assert.True(
            G5AcCheck.TryStackBack(supported, supportedPre.Hybrid, out ShapeDocument? stacked, out string note),
            "支撑良好的 hybrid 应能堆回去：" + note);

        Assert.True(
            G5Judge.SameStructure(stacked!, supported),
            "堆回后应与目标一致：" + note);

        // 反向：hybrid 要停的层下面隔了一层空层（z4 要堆回 z4，但 z3 是空的）
        // ⇒ 料落不到该层，堆回失败，不能算 AC。
        ShapeDocument gap = FromTopDown("TTTT", "....", "c...", "TTTT", "TTTT");

        G5Precompute gapPre = G5Precompute.Compute(gap);

        Assert.False(
            G5AcCheck.TryStackBack(gap, gapPre.Hybrid, out _, out string gapNote),
            "料落不到原来的层 ⇒ 堆回必须失败");

        Console.WriteLine("        （堆回验证：正向一致 / 反向落不到该层）");
    }

    /// <summary>半边白名单：两个方向都查，任一方向两半都命中 ⇒ 可交换。</summary>
    public static void HalvesCheckTriesBothDirections()
    {
        // 只有方向 2（q1q2 | q3q0）命中白名单时，也应判可交换。
        ShapeDocument shape = FromTopDown("TTTT", "TTTT");

        G5HalfResult result = G5Halves.Check(
            shape,
            (half, start) => start == 1 || start == 3);

        Assert.True(result.IsAc, result.Text);
        Assert.Equal(1, result.Hit!.Start, "命中的应是方向 2（start=1）");
        Assert.False(result.Directions[0].Ok, "方向 1 不应成立");

        // 两半只命中一半 ⇒ 不可交换。
        G5HalfResult partial = G5Halves.Check(
            shape,
            (half, start) => start == 0);

        Assert.False(partial.IsAc, "只有左半命中 ⇒ 不可交换：" + partial.Text);

        Console.WriteLine("        （半边白名单：" + result.Text + "）");
    }

    /// <summary>
    /// 规范化：把最高晶体旋到 q0；canonical 分析完能原样旋回去。
    /// </summary>
    public static void NormalizationMovesTopCrystalToQ0()
    {
        // 最高晶体在 q2。
        ShapeDocument shape = FromTopDown("..c.", "TTTT");

        Assert.Equal(2, G5Normalize.ComputeRotation(shape), "q2 的晶体应转 2 格到 q0");

        ShapeDocument canonical = G5Normalize.ToCanonical(shape, out int rotation);

        Assert.Equal(2, rotation);
        Assert.Equal(CellType.Crystal, canonical[1, 0].Type, "canonical 的最高晶体应在 q0");

        ShapeDocument back = G5Normalize.FromCanonical(canonical, rotation);

        Assert.True(
            G5Judge.SameStructure(back, shape),
            "canonical 旋回来应等于原图");
        // 事实按键位旋回原方向：canonical 的 q0 晶体对应原图 q2。
        G5KeyFacts canonicalFacts = new(
            1,
            canonical.PartCount == 4
                ? new[] { canonical[1, 0].Type, canonical[1, 1].Type, canonical[1, 2].Type, canonical[1, 3].Type }
                : Array.Empty<CellType>(),
            new[] { true, true, true, true },
            new[] { false, false, false, false },
            new[] { false, false },
            null);

        G5KeyFacts originalFacts = G5Normalize.RotateFacts(canonicalFacts, rotation, 4);

        Assert.Equal(CellType.Crystal, originalFacts.Types[2], "旋回后晶体应在原图的 q2");
    }

    /// <summary>镜像：交换 q1/q3；不对称图形变化，q1/q3 对称图形不变。</summary>
    public static void MirrorSwapsQ1AndQ3()
    {
        var asymmetric = new ShapeDocument(5, 4);
        asymmetric[2, 1] = ShapeCell.Pin();

        ShapeDocument mirrored = G5Normalize.Mirror(asymmetric);

        Assert.Equal(CellType.Empty, mirrored[2, 1].Type);
        Assert.Equal(CellType.Pin, mirrored[2, 3].Type);
        Assert.False(
            G5Normalize.SameStructure(asymmetric, mirrored),
            "只在一侧有块的图形镜像后应不同");

        var symmetric = new ShapeDocument(5, 4);
        symmetric[2, 1] = ShapeCell.Pin();
        symmetric[2, 3] = ShapeCell.Pin();

        ShapeDocument sameMirror = G5Normalize.Mirror(symmetric);

        Assert.True(
            G5Normalize.SameStructure(symmetric, sameMirror),
            "q1/q3 对称的图形镜像后应相同");
    }

    /// <summary>
    /// 旋转不变性：同一图形旋转 0/90/180/270 后，判定、命中层与 rank 必须一致
    /// （否则条件表会因方向不同而膨胀）。
    /// </summary>
    public static void RotationInvarianceKeepsVerdictAndRank()
    {
        ShapeDocument shape = FromTopDown("...c", "TTT.", "TTTT", "TTTT");

        G5ConditionSet set = Set("""
"L3": { "rules": [ { "order": 1, "key": {}, "action": "strip:1111" } ], "default": "keep" },
"L2": { "rules": [ { "order": 1, "key": {}, "action": "reject" } ], "default": "keep" }
""");

        G5Verdict baseline = G5Evaluator.Shared.Solve(shape, set);

        Assert.Equal(G5Outcome.AcHit, baseline.Outcome, baseline.Reason);
        Assert.Equal(0, baseline.Rank, "AC 命中不用顶针，rank 应为 0");

        for (int k = 1; k < 4; k++)
        {
            ShapeDocument rotated = ShapeOps.Rotate(shape, k);

            G5Verdict verdict = G5Evaluator.Shared.Solve(rotated, set);

            Assert.Equal(baseline.Outcome, verdict.Outcome, $"旋转 {k * 90}° 后结论应不变：" + verdict.Reason);
            Assert.Equal(baseline.HitIteration, verdict.HitIteration, $"旋转 {k * 90}° 后命中 iteration 应不变");
            Assert.Equal(baseline.HitLayer, verdict.HitLayer, $"旋转 {k * 90}° 后命中层应不变");
            Assert.Equal(baseline.Rank, verdict.Rank, $"旋转 {k * 90}° 后 rank 应不变");
        }

        Console.WriteLine("        （旋转不变：0/90/180/270 判定一致）");
    }

    /// <summary>管线可插拔：只装半边白名单那一步时，命中 ⇒ 成功，不命中 ⇒ 失败。</summary>
    public static void CompareStageIsPluggable()
    {
        ShapeDocument document = FromTopDown("TTTT", "TTTT");

        var pipeline = new G5Pipeline(new G5HalvesStage());

        var context = new G5PipelineContext(G5Iteration.I3, document, document.Clone())
        {
            Halves = null
        };

        // 没装白名单 ⇒ 明确失败（不是静默成功）。
        G5PipelineResult missing = pipeline.Run(context);

        Assert.False(missing.Success, "没有白名单时不能判成功");
        Assert.Equal("halves", missing.Stage);

        // 装上「全部命中」的假白名单 ⇒ 成功。
        var withHalves = new G5PipelineContext(G5Iteration.I3, document, document.Clone())
        {
            Halves = null
        };

        // 用真实的 G5Halves 判定（两个方向都命中）。
        G5HalfResult check = G5Halves.Check(document, (half, start) => true);

        Assert.True(check.IsAc, "全命中应判可交换");
        Assert.Equal(2, check.Directions.Count, "应查两个方向");
    }

    /// <summary>
    /// S1 / S2 槽位钩子：配了内容就要被调用，顺序 S2 → S1，并在结论 / 失败记录里留痕。
    /// </summary>
    public static void SlotHooksAreInvokedAndRecorded()
    {
        // 含晶体的图形 + I2 空表 ⇒ 拆到底失败，走 S2 → S1。
        ShapeDocument document = FromTopDown("....", "....", "c...", "TTT.", "P...");

        G5ConditionSet set = G5ConditionSet.Parse("""
{
  "name": "slots",
  "iteration": {
    "I2": {
      "layers": { "L2": { "rules": [], "default": "keep" } },
      "slots": { "S1": "fisherman", "S2": "cross-layer-deny" }
    }
  }
}
""");

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, set);

        G5IterationResult i2 = verdict.Iterations.First(result => result.Iteration == G5Iteration.I2);

        Assert.True(i2.Failure is not null, "I2 空表应留下失败定位");
        Assert.Equal("enable-zero", i2.Failure!.Stage);

        Assert.True(
            i2.Failure.Note.Contains("S2", StringComparison.Ordinal) &&
            i2.Failure.Note.Contains("S1", StringComparison.Ordinal),
            "失败记录应注明走了 S2 / S1：" + i2.Failure.Note);

        Assert.True(
            verdict.Notes.Any(note => note.Contains("走了 S2", StringComparison.Ordinal)),
            "结论备注应留痕走了 S2：" + string.Join("；", verdict.Notes));

        Assert.Equal(2, i2.Slots.Count, "S2 与 S1 都应被调用");
        Assert.Equal("S2", i2.Slots[0].Slot, "先走 S2");
        Assert.Equal("S1", i2.Slots[1].Slot, "再走 S1");
        Assert.True(i2.Slots[0].Invoked && i2.Slots[1].Invoked);
        Assert.False(i2.Slots[0].Implemented, "钩子目前是空实现");
        Assert.True(i2.StrippedShape is not null, "I2 应把已拆图形传给 I3");
    }

    #endregion

    #region OR 组与否定谓词

    /// <summary>
    /// group 不参与求值：首条命中且无 continue 即停；只有 continue 才并集。
    /// </summary>
    public static void GroupUnionOrsMasks()
    {
        G5ConditionSet set = G5ConditionSet.Parse("""
{
  "name": "G",
  "iteration": {
    "I2": {
      "layers": {
        "L1": {
          "rules": [
            { "order": 1, "group": "G0", "key": { "types": "c***" }, "action": "strip:1000" },
            { "order": 2, "group": "G0", "key": { "types": "*c**" }, "action": "strip:0100" },
            { "order": 3, "key": { "types": "c***" }, "action": "strip:0010" }
          ]
        }
      }
    }
  }
}
""");

        G5LayerPlan plan = set.Plan(G5Iteration.I2)!.LayerOrDefault("L1");

        G5KeyFacts facts = Facts(
            layer: 1,
            types: new[] { CellType.Crystal, CellType.Crystal, CellType.Empty, CellType.Empty });

        G5ChainResult result = G5Evaluator.EvaluateLayerTable(
            plan,
            facts,
            new G5EvalContext(Shape(), null, 1, new[] { true, true, true, true }, null),
            new G5PredicateEvaluator(set));

        // group 不参与求值：R1 命中且无 continue ⇒ 立即停止，只取 R1 的 strip:1000。
        Assert.Equal(0b0001, result.Action.Mask, "首条命中应即停：" + result.Action.Text);
        Assert.Equal("G0", result.MatchedRule);
        Assert.Equal(1, result.GroupPositions.Count, "默认只应命中第一条");
        Assert.False(
            result.GroupNote.Contains("R2", StringComparison.Ordinal),
            "默认不应继续到 R2：" + result.GroupNote);
    }

    /// <summary>
    /// `"continue": true`：同层命中后继续看后面的规则，最终掩码是并集
    /// （C00 命中 0010，C01 再命中 0111 ⇒ 0111）。
    /// </summary>
    public static void ContinueAfterHitUnionsLaterRules()
    {
        G5ConditionSet set = G5ConditionSet.Parse("""
{
  "name": "C",
  "iteration": {
    "I2": {
      "layers": {
        "L1": {
          "rules": [
            { "order": 1, "group": "C00", "key": { "types": "*.**", "enable": "*1**" }, "action": "strip:0100", "continue": true },
            { "order": 2, "group": "C00", "key": { "types": "*P**", "enable": "*1**" }, "action": "strip:0100", "continue": true },
            { "order": 3, "group": "C01", "key": {}, "action": "strip:0111" }
          ]
        }
      }
    }
  }
}
""");

        G5LayerPlan plan = set.Plan(G5Iteration.I2)!.LayerOrDefault("L1");

        G5ChainResult result = G5Evaluator.EvaluateLayerTable(
            plan,
            Facts(1, new[] { CellType.Shape, CellType.Empty, CellType.Shape, CellType.Shape }),
            new G5EvalContext(Shape(), null, 1, new[] { true, true, true, true }, null),
            new G5PredicateEvaluator(set));

        Assert.Equal(0b1110, result.Action.Mask, "C00(q1) 与 C01(q1+q2+q3) 的掩码应并集：" + result.Action.Text);
        Assert.Equal(2, result.GroupPositions.Count, "应同时记下 C00 与 C01 的命中");
        Assert.True(
            result.GroupNote.Contains("合计 strip:0111", StringComparison.Ordinal),
            "日志应写出并集结果：" + result.GroupNote);
    }

    /// <summary>对照：`continue` 缺省（false）时，命中后立刻停止，后面的规则不生效。</summary>
    public static void WithoutContinueStopsAfterFirstHit()
    {
        G5ConditionSet set = G5ConditionSet.Parse("""
{
  "name": "C",
  "iteration": {
    "I2": {
      "layers": {
        "L1": {
          "rules": [
            { "order": 1, "group": "C00", "key": { "types": "*.**", "enable": "*1**" }, "action": "strip:0010" },
            { "order": 2, "group": "C01", "key": {}, "action": "strip:0111" }
          ]
        }
      }
    }
  }
}
""");

        G5LayerPlan plan = set.Plan(G5Iteration.I2)!.LayerOrDefault("L1");

        G5ChainResult result = G5Evaluator.EvaluateLayerTable(
            plan,
            Facts(1, new[] { CellType.Shape, CellType.Empty, CellType.Shape, CellType.Shape }),
            new G5EvalContext(Shape(), null, 1, new[] { true, true, true, true }, null),
            new G5PredicateEvaluator(set));

        Assert.Equal(0b0100, result.Action.Mask, "没有 continue 时后面的 C01 不应生效：" + result.Action.Text);
        Assert.Equal(1, result.GroupPositions.Count);
    }

    /// <summary>组优先级：组之间按顺序，只取第一个命中的组（后面的组不再求值）。</summary>
    public static void GroupPriorityTakesFirstMatchingGroup()
    {
        G5ConditionSet set = G5ConditionSet.Parse("""
{
  "name": "G",
  "iteration": {
    "I2": {
      "layers": {
        "L1": {
          "rules": [
            { "order": 1, "group": "G1", "key": {}, "action": "strip:1000" },
            { "order": 2, "group": "G2", "key": {}, "action": "strip:0100" }
          ]
        }
      }
    }
  }
}
""");

        G5LayerPlan plan = set.Plan(G5Iteration.I2)!.LayerOrDefault("L1");

        G5ChainResult result = G5Evaluator.EvaluateLayerTable(
            plan,
            Facts(1, new[] { CellType.Shape, CellType.Shape, CellType.Shape, CellType.Shape }),
            new G5EvalContext(Shape(), null, 1, new[] { true, true, true, true }, null),
            new G5PredicateEvaluator(set));

        Assert.Equal(0b0001, result.Action.Mask, "只应取第一个命中的组：" + result.Action.Text);
        Assert.Equal("G1", result.MatchedRule);
    }

    /// <summary>否定谓词：`"negate": true` 对结果取反。</summary>
    public static void NegatedPredicateInvertsResult()
    {
        G5ConditionSet set = G5ConditionSet.Parse("""
{
  "name": "N",
  "predicates": {
    "P01": { "kind": "cellType", "args": { "at": "L:q1", "value": "crystal" } },
    "P02": { "kind": "cellType", "args": { "at": "L:q1", "value": "crystal" }, "negate": true }
  },
  "iteration": {}
}
""");

        var evaluator = new G5PredicateEvaluator(set);

        // q1 是普通块：P01（是晶体）假，P02（不是晶体）真。
        var context = new G5EvalContext(
            Shape(),
            null,
            1,
            new[] { true, true, true, true },
            null);

        Assert.False(Eval(evaluator, "P01", context), "q1 不是晶体 ⇒ P01 假");
        Assert.True(Eval(evaluator, "P02", context), "negate 之后应为真");

        // 换成 q1 是晶体：两者互换。
        G5KeyFacts crystals = Facts(
            1,
            new[] { CellType.Shape, CellType.Crystal, CellType.Shape, CellType.Shape });

        var crystalContext = new G5EvalContext(
            Shape(crystals.Types), null, 1, new[] { true, true, true, true }, null);

        Assert.True(Eval(evaluator, "P01", crystalContext), "q1 是晶体 ⇒ P01 真");
        Assert.False(Eval(evaluator, "P02", crystalContext), "negate 之后应为假");
    }

    /// <summary>造一层事实（enable 全 true、无支撑标记、无 tower、无 topCrystal）。</summary>
    private static G5KeyFacts Facts(int layer, IReadOnlyList<CellType> types)
    {
        return new G5KeyFacts(
            layer,
            types,
            new[] { true, true, true, true },
            new[] { false, false, false, false },
            new[] { false, false },
            null);
    }

    /// <summary>造一个只有一层的占位图形（谓词测试只需要 PartCount）。</summary>
    private static ShapeDocument Shape(IReadOnlyList<CellType>? types = null)
    {
        var document = new ShapeDocument(2, 4);

        if (types is null)
        {
            document[1, 0] = ShapeCell.Shape('C', 'u');
            return document;
        }

        for (int part = 0; part < types.Count && part < 4; part++)
        {
            document[1, part] = types[part] switch
            {
                CellType.Crystal => ShapeCell.Crystal('r'),
                CellType.Pin => ShapeCell.Pin(),
                CellType.Empty => ShapeCell.Empty(),
                _ => ShapeCell.Shape('C', 'u')
            };
        }

        return document;
    }

    #endregion

    #region I4 抬升

    /// <summary>抬升 1 层：只移动点名的单块（1to2）。</summary>
    public static void LiftMovesOneLayer()
    {
        ShapeDocument shape = FromTopDown("....", "....", "T...", "T...");

        G5LiftPlan plan = LiftPlanOf("""
{ "order": 1,
  "conditions": [ { "at": "L1:q0", "value": "shape" }, { "at": "L2:q0", "value": "empty" } ],
  "action": { "lift": { "q0": "1to2" } } }
""");

        G5LiftResult result = G5Lifter.Apply(shape, plan);

        Assert.True(result.Matched, result.Note);
        Assert.Equal(CellType.Shape, result.Shape[2, 0].Type, "应抬到 L2");
        Assert.Equal(CellType.Empty, result.Shape[1, 0].Type, "源层应清空");
        Assert.Equal(1, result.Moves);

        Console.WriteLine("        （抬升 1 层：" + result.Note + "）");
    }

    /// <summary>抬升 2 层：1to3。</summary>
    public static void LiftMovesTwoLayers()
    {
        ShapeDocument shape = FromTopDown("....", "....", "T...", "....");

        G5LiftPlan plan = LiftPlanOf("""
{ "order": 1,
  "conditions": [ { "at": "L1:q0", "value": "shape" }, { "at": "L3:q0", "value": "empty" } ],
  "action": { "lift": { "q0": "1to3" } } }
""");

        G5LiftResult result = G5Lifter.Apply(shape, plan);

        Assert.True(result.Matched, result.Note);
        Assert.Equal(CellType.Shape, result.Shape[3, 0].Type, "应抬到 L3");
        Assert.Equal(CellType.Empty, result.Shape[1, 0].Type, "源层应清空");
    }

    /// <summary>C05 与 C06 天然互斥：L3q0 非空走 1to2，全空走 1to3。</summary>
    public static void LiftRulesAreMutuallyExclusive()
    {
        G5LiftPlan plan = LiftPlanOf("""
{ "order": 1,
  "conditions": [ { "at": "L1:q0", "value": "shape" }, { "at": "L2:q0", "value": "empty" },
                  { "at": "L3:q0", "value": "empty", "negate": true } ],
  "action": { "lift": { "q0": "1to2" } } },
{ "order": 2,
  "conditions": [ { "at": "L1:q0", "value": "shape" }, { "at": "L2:q0", "value": "empty" },
                  { "at": "L3:q0", "value": "empty" } ],
  "action": { "lift": { "q0": "1to3" } } }
""");

        ShapeDocument blocked = FromTopDown("T...", "....", "T...", "....");
        G5LiftResult one = G5Lifter.Apply(blocked, plan);

        Assert.Equal(1, one.Rule!.Order, "L3q0 非空 ⇒ 只能命中 C05（1to2）");
        Assert.Equal(CellType.Shape, one.Shape[2, 0].Type);

        ShapeDocument free = FromTopDown("....", "....", "T...", "....");
        G5LiftResult two = G5Lifter.Apply(free, plan);

        Assert.Equal(2, two.Rule!.Order, "L3q0 空 ⇒ 走 C06（1to3）");
        Assert.Equal(CellType.Shape, two.Shape[3, 0].Type);
    }

    /// <summary>
    /// moves 列表：同一动作里先记源块再统一清空 / 写入，避免同层覆盖；
    /// 同一象限不同层可以各抬一块。
    /// </summary>
    public static void LiftMovesListIsAtomicAndMultiBlock()
    {
        var shape = new ShapeDocument(5, 4);

        shape[1, 1] = ShapeCell.Shape('A', 'u'); // L1q1
        shape[2, 1] = ShapeCell.Shape('B', 'u'); // L2q1
        shape[1, 2] = ShapeCell.Shape('C', 'u'); // L1q2

        G5LiftPlan plan = LiftPlanOf("""
{ "order": 1, "conditions": [],
  "action": { "moves": [
    { "at": "L1:q1", "to": "L2" },
    { "at": "L2:q1", "to": "L3" },
    { "at": "L1:q2", "to": "L2" }
  ] } }
""");

        G5LiftResult result = G5Lifter.Apply(shape, plan);

        Assert.True(result.Matched, result.Note);
        Assert.Equal(3, result.Moves);

        // 原子抬升：L2q1 收原始 L1q1，L3q1 收原始 L2q1；顺序执行会把 L3q1 变成 A。
        Assert.Equal('A', result.Shape[2, 1].ShapeCode, "L2q1 应是原始 L1q1");
        Assert.Equal('B', result.Shape[3, 1].ShapeCode, "L3q1 应是原始 L2q1");
        Assert.Equal('C', result.Shape[2, 2].ShapeCode, "L2q2 应是原始 L1q2");
        Assert.Equal(CellType.Empty, result.Shape[1, 1].Type);
        Assert.Equal(CellType.Empty, result.Shape[1, 2].Type);

        Console.WriteLine("        （moves 原子抬升：" + result.Note + "）");
    }

    /// <summary>any 条件：组内任一子条件成立即可；全部不成立时规则不命中。</summary>
    public static void LiftAnyConditionUsesOr()
    {
        G5LiftPlan plan = LiftPlanOf("""
{ "order": 1,
  "conditions": [
    { "any": [
      { "at": "L3:q0", "value": "shape" },
      { "at": "L3:q0", "value": "crystal" },
      { "at": "L3:q1", "value": "empty", "negate": true }
    ] }
  ],
  "action": { "moves": [ { "at": "L1:q0", "to": "L2" } ] } }
""");

        Assert.True(plan.Rules[0].Conditions[0].IsAny, "第一条应是 any 条件");

        var first = new ShapeDocument(5, 4);
        first[3, 0] = ShapeCell.Shape('A', 'u'); // L3q0 shape ⇒ 第一条子条件成立
        first[1, 0] = ShapeCell.Shape('B', 'u');

        Assert.True(G5Lifter.Apply(first, plan).Matched, "L3q0 普通 ⇒ any 成立");

        var second = new ShapeDocument(5, 4);
        second[3, 0] = ShapeCell.Pin(); // 不是 shape / crystal
        second[3, 1] = ShapeCell.Shape('C', 'u'); // L3q1 非空 ⇒ 第三条子条件成立
        second[1, 0] = ShapeCell.Shape('B', 'u');

        Assert.True(G5Lifter.Apply(second, plan).Matched, "L3q1 非空 ⇒ any 成立");

        var third = new ShapeDocument(5, 4);
        third[3, 0] = ShapeCell.Pin();
        third[1, 0] = ShapeCell.Shape('B', 'u');

        Assert.False(G5Lifter.Apply(third, plan).Matched, "三条都不成立 ⇒ any 不成立");
    }

    /// <summary>C16：L1q2 普通 + L2q1/q3 有晶体 + L2q2 空 ⇒ L1q2 抬到 L2q2。</summary>
    public static void LiftC16MovesL1Q2ToL2Q2()
    {
        G5LiftPlan plan = LiftPlanOf("""
{ "order": 22, "group": "C16",
  "conditions": [
    { "at": "L1:q2", "value": "shape" },
    { "any": [
      { "at": "L2:q1", "value": "crystal" },
      { "at": "L2:q3", "value": "crystal" }
    ] },
    { "at": "L2:q2", "value": "empty" } ],
  "action": { "moves": [ { "at": "L1:q2", "to": "L2" } ] } }
""");

        var shape = new ShapeDocument(5, 4);
        shape[1, 2] = ShapeCell.Shape('C', 'u'); // L1q2
        shape[2, 1] = ShapeCell.Crystal('r');    // L2q1
        shape[2, 2] = ShapeCell.Empty();         // L2q2 空

        G5LiftResult result = G5Lifter.Apply(shape, plan);

        Assert.True(result.Matched, result.Note);
        Assert.Equal(1, result.Moves);
        Assert.Equal(CellType.Shape, result.Shape[2, 2].Type, "L1q2 应抬到 L2q2");
        Assert.Equal(CellType.Empty, result.Shape[1, 2].Type, "L1q2 应清空");
    }

    /// <summary>C17-1b 在 1a 前：满足 1b 时优先多抬 L0q0 一颗。</summary>
    public static void LiftC17OneBPrefersOverOneA()
    {
        G5LiftPlan plan = LiftPlanOf("""
{ "order": 1, "group": "C17-1b",
  "conditions": [
    { "at": "L3:q0", "value": "empty" }, { "at": "L1:q0", "value": "empty" },
    { "at": "L3:q3", "value": "empty" }, { "at": "L2:q0", "value": "shape" },
    { "at": "L2:q3", "value": "shape" }, { "at": "L3:q1", "value": "pin" },
    { "at": "L0:q0", "value": "shape" } ],
  "action": { "moves": [
    { "at": "L2:q0", "to": "L3" }, { "at": "L2:q3", "to": "L3" },
    { "at": "L0:q0", "to": "L2" } ] } },
{ "order": 2, "group": "C17-1a",
  "conditions": [
    { "at": "L3:q0", "value": "empty" }, { "at": "L1:q0", "value": "empty" },
    { "at": "L3:q3", "value": "empty" }, { "at": "L2:q0", "value": "shape" },
    { "at": "L2:q3", "value": "shape" }, { "at": "L3:q1", "value": "pin" } ],
  "action": { "moves": [
    { "at": "L2:q0", "to": "L3" }, { "at": "L2:q3", "to": "L3" } ] } }
""");

        var shape = new ShapeDocument(5, 4);
        shape[0, 0] = ShapeCell.Shape('A', 'u'); // L0q0
        shape[2, 0] = ShapeCell.Shape('B', 'u'); // L2q0
        shape[2, 3] = ShapeCell.Shape('C', 'u'); // L2q3
        shape[3, 1] = ShapeCell.Pin();           // L3q1

        G5LiftResult result = G5Lifter.Apply(shape, plan);

        Assert.True(result.Matched, result.Note);
        Assert.Equal(1, result.Rule!.Order, "1b 在 1a 前，应先命中 1b");
        Assert.Equal(3, result.Moves);
        Assert.Equal(CellType.Shape, result.Shape[3, 0].Type);
        Assert.Equal(CellType.Shape, result.Shape[3, 3].Type);
        Assert.Equal(CellType.Shape, result.Shape[2, 0].Type, "L0q0 应抬到 L2q0");
        Assert.Equal(CellType.Empty, result.Shape[0, 0].Type);
    }

    /// <summary>C17-5：L1q0/q1 同时抬到 L2。</summary>
    public static void LiftC17Rule5MovesTwoBlocks()
    {
        G5LiftPlan plan = LiftPlanOf("""
{ "order": 1, "group": "C17-5",
  "conditions": [
    { "at": "L2:q0", "value": "empty" }, { "at": "L0:q0", "value": "empty" },
    { "at": "L2:q1", "value": "empty" }, { "at": "L1:q0", "value": "shape" },
    { "at": "L1:q1", "value": "shape" }, { "at": "L2:q3", "value": "pin" } ],
  "action": { "moves": [
    { "at": "L1:q0", "to": "L2" }, { "at": "L1:q1", "to": "L2" } ] } }
""");

        var shape = new ShapeDocument(5, 4);
        shape[1, 0] = ShapeCell.Shape('A', 'u');
        shape[1, 1] = ShapeCell.Shape('B', 'u');
        shape[2, 3] = ShapeCell.Pin();

        G5LiftResult result = G5Lifter.Apply(shape, plan);

        Assert.True(result.Matched, result.Note);
        Assert.Equal(2, result.Moves);
        Assert.Equal(CellType.Shape, result.Shape[2, 0].Type);
        Assert.Equal(CellType.Shape, result.Shape[2, 1].Type);
        Assert.Equal(CellType.Empty, result.Shape[1, 0].Type);
        Assert.Equal(CellType.Empty, result.Shape[1, 1].Type);
    }

    /// <summary>C17-6：L1q0/q3 同时抬到 L2。</summary>
    public static void LiftC17Rule6MovesTwoBlocks()
    {
        G5LiftPlan plan = LiftPlanOf("""
{ "order": 1, "group": "C17-6",
  "conditions": [
    { "at": "L2:q0", "value": "empty" }, { "at": "L0:q0", "value": "empty" },
    { "at": "L2:q3", "value": "empty" }, { "at": "L1:q0", "value": "shape" },
    { "at": "L1:q3", "value": "shape" }, { "at": "L2:q1", "value": "pin" } ],
  "action": { "moves": [
    { "at": "L1:q0", "to": "L2" }, { "at": "L1:q3", "to": "L2" } ] } }
""");

        var shape = new ShapeDocument(5, 4);
        shape[1, 0] = ShapeCell.Shape('A', 'u');
        shape[1, 3] = ShapeCell.Shape('B', 'u');
        shape[2, 1] = ShapeCell.Pin();

        G5LiftResult result = G5Lifter.Apply(shape, plan);

        Assert.True(result.Matched, result.Note);
        Assert.Equal(2, result.Moves);
        Assert.Equal(CellType.Shape, result.Shape[2, 0].Type);
        Assert.Equal(CellType.Shape, result.Shape[2, 3].Type);
        Assert.Equal(CellType.Empty, result.Shape[1, 0].Type);
        Assert.Equal(CellType.Empty, result.Shape[1, 3].Type);
    }

    /// <summary>deny 规则：命中后从 hybrid 移出 mask，且第一条命中后不再看后面的规则。</summary>
    public static void DenyRuleRemovesHybridAndStopsAtFirst()
    {
        G5ConditionSet set = G5ConditionSet.Parse("""
{ "name": "deny-test",
  "iteration": { "I2": { "layers": { "L3": {
    "rules": [], "default": "keep",
    "denyRules": [
      { "order": 1, "group": "D1",
        "conditions": [
          { "at": "L3:q2", "value": "stripped" },
          { "any": [
            { "at": "L3:q1", "value": "crystal" },
            { "at": "L3:q3", "value": "crystal" } ] } ],
        "action": "deny:0010" },
      { "order": 2, "group": "D2",
        "conditions": [], "action": "deny:0001" }
    ] } } } }
}
""");

        var shape = new ShapeDocument(5, 4);
        shape[3, 1] = ShapeCell.Crystal('r');
        shape[3, 2] = ShapeCell.Pin();
        shape[3, 3] = ShapeCell.Crystal('r');

        G5IterationPlan plan = set.Plan(G5Iteration.I2)!;
        G5Precompute pre = G5Precompute.Compute(shape);

        var hybrid = new G5Hybrid(5, 4);
        hybrid.Add(3, 2);
        hybrid.Add(3, 3);

        var trace = new List<G5TraceStep>();
        int denied = G5Evaluator.ApplyDenyRules(plan, shape, pre, hybrid, trace);

        Assert.Equal(1, denied);
        Assert.False(hybrid.Contains(3, 2), "D1 应把 L3q2 移出 hybrid");
        Assert.True(hybrid.Contains(3, 3), "D1 命中后 D2 不应再执行");
        Assert.True(
            trace.Any(step => step.Title.Contains("D1", StringComparison.Ordinal)),
            "轨迹应记录 D1 deny");
    }

    /// <summary>deny 规则：第一条不成立时继续看下一条；D2 可命中。</summary>
    public static void DenyRuleFallsThroughToNext()
    {
        G5ConditionSet set = G5ConditionSet.Parse("""
{ "name": "deny-test",
  "iteration": { "I2": { "layers": { "L3": {
    "rules": [], "default": "keep",
    "denyRules": [
      { "order": 1, "group": "D1",
        "conditions": [ { "at": "L3:q2", "value": "stripped", "negate": true } ],
        "action": "deny:0010" },
      { "order": 2, "group": "D2",
        "conditions": [], "action": "deny:0001" }
    ] } } } }
}
""");

        var shape = new ShapeDocument(5, 4);
        shape[3, 2] = ShapeCell.Pin();
        shape[3, 3] = ShapeCell.Crystal('r');

        G5IterationPlan plan = set.Plan(G5Iteration.I2)!;
        G5Precompute pre = G5Precompute.Compute(shape);

        var hybrid = new G5Hybrid(5, 4);
        hybrid.Add(3, 2);
        hybrid.Add(3, 3);

        var trace = new List<G5TraceStep>();
        int denied = G5Evaluator.ApplyDenyRules(plan, shape, pre, hybrid, trace);

        Assert.Equal(1, denied);
        Assert.True(hybrid.Contains(3, 2), "D1 不成立，q2 应留下");
        Assert.False(hybrid.Contains(3, 3), "D2 应把 q3 移出");
        Assert.True(
            trace.Any(step => step.Title.Contains("D2", StringComparison.Ordinal)),
            "轨迹应记录 D2 deny");
    }

    /// <summary>stripped 内联条件：查 hybrid；negate 表示不在 hybrid。</summary>
    public static void InlineStrippedConditionChecksHybrid()
    {
        using JsonDocument doc = JsonDocument.Parse(
            """{ "at": "L3:q2", "value": "stripped" }""");

        using JsonDocument negatedDoc = JsonDocument.Parse(
            """{ "at": "L3:q2", "value": "stripped", "negate": true }""");

        G5InlinePredicate predicate = G5InlinePredicate.Parse(doc.RootElement);
        G5InlinePredicate negated = G5InlinePredicate.Parse(negatedDoc.RootElement);

        var shape = new ShapeDocument(5, 4);
        shape[3, 2] = ShapeCell.Pin();

        G5Precompute pre = G5Precompute.Compute(shape);

        var hybrid = new G5Hybrid(5, 4);

        var context = new G5EvalContext(shape, pre, 3, new[] { true, true, true, true }, hybrid);

        Assert.False(predicate.Holds(context), "q2 不在 hybrid ⇒ stripped=false");
        Assert.True(negated.Holds(context), "negate ⇒ 不在 hybrid 时成立");

        hybrid.Add(3, 2);

        Assert.True(predicate.Holds(context), "q2 在 hybrid ⇒ stripped=true");
        Assert.False(negated.Holds(context));
    }

    /// <summary>失败 bin：排序去重后写成 ShapeSet，读回顺序正确。</summary>
    public static void FailuresBinRoundTripsSortedUnique()
    {
        string id = Guid.NewGuid().ToString("N");
        string path = Path.Combine(Path.GetTempPath(), $"g5-failures-{id}.bin");
        string rawPath = Path.Combine(Path.GetTempPath(), $"g5-failures-{id}.raw");

        try
        {
            using (var raw = new BinaryWriter(File.Create(rawPath)))
            {
                foreach (ulong value in new ulong[] { 9, 3, 5, 3 })
                {
                    raw.Write(value);
                }
            }

            int count = G5Probe.FinishFailuresBin(
                rawPath,
                path,
                new ShapeConfig(5, 4),
                totalFailures: 4);

            Assert.Equal(3, count);
            Assert.False(File.Exists(rawPath), "raw 临时文件应删除");

            using var reader = new ShapeSetBinReader(path);

            Assert.Equal(
                ShapeSetFlags.Sorted | ShapeSetFlags.Unique,
                reader.Header.Flags);

            string text = string.Join(",", reader.ReadAll());

            Assert.Equal("3,5,9", text);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            if (File.Exists(rawPath))
            {
                File.Delete(rawPath);
            }
        }
    }

    /// <summary>旧 action.lift 映射保持可用。</summary>
    public static void LegacyLiftMappingStillWorks()
    {
        ShapeDocument shape = FromTopDown("....", "....", "T..T", "T..T");

        G5LiftPlan plan = LiftPlanOf("""
{ "order": 1,
  "conditions": [ { "at": "L1:q0", "value": "shape" }, { "at": "L1:q3", "value": "shape" } ],
  "action": { "lift": { "q0": "1to2", "q3": "1to2" } } }
""");

        G5LiftResult result = G5Lifter.Apply(shape, plan);

        Assert.True(result.Matched, result.Note);
        Assert.Equal(2, result.Moves);
        Assert.Equal(CellType.Shape, result.Shape[2, 0].Type);
        Assert.Equal(CellType.Shape, result.Shape[2, 3].Type);
        Assert.Equal(CellType.Empty, result.Shape[1, 0].Type);
        Assert.Equal(CellType.Empty, result.Shape[1, 3].Type);
    }

    /// <summary>源块不存在 ⇒ 阶段 lift@qN 失败，而不是假成功。</summary>
    public static void LiftFailsWhenSourceMissing()
    {
        ShapeDocument shape = FromTopDown("....", "....", "....", "....");

        G5LiftPlan plan = LiftPlanOf("""
{ "order": 1, "conditions": [], "action": { "lift": { "q0": "1to2" } } }
""");

        G5LiftResult result = G5Lifter.Apply(shape, plan);

        Assert.True(result.Matched, "条件为空 ⇒ 规则命中");
        Assert.Equal("lift@q0", result.Stage);
        Assert.True(
            result.Note.Contains("空", StringComparison.Ordinal),
            "说明里应写源层是空的：" + result.Note);
    }

    /// <summary>抬升后管线继续（不因可能不稳定提前判失败）。</summary>
    public static void LiftStageContinuesPipeline()
    {
        ShapeDocument target = FromTopDown("....", "....", "T...", "....");

        var plan = LiftPlanOf("""
{ "order": 1, "conditions": [ { "at": "L1:q0", "value": "shape" } ],
  "action": { "lift": { "q0": "1to2" } } }
""");

        var context = new G5PipelineContext(
            G5Iteration.I4,
            target,
            target.Clone(),
            null,
            null,
            plan);

        G5PipelineResult result = G5Pipeline.I4.Run(context);

        Assert.NotEqual("lift", result.Stage, "抬升成功 ⇒ 不应停在 lift：" + result.Note);
        Assert.True(
            context.Notes.Any(note => note.Contains("抬升命中", StringComparison.Ordinal)),
            "日志应记录抬升这一步：" + string.Join("；", context.Notes));
    }

    /// <summary>fillable 条件为真：复用 6 条禁填规则，L2q1 可填。</summary>
    public static void LiftFillableConditionIsTrue()
    {
        // 与 R19 首例同构（已规范化为 q0 为顶晶）：L3q0 是晶体，
        // L2q1 空、下方 L0q1 有块、四邻没有原生晶体 ⇒ 可填。
        ShapeDocument shape = FromTopDown("....", "cT.T", "...P", "...P", "TPPP");

        G5LiftCondition condition = LiftConditionOf(
            """{ "at": "L2:q1", "value": "fillable" }""");

        Assert.True(condition.IsFillable, "应解析成 fillable 条件：" + condition.Text);
        Assert.True(condition.Holds(shape), "L2q1 应可填：" + condition.Text);

        Console.WriteLine("        （fillable 为真：" + condition.Text + "）");
    }

    /// <summary>fillable 条件为假：四邻有原生晶体 ⇒ 禁填。</summary>
    public static void LiftFillableConditionIsFalse()
    {
        ShapeDocument shape = FromTopDown("....", "cT.T", "...P", "...P", "TPPP");

        // L2q0 的上方 L3q0 是原生晶体 ⇒ 第 ② 条禁填。
        G5LiftCondition condition = LiftConditionOf(
            """{ "at": "L2:q0", "value": "fillable" }""");

        Assert.False(condition.Holds(shape), "L2q0 顶着原生晶体，应不可填：" + condition.Text);

        Console.WriteLine("        （fillable 为假：" + condition.Text + "）");
    }

    /// <summary>fillable 的 negate 取反。</summary>
    public static void LiftFillableConditionNegates()
    {
        ShapeDocument shape = FromTopDown("....", "cT.T", "...P", "...P", "TPPP");

        G5LiftCondition can = LiftConditionOf(
            """{ "at": "L2:q1", "value": "fillable" }""");

        G5LiftCondition cannot = LiftConditionOf(
            """{ "at": "L2:q1", "value": "fillable", "negate": true }""");

        Assert.True(can.Holds(shape), "正向应真：" + can.Text);
        Assert.False(cannot.Holds(shape), "取反后应假：" + cannot.Text);

        Console.WriteLine("        （fillable 取反：" + cannot.Text + "）");
    }

    /// <summary>造一份只含一条抬升规则的 I4 抬升表。</summary>
    private static G5LiftPlan LiftPlanOf(string rules)
    {
        G5ConditionSet set = G5ConditionSet.Parse("{ \"name\": \"L\", \"iteration\": { \"I4\": { \"rules\": [ " + rules + " ] } } }");

        return set.Plan(G5Iteration.I4)!.LiftPlan;
    }

    /// <summary>解析单条抬升条件（包在一条无动作的 I4 规则里）。</summary>
    private static G5LiftCondition LiftConditionOf(string conditionJson)
    {
        G5LiftPlan plan = LiftPlanOf("{ \"conditions\": [ " + conditionJson + " ] }");

        return plan.Rules[0].Conditions[0];
    }

    #endregion

    #region 轨迹与单图形

    /// <summary>管线轨迹：至少记录前态 + 每一步的图形。</summary>
    public static void PipelineTraceRecordsEveryStep()
    {
        // z3 = ...c / 下面三层实心：I2 拆 L3 后 AC，走不到 I3；换一个走 I3 的图形。
        ShapeDocument target = FromTopDown("...c", "TTT.", "TTTT", "TTTT");
        ShapeDocument current = FromTopDown("TTTT");

        var context = new G5PipelineContext(G5Iteration.I3, target, current, null, null, null);

        G5Pipeline.I3.Run(context);

        Assert.True(context.Trace.Count >= 2, "至少要有前态 + 一步：" + context.Trace.Count);
        Assert.Equal("前态", context.Trace[0].Title);
        Assert.True(context.Trace[0].Shape is not null, "前态要带图形");

        Assert.True(
            context.Trace.Any(step => step.Title == "fill"),
            "应记录填充这一步：" + string.Join("、", context.Trace.Select(step => step.Title)));

        Console.WriteLine("        （轨迹：" + string.Join(" → ", context.Trace.Select(step => step.Title)) + "）");
    }

    /// <summary>轨迹里的图形必须用多行竖式图（顶层在前、行内不画 `|`）。</summary>
    public static void TraceShapeRendersAsMultiLineLadder()
    {
        ShapeDocument shape = FromTopDown("....", "cT..", ".P..", "TP.T", ".PPP");

        var builder = new StringBuilder();

        G5Ladder.AppendStep(
            builder,
            "  ",
            new G5TraceStep("前态", "进入管线时的图形", shape));

        string text = builder.ToString();
        string[] lines = text.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();

        Assert.True(text.Contains("  前态", StringComparison.Ordinal), text);
        Assert.False(text.Contains("|"), "竖式图里不应再有 |：" + text);

        // 连续两行形如「    ....」的四字符层行。
        Assert.True(
            lines.Any(line => line == "    ...."),
            "应有一行 `    ....`：" + text);

        Assert.True(
            lines.Any(line => line == "    cT.."),
            "应有第二行 `    cT..`：" + text);

        // 顶层在前：第一行是 z4（空），z0 的 `.PPP` 在最后。
        int top = Array.IndexOf(lines, "    ....");
        int bottom = Array.IndexOf(lines, "    .PPP");

        Assert.True(top >= 0 && bottom > top, "顶层应在前面：" + text);

        Console.WriteLine("        （轨迹竖式图：多行渲染正常）");
    }

    /// <summary>差异定位：给出层、象限、期望与实际。</summary>
    public static void ShapeDiffReportsPosition()
    {
        ShapeDocument expected = FromTopDown("TTTT", "TTTT");
        ShapeDocument actual = FromTopDown("TTTT", "TTT.");

        string diff = G5ShapeDiff.Describe(expected, actual);

        Assert.True(diff.Contains("L0 q3", StringComparison.Ordinal), "应定位到 L0 q3：" + diff);
        Assert.True(diff.Contains("期望 T", StringComparison.Ordinal), diff);
        Assert.True(diff.Contains("实际 .", StringComparison.Ordinal), diff);
        Assert.Equal(-1, G5ShapeDiff.FirstLayer(expected, expected.Clone()));
    }

    /// <summary>
    /// 单图形模式：`--g5 run --shape "&lt;shortCode&gt;"` 能跑通、输出轨迹、写 single.md，
    /// 退出码 = 可做 0 / 否则 1。
    /// </summary>
    public static void SingleShapeModeRunsAndWritesTrace()
    {
        string outDir = Path.Combine(Path.GetTempPath(), "g5-single-" + Guid.NewGuid().ToString("N"));

        string code = "--P-P-P-:CuP---Cu:--P-----:crCu----";

        bool handled = G5Probe.TryRun(
            new[]
            {
                "--g5", "run",
                "--shape", code,
                "--conditions", Path.Combine(FindRepoRoot(), "artifacts", "g5", "R7", "conditions.json"),
                "--out", outDir
            },
            out int exitCode);

        Assert.True(handled, "单图形模式应由 G5Probe 处理");
        Assert.Equal(0, exitCode, "该图形经 I4 抬升 + 顶针 1 次后构造成功 ⇒ 退出码 0");

        string single = Path.Combine(outDir, "single.md");

        Assert.True(File.Exists(single), "应写出 single.md：" + single);

        string text = File.ReadAllText(single, Encoding.UTF8);

        Assert.True(text.Contains(code, StringComparison.Ordinal), "single.md 应含 shortCode");
        Assert.True(text.Contains("== I2 ==", StringComparison.Ordinal), "应有 I2 轨迹：" + text);
        Assert.True(text.Contains("== I3 ==", StringComparison.Ordinal), "应有 I3 轨迹：" + text);
        Assert.True(text.Contains("halves", StringComparison.Ordinal), "应有半边白名单判定：" + text);
        Assert.True(text.Contains("命中", StringComparison.Ordinal), "应写出白名单命中情况：" + text);

        Directory.Delete(outDir, true);

        Console.WriteLine("        （单图形模式：退出码 " + exitCode + "）");
    }

    /// <summary>找仓库根目录（测试从 bin 目录跑）。</summary>
    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "ShapeEditor.Core")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return Directory.GetCurrentDirectory();
    }

    #endregion

    #region 失败报告（人读）

    /// <summary>
    /// failures.md：每条失败都要有竖式图（顶层在前）和每层支撑标记表，
    /// 并且标出失败层、带顶部汇总。
    /// </summary>
    public static void FailureMarkdownHasLadderAndSupports()
    {
        // z3 = ...c（整图不可交换）/ 下面三层实心 ⇒ I2 五层表全空会停在 L3。
        ShapeDocument document = FromTopDown("...c", "TTT.", "TTTT", "TTTT");

        G5Verdict verdict = G5Evaluator.Shared.Solve(document, G5ConditionSet.Baseline());

        Assert.True(verdict.Failure is not null, "应有失败定位：" + verdict.Reason);

        var entry = new G5FailureMarkdownEntry(
            index: 42,
            shortCode: "test-short",
            originalShape: document,
            verdict: verdict,
            point: verdict.Failure!);

        string markdown = G5FailureMarkdown.Render("处理 1 条；失败 1", new[] { entry });

        Assert.True(
            markdown.Contains("## #42", StringComparison.Ordinal),
            "应有一条失败 section：" + markdown);

        Assert.True(
            markdown.Contains("竖式图（顶层在前）", StringComparison.Ordinal),
            "应有竖式图标题：" + markdown);

        // 竖式图按「z<层号>  <四格>」渲染（顶层在前，含空层）。
        Assert.True(
            markdown.Contains("z3  ...c", StringComparison.Ordinal),
            "顶层竖式图行应存在：" + markdown);
        Assert.True(
            markdown.Contains("z0  TTTT", StringComparison.Ordinal),
            "底层竖式图行应存在：" + markdown);

        Assert.True(
            markdown.Contains("支撑标记", StringComparison.Ordinal),
            "应有支撑标记表头：" + markdown);
        Assert.True(
            markdown.Contains("1:", StringComparison.Ordinal) &&
            markdown.Contains("4:", StringComparison.Ordinal),
            "四个支撑标记都要列出来：" + markdown);

        Assert.True(
            markdown.Contains("← 失败层", StringComparison.Ordinal),
            "应标出失败层：" + markdown);

        Assert.True(
            markdown.Contains("处理 1 条；失败 1", StringComparison.Ordinal),
            "顶部应有汇总：" + markdown);

        // 失败层在竖式图和局部键表里都应标出来（两次）。
        int markers = markdown.Split("← 失败层").Length - 1;

        Assert.True(markers >= 2, "失败层在竖式图和局部键表里都要标：" + markers);

        Console.WriteLine("        （failures.md 渲染正常）");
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

        var hybrid = new G5Hybrid(document.LayerCount, document.PartCount);

        G5EvalContext context = new(
            document,
            pre,
            1,
            new[] { true, true, true, true },
            hybrid);

        Assert.True(Eval(evaluator, "P01", context), "z2 的 q0 是空 ⇒ P01 应为 true");
        Assert.True(Eval(evaluator, "P02", context), "z1 的 q0 是普通块 ⇒ P02 应为 true");
        Assert.False(Eval(evaluator, "P03", context), "还没拆 ⇒ P03 应为 false");

        hybrid.Add(1, 0);

        Assert.True(Eval(evaluator, "P03", context), "标记为已拆后 ⇒ P03 应为 true");

        Assert.True(Eval(evaluator, "P04", context), "z1 q0 带左支撑标记 ⇒ P04 应为 true");
        Assert.False(Eval(evaluator, "P05", context), "z1 没有主水晶塔象限的块 ⇒ P05 应为 false");

        G5EvalContext layer3 = new(
            document,
            pre,
            3,
            new[] { true, true, true, true },
            hybrid);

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
        // 顶晶在顶层 ⇒ hybrid 初值为空，层初始化不会直接 AC。
        ShapeDocument document = FromTopDown("...c", "TTT.", "TTTT", "TTTT");

        G5ConditionSet set = Set(
            """
"L3": {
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

        G5IterationResult i2 = verdict.Iterations.First(result => result.Iteration == G5Iteration.I2);

        Assert.Equal("enable-zero", i2.Stage, verdict.Reason);

        G5FailurePoint failure = i2.Failure!;

        Assert.Equal("2", failure.MatchedRule, "第 1 条被谓词挡住，应命中第 2 条");
        Assert.Equal("0", failure.PredicateBits, "P01 在上方（越界层 = 空）应为 false");

        Assert.True(
            failure.CandidateRules.Contains("P01翻转", StringComparison.Ordinal),
            "应给出谓词翻转提示：" + failure.CandidateRules);

        Console.WriteLine($"        （反事实提示：{failure.CandidateRules}）");
    }

    /// <summary>
    /// 内联谓词：any / all 嵌套 + 绝对层 L4 / 相对层 L-1。
    /// </summary>
    public static void InlinePredicatesSupportAnyAllAndAbsoluteLayers()
    {
        ShapeDocument shape = FromTopDown(
            "c...", // L4 q0 晶体
            "....",
            "T...", // L2 q0 普通
            "...P", // L1 q3 顶针
            "....");

        G5EvalContext context = new(
            shape,
            null,
            1,
            new[] { true, true, true, true },
            null);

        using JsonDocument passing = JsonDocument.Parse("""
{
  "all": [
    { "at": "L2:q0", "value": "shape" },
    { "any": [
      { "at": "L4:q0", "value": "crystal" },
      { "at": "L1:q2", "value": "pin" }
    ] },
    { "at": "L-1:q3", "value": "empty" }
  ]
}
""");

        G5InlinePredicate pass = G5InlinePredicate.Parse(passing.RootElement);

        Assert.True(pass.Holds(context), "all 内层 any 应成立：" + pass.Text);

        using JsonDocument failing = JsonDocument.Parse("""
{
  "all": [
    { "at": "L2:q0", "value": "shape" },
    { "any": [
      { "at": "L4:q1", "value": "crystal" },
      { "at": "L1:q2", "value": "pin" }
    ] }
  ]
}
""");

        G5InlinePredicate fail = G5InlinePredicate.Parse(failing.RootElement);

        Assert.False(fail.Holds(context), "两条 any 都不成立：" + fail.Text);
    }

    /// <summary>内联条件里的 any/all/not 可以引用谓词库 P 编号。</summary>
    public static void InlinePredicatesCanReferencePredicateIds()
    {
        G5ConditionSet set = G5ConditionSet.Parse("""
{
  "name": "inline-refs",
  "predicates": {
    "P10": { "kind": "cellType", "args": { "at": "L4:q0", "value": "crystal" } },
    "P21": { "kind": "cellType", "args": { "at": "L2:q0", "value": "shape" } },
    "P27": { "kind": "cellType", "args": { "at": "L1:q3", "value": "pin" } }
  },
  "iteration": {}
}
""");

        var evaluator = new G5PredicateEvaluator(set);

        ShapeDocument shape = FromTopDown(
            "c...",
            "....",
            "T...",
            "...P",
            "....");

        var context = new G5EvalContext(
            shape,
            null,
            1,
            new[] { true, true, true, true },
            null,
            evaluator);

        using JsonDocument doc = JsonDocument.Parse("""
{ "any": [ "P10", { "all": [ "P27", "P21" ] } ] }
""");

        G5InlinePredicate predicate = G5InlinePredicate.Parse(doc.RootElement);

        Assert.True(predicate.Holds(context), "P10 成立 ⇒ any 成立：" + predicate.Text);
        Assert.True(
            predicate.Text.Contains("P10", StringComparison.Ordinal) &&
            predicate.Text.Contains("P27", StringComparison.Ordinal),
            "Text 应保留 P 编号：" + predicate.Text);
    }

    /// <summary>内联条件引用不存在的 P 编号 ⇒ 加载条件表时明确报错。</summary>
    public static void InlinePredicateMissingReferenceFailsLoad()
    {
        const string json = """
{
  "name": "inline-missing",
  "predicates": {},
  "iteration": {
    "I2": {
      "layers": {
        "L1": {
          "rules": [
            { "order": 1, "predicates": [ { "any": [ "P999" ] } ], "action": "keep" }
          ]
        }
      }
    }
  }
}
""";

        try
        {
            G5ConditionSet.Parse(json);
            Assert.True(false, "引用不存在的 P999 应抛 FormatException");
        }
        catch (FormatException error)
        {
            Assert.True(
                error.Message.Contains("P999", StringComparison.Ordinal),
                "错误信息应指出 P999：" + error.Message);
        }
    }

    /// <summary>内联谓词 not：可包 all/any，真值取反。</summary>
    public static void InlinePredicateNotNegatesNestedCondition()
    {
        ShapeDocument shape = FromTopDown(
            "c...", // L4 q0 晶体
            "....",
            "T...", // L2 q0 普通
            "...P",
            "....");

        G5EvalContext context = new(
            shape,
            null,
            1,
            new[] { true, true, true, true },
            null);

        using JsonDocument innerTrue = JsonDocument.Parse("""
{
  "not": {
    "all": [
      { "at": "L2:q0", "value": "shape" },
      { "any": [
        { "at": "L4:q0", "value": "crystal" },
        { "at": "L1:q2", "value": "pin" }
      ] }
    ]
  }
}
""");

        G5InlinePredicate notTrue = G5InlinePredicate.Parse(innerTrue.RootElement);

        Assert.False(notTrue.Holds(context), "内层 all/any 成立 ⇒ not 应为 false：" + notTrue.Text);

        using JsonDocument innerFalse = JsonDocument.Parse("""
{
  "not": {
    "any": [
      { "at": "L4:q1", "value": "crystal" },
      { "at": "L1:q2", "value": "pin" }
    ]
  }
}
""");

        G5InlinePredicate notFalse = G5InlinePredicate.Parse(innerFalse.RootElement);

        Assert.True(notFalse.Holds(context), "内层 any 不成立 ⇒ not 应为 true：" + notFalse.Text);
    }

    /// <summary>I2 循环下探到 L0：L0 规则能命中并进入 hybrid / AC 校验。</summary>
    public static void I2QueriesAndHitsL0Rule()
    {
        G5ConditionSet set = G5ConditionSet.Parse("""
{
  "name": "L0",
  "iteration": {
    "I2": {
      "layers": {
        "L4": { "rules": [ { "order": 1, "key": {}, "action": "strip:0001" } ] },
        "L3": { "rules": [ { "order": 1, "key": {}, "action": "strip:0001" } ] },
        "L2": { "rules": [ { "order": 1, "key": {}, "action": "strip:0001" } ] },
        "L1": { "rules": [ { "order": 1, "key": {}, "action": "strip:0001" } ] },
        "L0": {
          "rules": [
            {
              "order": 1,
              "key": { "types": "***P", "enable": "***1" },
              "predicates": [
                { "any": [
                  { "at": "L4:q0", "value": "crystal" },
                  { "at": "L1:q3", "value": "crystal" }
                ] }
              ],
              "action": "strip:0001"
            }
          ]
        }
      }
    }
  }
}
""");

        ShapeDocument shape = FromTopDown(
            "cT..", // L4 q0 晶体
            "P...",
            "PP..",
            "PTT.",
            "P.PP"); // L0 q3 顶针

        G5Verdict verdict = G5Evaluator.Shared.Solve(shape, set);

        G5IterationResult i2 = verdict.Iterations.First(result => result.Iteration == G5Iteration.I2);

        Assert.True(
            i2.LayerTrail.Any(facts => facts.Layer == 0),
            "I2 应查询到 L0");
        Assert.True(
            i2.Trace.Any(step => step.Title.StartsWith("L0", StringComparison.Ordinal)),
            "L0 规则应命中并留下轨迹");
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

    /// <summary>
    /// 批量统计开关：参数能被解析，但 <c>--shape</c> 模式必须报错退出（返回码 1）；
    /// 另外 <c>--action-digest</c> 必须显式给上限，<c>--action-digest-limit</c> 不能单独用。
    /// </summary>
    public static void ProbeBatchStatsSwitchesRejectSingleShapeMode()
    {
        // --shape 模式：批量统计开关一律拒绝（action-digest 已带合法上限）。
        foreach (string flag in new[]
                 {
                     "--rules-hit",
                     "--action-digest",
                     "--action-hash",
                     "--prefix-redundancy"
                 })
        {
            string[] args = flag == "--action-digest"
                ? new[] { "--g5", "run", "--shape", "T.", flag, "--action-digest-limit", "10" }
                : new[] { "--g5", "run", "--shape", "T.", flag };

            bool handled = G5Probe.TryRun(args, out int exitCode);

            Assert.True(handled, flag + " 应由 G5Probe 处理");
            Assert.Equal(1, exitCode, flag + " 只支持批量模式，--shape 模式应报错退出");
        }

        // --action-digest 不给上限 ⇒ 参数错误、直接失败（避免写满磁盘）。
        Assert.True(
            G5Probe.TryRun(
                new[] { "--g5", "run", "--action-digest" },
                out int missingLimitExit),
            "--action-digest 应由 G5Probe 处理");

        Assert.Equal(1, missingLimitExit, "--action-digest 缺少 --action-digest-limit 应失败");

        // --action-digest-limit 单独用 ⇒ 参数错误。
        Assert.True(
            G5Probe.TryRun(
                new[] { "--g5", "run", "--action-digest-limit", "10" },
                out int orphanLimitExit),
            "--action-digest-limit 应由 G5Probe 处理");

        Assert.Equal(1, orphanLimitExit, "--action-digest-limit 不能单独使用");
    }

    /// <summary>
    /// <c>--action-digest</c> 必须确定性：同一图形 + 同一条件表，线程数不同两次运行
    /// 的 actions.bin 逐字节相同；文件头自描述且 count = 记录数。
    /// 顺带校验 <c>--rules-hit</c> 的三计数自洽（evaluated ≥ hit ≥ covered）。
    /// </summary>
    public static void ActionDigestIsDeterministicAcrossRuns()
    {
        string root = FindRepoRoot();

        string file = Path.Combine(root, "artifacts", "g5", "failures", "R174full.bin");
        string conditions = Path.Combine(root, "artifacts", "g5", "R182", "conditions.json");

        Assert.True(File.Exists(file), "缺少测试数据：" + file);
        Assert.True(File.Exists(conditions), "缺少条件表：" + conditions);

        string id = Guid.NewGuid().ToString("N");
        string dir = Path.Combine(Path.GetTempPath(), "g5-digest-" + id);

        string out1 = Path.Combine(dir, "out1");
        string out2 = Path.Combine(dir, "out2");
        string out3 = Path.Combine(dir, "out3");

        try
        {
            int Run(string outDir, int threads, bool withDigest, bool withHash)
            {
                var arguments = new List<string>
                {
                    "--g5", "run",
                    "--file", file,
                    "--conditions", conditions,
                    "--mode", "full",
                    "--fill", "fast",
                    "--threads", threads.ToString(CultureInfo.InvariantCulture),
                    "--out", outDir,
                    "--rules-hit",
                    "--prefix-redundancy"
                };

                if (withDigest)
                {
                    arguments.Add("--action-digest");
                    arguments.Add("--action-digest-limit");
                    arguments.Add("4");
                }

                if (withHash)
                {
                    arguments.Add("--action-hash");
                }

                bool handled = G5Probe.TryRun(arguments.ToArray(), out int exitCode);

                Assert.True(handled, "统计开关应由 G5Probe 处理");

                return exitCode;
            }

            Assert.Equal(0, Run(out1, 1, withDigest: true, withHash: true),
                "4 条 R174 失败集在 R182 下应 0 失败");
            Assert.Equal(0, Run(out2, 4, withDigest: true, withHash: true),
                "同一输入换线程数仍应 0 失败");
            Assert.Equal(0, Run(out3, 3, withDigest: false, withHash: true),
                "只开 --action-hash 也应正常完成");

            byte[] first = File.ReadAllBytes(Path.Combine(out1, "actions.bin"));
            byte[] second = File.ReadAllBytes(Path.Combine(out2, "actions.bin"));

            Assert.True(first.SequenceEqual(second), "动作摘要必须与线程数 / 运行次数无关");

            Assert.Equal(32 + 4 * 16, first.Length, "header 32 字节 + 4 条 × 16 字节");

            Assert.Equal(
                "SZ2ACT01",
                Encoding.ASCII.GetString(first, 0, 8),
                "actions.bin 使用自描述头");

            Assert.Equal(1, BitConverter.ToInt32(first, 8), "版本");
            Assert.Equal(5, BitConverter.ToInt32(first, 12), "5 层");
            Assert.Equal(4, BitConverter.ToInt32(first, 16), "4 象限");
            Assert.Equal(4L, BitConverter.ToInt64(first, 20), "header count = 实际条数");
            Assert.Equal(16, BitConverter.ToInt32(first, 28), "保留字段 = 每条记录字节数");

            // actions.hash：输入顺序流式 FNV-1a 64；线程数不同 / 只开 hash 都必须一致。
            string hash1 = Path.Combine(out1, "actions.hash");
            string hash2 = Path.Combine(out2, "actions.hash");
            string hash3 = Path.Combine(out3, "actions.hash");

            byte[] hashBytes1 = File.ReadAllBytes(hash1);

            Assert.True(
                hashBytes1.SequenceEqual(File.ReadAllBytes(hash2)),
                "actions.hash 必须与线程数无关");

            Assert.True(
                hashBytes1.SequenceEqual(File.ReadAllBytes(hash3)),
                "actions.hash 不应受 --action-digest 是否开启影响");

            string[] hashLines = File.ReadAllLines(hash1);

            Assert.Equal(3, hashLines.Length, "actions.hash 固定三行：count / hash / seed");
            Assert.Equal("count 4", hashLines[0], "count = 实际条数");
            Assert.Equal("seed  0xCBF29CE484222325", hashLines[2], "固定 seed 必须写出来");

            Assert.True(
                hashLines[1].StartsWith("hash  0x", StringComparison.Ordinal),
                "hash 行应为 16 进制：" + hashLines[1]);

            ulong reported = ulong.Parse(
                hashLines[1]["hash  0x".Length..],
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture);

            Assert.Equal(
                ActionHashOfBin(first),
                reported,
                "actions.hash 必须等于按记录顺序重算的 FNV-1a 64");

            string[] rules = File.ReadAllLines(Path.Combine(out1, "rules-hit.tsv"));

            Assert.Equal(
                "table\torder\tgroup\tevaluated\thit\tcovered\teval_mirror\thit_mirror",
                rules[0],
                "rules-hit.tsv 表头固定（含镜像两列）");

            bool anyEvaluated = false;

            foreach (string line in rules.Skip(1))
            {
                string[] columns = line.Split('\t');

                Assert.Equal(8, columns.Length, "rules-hit.tsv 每行 8 列：" + line);

                long evaluated = long.Parse(columns[3], CultureInfo.InvariantCulture);
                long hit = long.Parse(columns[4], CultureInfo.InvariantCulture);
                long covered = long.Parse(columns[5], CultureInfo.InvariantCulture);
                long evalMirror = long.Parse(columns[6], CultureInfo.InvariantCulture);
                long hitMirror = long.Parse(columns[7], CultureInfo.InvariantCulture);

                Assert.True(
                    evaluated >= hit && hit >= covered,
                    "三计数应自洽（evaluated ≥ hit ≥ covered）：" + line);

                Assert.True(
                    evalMirror <= evaluated && hitMirror <= hit && hitMirror <= evalMirror,
                    "镜像计数应不超过合计（eval_mirror ≤ evaluated，" +
                    "hit_mirror ≤ hit，hit_mirror ≤ eval_mirror）：" + line);

                // 这一轮没开 --mirror-check ⇒ 镜像列必须全 0。
                Assert.Equal(0L, evalMirror, "未开 --mirror-check 时 eval_mirror 应为 0：" + line);
                Assert.Equal(0L, hitMirror, "未开 --mirror-check 时 hit_mirror 应为 0：" + line);

                anyEvaluated |= evaluated > 0;
            }

            Assert.True(anyEvaluated, "这 4 条图形应至少查过一张层表（evaluated > 0）");
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    /// <summary>
    /// <c>--action-digest-limit</c>：超过上限就停止写，header count 只记实际写入条数
    /// （防止旧版 2.5 亿 × 16 字节把磁盘写满）。
    /// </summary>
    public static void ActionDigestStopsAtConfiguredLimit()
    {
        string root = FindRepoRoot();

        string file = Path.Combine(root, "artifacts", "g5", "failures", "R174full.bin");
        string conditions = Path.Combine(root, "artifacts", "g5", "R182", "conditions.json");

        Assert.True(File.Exists(file), "缺少测试数据：" + file);
        Assert.True(File.Exists(conditions), "缺少条件表：" + conditions);

        string dir = Path.Combine(
            Path.GetTempPath(),
            "g5-digest-limit-" + Guid.NewGuid().ToString("N"));

        try
        {
            bool handled = G5Probe.TryRun(
                new[]
                {
                    "--g5", "run",
                    "--file", file,
                    "--conditions", conditions,
                    "--mode", "full",
                    "--fill", "fast",
                    "--out", dir,
                    "--action-digest",
                    "--action-digest-limit", "2"
                },
                out int exitCode);

            Assert.True(handled, "--action-digest 应由 G5Probe 处理");
            Assert.Equal(0, exitCode, "4 条 R174 样本在 R182 下应 0 失败");

            byte[] bin = File.ReadAllBytes(Path.Combine(dir, "actions.bin"));

            Assert.Equal(
                32 + 2 * 16,
                bin.Length,
                "超过 --action-digest-limit 2 后不再写：header + 2 条记录");

            Assert.Equal(2L, BitConverter.ToInt64(bin, 20), "header count = 实际写入条数 2");
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    /// <summary>按 actions.bin 的记录顺序重算 FNV-1a 64（跳过 32 字节头）。</summary>
    private static ulong ActionHashOfBin(byte[] bin)
    {
        ulong hash = 14695981039346656037UL;

        for (int offset = 32; offset + 16 <= bin.Length; offset += 16)
        {
            for (int index = 0; index < 16; index++)
            {
                hash ^= bin[offset + index];
                hash *= 1099511628211UL;
            }
        }

        return hash;
    }

    /// <summary>
    /// 前缀冗余：一条非 continue 规则有两个顶层谓词——一个恒真、一个恒假。
    /// 删掉恒真的那个不影响命中（would_change = 0）；删掉恒假的那个会让规则改命中
    /// （would_change &gt; 0）。同时 evaluated 与 rules-hit 同口径。
    /// </summary>
    public static void PrefixRedundancyFindsAlwaysTruePredicate()
    {
        G5ConditionSet set = G5ConditionSet.Parse("""
{
  "name": "PR",
  "iteration": {
    "I2": {
      "layers": {
        "L4": {
          "rules": [
            {
              "order": 1,
              "group": "P",
              "key": {},
              "predicates": [
                { "at": "L4:q0", "value": "crystal" },
                { "at": "L4:q1", "value": "crystal" }
              ],
              "action": "strip:0001"
            }
          ]
        }
      }
    }
  }
}
""");

        // L4q0 是晶体（谓词 0 恒真）、L4q1 是普通块（谓词 1 恒假）。
        ShapeDocument shape = FromTopDown(
            "cT..",
            "P...",
            "PP..",
            "PTT.",
            "P.PP");

        var stats = new G5RuleStats(collectPrefix: true);

        G5Evaluator.Shared.Solve(shape, set, ruleStats: stats);

        Assert.Equal(1, stats.Evaluated("L4", 1), "L4 表第 1 条应被求值 1 次");
        Assert.Equal(0, stats.Hit("L4", 1), "谓词 1 恒假 ⇒ 这条规则不应命中");
        Assert.Equal(
            0,
            stats.PrefixWouldChange("L4", 1, 0),
            "谓词 0 恒真：删掉它，谓词 1 仍假 ⇒ 行为不变（冗余）");

        Assert.Equal(
            1,
            stats.PrefixWouldChange("L4", 1, 1),
            "谓词 1 恒假：删掉它，谓词 0 成立 ⇒ 会改命中（必须保留）");
    }

    /// <summary>
    /// 镜像统计：已知反例 key <c>0x2B0505A515</c>（原图 AcHit、镜像 Failed），
    /// R182 的 L4#13（C07）只在镜像上命中。验证：
    /// <list type="bullet">
    /// <item><c>eval_mirror &gt; 0</c>、<c>hit_mirror &gt; 0</c>；</item>
    /// <item>原图部分命中为 0 ⇒ 合计 <c>hit</c> 等于 <c>hit_mirror</c>（这正是
    /// 「hit=0 且 hit_mirror&gt;0」会误删的规则）；</item>
    /// <item>prefix 表头带 <c>would_change_mirror</c> / <c>eval_mirror</c>。</item>
    /// </list>
    /// </summary>
    public static void RulesHitCountsMirrorOnlyRule()
    {
        string root = FindRepoRoot();
        string conditions = Path.Combine(root, "artifacts", "g5", "R182", "conditions.json");

        Assert.True(File.Exists(conditions), "缺少条件表：" + conditions);

        string dir = Path.Combine(
            Path.GetTempPath(),
            "g5-mirror-stats-" + Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(dir);

        string file = Path.Combine(dir, "shape.bin");

        using (var writer = new ShapeSetBinWriter(
                   file,
                   new ShapeConfig(5, 4),
                   ShapeSetFlags.Sorted | ShapeSetFlags.Unique))
        {
            writer.Write(0x2B0505A515UL);
        }

        try
        {
            bool handled = G5Probe.TryRun(
                new[]
                {
                    "--g5", "run",
                    "--file", file,
                    "--conditions", conditions,
                    "--mode", "full",
                    "--fill", "fast",
                    "--threads", "1",
                    "--out", Path.Combine(dir, "out"),
                    "--mirror-check",
                    "--rules-hit",
                    "--prefix-redundancy"
                },
                out int exitCode);

            Assert.True(handled, "镜像统计应由 G5Probe 处理");
            Assert.Equal(0, exitCode, "原图 AcHit ⇒ 探针退出码 0（镜像失败单独记在 failMirror）");

            string outDir = Path.Combine(dir, "out");

            string[] rules = File.ReadAllLines(Path.Combine(outDir, "rules-hit.tsv"));

            string? row = rules.FirstOrDefault(
                line => line.StartsWith("L4\t13\t", StringComparison.Ordinal));

            Assert.True(row is not null, "rules-hit.tsv 应有 L4 order 13 这一行");

            string[] columns = row!.Split('\t');

            Assert.Equal(8, columns.Length, "rules-hit.tsv 每行 8 列：" + row);

            long evaluated = long.Parse(columns[3], CultureInfo.InvariantCulture);
            long hit = long.Parse(columns[4], CultureInfo.InvariantCulture);
            long evalMirror = long.Parse(columns[6], CultureInfo.InvariantCulture);
            long hitMirror = long.Parse(columns[7], CultureInfo.InvariantCulture);

            Assert.True(evalMirror > 0, "L4#13 的 eval_mirror 应 > 0：" + row);
            Assert.True(hitMirror > 0, "L4#13 应只在镜像上命中：" + row);
            Assert.Equal(hitMirror, hit, "原图不命中 ⇒ 合计 hit = hit_mirror：" + row);
            Assert.True(evaluated >= evalMirror, "合计 evaluated 应 ≥ eval_mirror：" + row);

            string[] prefix = File.ReadAllLines(
                Path.Combine(outDir, "prefix-redundancy.tsv"));

            Assert.Equal(
                "table\torder\tgroup\tpred_index\tpred_text\twould_change\tevaluated" +
                "\twould_change_mirror\teval_mirror",
                prefix[0],
                "prefix-redundancy.tsv 表头固定（含镜像两列）");

            bool anyMirrorEval = false;

            foreach (string line in prefix.Skip(1))
            {
                string[] parts = line.Split('\t');

                Assert.Equal(9, parts.Length, "prefix-redundancy.tsv 每行 9 列：" + line);

                if (parts[0] == "L4" && parts[1] == "13" &&
                    long.Parse(parts[8], CultureInfo.InvariantCulture) > 0)
                {
                    anyMirrorEval = true;
                }
            }

            Assert.True(anyMirrorEval, "L4#13 的谓词应有 eval_mirror > 0");
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    #endregion

    #region 列条件表（G5ColumnTable）

    /// <summary>
    /// 列表解析：旧写法（一行一列 <c>column</c>）与新写法（<c>columns</c> + <c>mirror</c>）都能载入；
    /// 折叠行展开成 q1 / q3 两列，strip 落在本行层那一格。
    /// </summary>
    public static void ColumnTableParsesBothFormats()
    {
        G5ColumnTableSet table = G5ColumnTableSet.Parse("""
{
  "schema": "g5-column-table/1",
  "name": "T",
  "layer": "L4",
  "tables": {
    "q2": {
      "columns": ["q2"],
      "rules": [
        { "id": "q2.L4.2", "source": "L4#2/q2", "ruleId": "L4#2",
          "branch": { "index": 1, "count": 1 }, "column": "q2",
          "layer": "L4", "order": 2, "continue": true,
          "key": { "types": { "self": ".****" }, "enable": { "self": "1" } },
          "conditions": [], "strip": "1....", "group": "C00" }
      ]
    },
    "q13": {
      "columns": ["q1", "q3"],
      "rules": [
        { "id": "q1.L4.10", "source": "L4#10/q1", "ruleId": "L4#10",
          "branch": { "index": 1, "count": 2 }, "column": "q1",
          "columns": ["q1", "q3"], "mirror": "role-swap",
          "layer": "L4", "order": 10, "continue": false,
          "key": { "types": { "self": "T****" }, "enable": { "self": "1" } },
          "conditions": [
            { "at": { "layer": "L", "role": "self" }, "flag": "diagRight", "value": true }
          ],
          "strip": "1....", "group": "C01a" },
        { "id": "q3.L4.20", "source": "L4#20/q3", "ruleId": "L4#20",
          "branch": { "index": 1, "count": 1 }, "column": "q3",
          "layer": "L4", "order": 20, "continue": false,
          "key": { "types": { "self": ".****" }, "enable": { "self": "*" } },
          "conditions": [], "strip": "1...." }
      ]
    }
  }
}
""");

        Assert.Equal(3, table.Rules.Count, "折叠规则 3 条（q2 1 + q13 2）");
        Assert.Equal(4, table.RowCount, "展开行 4 行（q2 1 + 折叠 2 + q3 1）");

        G5ColumnRule folded = table.Rules.First(rule => rule.Id == "q1.L4.10");

        Assert.Equal(2, folded.Columns.Count, "折叠行作用于两列");
        Assert.Equal("q1+q3", folded.ColumnText);
        Assert.Equal(G5ColumnMirror.RoleSwap, folded.Mirror);
        Assert.Equal("1....", folded.Strip, "strip 是五格窗口");
        Assert.True(folded.StripBit, "strip 在本行层（L4）置位");
        Assert.Equal(0b1010, folded.MaskUnion, "折叠行在两列上的掩码并集 = q1|q3");

        // 旧写法：只有 column，没有 columns / mirror。
        G5ColumnRule legacy = table.Rules.First(rule => rule.Id == "q3.L4.20");
        Assert.Equal(1, legacy.Columns.Count);
        Assert.Equal(G5ColumnMirror.None, legacy.Mirror);

        // 没有 strip 置位的规则不贡献掩码。
        G5ColumnTableSet noStrip = G5ColumnTableSet.Parse("""
{
  "schema": "g5-column-table/1",
  "tables": {
    "q13": { "columns": ["q1"], "rules": [
      { "id": "q1.L4.1", "source": "L4#1/q1", "ruleId": "L4#1",
        "column": "q1", "layer": "L4", "order": 1, "continue": false,
        "key": { "types": {} }, "conditions": [], "strip": "....." } ] }
  }
}
""");

        Assert.False(noStrip.Rules[0].StripBit, "strip 没有置位 ⇒ 不拆");
        Assert.Equal(0, noStrip.Rules[0].MaskUnion);
    }

    /// <summary>
    /// 同生共死：同一 order 组要么整组生效、要么整组不生效；
    /// role-swap 折叠行的两列检查同一条绝对断言（q1 列），flag-swap 才是真正的镜像列。
    /// </summary>
    public static void ColumnGroupTakesEffectTogether()
    {
        // L4 的 q0、q1 是晶体（q0 有晶体 ⇒ canonical 旋转 0），q3 是空的；下层给足 5 层。
        ShapeDocument shape = FromTopDown("cc..", "PPPP", "PPPP", "PPPP", "PPPP");

        // role-swap：q3 视图把 self 换成 opposite（→ q1），两列都看 q1 ⇒ 两列一起拆。
        G5ColumnTableSet roleSwap = ColumnTableOf("role-swap");
        G5ColumnTableSet flagSwap = ColumnTableOf("flag-swap");

        var canonical = G5Normalize.ToCanonical(shape, out _);
        G5Precompute pre = G5Precompute.Compute(canonical);
        var hybrid = new G5Hybrid(canonical.LayerCount, 4);
        var enable = new bool[] { true, true, true, true };

        var context = new G5EvalContext(canonical, pre, 4, enable, hybrid);

        // role-swap：q1 视图看 q1（晶体 ✓），q3 视图的 self 换成 opposite（→ q1，晶体 ✓）⇒ 两列。
        Assert.Equal(0b1010, roleSwap.EvaluateMask(4, context));

        // flag-swap：q3 视图看 q3（空 ✗）⇒ 组内不成立 ⇒ 整组不生效（同生共死）。
        Assert.Equal(0, flagSwap.EvaluateMask(4, context));

        Console.WriteLine(
            "  列组同生共死：role-swap 两列一起拆；flag-swap 缺一列则整组不拆");
    }

    /// <summary>
    /// 折叠表（v2-fold 95 行，role-swap）与展开表（v2-draft-r184 110 行，一行一列）
    /// 在同一批真实图形上逐层掩码完全相同。
    /// </summary>
    public static void ColumnFoldMatchesExpandedOnSample()
    {
        string root = FindRepoRoot();
        string foldedPath = Path.Combine(root, "artifacts", "g5", "v2-fold", "conditions-v2-draft.json");
        string expandedPath = Path.Combine(
            root, "artifacts", "g5", "v2-draft-r184", "conditions-v2-draft.json");
        string shapesPath = Path.Combine(root, "artifacts", "g5", "failures", "R101.bin");

        if (!File.Exists(foldedPath) || !File.Exists(expandedPath) || !File.Exists(shapesPath))
        {
            Console.WriteLine("  （跳过：缺少 v2-fold / v2-draft-r184 / R101.bin）");
            return;
        }

        G5ColumnTableSet folded = G5ColumnTableSet.Load(foldedPath);
        G5ColumnTableSet expanded = G5ColumnTableSet.Load(expandedPath);

        Assert.Equal(160, folded.Rules.Count, "折叠表：q13 95 行 + q2 65 行 = 160");
        Assert.Equal(175, folded.RowCount, "折叠表展开后 175 行");
        Assert.True(expanded.Rules.Count > folded.Rules.Count, "展开表规则更多");

        var config = new ShapeConfig(5, 4);

        int shapesChecked = 0;
        int layersChecked = 0;
        int nonZeroMasks = 0;

        using var reader = new ShapeSetBinReader(shapesPath);

        foreach (ulong value in reader.ReadAll().Take(2000))
        {
            ShapeDocument document = ShapeBridge.ToDocument(value, config);
            ShapeDocument canonical = G5Normalize.ToCanonical(document, out _);

            int[] foldedMasks = ColumnMasks(folded, canonical);
            int[] expandedMasks = ColumnMasks(expanded, canonical);

            for (int layer = 0; layer < foldedMasks.Length; layer++)
            {
                layersChecked++;

                if (foldedMasks[layer] != 0)
                {
                    nonZeroMasks++;
                }

                if (foldedMasks[layer] != expandedMasks[layer])
                {
                    Assert.Equal(
                        expandedMasks[layer],
                        foldedMasks[layer]);
                }
            }

            shapesChecked++;
        }

        Assert.Equal(2000, shapesChecked, "应跑满 2000 条样本");
        Assert.True(nonZeroMasks > 0, "样本必须真的拆过块（否则比对是空转）");

        Console.WriteLine(
            $"  折叠 vs 展开：{shapesChecked:N0} 条图形 / {layersChecked:N0} 个层决策，" +
            $"其中真的拆 {nonZeroMasks:N0} 次；0 差异");
    }

    /// <summary>
    /// 行为摘要不含规则位置 / 层号：只改命中位置、层、尝试次数、说明文本，摘要不变；
    /// 改每层拆掉的掩码 / 失败阶段，摘要必变。
    /// </summary>
    public static void BehaviorDigestIgnoresRulePositions()
    {
        var observation = new G5ActionObservation();

        observation.Reset();
        observation.RecordStrip(4, 0b0110);
        observation.RecordStrip(3, 0b0110);

        var left = new G5Verdict(
            G5Outcome.AcHit,
            G5Iteration.I2,
            3,
            2,
            10,
            4,
            "命中 L2 第 3 条",
            null,
            null,
            null,
            null);

        var right = new G5Verdict(
            G5Outcome.AcHit,
            G5Iteration.I2,
            17,
            4,
            99,
            9,
            "命中 L4 第 17 条",
            null,
            null,
            null,
            null);

        Assert.Equal(
            G5Probe.ComputeBehaviorDigest(left, observation),
            G5Probe.ComputeBehaviorDigest(right, observation));

        // 换一层拆的掩码 ⇒ 行为变了。
        var otherMasks = new G5ActionObservation();
        otherMasks.Reset();
        otherMasks.RecordStrip(4, 0b0110);
        otherMasks.RecordStrip(3, 0b0010);

        Assert.NotEqual(
            G5Probe.ComputeBehaviorDigest(left, observation),
            G5Probe.ComputeBehaviorDigest(left, otherMasks));

        // 失败阶段变 ⇒ 行为变了；只换失败层（层号不算行为）⇒ 摘要不变。
        var failureA = new G5FailurePoint(
            G5Iteration.I2, "ac-miss", 2, "L2", "k", "-", "C00", "-", 5, 10, "n");
        var failureB = new G5FailurePoint(
            G5Iteration.I2, "ac-miss", 4, "L4", "k", "-", "C00", "-", 5, 10, "n");
        var failureC = new G5FailurePoint(
            G5Iteration.I2, "no-strip", 2, "L2", "k", "-", "default", "-", 0, 10, "n");

        var failedA = new G5Verdict(
            G5Outcome.Failed, null, 0, -1, 10, 4, "失败", null, null, failureA, null);
        var failedB = new G5Verdict(
            G5Outcome.Failed, null, 0, -1, 10, 4, "失败", null, null, failureB, null);
        var failedC = new G5Verdict(
            G5Outcome.Failed, null, 0, -1, 10, 4, "失败", null, null, failureC, null);

        var empty = new G5ActionObservation();
        empty.Reset();

        Assert.Equal(
            G5Probe.ComputeBehaviorDigest(failedA, empty),
            G5Probe.ComputeBehaviorDigest(failedB, empty));
        Assert.NotEqual(
            G5Probe.ComputeBehaviorDigest(failedA, empty),
            G5Probe.ComputeBehaviorDigest(failedC, empty));
    }

    /// <summary>造一张只有 L4 一条折叠规则的列条件表（测试 role-swap / flag-swap 的区别用）。</summary>
    private static G5ColumnTableSet ColumnTableOf(string mirror)
    {
        return G5ColumnTableSet.Parse($$"""
{
  "schema": "g5-column-table/1",
  "name": "T",
  "tables": {
    "q13": { "columns": ["q1", "q3"], "rules": [
      { "id": "q1.L4.1", "source": "L4#1/q1", "ruleId": "L4#1",
        "branch": { "index": 1, "count": 2 }, "column": "q1",
        "columns": ["q1", "q3"], "mirror": "{{mirror}}",
        "layer": "L4", "order": 1, "continue": false,
        "key": { "types": { "self": "c****" }, "enable": { "self": "*" } },
        "conditions": [], "strip": "1...." } ] }
  }
}
""");
    }

    /// <summary>
    /// 复刻 I2 的 driver（层初始化 + enable 链 + enable-zero 剪枝），返回<b>逐层</b>掩码。
    /// 支撑定向重算 / denyRules 与两张表无关，这里省略（A/B 对比仍是同口径）。
    /// </summary>
    private static int[] ColumnMasks(G5ColumnTableSet table, ShapeDocument canonical)
    {
        G5Precompute pre = G5Precompute.Compute(canonical);

        var hybrid = new G5Hybrid(canonical.LayerCount, canonical.PartCount);

        foreach ((int layer, int part) in pre.Hybrid.Cells())
        {
            hybrid.Add(layer, part);
        }

        var enable = new bool[] { true, true, true, true };
        var masks = new int[canonical.LayerCount];

        for (int layer = pre.SwapOnlyTop; layer >= 0; layer--)
        {
            if (canonical.IsLayerEmpty(layer))
            {
                continue;
            }

            if (!enable[1] && !enable[2] && !enable[3])
            {
                break;
            }

            var context = new G5EvalContext(canonical, pre, layer, enable, hybrid);
            int mask = table.EvaluateMask(layer, context);

            masks[layer] = mask;

            for (int quadrant = 0; quadrant < 4; quadrant++)
            {
                if ((mask & (1 << quadrant)) != 0 &&
                    canonical[layer, quadrant].Type != CellType.Empty)
                {
                    hybrid.Add(layer, quadrant);
                }

                enable[quadrant] &= (mask & (1 << quadrant)) != 0;
            }
        }

        return masks;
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

    /// <summary>造一张测试条件表：I0 / I1 是固定判据，I2 的层表由参数给出。</summary>
    private static G5ConditionSet Set(string i2Layers, string predicates = "{}")
    {
        string json = $$"""
{
  "name": "T",
  "predicates": {{predicates}},
  "iteration": {
    "I0": {},
    "I1": {},
    "I2": { "layers": { {{i2Layers}} } }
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
