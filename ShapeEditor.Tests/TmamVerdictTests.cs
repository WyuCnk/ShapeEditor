using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Presentation.Tmam;

namespace ShapeEditor.Tests;

/// <summary>
/// 严格版 TMAM（Solver4）在 Web 分析页上的服务层投影：
/// 三个已知结论的用例 + 非 4 象限的「仅支持 4 象限」兜底。
///
/// <para>
/// 断言的就是页面上显示的那几个值（结论文案 / rank / pin_bound / 失败阶段 / 配色），
/// 判定本身仍然完全由 <c>Solver4.Solve</c> 给出，本层只做文案投影与外层回放兜底。
/// </para>
/// </summary>
internal static class TmamVerdictTests
{
    /// <summary>
    /// 4q4l 基础用例：三层满晶体 + 一层空。
    /// Solver4 已知结论：可做，rank 0，pin_bound 0。
    /// </summary>
    public static void FourLayerSolvedShowsRankZero()
    {
        const string code = "CuCuCuCu:CuCuCuCu:CuCuCuCu:--------";

        TmamVerdictView view = Evaluate(code);

        Assert.True(view.IsSolved, "应判可做：" + view.Reason);
        Assert.Equal("可做", view.OutcomeText);
        Assert.Equal(TmamVerdictView.ToneSolved, view.Tone);
        Assert.True(view.IsSupported, "4 象限应在覆盖范围内");
        Assert.Equal(0, view.Rank, "rank 应为 0");
        Assert.Equal(0, view.PinBound, "pin_bound 应为 0");
        Assert.True(view.FailStage is null, "可做时不应有失败阶段");
        Assert.True(view.HasRecipeSteps, "可做时应能展开配方步骤");
    }

    /// <summary>
    /// 4q5l 的「必用两次尾针」见证（与 Solver4Tests 同一个目标）：
    /// 可做，rank 2，pin_bound 2。
    /// </summary>
    public static void FiveLayerTwoPinShowsRankTwo()
    {
        const string code = "--P-P---:--P-P---:--CuCu--:Cucr----:cr----Cu";

        TmamVerdictView view = Evaluate(code);

        Assert.True(view.IsSolved, "应判可做：" + view.Reason);
        Assert.Equal("可做", view.OutcomeText);
        Assert.Equal(TmamVerdictView.ToneSolved, view.Tone);
        Assert.Equal(2, view.Rank, "rank 应为 2（尾部两次顶针）");
        Assert.Equal(2, view.PinBound, "pin_bound 应为 2");
    }

    /// <summary>
    /// 规则 A 反例：第 1 象限违反列内铁律。Solver4 已知结论：不可做 / ruleA。
    /// </summary>
    public static void RuleAViolationIsUnsolvable()
    {
        const string code = "--------:--------:P-------:--------:CuCuCuCu";

        TmamVerdictView view = Evaluate(code);

        Assert.False(view.IsSolved, "不应判可做");
        Assert.Equal("不可做", view.OutcomeText);
        Assert.Equal(TmamVerdictView.ToneUnsolvable, view.Tone);
        Assert.Equal("规则 A", view.FailStage);
        Assert.Equal(0, view.RecipeSteps.Count, "不可做时没有配方步骤");

        Console.WriteLine($"        （失败阶段 {view.FailStage}；原因 {view.Reason}）");
    }

    /// <summary>
    /// 非 4 象限：直接给「仅支持 4 象限」，不调用求解器、不抛异常。
    /// </summary>
    public static void NonFourQuadrantsIsUnsupported()
    {
        var document = new ShapeDocument(3, 6);

        TmamVerdictView view = TmamVerdictService.Evaluate(document);

        Assert.False(view.IsSolved, "6 象限不应判可做");
        Assert.False(view.IsSupported, "6 象限不在覆盖范围内");
        Assert.Equal("不支持", view.OutcomeText);
        Assert.Equal(TmamVerdictView.ToneMuted, view.Tone);
        Assert.True(
            view.Reason.Contains("仅支持 4 象限", StringComparison.Ordinal),
            "原因应写明仅支持 4 象限：" + view.Reason);
        Assert.Equal(0, view.Rank);
        Assert.Equal(0, view.PinBound);
        Assert.Equal(0, view.RecipeSteps.Count);

        Console.WriteLine($"        （{view.OutcomeText}；{view.Reason}）");
    }

