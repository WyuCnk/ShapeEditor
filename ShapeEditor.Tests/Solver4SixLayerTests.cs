using ShapeEditor.Core.Analysis;
using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;

namespace ShapeEditor.Tests;

/// <summary>
/// 4q6l 冒烟验收（2026-12-02 修正后的口径）：
///
/// <para><b>H ≥ 6 的半边必须走 §4 真实通用构造</b>，不能把 4/5 层的
/// 「规则 A + 整半稳定」判据外推到任意层高。构造不覆盖时报
/// <see cref="Solver4Outcome.HalfUnproven"/>（未知），不报不可做。</para>
///
/// <list type="number">
/// <item>两条可真实构造（<see cref="Solver4.TryBuildHalf"/>）的稳定半边，
///   用真实 <see cref="ShapeExchange.Exchange"/> 拼成 6 层目标 ⇒ rank 0 解出并回放。</item>
/// <item>反例半边 <c>TTcTcT | cT.T.c</c>：判据通过但 ExchangeChain 造不出 ⇒
///   目标必须 HalfUnproven / Unsolvable，绝不能再 Solved。</item>
/// <item>含晶体层、需要一次真实顶针的 6 层目标（rank 1）必须解出并回放。</item>
/// <item>悬空 / 违反规则 A 的 6 层图形必须报 Unsolvable（support / ruleA）。</item>
/// <item>200 条随机「规则 A + 稳定」的 6 层半边：能真实构造的必须造出并回放；
///   另抽一批统计「构造未覆盖」的比例（预计 ~0.04%）。</item>
/// </list>
/// </summary>
internal static class Solver4SixLayerTests
{
    private const int Layers = 6;

    /*
     * 反例半边（底到顶）：左列在 S，右列的晶体/普通块靠横向连到左列才稳定。
     * 它过「规则 A + 整半稳定」，但 ExchangeChain（算法 8）的两个候选都拒绝：
     * 右列不在 S；联合逆提升又因 h = b−1 不满足条件。
     * 这是「判据不能外推到 H ≥ 6」的最小见证。
     */
    private const string CounterColumnA = "TTcTcT";
    private const string CounterColumnB = "cT.T.c";

    // 可真实构造的一对 6 层半边（rank 1 用例的内层就是它们）。
    private const string LeftColumnA = ".T....";
    private const string LeftColumnB = "Pc....";
    private const string RightColumnA = ".T....";
    private const string RightColumnB = "cccccc";

