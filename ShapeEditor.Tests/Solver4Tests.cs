using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Tests;

/// <summary>
/// Solver4（理论 II §4）单元测试。
///
/// 覆盖：规则 A 否定、K 类否定、尾针上界、见证图形、真实物理回放、
/// 回放不可被伪造的明细糊弄、4q1l 全枚举。
/// </summary>
internal static class Solver4Tests
{
    private static ShapeDocument FromTopDown(
        int layers,
        params string[] rows)
    {
        var document = new ShapeDocument(layers, 4);

        for (int index = 0; index < rows.Length; index++)
        {
            int layer = layers - 1 - index;

            for (int part = 0; part < 4; part++)
            {
                document[layer, part] = rows[index][part] switch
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

    /// <summary>理论 II §2.2 的 4q4l 见证：跨半针撑门拱。</summary>
    public static void GateArchWitnessSolvesAndReplays()
    {
        ShapeDocument target = FromTopDown(
            4,
            "TTTT",
            "TcT.",
            "cT.T",
            "PPPP");

        Solver4Verdict verdict = Solver4.Solve(target);

        Assert.Equal(Solver4Outcome.Solved, verdict.Outcome, verdict.Reason);
        Assert.True(verdict.Recipe is not null, "没有配方");
        Assert.Equal(RecipeKind.Solver4Swap, verdict.Recipe!.Kind);
        Assert.True(
            Replay.Verify(verdict.Recipe, target, out IReadOnlyList<string> errors),
            "回放失败：" + string.Join("；", errors));

        // 交换起点的明细必须是「两个半边 + 各自的脚手架」。
        Solver4SwapDetails details = verdict.Recipe.Solver4Swap!;

        Assert.Equal(2, verdict.Recipe.Inputs.Count);
        Assert.True(details.LeftStart.LayerCount == target.LayerCount);
    }

    /// <summary>规则 A 的列内铁律是硬否定：悬空晶体直接不可制作。</summary>
    public static void RuleARejectsFloatingCrystal()
    {
        // z1 的晶体正下方为空，且下方没有任何普通格。
        ShapeDocument target = FromTopDown(
            2,
            ".c..",
            "....");

        Solver4Verdict verdict = Solver4.Solve(target);

        Assert.Equal(Solver4Outcome.Unsolvable, verdict.Outcome, verdict.Reason);
        Assert.Equal(Solver4Stage.RuleA, verdict.FailStage);
    }

    /// <summary>K 类否定：z0 有料，但另一个粘连组悬空。</summary>
    public static void SupportClassRejectsHoveringGroup()
    {
        ShapeDocument target = FromTopDown(
            2,
            "..T.",
            "T...");

        Assert.False(Solver4.InSupportClass(target), "不应属于 K 类");

        Solver4Verdict verdict = Solver4.Solve(target);

        Assert.Equal(Solver4Outcome.Unsolvable, verdict.Outcome, verdict.Reason);
        Assert.Equal(Solver4Stage.Support, verdict.FailStage);
    }

    /// <summary>K 类肯定：满柱接地。</summary>
    public static void SupportClassAcceptsGroundedBlock()
    {
        ShapeDocument target = FromTopDown(
            4,
            "TTTT",
            "TTTT",
            "TTTT",
            "TTTT");

        Assert.True(Solver4.InSupportClass(target), "满柱应属于 K 类");
        Assert.True(Solver4.Solve(target).IsSolved);
    }

    /// <summary>尾针上界与理论 II §4 的 pin_bound 公式一致。</summary>
    public static void PinBoundMatchesTheory()
    {
        // 4 层：H = 4 ⇒ 再 min 1。
        ShapeDocument four = FromTopDown(
            4,
            "....",
            "c...",
            "T...",
            "....");

        Assert.Equal(1, Solver4.PinBound(four));

        // 5 层且 z4 含保留晶 ⇒ 至多 2。
        ShapeDocument fiveReserved = FromTopDown(
            5,
            "c...",
            "T...",
            "T...",
            "....",
            "....");

        Assert.Equal(2, Solver4.PinBound(fiveReserved));

        // 5 层但没有 z4 晶体 ⇒ 至多 1。
        ShapeDocument five = FromTopDown(
            5,
            "T...",
            "c...",
            "T...",
            "....",
            "....");

        Assert.Equal(1, Solver4.PinBound(five));

        // 无晶体 ⇒ 0。
        Assert.Equal(
            0,
            Solver4.PinBound(FromTopDown(3, "T...", "T...", "....")));
    }

    /// <summary>
    /// 回放不是走过场：把明细里的废料换掉，必须报错。
    /// （保证 VerifySwap 真的重算了物理，而不是相信记录。）
    /// </summary>
    public static void ReplayRejectsTamperedDetails()
    {
        ShapeDocument target = FromTopDown(
            2,
            "TT..",
            "TT..");

        Solver4Verdict verdict = Solver4.Solve(target);

        Assert.True(verdict.IsSolved, verdict.Reason);

        Solver4SwapDetails details = verdict.Recipe!.Solver4Swap!;

        var tampered = details with
        {
            LeftHalf = FromTopDown(2, "T...", "T...")
        };

        var errors = new List<string>();

        Solver4Replay.VerifySwap(tampered, target, errors);

        Assert.True(errors.Count > 0, "篡改之后回放仍然通过，说明回放没有真算物理");
    }

    /// <summary>4q1l 全枚举：256 个组合全部可制作且回放通过。</summary>
    public static void OneLayerEnumerationAllSolvable()
    {
        var config = new ShapeConfig(1, 4);

        int solved = 0;

        for (ulong value = 0; value < 256; value++)
        {
            ShapeDocument document = ShapeBridge.ToDocument(value, config);

            Solver4Verdict verdict = Solver4.Solve(document);

            if (!verdict.IsSolved)
            {
                throw new InvalidOperationException(
                    $"4q1l 组合 {value:X2} 判 {verdict.Outcome}：" + verdict.Reason);
            }

            if (!Replay.Verify(verdict.Recipe!, document, out IReadOnlyList<string> errors))
            {
                throw new InvalidOperationException(
                    $"4q1l 组合 {value:X2} 回放失败：" + string.Join("；", errors));
            }

            solved++;
        }

        Assert.Equal(256, solved);
    }

    /// <summary>4q2l 抽样（步长 16，4096 条）：判定 + 回放全部通过。</summary>
    public static void TwoLayerSampleAlwaysReplays()
    {
        var config = new ShapeConfig(2, 4);

        long solved = 0;
        long unsolvable = 0;

        for (ulong value = 0; value < 1UL << 16; value += 16)
        {
            ShapeDocument document = ShapeBridge.ToDocument(value, config);

            Solver4Verdict verdict = Solver4.Solve(document);

            switch (verdict.Outcome)
            {
                case Solver4Outcome.Solved:
                    solved++;

                    if (!Replay.Verify(
                            verdict.Recipe!,
                            document,
                            out IReadOnlyList<string> errors))
                    {
                        throw new InvalidOperationException(
                            $"4q2l 组合 {value:X4} 回放失败：" + string.Join("；", errors));
                    }

                    break;

                case Solver4Outcome.Unsolvable:
                    unsolvable++;
                    break;

                default:
                    throw new InvalidOperationException(
                        $"4q2l 组合 {value:X4} 出现非预期结论 {verdict.Outcome}");
            }
        }

        Assert.True(solved > 0 && unsolvable > 0, "抽样应同时出现两种结论");
    }

    /// <summary>非四象限不在 Solver4 的覆盖范围，必须如实报 Unsupported。</summary>
    public static void NonFourQuadrantsIsUnsupported()
    {
        var document = new ShapeDocument(4, 6);

        for (int part = 0; part < 6; part++)
        {
            document[0, part] = ShapeCell.Shape('C', 'u');
        }

        Solver4Verdict verdict = Solver4.Solve(document);

        Assert.Equal(Solver4Outcome.Unsupported, verdict.Outcome);
    }

    /// <summary>
    /// 轴 1 的最小交换起点（真实 Cut 只能切 (q0,q1)/(q2,q3)，必须先旋转）：
    /// 判定改为 Solved，回放逐格通过，并且配方里确实记了 <c>Rotation = 1</c>。
    /// </summary>
    public static void AxisOneMinimalStartSolvesAndReplays()
    {
        // 参考实现的 s1 非空、s0 为空 ⇒ 只能走轴 1。
        ShapeDocument target = FromShortCode("P---crP-:--CuCuP-:CuCucr--:P-------");

        Solver4Verdict verdict = Solver4.Solve(target);

        Assert.Equal(Solver4Outcome.Solved, verdict.Outcome, verdict.Reason);
        Assert.True(verdict.Recipe is not null, "没有配方");

        Assert.True(
            Replay.Verify(verdict.Recipe!, target, out IReadOnlyList<string> errors),
            "回放失败：" + string.Join("；", errors));

        Assert.True(
            HasSwapWithRotation(verdict.Recipe!, 1),
            "配方里没有 Rotation = 1 的交换起点（轴 1 没有被走到）");

        // 每个交换节点的 Rotation 都必须等于它的切向。
        CheckSwapRotationsMatchAxis(verdict.Recipe!);
    }

    /// <summary>
    /// 清单里仍被本实现判死的条目。
    ///
    /// <para>
    /// Phase 1 把 <c>inverse.pin_predecessors</c> 与
    /// <c>prefix_closure.stack_predecessors</c> 换成参考实现的完整版之后，
    /// 原先唯一的「底部针」缺口（<c>P-P-P-P-:----P-Cu:CuCu--Cu:crP-----</c>）
    /// 已经能走「Pin 一次 + 两次含针上料 Stack」解出，清单里不再有未解项。
    /// </para>
    /// </summary>
    private static readonly string[] KnownUnresolvedCodes = Array.Empty<string>();

    /// <summary>
    /// 已知误判清单（artifacts/solver4/codes-120.txt）：
    /// 除 <see cref="KnownUnresolvedCodes"/> 之外必须全部 Solved 且回放通过。
    /// 清单不存在时跳过（不污染无 artifacts 的环境）。
    /// </summary>
    public static void KnownMisjudgmentCodesAllSolve()
    {
        string path = Path.GetFullPath(
            Path.Combine(
                AppContext.BaseDirectory,
                "..", "..", "..", "..",
                "artifacts", "solver4", "codes-120.txt"));

        if (!File.Exists(path))
        {
            Console.WriteLine($"        （跳过：找不到 {path}）");
            return;
        }

        var codes = new List<string>();

        foreach (string line in File.ReadAllLines(path))
        {
            string trimmed = line.Trim();

            if (trimmed.Length > 0 && !trimmed.StartsWith('#'))
            {
                codes.Add(trimmed);
            }
        }

        Assert.True(codes.Count > 0, "清单为空");

        int solved = 0;
        var unresolved = new List<string>();

        foreach (string code in codes)
        {
            ShapeDocument document = FromShortCode(code);

            Solver4Verdict verdict = Solver4.Solve(document);

            if (!verdict.IsSolved)
            {
                if (!KnownUnresolvedCodes.Contains(code, StringComparer.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"{code} 判 {verdict.Outcome}/{verdict.FailStage}：" + verdict.Reason);
                }

                unresolved.Add(code);
                continue;
            }

            if (!Replay.Verify(verdict.Recipe!, document, out IReadOnlyList<string> errors))
            {
                throw new InvalidOperationException(
                    $"{code} 回放失败：" + string.Join("；", errors));
            }

            CheckSwapRotationsMatchAxis(verdict.Recipe!);

            solved++;
        }

        Assert.Equal(KnownUnresolvedCodes.Length, unresolved.Count);
        Assert.Equal(codes.Count - KnownUnresolvedCodes.Length, solved);

        Console.WriteLine(
            $"        （{solved}/{codes.Count} 可解；未解 {unresolved.Count} 条）");
    }

    /// <summary>
    /// 「底部针」见证（参考实现任务 3 的目标图形）：
    /// <c>P-P-P-P-:----P-Cu:CuCu--Cu:crP-----</c>。
    ///
    /// <para>
    /// 参考实现 48 步的尾部是「Pin 一次（z0 整层变针）→ 两次含针单层上料 Stack」。
    /// 这里断言：判定 Solved、rank = 1、Pin 产物正好是参考实现第 43 步的中间态
    /// <c>P-P-P-P-:------Cu:CuCu--Cu:cr------</c>，Pin 与目标之间恰好两次 Stack，
    /// 且整条配方真实物理回放逐格通过。
    /// </para>
    /// </summary>
    public static void BottomPinWitnessSolvesAndReplays()
    {
        ShapeDocument target = FromShortCode("P-P-P-P-:----P-Cu:CuCu--Cu:crP-----");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Solver4Verdict verdict = Solver4.Solve(target);
        watch.Stop();

        Console.WriteLine($"        （单例求解耗时 {watch.ElapsedMilliseconds} ms，含自检回放）");

        Assert.Equal(Solver4Outcome.Solved, verdict.Outcome, verdict.Reason);
        Assert.Equal(1, verdict.Rank);
        Assert.True(verdict.Recipe is not null, "没有配方");

        Assert.True(
            Replay.Verify(verdict.Recipe!, target, out IReadOnlyList<string> errors),
            "回放失败：" + string.Join("；", errors));

        Recipe? pin = FindFirst(verdict.Recipe!, RecipeKind.Pin);

        Assert.True(pin is not null, "配方里没有真实的 Pin 节点（尾部没有走顶针）");

        ShapeDocument intermediate = FromShortCode(
            "P-P-P-P-:------Cu:CuCu--Cu:cr------");

        Assert.True(
            ShapeOps.Same(pin!.Shape, intermediate),
            "Pin 产物不是参考实现第 43 步的中间态：" +
            Solver4Text.DescribeTopDown(pin.Shape));

        // Pin 节点本身必须真实可回放。
        Assert.True(
            ShapeOps.Same(
                ShapePhysics.Pin(pin.Inputs[0].Shape).Document,
                pin.Shape),
            "Pin 节点的输入经真实顶针得不到它的产物");

        // Pin 与目标之间：两次含针单层上料（参考步骤 44–47）。
        var abovePin = new List<Recipe>();
        Recipe cursor = verdict.Recipe!;

        while (cursor.Kind != RecipeKind.Pin && cursor.Inputs.Count > 0)
        {
            abovePin.Add(cursor);
            cursor = cursor.Inputs[0];
        }

        Assert.Equal(2, abovePin.Count(node => node.Kind == RecipeKind.Stack));
        Assert.Equal(0, abovePin.Count(node => node.Kind != RecipeKind.Stack));
    }

    /// <summary>
    /// <c>pin_predecessors</c> 的移植自洽性：每个候选都必须被真实
    /// <see cref="ShapePhysics.Pin"/> 送到指定中间态，且每一列都过列判定
    /// （<c>CornerBuilder.admissible</c>）。
    /// </summary>
    public static void PinPredecessorsEnumerateRealPinsOnly()
    {
        ShapeDocument pushed = FromShortCode(
            "P-P-P-P-:------Cu:CuCu--Cu:cr------");

        int count = 0;

        foreach (ShapeDocument source in Solver4Inverse.PinPredecessors(pushed, 4))
        {
            count++;

            Assert.True(
                ShapeOps.Same(ShapePhysics.Pin(source).Document, pushed),
                "顶针前态的物理结果不是指定中间态：" +
                Solver4Text.DescribeTopDown(source));

            for (int part = 0; part < source.PartCount; part++)
            {
                var column = new ShapeCell[source.LayerCount];

                for (int layer = 0; layer < source.LayerCount; layer++)
                {
                    column[layer] = source[layer, part];
                }

                Assert.True(
                    Solver4Inverse.Admissible(column),
                    $"第 {part + 1} 列不过 admissible：" +
                    Solver4Text.DescribeTopDown(source));
            }
        }

        Assert.True(count > 0, "顶针前态为空");
        Console.WriteLine($"        （顶针前态 {count} 个，全部经真实 Pin 复核）");
    }

    /// <summary>
    /// <c>stack_predecessors</c> 的「无锚追加闭包」必须包含参考实现的
    /// Pin 前态（第 43 步中间态），否则尾部永远走不到 Pin 那一支。
    /// </summary>
    public static void StackPredecessorsCoverBottomPinPrefix()
    {
        ShapeDocument target = FromShortCode(
            "P-P-P-P-:----P-Cu:CuCu--Cu:crP-----");

        ShapeDocument pushed = FromShortCode(
            "P-P-P-P-:------Cu:CuCu--Cu:cr------");

        int count = 0;
        bool found = false;

        foreach (ShapeDocument source in Solver4Inverse.StackPredecessors(target, 4))
        {
            count++;

            Assert.True(
                Solver4.InSupportClass(source),
                "堆叠前态不在含针稳态类 K：" + Solver4Text.DescribeTopDown(source));

            found |= ShapeOps.Same(source, pushed);
        }

        Assert.True(count > 0, "堆叠前态为空");
        Assert.True(
            found,
            "列前缀闭包漏掉了参考实现的 Pin 前态（43 步中间态）");

        Console.WriteLine($"        （堆叠前态 {count} 个，包含 43 步中间态）");
    }

    /// <summary>
    /// <c>column_admissible</c> 与既有的 <see cref="ShapeSignature.IsLegalColumn"/>
    /// 必须完全等价：穷举 4^5 = 1024 个材料组合逐一对照。
    /// </summary>
    public static void ColumnAdmissibleMatchesRuleA()
    {
        var document = new ShapeDocument(5, 4);

        for (int code = 0; code < 1024; code++)
        {
            var column = new ShapeCell[5];

            for (int layer = 0; layer < 5; layer++)
            {
                int material = (code >> (2 * layer)) & 3;

                column[layer] = material switch
                {
                    0 => ShapeCell.Empty(),
                    1 => ShapeCell.Shape('C', 'u'),
                    2 => ShapeCell.Pin(),
                    _ => ShapeCell.Crystal('r')
                };

                document[layer, 0] = column[layer];
            }

            bool expected = ShapeSignature.IsLegalColumn(document, 0);
            bool actual = Solver4Inverse.Admissible(column);

            if (expected != actual)
            {
                throw new InvalidOperationException(
                    $"材料码 {code:X3} 判定不一致：规则 A = {expected}，admissible = {actual}");
            }
        }
    }

    /// <summary>
    /// <c>pin_prefix_limits</c> / <c>pin_base_possible</c> 的参考实现分支：
    /// 地面针 = 5、地面晶体 = −1、z1 晶体 = −1、空列 = 3。
    /// </summary>
    public static void PinPrefixLimitsMatchReferenceCases()
    {
        var mixed = new ShapeDocument(5, 4);

        mixed[0, 0] = ShapeCell.Pin();
        mixed[0, 1] = ShapeCell.Crystal('r');
        mixed[1, 3] = ShapeCell.Crystal('r');

        Assert.True(
            Solver4Inverse.PinPrefixLimits(mixed).SequenceEqual(new[] { 5, -1, 3, -1 }),
            "pin_prefix_limits = " +
            string.Join(",", Solver4Inverse.PinPrefixLimits(mixed)));
        Assert.False(Solver4Inverse.PinBasePossible(mixed), "有 −1 列时不应判 base 可行");

        var groundedPins = new ShapeDocument(5, 4);

        for (int part = 0; part < 4; part++)
        {
            groundedPins[0, part] = ShapeCell.Pin();
        }

        Assert.True(
            Solver4Inverse.PinPrefixLimits(groundedPins).SequenceEqual(new[] { 5, 5, 5, 5 }),
            "地面全针时每列上界都应为 5");
        Assert.True(Solver4Inverse.PinBasePossible(groundedPins), "地面全针应判 base 可行");
    }

    /// <summary>
    /// 4q5l 的「必用两次尾针」见证（参考实现 <c>docs/4q5l.md</c> §3 给出的目标）：
    /// <c>--P-P---:--P-P---:--CuCu--:Cucr----:cr----Cu</c>。
    ///
    /// <para>参考原文：「最坏需两次尾针。第 4 层没有保留晶体时至多一次。
    /// 必用两次的目标是 <c>--P-P---:--P-P---:--CuCu--:Cucr----:cr----Cu</c>」。
    /// 它不是论文插图 <c>c...|NNNN|.c..|NNNN|PPPP</c>（那张图是示意图，
    /// 按图复刻会违反规则 A，见 tester 报告）—— 真正的紧确界见证是上面这条短代码。</para>
    ///
    /// <para>断言：<c>pin_bound = 2</c>、判定 Solved、<c>rank = 2</c>（尾部正好两次 Pin）、
    /// 整条配方真实物理回放逐格通过。</para>
    /// </summary>
    public static void TwoPinWitnessSolvesAndReplays()
    {
        ShapeDocument target = FromShortCode(
            "--P-P---:--P-P---:--CuCu--:Cucr----:cr----Cu");

        Assert.Equal(2, Solver4.PinBound(target), "4q5l 的 z4 保留晶见证 pin_bound 应为 2");

        Solver4Verdict verdict = Solver4.Solve(target);

        Assert.Equal(Solver4Outcome.Solved, verdict.Outcome, verdict.Reason);
        Assert.Equal(2, verdict.Rank);
        Assert.True(verdict.Recipe is not null, "没有配方");

        Assert.True(
            Replay.Verify(verdict.Recipe!, target, out IReadOnlyList<string> errors),
            "回放失败：" + string.Join("；", errors));

        Assert.Equal(2, CountKind(verdict.Recipe!, RecipeKind.Pin));
    }

    /// <summary>
    /// <c>pin_families</c> 的自洽性：每个族（前四层 + 顶层晶体掩码）的<b>每个成员</b>
    /// 经真实 <see cref="ShapePhysics.Pin"/> 都必须送回同一个中间态。
    ///
    /// <para>这正好是「族」的定义（族内一次顶针的输出相同），也是
    /// <c>_family_recipe</c> 能复用一次 Pin 核对的前提。</para>
    /// </summary>
    public static void PinFamiliesMembersShareOneRealPin()
    {
        ShapeDocument pushed = FromShortCode(
            "--P-P---:--P-P---:--CuCu--:Cucr----:cr----Cu");

        int families = 0;
        int members = 0;

        foreach (Solver4Inverse.PinFamily family in Solver4Inverse.PinFamilies(pushed, 5))
        {
            families++;

            int inFamily = 0;

            foreach (ShapeDocument member in family.Members(5, 4))
            {
                inFamily++;
                members++;

                Assert.True(
                    ShapeOps.Same(ShapePhysics.Pin(member).Document, pushed),
                    "族成员的顶针输出不是指定中间态：" +
                    Solver4Text.DescribeTopDown(member));

                for (int part = 0; part < member.PartCount; part++)
                {
                    var column = new ShapeCell[member.LayerCount];

                    for (int layer = 0; layer < member.LayerCount; layer++)
                    {
                        column[layer] = member[layer, part];
                    }

                    Assert.True(
                        Solver4Inverse.Admissible(column),
                        $"第 {part + 1} 列不过 admissible：" +
                        Solver4Text.DescribeTopDown(member));
                }
            }

            Assert.True(inFamily > 0, "出现了空族");
        }

        Assert.True(families > 0, "pin_families 没有产出任何族");
        Console.WriteLine($"        （{families} 个族，{members} 个成员，全部经真实 Pin 复核）");
    }

    /// <summary>
    /// <c>pin_image_matches</c>（<c>check_output=False</c> 的快判据）必须与
    /// <b>真实 Pin</b> 的结论一致：两者都是「这个族的前态能不能产出目标」。
    ///
    /// <para>用族自己给出的 <c>(lower, top_crystals)</c> 建代表性前态，
    /// 逐族比较「静止集合判据」与「真实 Pin 逐格相等」。</para>
    /// </summary>
    public static void PinImageMatchesAgreesWithRealPin()
    {
        ShapeDocument pushed = FromShortCode(
            "--P-P---:--P-P---:--CuCu--:Cucr----:cr----Cu");

        int compared = 0;

        foreach (Solver4Inverse.PinFamily family in Solver4Inverse.PinFamilies(pushed, 5))
        {
            var cells = new Dictionary<(int Layer, int Part), ShapeCell>();

            for (int layer = 0; layer < 4; layer++)
            {
                for (int part = 0; part < 4; part++)
                {
                    if (family.Lower[layer, part].Type != CellType.Empty)
                    {
                        cells[(layer, part)] = family.Lower[layer, part];
                    }
                }
            }

            for (int part = 0; part < 4; part++)
            {
                if ((family.TopCrystals & (1 << part)) != 0)
                {
                    cells[(4, part)] = ShapeCell.Crystal('r');
                }
            }

            var representative = new ShapeDocument(5, 4);

            foreach (((int layer, int part), ShapeCell cell) in cells)
            {
                representative[layer, part] = cell;
            }

            bool byPin = ShapeOps.Same(ShapePhysics.Pin(representative).Document, pushed);

            bool byImage = Solver4Inverse.PinImageMatches(
                family.Lower,
                family.TopCrystals,
                pushed,
                4,
                5);

            Assert.Equal(byPin, byImage, "pin_image_matches 与真实 Pin 结论不一致");

            compared++;
        }

        Assert.True(compared > 0, "没有可比较的族");
        Console.WriteLine($"        （{compared} 个族：静止集合判据与真实 Pin 一致）");
    }

    /// <summary>
    /// <c>cut_families</c> 的自洽性：族成员经<b>真实 <see cref="ShapePhysics.Cut"/></b>
    /// 切出来的西半边必须逐格等于目标。
    ///
    /// <para>每个族只取前 3 个成员（另一半的枚举空间是 4^10，逐个跑太慢）。
    /// 这是「切割逆像族覆盖真实前态」的正面证据。</para>
    /// </summary>
    public static void CutFamiliesRecoverTargetHalf()
    {
        ShapeDocument target = FromTopDown(
            5,
            "....",
            "....",
            "TT..",
            ".c..",
            "TT..");

        int families = 0;
        int checkedMembers = 0;

        foreach (Solver4Inverse.CutFamily family in Solver4Inverse.CutFamilies(target, 5))
        {
            families++;

            int taken = 0;

            foreach (ShapeDocument member in family.Members(5, 4))
            {
                ShapeDocument? west = ShapePhysics.Cut(member).West;

                Assert.True(
                    west is not null && ShapeOps.Same(west, target),
                    "切割逆像族的成员没有切回目标：" +
                    Solver4Text.DescribeTopDown(member) + " → " +
                    (west is null ? "null" : Solver4Text.DescribeTopDown(west)));

                checkedMembers++;

                if (++taken >= 3)
                {
                    break;
                }
            }
        }

        Assert.True(families > 0, "cut_families 没有产出任何族");
        Console.WriteLine($"        （{families} 个族，{checkedMembers} 个成员经真实 Cut 复核）");
    }

    /// <summary>
    /// <c>in_support_class(..., optional_top=True)</c> 的豁免范围：
    /// <b>只有最高层的普通格</b>允许不在可达集里；针与晶体不享受这条豁免。
    /// </summary>
    public static void OptionalTopOnlyRelaxesOrdinaryTopCells()
    {
        ShapeDocument ordinary = FromTopDown(5, "T...", "....", "....", "....", "T...");

        Assert.False(
            Solver4.InSupportClass(ordinary),
            "最高层普通格悬空时，严格 K 类不应接受");
        Assert.True(
            Solver4.InSupportClass(ordinary, grounded: false, optionalTop: true),
            "optional_top 应允许最高层普通格不在可达集");

        ShapeDocument crystal = FromTopDown(5, "c...", "....", "....", "....", "T...");

        Assert.False(
            Solver4.InSupportClass(crystal, grounded: false, optionalTop: true),
            "最高层晶体不享受 optional_top 豁免");

        ShapeDocument pin = FromTopDown(5, "P...", "....", "....", "....", "T...");

        Assert.False(
            Solver4.InSupportClass(pin, grounded: false, optionalTop: true),
            "针不享受 optional_top 豁免（浮空针本来就否定）");
    }

    /// <summary>
    /// <c>--stride</c>（bin 流式路径的跨文件均匀取样）必须按<b>全局文件行号</b>过滤：
    /// 只交出行号 <c>% stride == 0</c> 的记录，且分批读不会让行号漂移；
    /// <c>--limit</c> 统计的是实际送检条数。
    ///
    /// <para>回归背景：这个参数以前只被解析、从未参与取样（死参数）。</para>
    /// </summary>
    public static void StridedBatchesSelectEveryNthFileRow()
    {
        // 用「值 = 文件行号」构造三批（0–9 / 10–19 / 20–29）。
        var batches = new List<ulong[]>();

        for (int start = 0; start < 30; start += 10)
        {
            var batch = new ulong[10];

            for (int index = 0; index < 10; index++)
            {
                batch[index] = (ulong)(start + index);
            }

            batches.Add(batch);
        }

        List<ulong> Selected(int stride)
            => SelectedFrom(batches, stride);

        List<ulong> SelectedFrom(
            IEnumerable<ulong[]> source,
            int stride,
            long startRow = 0)
        {
            var values = new List<ulong>();

            foreach (ulong[] batch in Solver4Probe.StridedBatches(source, stride, startRow))
            {
                values.AddRange(batch);
            }

            return values;
        }

        // stride = 1：原样全给。
        Assert.True(
            Selected(1).SequenceEqual(Enumerable.Range(0, 30).Select(value => (ulong)value)),
            "stride = 1 时不应丢弃任何记录");

        // stride = 3：行号 0,3,…,27（跨批边界连续，不漂移）。
        Assert.True(
            Selected(3).SequenceEqual(
                Enumerable.Range(0, 10).Select(index => (ulong)(index * 3))),
            "stride = 3 应取 0,3,…,27，实际：" + string.Join(",", Selected(3)));

        // stride = 251：30 行里只剩行号 0（= --stride 251 --limit 1 的那一条）。
        Assert.True(
            Selected(251).SequenceEqual(new ulong[] { 0 }),
            "stride = 251 时只应留下行号 0");

        // 有 --skip 时行号从跳过位置继续（先 skip 再 stride）：
        // 跳过前 10 条后批次从值 10 开始，行号也从 10 计 ⇒ 10, 15, 20, 25。
        ulong[] afterSkip = batches.SelectMany(batch => batch).Skip(10).ToArray();

        List<ulong> selectedAfterSkip = SelectedFrom(new[] { afterSkip }, 5, startRow: 10);

        Assert.True(
            selectedAfterSkip.SequenceEqual(new ulong[] { 10, 15, 20, 25 }),
            "skip 之后的行号没有从跳过位置继续，实际：" +
            string.Join(",", selectedAfterSkip));

        // 空输入不产出任何批次。
        Assert.Equal(0, Solver4Probe.StridedBatches(Array.Empty<ulong[]>(), 7).Count());
    }

    /// <summary>
    /// <c>--skip N</c>（断点续跑）：跳过文件前 N 条后处理的一段，起点必须正好是文件第 N 条，
    /// 且 <c>--limit</c> 只做截断、不改变起点。
    ///
    /// <para>
    /// 用探针自己的指纹验证（判定指纹混了号与判定码，内容指纹还混了记录值）：
    /// 逐条贡献是「累加 + 异或」，所以分段可分解 ——
    /// <c>--skip 100 --limit 100</c> 必须等于「第 100 条」+「--skip 101 --limit 99」，
    /// <c>--skip 100 --limit 200</c> 必须等于「第 100 条」+「--skip 101 --limit 199」，
    /// 两个 <c>--limit</c> 共用第 100 条这个开头。
    /// </para>
    /// </summary>
    public static void SkipStartsAtRequestedFileRow()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "shapeeditor-solver4-tests",
            $"{nameof(SkipStartsAtRequestedFileRow)}-{Guid.NewGuid():N}");

        Directory.CreateDirectory(directory);

        try
        {
            string binPath = Path.Combine(directory, "set.bin");

            var config = new ShapeConfig(2, 4);

            ulong[] values = Solver4Probe.Sample(400, config, 20261202, out _);

            using (var writer = new ShapeSetBinWriter(
                       binPath,
                       config,
                       ShapeSetFlags.None))
            {
                writer.WriteRange(values);
            }

            // 1) 存储层：skip 直接定位到第 N 条（剩余条数与首条都对）。
            using (var reader = new ShapeSetBinReader(binPath, 100))
            {
                Assert.Equal(300L, reader.RemainingCount, "跳过 100 条后剩余条数不对");

                Assert.True(
                    reader.ReadAll().First() == values[100],
                    "skip 之后的第一条不是文件第 100 条");
            }

            // 2) 探针：--skip 100 --limit 100 与 --skip 100 --limit 200 的第 100 条判定相同。
            Fingerprint one = RunBinFingerprint(binPath, directory, "one", skip: 100, limit: 1);
            Fingerprint hundred = RunBinFingerprint(binPath, directory, "hundred", skip: 100, limit: 100);
            Fingerprint twoHundred = RunBinFingerprint(binPath, directory, "twohundred", skip: 100, limit: 200);
            Fingerprint next = RunBinFingerprint(binPath, directory, "next", skip: 101, limit: 99);
            Fingerprint next199 = RunBinFingerprint(binPath, directory, "next199", skip: 101, limit: 199);
            Fingerprint tail = RunBinFingerprint(binPath, directory, "tail", skip: 200, limit: 100);

            string hundredLog = File.ReadAllText(
                Path.Combine(directory, "digest-hundred.log"));

            Assert.True(
                hundredLog.Contains("跳过前 100 条，从第 101 条开始", StringComparison.Ordinal),
                "头部没有打印「跳过前 N 条」");

            // 第 100 条 + 101..199 = 100..199。
            Assert.True(
                hundred.Sum == unchecked(one.Sum + next.Sum) &&
                hundred.Xor == (one.Xor ^ next.Xor),
                "判定指纹：--skip 100 --limit 100 与「第 100 条 + 101..199」对不上");

            Assert.True(
                hundred.ContentSum == unchecked(one.ContentSum + next.ContentSum) &&
                hundred.ContentXor == (one.ContentXor ^ next.ContentXor),
                "内容指纹：--skip 100 --limit 100 与「第 100 条 + 101..199」对不上");

            // --limit 200 的第一条同样是第 100 条。
            Assert.True(
                twoHundred.Sum == unchecked(one.Sum + next199.Sum) &&
                twoHundred.Xor == (one.Xor ^ next199.Xor),
                "判定指纹：--skip 100 --limit 200 的起点不是第 100 条");

            Assert.True(
                twoHundred.ContentSum == unchecked(one.ContentSum + next199.ContentSum) &&
                twoHundred.ContentXor == (one.ContentXor ^ next199.ContentXor),
                "内容指纹：--skip 100 --limit 200 的起点不是第 100 条");

            // 两段拼起来正好是 100..299。
            Assert.True(
                twoHundred.Sum == unchecked(hundred.Sum + tail.Sum) &&
                twoHundred.Xor == (hundred.Xor ^ tail.Xor),
                "判定指纹：100..199 + 200..299 拼不出 100..299");

            Assert.True(
                twoHundred.ContentSum == unchecked(hundred.ContentSum + tail.ContentSum) &&
                twoHundred.ContentXor == (hundred.ContentXor ^ tail.ContentXor),
                "内容指纹：100..199 + 200..299 拼不出 100..299");
        }
        finally
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch (IOException)
            {
                // 临时目录清理失败不影响测试结论。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }
    }

    /// <summary>
    /// failfast + expect-producible 不能「静默退出」：遇到第一条不可做记录时，
    /// 必须打印完整的首个失败记录（含 index / stage / reason）并以 1 退出。
    ///
    /// <para>回归背景：全量 4q5l 跑到一千多万条时进程无声结束、stdout 只有进度行、
    /// 失败清单没落盘。这里把「failfast 失败 → 打印 → 退出 1」的契约钉死，
    /// 并顺带断言结束标记一定出现（报告确实写完了）。</para>
    /// </summary>
    public static void FailFastPrintsFailureInsteadOfExitingSilently()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "shapeeditor-solver4-tests",
            $"{nameof(FailFastPrintsFailureInsteadOfExitingSilently)}-{Guid.NewGuid():N}");

        Directory.CreateDirectory(directory);

        try
        {
            string binPath = Path.Combine(directory, "set.bin");

            var config = new ShapeConfig(2, 4);

            // 999 条两层实心块（可做）+ 第 500 条「z0 全空但非空」（已知不可做）。
            var values = new ulong[1000];

            for (int index = 0; index < values.Length; index++)
            {
                values[index] = 0xAAAA;
            }

            values[500] = 0x200;

            using (var writer = new ShapeSetBinWriter(
                       binPath,
                       config,
                       ShapeSetFlags.None))
            {
                writer.WriteRange(values);
            }

            var output = new StringWriter();

            TextWriter previous = Console.Out;

            int exitCode;

            try
            {
                // 探针会往控制台刷完整报告；重定向到 StringWriter 以便断言。
                Console.SetOut(output);

                Assert.True(
                    Solver4Probe.TryRun(
                        new[]
                        {
                            "--solver4", "bin",
                            "--file", binPath,
                            "--threads", "1",
                            "--mode", "failfast",
                            "--expect-producible",
                            "--no-halves",
                            "--progress", "1000000"
                        },
                        out exitCode),
                    "探针没有接管 --solver4 命令行");
            }
            finally
            {
                Console.SetOut(previous);
            }

            string text = output.ToString();

            Assert.Equal(1, exitCode, "failfast 命中后必须以 1 退出：" + text);

            Assert.True(
                text.Contains("== FailFast：首个失败 ==", StringComparison.Ordinal),
                "没有打印首个失败记录：\n" + text);

            Assert.True(
                text.Contains("index      500", StringComparison.Ordinal),
                "首个失败记录的 index 不是第 500 条：\n" + text);

            Assert.True(
                text.Contains("失败记录 1", StringComparison.Ordinal),
                "失败计数不是 1：\n" + text);

            Assert.True(
                text.Contains("[solver4] bin 结束，退出码 1", StringComparison.Ordinal),
                "缺少结束标记（报告可能被截断）：\n" + text);
        }
        finally
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch (IOException)
            {
                // 临时目录清理失败不影响测试结论。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }
    }

    /// <summary>
    /// **控制台卡住不能拖死校验**（2026-12-02 全量「静默退出」的根因回归）：
    /// 进度行以前是在 <c>ProgressLock</c> 里直接写 Console 的，stdout 一旦是
    /// 「没人收 / 被挂起」的管道，写操作永久阻塞、四个 worker 全堵在锁上，
    /// CPU 归零且再无输出。现在进度行走后台输出通道（有界队列 + 丢弃），
    /// 这里用一个「永远阻塞」的 TextWriter 模拟卡死的管道：
    /// 校验必须照常跑完并返回，不能被拖住。
    /// </summary>
    public static void BlockedConsoleDoesNotStallVerification()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "shapeeditor-solver4-tests",
            $"{nameof(BlockedConsoleDoesNotStallVerification)}-{Guid.NewGuid():N}");