    /// <summary>
    /// 折叠摘要：可做时带 rank / pin_bound，其它结论只带结论与耗时。
    /// </summary>
    public static void SummaryAndToneMatchOutcome()
    {
        var solved = new TmamVerdictView(
            "可做",
            true,
            2,
            2,
            null,
            "ok",
            new[] { "顶针", "顶针", "交换起点" },
            12.34)
        {
            Tone = TmamVerdictView.ToneSolved
        };

        Assert.True(
            solved.Summary.Contains("rank 2", StringComparison.Ordinal) &&
            solved.Summary.Contains("pin_bound 2", StringComparison.Ordinal),
            "可做摘要应带 rank / pin_bound：" + solved.Summary);
        Assert.True(
            solved.ElapsedText.Contains("12.3", StringComparison.Ordinal),
            "耗时文本应保留一位小数：" + solved.ElapsedText);
        Assert.Equal(3, solved.RecipeSteps.Count);

        var unsupported = new TmamVerdictView(
            "不支持",
            false,
            0,
            0,
            null,
            "仅支持 4 象限（当前 6 象限）。",
            Array.Empty<string>(),
            0.4)
        {
            Tone = TmamVerdictView.ToneMuted,
            IsSupported = false
        };

        Assert.True(
            unsupported.Summary.Contains("仅支持 4 象限", StringComparison.Ordinal),
            "不支持摘要应写明仅支持 4 象限：" + unsupported.Summary);
        Assert.False(unsupported.HasRecipeSteps, "不支持时没有配方步骤");
    }

    /// <summary>
    /// 4 层满晶体：配方面板默认平铺后应为 17 步，
    /// 左 / 右两个交换子配方各 8 步，并且都带前态缩略图（第一步除外）。
    /// </summary>
    public static void FourLayerStepsAreFlattenedWithPreStates()
    {
        const string code = "CuCuCuCu:CuCuCuCu:CuCuCuCu:--------";

        TmamVerdictView view = Evaluate(code);

        Assert.True(view.IsSolved, "应判可做：" + view.Reason);
        Assert.Equal(17, view.Steps.Count, "4 层用例应为 17 步");
        Assert.Equal(view.RecipeSteps.Count, view.Steps.Count, "文字步骤与详细步骤条数必须一致");

        for (int index = 0; index < view.Steps.Count; index++)
        {
            Assert.Equal(index + 1, view.Steps[index].Index, "序号应从 1 连续递增");
        }

        Assert.Equal("左半边", view.Steps[0].Block, "前 8 步属于左半边子配方");
        Assert.Equal("右半边", view.Steps[8].Block, "后 8 步属于右半边子配方");
        Assert.NotEqual(view.Steps[0].Block, view.Steps[8].Block,
            "两段子配方必须有块标签，不能再显示成连续重复块");

        int withInput = view.Steps.Count(step => step.Input is not null);

        Assert.True(withInput >= 14, "绝大多数步骤应能拿到前态；实际 " + withInput);
        Assert.True(view.Steps[0].Input is null, "交换链第一步没有前态");
        Assert.True(view.Steps[1].Input is not null, "第二步的前态是第一步产物");

        Console.WriteLine(
            $"        （4 层：{view.Steps.Count} 步；" +
            $"带前态 {withInput} 步；块 {view.Steps[0].Block}/{view.Steps[8].Block}）");
    }