    /// <summary>
    /// 情形一：rank 0。两条 6 层半边都能通过 §4 的真实构造
    /// （<see cref="Solver4.TryBuildHalf"/>），用真实 Cut / Exchange 拼成目标；
    /// 目标必须 Solved、rank 0、真实回放通过，交换起点的半形记
    /// <see cref="Solver4HalfKind.PillarPieces"/>（真实构造来源）。
    /// </summary>
    public static void ConstructibleHalvesSolveAtRankZero()
    {
        ShapeDocument left = HalfAt(0, LeftColumnA, LeftColumnB);
        ShapeDocument right = HalfAt(2, RightColumnA, RightColumnB);

        Assert.True(Solver4.AcceptsHalf(left), "左半边不过规则 A + 稳定判据");
        Assert.True(Solver4.AcceptsHalf(right), "右半边不过规则 A + 稳定判据");

        // H ≥ 6 的判据是真实构造：两条半边都必须造得出来。
        Assert.True(
            Solver4.TryBuildHalf(left, out Recipe? leftRecipe),
            "左半边没有通过 §4 真实构造");
        Assert.True(
            Solver4.TryBuildHalf(right, out Recipe? rightRecipe),
            "右半边没有通过 §4 真实构造");
        Assert.True(leftRecipe is not null, "左半边构造缺少子配方");
        Assert.True(rightRecipe is not null, "右半边构造缺少子配方");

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
            Solver4HalfKind.PillarPieces,
            verdict.Recipe.Solver4Swap!.LeftKind,
            "左半形应记真实构造来源");
        Assert.Equal(
            Solver4HalfKind.PillarPieces,
            verdict.Recipe.Solver4Swap!.RightKind,
            "右半形应记真实构造来源");
    }

    /// <summary>
    /// 情形二（反例）：<c>TTcTcT | cT.T.c</c> 过「规则 A + 整半稳定」，
    /// 但 <see cref="Solver4.TryBuildHalf"/> 造不出。目标必须报
    /// <see cref="Solver4Outcome.HalfUnproven"/>（或 Unsolvable），绝不能 Solved。
    ///
    /// <para>目标就是上次误判为 rank 0 的那张 4q6l 图：两条同样的反例半边
    /// （q0–q1 / q2–q3），必须从 Solved 改成 HalfUnproven。</para>
    /// </summary>
    public static void CounterExampleHalfIsHalfUnproven()
    {
        ShapeDocument half = HalfAt(0, CounterColumnA, CounterColumnB);
        ShapeDocument right = HalfAt(2, CounterColumnA, CounterColumnB);

        // 判据仍然通过（所以不能用它来判 H ≥ 6 的可造性）。
        Assert.True(
            Solver4.AcceptsHalf(half),
            "反例半边应当仍然通过「规则 A + 整半稳定」判据");

        // 但真实构造必须失败。
        Assert.False(
            Solver4.TryBuildHalf(half, out Recipe? built),
            "反例半边不应被 ExchangeChain 造出");
        Assert.True(built is null, "构造失败时不应该给配方");

        ShapeDocument target = MergeHalves(half, right);

        Solver4Verdict verdict = Solver4.Solve(target);

        Assert.False(verdict.IsSolved, "反例半边拼出的目标不能判 Solved：" + verdict.Reason);

        Assert.True(
            verdict.Outcome is Solver4Outcome.HalfUnproven or Solver4Outcome.Unsolvable,
            "反例的结论应当是 HalfUnproven / Unsolvable，实际 " + verdict.Outcome);

        if (verdict.Outcome == Solver4Outcome.HalfUnproven)
        {
            Assert.Equal(Solver4Stage.TemplateMissing, verdict.FailStage);
            Assert.True(
                verdict.Reason.Contains("构造未覆盖", StringComparison.Ordinal),
                "HalfUnproven 的原因没有说明「构造未覆盖」：" + verdict.Reason);
        }
    }

    /// <summary>
    /// 情形三：rank 1。先用两条可构造的稳定半边经真实 Exchange 拼出内层目标，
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
        Assert.True(
            Solver4.TryBuildHalf(innerLeft, out _),
            "内层左半边没有通过 §4 真实构造");
        Assert.True(
            Solver4.TryBuildHalf(innerRight, out _),
            "内层右半边没有通过 §4 真实构造");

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
    /// 情形四：不可做。悬空组必须报 support，违反规则 A 的晶体洞必须报 ruleA；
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
    /// 情形五：200 条随机「规则 A + 整半稳定」的 6 层半边。
    ///
    /// <para>判可造 = <see cref="Solver4.TryBuildHalf"/> 真实构造成功；成功必须附带
    /// 逐格相等的配方并通过真实回放。<b>200/200 必须成功</b>（种子 20261202）。</para>
    ///
    /// <para>再抽 10,000 条同类半边统计「构造未覆盖」比例（预期 ~0.04%）。
    /// 这些失败在 Solver4 里记 HalfUnproven（见反例用例），不是 Unsolvable。</para>
    /// </summary>
    public static void TwoHundredRandomHalvesConstructionIsComplete()
    {
        List<string> legalColumns = LegalColumns();

        var random = new Random(20261202);

        int accepted = 0;
        int built = 0;

        while (accepted < 200)
        {
            ShapeDocument? half = NextAcceptedHalf(random, legalColumns);

            if (half is null)
            {
                continue;
            }

            accepted++;

            if (!Solver4.TryBuildHalf(half, out Recipe? recipe) || recipe is null)
            {
                throw new InvalidOperationException(
                    $"第 {accepted} 条随机半边没有通过 §4 真实构造：" +
                    Solver4Text.DescribeTopDown(half));
            }

            bool same = ShapeOps.Same(recipe.Shape, half);
            IReadOnlyList<string> errors = Array.Empty<string>();

            if (!same || !Replay.Verify(recipe, half, out errors))
            {
                throw new InvalidOperationException(
                    $"第 {accepted} 条随机半边的构造配方回放失败：" +
                    string.Join("；", errors));
            }

            built++;
        }

        // 额外统计：换一个随机种子抽 10,000 条，量「构造未覆盖」的比例。
        var statisticsRandom = new Random(987654321);
        int sampled = 0;
        int uncovered = 0;

        while (sampled < 10000)
        {
            ShapeDocument? half = NextAcceptedHalf(statisticsRandom, legalColumns);

            if (half is null)
            {
                continue;
            }

            sampled++;

            if (!Solver4.TryBuildHalf(half, out _))
            {
                uncovered++;
            }
        }

        Console.WriteLine(
            $"        （6 层半边随机样本：200/200 真实构造 + 回放；" +
            $"另 10,000 条构造未覆盖 {uncovered} 条 = " +
            $"{100.0 * uncovered / sampled:F3}%）");

        Assert.Equal(200, accepted);
        Assert.Equal(200, built, "判可造 ⇒ 真能造出的比例不是 100%");
        Assert.True(uncovered < sampled / 100, "构造未覆盖比例异常（应远小于 1%）");
    }

    // ---------------- 工具 ----------------

    /// <summary>从合法列里随机取一对，返回过「规则 A + 稳定」判据的半边；不满足返回 null。</summary>
    private static ShapeDocument? NextAcceptedHalf(
        Random random,
        List<string> legalColumns)
    {
        string left = legalColumns[random.Next(legalColumns.Count)];
        string right = legalColumns[random.Next(legalColumns.Count)];

        ShapeDocument half = HalfAt(0, left, right);

        return Solver4.AcceptsHalf(half) ? half : null;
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
