using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Analysis.Tmam.G5;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Tests;

/// <summary>
/// TMAM-G5-S（4,872 个特殊图形固定算法）的单元测试。
///
/// <para>样例值直接取 <c>artifacts/g5/diff-4872-canonical.bin</c> 的前几条与
/// 已知失败点（index 2724 / 2796 / 4764），把「rank / L4q2 命中 / 阶段」钉死，
/// 防止以后改动物理原语时悄悄改变结论。</para>
/// </summary>
internal static class G5SpecialTests
{
    private static readonly ShapeConfig Config = new(G5Special.LayerCount, G5Special.PartCount);

    /// <summary>index 0：rank1，没有 hybrid，一步顶针就能堆回目标。</summary>
    public static void Rank1WithoutHybridIsConstructible()
    {
        G5SpecialVerdict verdict = Solve(0x50bc26050UL);

        Assert.True(verdict.Supported);
        Assert.True(verdict.Solvable, verdict.Note);
        Assert.Equal(1, verdict.Rank);
        Assert.Equal(-1, verdict.L4Q2Hit);
        Assert.Equal(0, verdict.Hybrid.Count);
        Assert.Equal("ok", verdict.StageKey);
        Assert.Equal(string.Empty, verdict.Diff);
    }

    /// <summary>index 12：L2q2 的顶针进了 hybrid，最后一步要真实堆回。</summary>
    public static void Rank1L2Q2HybridIsStackedBack()
    {
        G5SpecialVerdict verdict = Solve(0x50bd26050UL);

        Assert.True(verdict.Solvable, verdict.Note);
        Assert.Equal(1, verdict.Rank);
        Assert.Equal(1, verdict.Hybrid.Count);
        Assert.Equal(new G5SpecialCell(2, 2), verdict.Hybrid[0]);
        Assert.Equal(CellType.Pin, verdict.Target[2, 2].Type);
        Assert.Equal(string.Empty, verdict.Diff);
    }

    /// <summary>index 552：rank2，没有 hybrid，真实顶针两次。</summary>
    public static void Rank2UsesTwoPins()
    {
        G5SpecialVerdict verdict = Solve(0xbc2605050UL);

        Assert.True(verdict.Solvable, verdict.Note);
        Assert.Equal(2, verdict.Rank);
        Assert.Equal(0, verdict.Hybrid.Count);
        Assert.Equal(string.Empty, verdict.Diff);
    }

    /// <summary>L4q2 命中第 0 条：顶针直接拆 L4q2。</summary>
    public static void L4Q2PinRuleIsStripped()
    {
        G5SpecialVerdict verdict = Solve(0x151bd26050UL);

        Assert.Equal(0, verdict.L4Q2Hit);
        AssertParts(new[] { 2 }, verdict.L4Q2Parts);
        Assert.True(
            verdict.Hybrid.Contains(new G5SpecialCell(4, 2)),
            "L4q2 的顶针应进 hybrid");
        Assert.True(verdict.Solvable, verdict.Note);
    }

    /// <summary>L4q2 命中第 1 条（L4q1 的标记2=真）：拆 L4q1、L4q2。</summary>
    public static void L4Q2RuleOneUsesLeftNeighbourMarkTwo()
    {
        G5SpecialVerdict verdict = Solve(0x68931e2414UL);

        Assert.Equal(1, verdict.L4Q2Hit);
        AssertParts(new[] { 1, 2 }, verdict.L4Q2Parts);
        Assert.True(verdict.Hybrid.Contains(new G5SpecialCell(4, 1)));
        Assert.True(verdict.Hybrid.Contains(new G5SpecialCell(4, 2)));
        Assert.True(verdict.Solvable, verdict.Note);
    }

    /// <summary>L4q2 命中第 2 条（L4q3 的标记1=真）：拆 L4q2、L4q3。</summary>
    public static void L4Q2RuleTwoUsesRightNeighbourMarkOne()
    {
        G5SpecialVerdict verdict = Solve(0xa51bd26050UL);

        Assert.Equal(2, verdict.L4Q2Hit);
        AssertParts(new[] { 2, 3 }, verdict.L4Q2Parts);
        Assert.True(verdict.Hybrid.Contains(new G5SpecialCell(4, 2)));
        Assert.True(verdict.Hybrid.Contains(new G5SpecialCell(4, 3)));
        Assert.True(verdict.Solvable, verdict.Note);
    }

    /// <summary>L4q2 命中第 3 条（中心标记4=真）：拆 L4q0、L4q2、L4q3。</summary>
    public static void L4Q2RuleThreeIsDiagonalRight()
    {
        // 人造目标：q2 是普通；q0/q3 普通且 q3 下方为空；q0 下方非空；
        // q1 为空，所以条件 1/2 不抢先。
        var document = new ShapeDocument(G5Special.LayerCount, G5Special.PartCount);

        document[4, 0] = ShapeCell.Shape('C', 'u');
        document[4, 2] = ShapeCell.Shape('C', 'u');
        document[4, 3] = ShapeCell.Shape('C', 'u');
        document[3, 0] = ShapeCell.Shape('C', 'u');

        IReadOnlyList<int> parts = G5Special.DecideL4Q2(document, out int hit);

        Assert.Equal(3, hit);
        AssertParts(new[] { 0, 2, 3 }, parts);
    }

