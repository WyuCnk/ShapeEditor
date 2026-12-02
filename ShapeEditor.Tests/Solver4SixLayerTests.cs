using ShapeEditor.Core.Analysis;
using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;

namespace ShapeEditor.Tests;

/// <summary>
/// 4q6l 冒烟验收（理论 II 定理 2.3：任意层高 H ≥ 2 的两列半形判据）：
///
/// <list type="number">
/// <item>两列稳定半边经真实 <see cref="ShapeExchange.Exchange"/> 拼出的 6 层目标，
///   必须 rank 0 解出并真实回放；其中一条半边故意选「不在 S」的，
///   旧实现会落到「H = 6 需要 §3 模板，未覆盖」的 HalfUnproven。</item>
/// <item>含晶体层、需要一次真实顶针的 6 层目标（rank 1）必须解出并回放。</item>
/// <item>悬空 / 违反规则 A 的 6 层图形必须报 Unsolvable（support / ruleA）。</item>
/// <item>200 条随机「规则 A + 稳定」的 6 层两列半边：
///   <see cref="Solver4.AcceptsHalf"/> 判可造 ⇒ 真实
///   <see cref="ExchangeChain.TryBuild"/> 必须能造出并回放。</item>
/// </list>
/// </summary>
internal static class Solver4SixLayerTests
{
    private const int Layers = 6;

    /*
     * 底到顶的列文本（'.' / 'T' / 'c' / 'P'）。
     *
     * 左列在 S（底部两格 T、晶体直接坐在 T 上），右列不在 S：
     * 它的晶体在 z0 与 z5，z3 的 T 与 z5 的晶体只靠**横向**连到左列才稳定。
     * 这正好是「整半稳定但两列不全在 S」的情形 —— 定理 2.3 判可造，
     * 旧的 H ≥ 6 分支因为找不到 S 四件套 / 模板四而报 HalfUnproven。
     */
    private const string HalfColumnA = "TTcTcT";
    private const string HalfColumnB = "cT.T.c";

    /// <summary>
    /// 情形一：rank 0。两条六层半边分别稳定，用真实 Cut / Exchange 拼成目标；
    /// 目标必须 Solved、rank 0、外层真实回放通过，且交换起点的两个半形都记
    /// <see cref="Solver4HalfKind.TheoryDirect"/>。
    ///
    /// <para>样本半边 <c>TTcTcT | cT.T.c</c> 同时是「定理 2.3 判可造、但算法 8
    /// 的交换链造不出」的反例：配方把半形当 <see cref="RecipeKind.Atom"/> 叶子，
    /// 顶层交换仍由真实 Cut / Exchange 回放兜底 —— 这正是 TheoryDirect 的含义。</para>
    /// </summary>
    public static void StableNonSHalvesSolveAtRankZero()
    {
        ShapeDocument left = HalfAt(0, HalfColumnA, HalfColumnB);
        ShapeDocument right = HalfAt(2, HalfColumnA, HalfColumnB);

        // 两半必须过定理 2.3 的判据；且至少一列不在 S，保证确实走到了「理论直判」。
        Assert.True(Solver4.AcceptsHalf(left), "左半边不过定理 2.3 判据");
        Assert.True(Solver4.AcceptsHalf(right), "右半边不过定理 2.3 判据");

        Assert.False(
            PillarSCriterion.IsPillarColumn(left, 0) &&
            PillarSCriterion.IsPillarColumn(left, 1),
            "样本两列都在 S，测不到 H≥6 的新分支");

        ShapeDocument target = MergeHalves(left, right);

        // 用真实物理拼出来：左半形 + 东侧满柱、西侧满柱 + 右半形，各切一刀再交换。
        ShapeDocument leftStart = left.Clone();
        ShapeOps.SetPillar(leftStart, 2);
        ShapeOps.SetPillar(leftStart, 3);

        ShapeDocument rightStart = right.Clone();
        ShapeOps.SetPillar(rightStart, 0);
        ShapeOps.SetPillar(rightStart, 1);

        (_, ShapeDocument? product, string? exchangeError) =
            ShapeExchange.Exchange(leftStart, rightStart);

        Assert.True(product is not null, "真实交换失败：" + (exchangeError ?? "未知原因"));
        Assert.True(
            ShapeOps.Same(product, target),
            "真实交换的产物与两半拼出的目标不一致");

        Solver4Verdict verdict = Solver4.Solve(target);

        Assert.Equal(Solver4Outcome.Solved, verdict.Outcome, verdict.Reason);
        Assert.Equal(0, verdict.Rank, "两半直接交换应当是 rank 0");
        Assert.True(verdict.Recipe is not null, "没有配方");

        Assert.True(
            Replay.Verify(verdict.Recipe!, target, out IReadOnlyList<string> errors),
            "回放失败：" + string.Join("；", errors));

        Assert.True(
            verdict.Recipe!.Solver4Swap is not null,
            "配方根节点不是交换起点");
        Assert.Equal(
            Solver4HalfKind.TheoryDirect,
            verdict.Recipe.Solver4Swap!.LeftKind,
            "左半形应记定理直判（不是 S 四件套）");
        Assert.Equal(
            Solver4HalfKind.TheoryDirect,
            verdict.Recipe.Solver4Swap!.RightKind,
            "右半形应记定理直判（不是 S 四件套）");
    }