    /// <summary>
    /// 5 层两针用例：19 步，末尾两步是顶针，顶针带前态；
    /// 两个交换子配方各有块标签。
    /// </summary>
    public static void FiveLayerStepsEndWithTwoPins()
    {
        const string code = "--P-P---:--P-P---:--CuCu--:Cucr----:cr----Cu";

        TmamVerdictView view = Evaluate(code);

        Assert.True(view.IsSolved, "应判可做：" + view.Reason);
        Assert.Equal(19, view.Steps.Count, "5 层用例应为 19 步");

        Assert.Equal(TmamRecipeStepView.KindPin, view.Steps[^2].Kind, "倒数第二步应是顶针");
        Assert.Equal(TmamRecipeStepView.KindPin, view.Steps[^1].Kind, "最后一步应是顶针");
        Assert.Equal("顶针", view.Steps[^1].Title);
        Assert.True(view.Steps[^1].HasInput, "顶针必须能显示前态");
        Assert.False(view.Steps[^1].IsReference, "顶针不是重复引用占位");

        Assert.True(
            view.Steps.Any(step => step.Kind == TmamRecipeStepView.KindExchange),
            "应能看到交换工序");
        Assert.True(
            view.Steps.All(step => step.Kind is not TmamRecipeStepView.KindWaste ||
                                   step.IsWaste),
            "废料步骤必须带 IsWaste 标记");

        Console.WriteLine(
            $"        （5 层：{view.Steps.Count} 步；末两步 {view.Steps[^2].Title}/" +
            $"{view.Steps[^1].Title}；前态 {view.Steps[^2].Input?.LayerCount} 层）");
    }

    /// <summary>
    /// 同一个子配方节点被引用两次时只展开一次，第二次输出「见第 n 步」。
    /// </summary>
    public static void SharedRecipeNodeIsExpandedOnce()
    {
        ShapeDocument shape = Parse(
            "CrCu----:CuCu----:--Cu----:CuCu----:--------:crcr----:P-cr----:Cucr----");

        var leafSteps = new[]
        {
            new RecipeStep("制作半边", shape)
        };

        Recipe leaf = Recipe.CreateExchange(shape, leafSteps);

        Recipe first = Recipe.Pin(leaf, shape);
        Recipe second = Recipe.Pin(leaf, shape);

        var details = new Solver4SwapDetails(
            0,
            shape,
            shape,
            shape,
            shape,
            shape,
            shape,
            null,
            Solver4HalfKind.PillarPieces,
            Solver4HalfKind.PillarPieces);

        Recipe root = Recipe.CreateSolver4Swap(
            shape,
            new[] { first, second },
            details);

        IReadOnlyList<RecipeStepInfo> steps = Replay.FlattenDetailed(root);

        // 制作（1）→ 顶针（2）→ 见第 1 步（3）→ 顶针（4）→ 交换起点（5）
        Assert.Equal(5, steps.Count, "共享子配方只应展开一次");
        Assert.Equal("见第 1 步", steps[2].Title);
        Assert.Equal(1, steps[2].SeeStep);
        Assert.True(steps[2].Input is null, "引用步骤不重复画预览");
        Assert.Equal("右半边", steps[2].Block, "第二次引用仍属于右半边块");

        Console.WriteLine(
            $"        （共享子配方：{steps.Count} 步；" +
            $"第 3 步 = {steps[2].Title}）");
    }

    /// <summary>按短代码建图形（与 Evaluate 同一入口）。</summary>
    private static ShapeDocument Parse(
        string code)
    {
        int layers = Math.Max(1, code.Split(':').Length);

        var config = new ShapeConfig(layers, 4);

        return ShapeBridge.ToDocument(
            ShapeBridge.FromShortCode(code, config),
            config);
    }

    /// <summary>按短代码建图形并跑一次服务层判定，顺便打印页面会显示的值。</summary>
    private static TmamVerdictView Evaluate(
        string code)
    {
        int layers = Math.Max(1, code.Split(':').Length);

        var config = new ShapeConfig(layers, 4);

        ShapeDocument document = ShapeBridge.ToDocument(
            ShapeBridge.FromShortCode(code, config),
            config);

        TmamVerdictView view = TmamVerdictService.Evaluate(document);

        Console.WriteLine(
            $"        （{code} → {view.OutcomeText}；rank {view.Rank}；" +
            $"pin_bound {view.PinBound}；{view.FailStage ?? "—"}；" +
            $"{view.ElapsedText}；{view.RecipeSteps.Count} 步）");

        return view;
    }
}