    /// <summary>L4q2 命中第 4 条（中心标记3=真）：拆 L4q0、L4q1、L4q2。</summary>
    public static void L4Q2RuleFourIsDiagonalLeft()
    {
        G5SpecialVerdict verdict = Solve(0x6a830e2414UL);

        Assert.Equal(4, verdict.L4Q2Hit);
        AssertParts(new[] { 0, 1, 2 }, verdict.L4Q2Parts);
        Assert.True(verdict.Hybrid.Contains(new G5SpecialCell(4, 0)));
        Assert.True(verdict.Hybrid.Contains(new G5SpecialCell(4, 1)));
        Assert.True(verdict.Hybrid.Contains(new G5SpecialCell(4, 2)));
        Assert.True(verdict.Solvable, verdict.Note);
    }

    /// <summary>L4q2 命中第 5 条（中心标记1=假且标记2=假）：只拆 L4q2。</summary>
    public static void L4Q2RuleFiveIsCenterBothFalse()
    {
        G5SpecialVerdict verdict = Solve(0x261bd26050UL);

        Assert.Equal(5, verdict.L4Q2Hit);
        AssertParts(new[] { 2 }, verdict.L4Q2Parts);
        Assert.True(verdict.Hybrid.Contains(new G5SpecialCell(4, 2)));
        Assert.True(verdict.Solvable, verdict.Note);
    }

    /// <summary>L4q2 命中第 6 条（中心标记2=真）：拆 L4q2、L4q3。</summary>
    public static void L4Q2RuleSixIsCenterMarkTwo()
    {
        G5SpecialVerdict verdict = Solve(0xa54bc26050UL);

        Assert.Equal(6, verdict.L4Q2Hit);
        AssertParts(new[] { 2, 3 }, verdict.L4Q2Parts);
        Assert.True(verdict.Hybrid.Contains(new G5SpecialCell(4, 2)));
        Assert.True(verdict.Hybrid.Contains(new G5SpecialCell(4, 3)));
        Assert.True(verdict.Solvable, verdict.Note);
    }

    /// <summary>L4q2 命中第 7 条（中心标记1=真）：拆 L4q1、L4q2。</summary>
    public static void L4Q2RuleSevenIsCenterMarkOne()
    {
        G5SpecialVerdict verdict = Solve(0x68870e2414UL);

        Assert.Equal(7, verdict.L4Q2Hit);
        AssertParts(new[] { 1, 2 }, verdict.L4Q2Parts);
        Assert.True(verdict.Hybrid.Contains(new G5SpecialCell(4, 1)));
        Assert.True(verdict.Hybrid.Contains(new G5SpecialCell(4, 2)));
        Assert.True(verdict.Solvable, verdict.Note);
    }

    /// <summary>规范化：同一个图形旋转后，rank / 结论不变，canonical 目标一致。</summary>
    public static void RotationNormalizesToSameCanonicalTarget()
    {
        ShapeDocument original = ShapeBridge.ToDocument(0x50bc26050UL, Config);

        G5SpecialVerdict baseline = G5Special.Solve(original);
        G5SpecialVerdict rotated = G5Special.Solve(ShapeOps.Rotate(original, 1));

        Assert.Equal(0, baseline.Rotation);
        Assert.NotEqual(0, rotated.Rotation);
        Assert.Equal(baseline.Rank, rotated.Rank);
        Assert.Equal(baseline.Solvable, rotated.Solvable);
        Assert.Equal(
            string.Empty,
            G5ShapeDiff.Describe(baseline.Target, rotated.Target),
            "旋转后 canonical 目标应一致");
    }

    /// <summary>尺寸不在 5 × 4 时只报不支持，不抛异常。</summary>
    public static void NonFiveLayerShapeIsUnsupported()
    {
        var document = new ShapeDocument(4, 4);
        document[0, 0] = ShapeCell.Shape('C', 'u');

        G5SpecialVerdict verdict = G5Special.Solve(document);

        Assert.False(verdict.Supported);
        Assert.False(verdict.Solvable);
        Assert.Equal(0, verdict.Rank);
        Assert.Equal(G5SpecialStage.Unsupported, verdict.Stage);
        Assert.Equal("unsupported", verdict.StageKey);
    }

    /// <summary>比较象限列表（数组默认是引用比较，这里按内容比）。</summary>
    private static void AssertParts(int[] expected, IReadOnlyList<int> actual)
    {
        Assert.Equal(
            string.Join(",", expected),
            string.Join(",", actual),
            "L4q2 要拆的象限不一致");
    }

    private static G5SpecialVerdict Solve(ulong value)
    {
        return G5Special.Solve(ShapeBridge.ToDocument(value, Config));
    }
}