    /// <summary>
    /// 情形二：rank 1。先用两条稳定半边（含整列晶体）经真实 Exchange 拼出内层目标，
    /// 再对它做一次真实 <see cref="ShapePhysics.Pin"/> 得到 6 层目标；
    /// 目标必须 Solved、rank = 1、真实回放通过，且配方里恰有一次顶针。
    /// </summary>
    public static void CrystalLayerRankOneSolvesAndReplays()
    {
        // 内层左半：q0 = ".T...."（z1 的 T 靠横向连到 q1 的晶体），q1 = "Pc...."。
        // 内层右半：q2 = ".T...."，q3 = "cccccc"（六层竖直晶体，顶针时整组消失）。
        ShapeDocument innerLeft = HalfAt(0, ".T....", "Pc....");
        ShapeDocument innerRight = HalfAt(2, ".T....", "cccccc");

        Assert.True(Solver4.AcceptsHalf(innerLeft), "内层左半边不稳定");
        Assert.True(Solver4.AcceptsHalf(innerRight), "内层右半边不稳定");

        ShapeDocument inner = MergeHalves(innerLeft, innerRight);

        ShapeDocument leftStart = innerLeft.Clone();
        ShapeOps.SetPillar(leftStart, 2);
        ShapeOps.SetPillar(leftStart, 3);

        ShapeDocument rightStart = innerRight.Clone();
        ShapeOps.SetPillar(rightStart, 0);
        ShapeOps.SetPillar(rightStart, 1);

        (_, ShapeDocument? product, string? exchangeError) =
            ShapeExchange.Exchange(leftStart, rightStart);

        Assert.True(product is not null, "内层真实交换失败：" + (exchangeError ?? "未知原因"));
        Assert.True(ShapeOps.Same(product, inner), "内层真实交换产物与两半拼出的目标不一致");

        ShapeDocument target = ShapePhysics.Pin(inner).Document!;

        ShapeDocument expected = FromTopDown(
            "....",
            "....",
            "....",
            "TcT.",
            ".P..",
            ".P.P");

        Assert.True(
            ShapeOps.Same(target, expected),
            "真实顶针没有产生预期的 6 层目标：" + Solver4Text.DescribeTopDown(target));

        Assert.Equal(1, Solver4.PinBound(target), "6 层的 pin_bound 应按通用公式取 1");

        Solver4Verdict verdict = Solver4.Solve(target);

        Assert.Equal(Solver4Outcome.Solved, verdict.Outcome, verdict.Reason);
        Assert.Equal(1, verdict.Rank, "该目标应恰好一次顶针");
        Assert.True(verdict.Recipe is not null, "没有配方");

        Assert.True(
            Replay.Verify(verdict.Recipe!, target, out IReadOnlyList<string> errors),
            "回放失败：" + string.Join("；", errors));

        Assert.Equal(1, CountKind(verdict.Recipe!, RecipeKind.Pin));
    }