        Directory.CreateDirectory(directory);

        try
        {
            string binPath = Path.Combine(directory, "set.bin");

            var config = new ShapeConfig(2, 4);

            var values = new ulong[200];

            for (int index = 0; index < values.Length; index++)
            {
                values[index] = 0xAAAA;
            }

            using (var writer = new ShapeSetBinWriter(
                       binPath,
                       config,
                       ShapeSetFlags.None))
            {
                writer.WriteRange(values);
            }

            TextWriter previous = Console.Out;

            var blocking = new BlockingWriter();

            int exitCode = -1;
            bool handled = false;

            try
            {
                Console.SetOut(blocking);

                // 进度间隔 1：200 条会触发 200 次进度输出，全部打向「卡死」的控制台。
                var probe = new Thread(() =>
                {
                    handled = Solver4Probe.TryRun(
                        new[]
                        {
                            "--solver4", "bin",
                            "--file", binPath,
                            "--threads", "2",
                            "--mode", "full",
                            "--no-halves",
                            "--progress", "1"
                        },
                        out exitCode);
                })
                {
                    IsBackground = true
                };

                probe.Start();

                bool finished = probe.Join(TimeSpan.FromSeconds(20));

                Assert.True(
                    finished,
                    "控制台卡住时校验被拖死（进度输出仍然在同步写 Console）");
            }
            finally
            {
                blocking.Release();
                Console.SetOut(previous);
            }

            Assert.True(handled, "探针没有接管命令行");
            Assert.Equal(0, exitCode, "控制台卡住时校验结论变了");
        }
        finally
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch (IOException)
            {
                // 临时目录清理失败不影响测试结论。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }
    }

