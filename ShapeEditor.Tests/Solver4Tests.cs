using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;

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