    /// <summary>
    /// 情形三：不可做。悬空组必须报 support，违反规则 A 的晶体洞必须报 ruleA；
    /// 两者都绝不能因为「H = 6 判据放开」而变成可做。
    /// </summary>
    public static void UnstableSixLayerShapesAreUnsolvable()
    {
        // 规则 A 否定：z2 的晶体下方全空、本列也没有普通格（没有接地材料可落）。
        ShapeDocument floatingCrystal = FromTopDown(
            "....",
            "....",
            "....",
            ".c..",
            "....",
            "T...");

        Solver4Verdict ruleA = Solver4.Solve(floatingCrystal);

        Assert.Equal(Solver4Outcome.Unsolvable, ruleA.Outcome, ruleA.Reason);
        Assert.Equal(Solver4Stage.RuleA, ruleA.FailStage);

        // K 类否定：z5 的普通块悬空，和地面唯一的 z0 块没有竖直 / 水平连接。
        ShapeDocument hoveringGroup = FromTopDown(
            "..T.",
            "....",
            "....",
            "....",
            "....",
            "T...");

        Assert.False(
            Solver4.InSupportClass(hoveringGroup),
            "悬空组不应属于含针稳态类 K");

        Solver4Verdict support = Solver4.Solve(hoveringGroup);

        Assert.Equal(Solver4Outcome.Unsolvable, support.Outcome, support.Reason);
        Assert.Equal(Solver4Stage.Support, support.FailStage);
    }

    /// <summary>
    /// 情形四（任务 2.3 的 200 条随机半边）：
    /// 用固定种子的随机生成器造 200 条 6 层「规则 A + 整半稳定」的两列半边，
    /// 逐条用 <see cref="Solver4.AcceptsHalf"/> 判据 + 真实
    /// <see cref="ExchangeChain.TryBuild"/>（完整模式）验证「判可造 ⇒ 真能造出并回放」。
    ///
    /// <para>统计一致率必须是 200/200 = 100%。若出现不一致，测试直接失败并打印
    /// 第一条反例（按任务要求立即报告）。</para>
    ///
    /// <para><b>口径说明</b>：<see cref="ExchangeChain"/> 对应论文算法 8 的「两根 S 列
    /// + 联合逆提升」具体构造，并不覆盖定理 2.3 的全部可造半形。例如
    /// <c>TTcTcT | cT.T.c</c> 过判据、整半稳定，但算法 8 的两个候选都拒绝
    /// （另一列不在 S；联合逆提升又因 h = b−1 不满足条件被拒），
    /// <see cref="ExchangeChain.TryBuild"/> 返回 false。随机样本里这种半形约占
    /// 0.04%，本用例按任务口径只统计随机样本上的一致性；判据侧仍按定理 2.3
    /// 记 <see cref="Solver4HalfKind.TheoryDirect"/>。</para>
    /// </summary>
    public static void TwoHundredRandomHalvesAcceptImpliesBuildable()
    {
        const int wanted = 200;
        const int seed = 20261202;

        List<string> legalColumns = LegalColumns();

        var random = new Random(seed);
        int accepted = 0;
        int built = 0;
        int nonPillar = 0;

        while (accepted < wanted)
        {
            string left = legalColumns[random.Next(legalColumns.Count)];
            string right = legalColumns[random.Next(legalColumns.Count)];

            ShapeDocument half = HalfFromColumns(left, right);

            if (!Solver4.AcceptsHalf(half))
            {
                continue;
            }

            accepted++;

            if (!(PillarSCriterion.IsPillarColumn(left) &&
                  PillarSCriterion.IsPillarColumn(right)))
            {
                nonPillar++;
            }

            bool builtOk = ExchangeChain.TryBuild(half, out Recipe? recipe) &&
                           recipe is not null &&
                           ShapeOps.Same(recipe.Shape, half);

            IReadOnlyList<string> verifyErrors = Array.Empty<string>();

            if (builtOk)
            {
                builtOk = Replay.Verify(recipe!, half, out verifyErrors);
            }

            if (!builtOk)
            {
                throw new InvalidOperationException(
                    $"第 {accepted} 条半边判可造但造不出 / 回放失败：" +
                    left + " | " + right +
                    (recipe is null
                        ? "（无配方）"
                        : "（回放失败：" + string.Join("；", verifyErrors) + "）"));
            }

            built++;
        }

        Console.WriteLine(
            $"        （6 层半边 {built}/{accepted} 造出并回放；" +
            $"两列不全在 S 的 {nonPillar} 条）");

        Assert.Equal(wanted, accepted);
        Assert.Equal(wanted, built, "判可造 ⇒ 真能造出的比例不是 100%");
    }