    /// <summary>永远阻塞的 TextWriter：模拟「stdout 管道没人收」。</summary>
    private sealed class BlockingWriter : TextWriter
    {
        private readonly ManualResetEventSlim _gate = new(false);

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            // 不阻塞单字符写（Console 内部可能用它拼行）。
        }

        public override void Write(string? value)
        {
            _gate.Wait(TimeSpan.FromSeconds(30));
        }

        public override void WriteLine(string? value)
        {
            _gate.Wait(TimeSpan.FromSeconds(30));
        }

        public override void Flush()
        {
        }

        public void Release()
        {
            _gate.Set();
        }
    }

    /// <summary>一次探针 bin 运行的四个指纹分量。</summary>
    private readonly record struct Fingerprint(
        ulong Sum,
        ulong Xor,
        ulong ContentSum,
        ulong ContentXor);

    /// <summary>跑一次 <c>--solver4 bin --skip ... --limit ...</c>，从日志里取指纹。</summary>
    private static Fingerprint RunBinFingerprint(
        string binPath,
        string directory,
        string tag,
        long skip,
        int limit)
    {
        string logPath = Path.Combine(directory, $"digest-{tag}.log");

        string[] args =
        {
            "--solver4", "bin",
            "--file", binPath,
            "--skip", skip.ToString(CultureInfo.InvariantCulture),
            "--limit", limit.ToString(CultureInfo.InvariantCulture),
            "--threads", "1",
            "--mode", "full",
            "--progress", "1000000",
            "--log", logPath
        };

        TextWriter previous = Console.Out;

        int exitCode;

        try
        {
            // 探针会往控制台刷报告；测试期间静音，结论从 --log 文件读。
            Console.SetOut(TextWriter.Null);

            Assert.True(
                Solver4Probe.TryRun(args, out exitCode),
                "探针没有接管 --solver4 命令行");
        }
        finally
        {
            Console.SetOut(previous);
        }

        Assert.Equal(0, exitCode, "探针返回失败：" + string.Join(' ', args));

        string log = File.ReadAllText(logPath);

        (ulong digestSum, ulong digestXor) =
            ParseFingerprint(log, "判定指纹（记录级 累加-异或）");

        (ulong contentSum, ulong contentXor) =
            ParseFingerprint(log, "内容指纹（含记录值 累加-异或）");

        return new Fingerprint(digestSum, digestXor, contentSum, contentXor);
    }

    /// <summary>从探针日志里解析一条 <c>XXXXXXXX-YYYYYYYY</c> 指纹。</summary>
    private static (ulong Sum, ulong Xor) ParseFingerprint(
        string log,
        string label)
    {
        Match match = Regex.Match(
            log,
            Regex.Escape(label) + @"([0-9A-F]{16})-([0-9A-F]{16})");

        Assert.True(match.Success, "日志里找不到「" + label + "」");

        return (
            ulong.Parse(
                match.Groups[1].Value,
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture),
            ulong.Parse(
                match.Groups[2].Value,
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture));
    }

    /// <summary>配方树里指定工序的节点数。</summary>
    private static int CountKind(Recipe recipe, RecipeKind kind)    {
        int total = recipe.Kind == kind ? 1 : 0;

        foreach (Recipe input in recipe.Inputs)
        {
            total += CountKind(input, kind);
        }

        if (recipe.BlockRecipe is not null)
        {
            total += CountKind(recipe.BlockRecipe, kind);
        }

        return total;
    }

    /// <summary>配方树里第一个指定工序（先序）。</summary>
    private static Recipe? FindFirst(Recipe recipe, RecipeKind kind)
    {
        if (recipe.Kind == kind)
        {
            return recipe;
        }

        foreach (Recipe input in recipe.Inputs)
        {
            if (FindFirst(input, kind) is { } found)
            {
                return found;
            }
        }

        if (recipe.BlockRecipe is not null)
        {
            return FindFirst(recipe.BlockRecipe, kind);
        }

        return null;
    }

    /// <summary>短代码 → 图形；层数 = 冒号分隔的层组数（短代码省略顶部空层）。</summary>
    private static ShapeDocument FromShortCode(string code)
    {
        int layers = Math.Max(1, code.Split(':').Length);

        var config = new ShapeConfig(layers, 4);

        return ShapeBridge.ToDocument(ShapeBridge.FromShortCode(code, config), config);
    }

    /// <summary>配方树里是否存在 Rotation = <paramref name="rotation"/> 的交换节点。</summary>
    private static bool HasSwapWithRotation(Recipe recipe, int rotation)
    {
        if (recipe.Kind == RecipeKind.Solver4Swap && recipe.Rotation == rotation)
        {
            return true;
        }

        return recipe.Inputs.Any(input => HasSwapWithRotation(input, rotation)) ||
               (recipe.BlockRecipe is not null &&
                HasSwapWithRotation(recipe.BlockRecipe, rotation));
    }

    /// <summary>每个交换节点的 Rotation 必须等于它的切向；其它节点恒为 0。</summary>
    private static void CheckSwapRotationsMatchAxis(Recipe recipe)
    {
        if (recipe.Kind == RecipeKind.Solver4Swap)
        {
            Assert.True(recipe.Solver4Swap is not null, "交换节点缺少明细");
            Assert.Equal(recipe.Solver4Swap!.Axis, recipe.Rotation);
        }
        else
        {
            Assert.Equal(0, recipe.Rotation);
        }

        foreach (Recipe input in recipe.Inputs)
        {
            CheckSwapRotationsMatchAxis(input);
        }

        if (recipe.BlockRecipe is not null)
        {
            CheckSwapRotationsMatchAxis(recipe.BlockRecipe);
        }
    }

    /// <summary>并行分块必须「不重不漏」地覆盖全部元素。</summary>
    public static void ParallelChunksCoverEveryIndexOnce()
    {
        long[] totals = { 0, 1, 2, 7, 8, 9, 100, 1_000_003, 2_002_457 };

        int[] threadCounts = { 1, 2, 3, 4, 7, 8, 16, 32 };

        foreach (long total in totals)
        {
            foreach (int threads in threadCounts)
            {
                (long Start, long End)[] chunks =
                    Solver4Probe.ComputeChunks(total, threads);

                if (total <= 0)
                {
                    Assert.Equal(0, chunks.Length);
                    continue;
                }

                Assert.True(
                    chunks.Length <= Math.Max(1, Math.Min(threads, (int)Math.Min(total, int.MaxValue))),
                    $"块数 {chunks.Length} 超过线程数 {threads}（total={total}）");

                long expected = 0;

                foreach ((long start, long end) in chunks)
                {
                    Assert.Equal(
                        expected,
                        start,
                        $"块起点不连续：期望 {expected}，实际 {start}（total={total}, threads={threads}）");

                    Assert.True(
                        end > start,
                        $"出现空块（total={total}, threads={threads}）");

                    expected = end;
                }

                Assert.Equal(
                    total,
                    expected,
                    $"分块没有覆盖到末尾（total={total}, threads={threads}）");
            }
        }
    }
}