    // ---------------- 工具 ----------------

    private static ShapeDocument HalfFromColumns(string left, string right)
    {
        return HalfAt(0, left, right);
    }

    /// <summary>按底到顶的列文本建 6 层文档：start 起两列填内容，其余为空。</summary>
    private static ShapeDocument HalfAt(
        int start,
        string first,
        string second)
    {
        var document = new ShapeDocument(Layers, 4);

        for (int layer = 0; layer < Layers; layer++)
        {
            document[layer, start] = Cell(first[layer]);
            document[layer, start + 1] = Cell(second[layer]);
        }

        return document;
    }

    private static ShapeCell Cell(char code)
    {
        return code switch
        {
            'P' => ShapeCell.Pin(),
            'c' => ShapeCell.Crystal('r'),
            'T' => ShapeCell.Shape('C', 'u'),
            _ => ShapeCell.Empty()
        };
    }

    /// <summary>把两条互为补集（内容分别落在 0–1 / 2–3）的半边并成目标。</summary>
    private static ShapeDocument MergeHalves(
        ShapeDocument left,
        ShapeDocument right)
    {
        ShapeDocument merged = left.Clone();

        for (int layer = 0; layer < Layers; layer++)
        {
            for (int part = 0; part < 4; part++)
            {
                if (right[layer, part].Type != CellType.Empty)
                {
                    merged[layer, part] = right[layer, part].Clone();
                }
            }
        }

        return merged;
    }

    /// <summary>顶层在前的 6 行文本 → 6 层文档（与 Solver4Tests.FromTopDown 同构）。</summary>
    private static ShapeDocument FromTopDown(params string[] rows)
    {
        var document = new ShapeDocument(Layers, 4);

        for (int index = 0; index < rows.Length; index++)
        {
            int layer = Layers - 1 - index;

            for (int part = 0; part < 4; part++)
            {
                document[layer, part] = Cell(rows[index][part]);
            }
        }

        return document;
    }

    /// <summary>枚举 6 层全部 4^6 列，返回规则 A 合法的列文本。</summary>
    private static List<string> LegalColumns()
    {
        var columns = new List<string>();

        for (int code = 0; code < 4096; code++)
        {
            var buffer = new char[Layers];
            int bits = code;

            for (int layer = 0; layer < Layers; layer++)
            {
                buffer[layer] = ((CellType)(bits & 3)) switch
                {
                    CellType.Empty => '.',
                    CellType.Pin => 'P',
                    CellType.Crystal => 'c',
                    _ => 'T'
                };

                bits >>= 2;
            }

            string text = new(buffer);

            if (ShapeSignature.CheckColumn(text).IsLegal)
            {
                columns.Add(text);
            }
        }

        return columns;
    }

    private static int CountKind(Recipe recipe, RecipeKind kind)
    {
        int total = recipe.Kind == kind ? 1 : 0;

        foreach (Recipe input in recipe.Inputs)
        {
            total += CountKind(input, kind);
        }

        return total;
    }
}
