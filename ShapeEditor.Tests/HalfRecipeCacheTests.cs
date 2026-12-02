using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Tests;

/// <summary>
/// 半形配方缓存（<see cref="HalfRecipeCache"/>）的语义与容量测试。
///
/// <para>
/// 验收口径：缓存只允许改变速度，不允许改变任何判定与配方内容。
/// 所以这里的核心用例都是「关缓存跑一遍 → 开缓存跑一遍」逐条对照
/// （判定码 + 失败阶段 + 配方树逐格），再加上线程安全、容量上限、
/// 颜色参与 key、默认关闭内部自检这几项。
/// </para>
/// </summary>
internal static class HalfRecipeCacheTests
{
    /// <summary>
    /// 关 / 开缓存逐条对照：判定码、失败阶段、配方树必须完全一致，
    /// 且每条 Solved 配方仍要经外层 <see cref="Replay.Verify"/> 真实回放。
    /// </summary>
    public static void CacheOffAndOnAgreeOnVerdicts()
    {
        List<(ShapeConfig Config, ulong Value)> corpus = BuildCorpus();

        var before = new List<byte>();
        var recipes = new List<Recipe?>();

        HalfRecipeCache.Enabled = false;
        HalfRecipeCache.Clear();

        try
        {
            foreach ((ShapeConfig config, ulong value) in corpus)
            {
                ShapeDocument document = ShapeBridge.ToDocument(value, config);

                Solver4Verdict verdict = Solver4.Solve(document);

                before.Add(Pack(verdict));
                recipes.Add(verdict.Recipe);
            }
        }
        finally
        {
            HalfRecipeCache.Enabled = true;
            HalfRecipeCache.Clear();
        }

        try
        {
            for (int index = 0; index < corpus.Count; index++)
            {
                (ShapeConfig config, ulong value) = corpus[index];

                ShapeDocument document = ShapeBridge.ToDocument(value, config);

                Solver4Verdict verdict = Solver4.Solve(document);

                Assert.Equal(
                    before[index],
                    Pack(verdict),
                    $"第 {index} 条判定不一致：缓存前 {before[index]}，缓存后 {Pack(verdict)}");

                SameRecipe(recipes[index], verdict.Recipe, $"第 {index} 条");

                if (verdict.Recipe is not null)
                {
                    Assert.True(
                        Replay.Verify(
                            verdict.Recipe,
                            document,
                            out IReadOnlyList<string> errors),
                        "外层回放失败：" + string.Join("；", errors));
                }
            }
        }
        finally
        {
            HalfRecipeCache.Enabled = true;
            HalfRecipeCache.ResetLimits();
        }
    }

    /// <summary>同一批图形再跑一遍：必须几乎全部命中，且配方仍然逐条一致。</summary>
    public static void SecondPassHitsCacheAndKeepsRecipes()
    {
        List<(ShapeConfig Config, ulong Value)> corpus = BuildCorpus();

        var first = new List<Recipe?>();

        HalfRecipeCache.Enabled = true;
        HalfRecipeCache.Clear();

        try
        {
            foreach ((ShapeConfig config, ulong value) in corpus)
            {
                first.Add(Solver4.Solve(ShapeBridge.ToDocument(value, config)).Recipe);
            }

            HalfRecipeCacheStats warm = HalfRecipeCache.Snapshot();

            for (int index = 0; index < corpus.Count; index++)
            {
                (ShapeConfig config, ulong value) = corpus[index];

                SameRecipe(
                    first[index],
                    Solver4.Solve(ShapeBridge.ToDocument(value, config)).Recipe,
                    $"第二轮第 {index} 条");
            }

            HalfRecipeCacheStats replayed = HalfRecipeCache.Snapshot();

            Assert.True(warm.Lookups > 0, "第一轮竟然没有查询缓存");

            Assert.True(
                replayed.Hits > warm.Hits,
                "第二轮没有命中缓存（命中数没有增长）");

            // 第二轮新增的命中数应该接近新增的查询数：缓存真的挡住了重复搜索。
            long newHits = replayed.Hits - warm.Hits;
            long newLookups = replayed.Lookups - warm.Lookups;

            Assert.True(
                newLookups > 0 && newHits * 2 >= newLookups,
                $"第二轮命中率过低：{newHits}/{newLookups}");
        }
        finally
        {
            HalfRecipeCache.Enabled = true;
            HalfRecipeCache.Clear();
            HalfRecipeCache.ResetLimits();
        }
    }

    /// <summary>「不可构造」的否定结果也会被缓存：连查两次只算一次未命中。</summary>
    public static void NegativeResultsAreCached()
    {
        ShapeDocument half = FindUnconstructibleHalf();

        HalfRecipeCache.Enabled = true;
        HalfRecipeCache.Clear();

        try
        {
            Assert.False(
                ExchangeChain.TryBuild(half, out Recipe? first),
                "这条半边应该是不可构造的");
            Assert.True(first is null, "失败时不应该给配方");

            HalfRecipeCacheStats afterMiss = HalfRecipeCache.Snapshot();

            Assert.Equal(1L, afterMiss.Misses, "第一次查询应当未命中");
            Assert.Equal(1L, afterMiss.Stores, "失败结果也应当写入缓存");

            Assert.False(
                ExchangeChain.TryBuild(half, out Recipe? second),
                "缓存的否定结果必须仍是失败");

            HalfRecipeCacheStats afterHit = HalfRecipeCache.Snapshot();

            Assert.Equal(1L, afterHit.Misses, "第二次查询不应再算未命中");
            Assert.Equal(1L, afterHit.Hits, "第二次查询应当命中");
            Assert.Equal(1L, afterHit.NegativeHits, "命中的是否定结果");
            Assert.True(second is null, "否定结果不能带配方");
        }
        finally
        {
            HalfRecipeCache.Enabled = true;
            HalfRecipeCache.Clear();
            HalfRecipeCache.ResetLimits();
        }
    }

    /// <summary>多线程并发查询：每条结果都与串行基准逐格一致，不抛异常。</summary>
    public static void CacheIsThreadSafe()
    {
        List<ShapeDocument> halves = BuildHalfCorpus();

        var expectedOk = new bool[halves.Count];
        var expectedRecipe = new Recipe?[halves.Count];

        HalfRecipeCache.Enabled = false;
        HalfRecipeCache.Clear();

        try
        {
            for (int index = 0; index < halves.Count; index++)
            {
                expectedOk[index] = ExchangeChain.TryBuild(
                    halves[index],
                    out Recipe? recipe);

                expectedRecipe[index] = recipe;
            }
        }
        finally
        {
            HalfRecipeCache.Enabled = true;
            HalfRecipeCache.Clear();
        }

        try
        {
            // 先并发跑一遍，再并发跑一遍：第二遍大量命中，命中 / 未命中的结果必须一致。
            for (int round = 0; round < 2; round++)
            {
                var actualOk = new bool[halves.Count];
                var actualRecipe = new Recipe?[halves.Count];

                System.Threading.Tasks.Parallel.For(
                    0,
                    halves.Count,
                    new System.Threading.Tasks.ParallelOptions
                    {
                        MaxDegreeOfParallelism = 4
                    },
                    index =>
                    {
                        actualOk[index] = ExchangeChain.TryBuild(
                            halves[index],
                            out Recipe? recipe);

                        actualRecipe[index] = recipe;
                    });

                for (int index = 0; index < halves.Count; index++)
                {
                    Assert.Equal(
                        expectedOk[index],
                        actualOk[index],
                        $"第 {round} 轮第 {index} 条结论不一致");

                    SameRecipe(
                        expectedRecipe[index],
                        actualRecipe[index],
                        $"第 {round} 轮第 {index} 条");
                }
            }

            HalfRecipeCacheStats stats = HalfRecipeCache.Snapshot();

            Assert.True(stats.Lookups >= halves.Count * 2, "并发查询次数不对");
            Assert.True(stats.Hits > 0, "并发第二轮应当命中缓存");
            Assert.True(
                stats.Entries <= HalfRecipeCache.MaxEntries,
                "条目数超过容量上限");
        }
        finally
        {
            HalfRecipeCache.Enabled = true;
            HalfRecipeCache.Clear();
            HalfRecipeCache.ResetLimits();
        }
    }

    /// <summary>容量上限（条目数与估算字节）必须真的生效，且清理后结果不变。</summary>
    public static void CapacityLimitsAreEnforced()
    {
        List<ShapeDocument> halves = BuildHalfCorpus();

        const int entries = 32;
        const long bytes = 4L * 1024 * 1024;

        HalfRecipeCache.Configure(entries, bytes);

        try
        {
            foreach (ShapeDocument half in halves)
            {
                ExchangeChain.TryBuild(half, out _);

                HalfRecipeCacheStats stats = HalfRecipeCache.Snapshot();

                Assert.True(
                    stats.Entries <= entries,
                    $"条目数 {stats.Entries} 超过上限 {entries}");

                Assert.True(
                    stats.EstimatedBytes <= bytes,
                    $"估算占用 {stats.EstimatedBytes} 超过上限 {bytes}");
            }

            HalfRecipeCacheStats final = HalfRecipeCache.Snapshot();

            Assert.True(final.Evictions > 0, "条目数超过上限时应当发生过清理");

            // 清理只丢缓存，不改变结论：逐条与关缓存时对照。
            var expected = new List<(bool Ok, Recipe? Recipe)>();

            HalfRecipeCache.Enabled = false;

            try
            {
                foreach (ShapeDocument half in halves)
                {
                    expected.Add((
                        ExchangeChain.TryBuild(half, out Recipe? built),
                        built));
                }
            }
            finally
            {
                HalfRecipeCache.Enabled = true;
            }

            for (int index = 0; index < halves.Count; index++)
            {
                bool actualOk = ExchangeChain.TryBuild(halves[index], out Recipe? actual);

                Assert.Equal(expected[index].Ok, actualOk, "清理后结论改变");
                SameRecipe(expected[index].Recipe, actual, "清理后配方");
            }
        }
        finally
        {
            HalfRecipeCache.ResetLimits();
            HalfRecipeCache.Enabled = true;
            HalfRecipeCache.Clear();
        }
    }

    /// <summary>颜色也是 key 的一部分：同形不同色的半边不能互相命中。</summary>
    public static void ColorsArePartOfTheKey()
    {
        ShapeDocument half = FindConstructibleHalfWithCrystal();

        ShapeDocument recolored = half.Clone();
        bool changed = false;

        for (int layer = 0; layer < recolored.LayerCount && !changed; layer++)
        {
            for (int part = 0; part < recolored.PartCount && !changed; part++)
            {
                if (recolored[layer, part].Type == CellType.Crystal)
                {
                    recolored[layer, part].SetColor('g');
                    changed = true;
                }
            }
        }

        Assert.True(changed, "样例半边里没有晶体，无法测试颜色区分");

        HalfRecipeCache.Enabled = true;
        HalfRecipeCache.Clear();

        try
        {
            Assert.True(
                ExchangeChain.TryBuild(half, out Recipe? first),
                "原色半边应当可构造");

            Assert.True(
                ExchangeChain.TryBuild(recolored, out Recipe? second),
                "改色后的半边应当仍然可构造（颜色不参与交换链判定）");

            Assert.True(
                ShapeOps.Same(first!.Shape, half),
                "缓存把原色半边的配方串给了别的图形");

            Assert.True(
                ShapeOps.Same(second!.Shape, recolored),
                "改色半边命中了错误缓存（颜色没有参与 key）");

            Assert.False(
                ShapeOps.Same(first.Shape, second.Shape),
                "两种颜色的配方不应逐格相同");
        }
        finally
        {
            HalfRecipeCache.Enabled = true;
            HalfRecipeCache.Clear();
            HalfRecipeCache.ResetLimits();
        }
    }

    /// <summary>
    /// 默认关闭内部自检：<see cref="Solver4Options.Default"/> 不再重复回放，
    /// 但外层 <see cref="Replay.Verify"/> 仍然能真实回放每条 Solved 配方；
    /// 打开内部自检时结论不变。
    /// </summary>
    public static void DefaultSkipsInternalVerifyButOuterReplayCovers()
    {
        Assert.False(
            Solver4Options.Default.SelfVerify,
            "默认应当在 Solver4 内部关闭自检（由外层回放兜底）");

        // 4q5l「必用两次尾针」的见证（与 Solver4Tests 同一份语料）。
        ShapeDocument target = FromShortCode(
            "--P-P---:--P-P---:--CuCu--:Cucr----:cr----Cu");

        Solver4Verdict plain = Solver4.Solve(target);

        Assert.Equal(Solver4Outcome.Solved, plain.Outcome, plain.Reason);
        Assert.True(plain.Recipe is not null, "没有配方");

        // 外层回放：每条 Solved 配方至少被真实回放一次。
        Assert.True(
            Replay.Verify(plain.Recipe!, target, out IReadOnlyList<string> errors),
            "外层回放失败：" + string.Join("；", errors));

        Solver4Verdict selfVerified = Solver4.Solve(
            target,
            new Solver4Options { SelfVerify = true });

        Assert.Equal(plain.Outcome, selfVerified.Outcome, "打开内部自检后结论改变");
        SameRecipe(plain.Recipe, selfVerified.Recipe, "内部自检前后的配方");
    }

    #region 语料

    /// <summary>
    /// 对照语料：4q2l 全枚举抽样（含不可制作）+ 4q4l / 4q5l 规则 A 约束抽样。
    /// 与探针的抽样器一致，保证和批量校验跑的是同一类图形。
    /// </summary>
    private static List<(ShapeConfig Config, ulong Value)> BuildCorpus()
    {
        var corpus = new List<(ShapeConfig, ulong)>();

        var twoLayers = new ShapeConfig(2, 4);

        for (ulong value = 0; value < 1UL << 16; value += 256)
        {
            corpus.Add((twoLayers, value));
        }

        foreach (int layers in new[] { 4, 5 })
        {
            var config = new ShapeConfig(layers, 4);

            foreach (ulong value in Solver4Probe.Sample(64, config, layers * 7919, out _))
            {
                corpus.Add((config, value));
            }
        }

        return corpus;
    }

    /// <summary>
    /// <c>--fast</c>（<see cref="Solver4Options.BuildHalfRecipes"/> = false）就是「只判定」：
    /// 半形按定理判据（每列规则 A + 整半稳定）判定，<b>一次都不调用
    /// <see cref="ExchangeChain.TryBuild"/></b>，配方里两个半形是 Atom，
    /// 交换节点保留、外层真实回放通过。
    /// </summary>
    public static void FastModeNeverCallsExchangeChain()
    {
        // 只用 4q4l / 4q5l（定理覆盖的层高）；4q2l 等层高 --fast 仍走原路径，不在本用例范围。
        var corpus = new List<(ShapeConfig Config, ulong Value)>();

        foreach (int layers in new[] { 4, 5 })
        {
            var config = new ShapeConfig(layers, 4);

            foreach (ulong value in Solver4Probe.Sample(48, config, layers * 104729, out _))
            {
                corpus.Add((config, value));
            }
        }

        HalfRecipeCache.Enabled = true;
        HalfRecipeCache.Clear();

        try
        {
            int solved = 0;

            foreach ((ShapeConfig config, ulong value) in corpus)
            {
                ShapeDocument document = ShapeBridge.ToDocument(value, config);

                Solver4Verdict verdict = Solver4.Solve(
                    document,
                    new Solver4Options { BuildHalfRecipes = false });

                if (!verdict.IsSolved)
                {
                    continue;
                }

                solved++;

                Assert.True(
                    Replay.Verify(
                        verdict.Recipe!,
                        document,
                        out IReadOnlyList<string> errors),
                    "--fast 的配方回放失败：" + string.Join("；", errors));

                // 半形叶子必须是 Atom（没有子配方），且整棵树里不允许有交换链叶子。
                Assert.False(
                    HasKind(verdict.Recipe!, RecipeKind.Exchange),
                    "--fast 的配方里出现了 ExchangeChain 构造的半形叶子");

                if (verdict.Recipe!.Solver4Swap is { } swap)
                {
                    Assert.Equal(2, verdict.Recipe.Inputs.Count, "交换起点应当有两个半形输入");

                    foreach (Recipe input in verdict.Recipe.Inputs)
                    {
                        Assert.Equal(RecipeKind.Atom, input.Kind, "半形输入应当是 Atom");
                        Assert.True(input.Atom is not null, "半形输入缺少原子说明");
                        Assert.True(
                            ShapeOps.Same(
                                input.Shape,
                                swap.LeftHalf) ||
                            ShapeOps.Same(
                                input.Shape,
                                swap.RightHalf),
                            "半形输入与交换起点的两半对不上");
                    }
                }
            }

            Assert.True(solved > 0, "语料里没有解出来的图形，测试没有意义");

            HalfRecipeCacheStats stats = HalfRecipeCache.Snapshot();

            Assert.Equal(
                0L,
                stats.Lookups,
                "--fast 仍然调用 ExchangeChain（缓存查询数不为 0）");
        }
        finally
        {
            HalfRecipeCache.Enabled = true;
            HalfRecipeCache.Clear();
            HalfRecipeCache.ResetLimits();
        }
    }

    /// <summary>半边语料：从 4q4l / 4q5l 抽样里取两列半边（含可构造与不可构造）。</summary>
    private static List<ShapeDocument> BuildHalfCorpus()
    {
        var halves = new List<ShapeDocument>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (int layers in new[] { 4, 5 })
        {
            var config = new ShapeConfig(layers, 4);

            foreach (ulong value in Solver4Probe.Sample(48, config, layers * 104729, out _))
            {
                ShapeDocument document = ShapeBridge.ToDocument(value, config);

                for (int start = 0; start < 4; start += 2)
                {
                    ShapeDocument half = ShapeOps.Project(document, start, 2);

                    if (seen.Add(Solver4Text.Describe(half)))
                    {
                        halves.Add(half);
                    }
                }
            }
        }

        return halves;
    }

    private static ShapeDocument FindUnconstructibleHalf()
    {
        foreach (ShapeDocument half in BuildHalfCorpus())
        {
            if (!ExchangeChain.TryBuild(half, out _))
            {
                return half;
            }
        }

        throw new InvalidOperationException("语料里找不到不可构造的半边");
    }

    private static ShapeDocument FindConstructibleHalfWithCrystal()
    {
        foreach (ShapeDocument half in BuildHalfCorpus())
        {
            bool hasCrystal = false;

            for (int layer = 0; layer < half.LayerCount && !hasCrystal; layer++)
            {
                for (int part = 0; part < half.PartCount; part++)
                {
                    if (half[layer, part].Type == CellType.Crystal)
                    {
                        hasCrystal = true;
                        break;
                    }
                }
            }

            if (hasCrystal && ExchangeChain.TryBuild(half, out _))
            {
                return half;
            }
        }

        throw new InvalidOperationException("语料里找不到含晶体且可构造的半边");
    }

    private static ShapeDocument FromShortCode(string code)
    {
        int layers = Math.Max(1, code.Split(':').Length);

        var config = new ShapeConfig(layers, 4);

        return ShapeBridge.ToDocument(
            ShapeBridge.FromShortCode(code, config),
            config);
    }

    #endregion

    #region 判定码 / 配方逐格对照

    /// <summary>与探针一致的判定码：结论 × 8 + 失败阶段。</summary>
    private static byte Pack(Solver4Verdict verdict)
    {
        return (byte)((int)verdict.Outcome * 8 + (int)verdict.FailStage);
    }

    private static void SameRecipe(
        Recipe? left,
        Recipe? right,
        string path)
    {
        if (left is null || right is null)
        {
            Assert.True(
                left is null && right is null,
                $"{path}：配方存在性不一致（左 {(left is null ? "无" : "有")}，右 {(right is null ? "无" : "有")}）");

            return;
        }

        Assert.Equal(left.Kind, right.Kind, $"{path}：工序类型不一致");
        Assert.Equal(left.Rank, right.Rank, $"{path}：rank 不一致");
        Assert.Equal(left.Rotation, right.Rotation, $"{path}：Rotation 不一致");
        Assert.Equal(left.CutRotation, right.CutRotation, $"{path}：CutRotation 不一致");

        SameShape(left.Shape, right.Shape, path + ".Shape");
        SameShape(left.Block, right.Block, path + ".Block");

        Assert.Equal(
            left.Steps.Count,
            right.Steps.Count,
            $"{path}：步骤数不一致");

        for (int index = 0; index < left.Steps.Count; index++)
        {
            RecipeStep stepLeft = left.Steps[index];
            RecipeStep stepRight = right.Steps[index];

            Assert.Equal(
                stepLeft.Title,
                stepRight.Title,
                $"{path}.Steps[{index}]：步骤名不一致");

            Assert.Equal(
                stepLeft.IsWaste,
                stepRight.IsWaste,
                $"{path}.Steps[{index}]：废料标记不一致");

            SameShape(
                stepLeft.Shape,
                stepRight.Shape,
                $"{path}.Steps[{index}].Shape");
        }

        Assert.Equal(
            left.Inputs.Count,
            right.Inputs.Count,
            $"{path}：输入数不一致");

        for (int index = 0; index < left.Inputs.Count; index++)
        {
            SameRecipe(
                left.Inputs[index],
                right.Inputs[index],
                $"{path}.Inputs[{index}]");
        }

        SameRecipe(left.BlockRecipe, right.BlockRecipe, path + ".BlockRecipe");

        SameAtom(left.Atom, right.Atom, path + ".Atom");
        SameExchange(left.Exchange, right.Exchange, path + ".Exchange");
        SameSwap(left.Solver4Swap, right.Solver4Swap, path + ".Swap");
        SameHalfAssembly(
            left.HalfAssembly,
            right.HalfAssembly,
            path + ".HalfAssembly");
    }

    private static void SameShape(
        ShapeDocument? left,
        ShapeDocument? right,
        string path)
    {
        Assert.True(
            ShapeOps.Same(left, right),
            $"{path}：图形不一致" +
            (left is null || right is null
                ? string.Empty
                : $"\n  左 {Solver4Text.Describe(left)}\n  右 {Solver4Text.Describe(right)}"));
    }

    private static bool HasKind(Recipe recipe, RecipeKind kind)
    {
        if (recipe.Kind == kind)
        {
            return true;
        }

        foreach (Recipe input in recipe.Inputs)
        {
            if (HasKind(input, kind))
            {
                return true;
            }
        }

        return recipe.BlockRecipe is not null &&
               HasKind(recipe.BlockRecipe, kind);
    }

    private static void SameAtom(
        Solver4AtomDetails? left,
        Solver4AtomDetails? right,
        string path)
    {
        if (left is null || right is null)
        {
            Assert.True(left is null && right is null, $"{path}：原子明细存在性不一致");
            return;
        }

        Assert.Equal(left.Note, right.Note, $"{path}：说明不一致");
        Assert.Equal(left.Kind, right.Kind, $"{path}：证据等级不一致");
    }

    private static void SamePiece(
        ExchangePiece left,
        ExchangePiece right,
        string path)
    {
        SameShape(left.Raw, right.Raw, path + ".Raw");
        SameShape(left.Rotated, right.Rotated, path + ".Rotated");
    }

    private static void SameHalf(
        ExchangeHalf left,
        ExchangeHalf right,
        string path)
    {
        SameShape(left.Raw, right.Raw, path + ".Raw");
        SameShape(left.Result, right.Result, path + ".Result");
        SameShape(left.Waste, right.Waste, path + ".Waste");
    }

    private static void SameExchange(
        ExchangeDetails? left,
        ExchangeDetails? right,
        string path)
    {
        if (left is null || right is null)
        {
            Assert.True(left is null && right is null, $"{path}：交换明细存在性不一致");
            return;
        }

        Assert.Equal(left.Axis, right.Axis, $"{path}：轴不一致");
        Assert.Equal(left.LeftSplit, right.LeftSplit, $"{path}：左切点不一致");
        Assert.Equal(left.RightSplit, right.RightSplit, $"{path}：右切点不一致");

        SamePiece(left.P1, right.P1, path + ".P1");
        SamePiece(left.P2, right.P2, path + ".P2");
        SamePiece(left.P3, right.P3, path + ".P3");
        SamePiece(left.P4, right.P4, path + ".P4");
        SameHalf(left.Left, right.Left, path + ".Left");
        SameHalf(left.Right, right.Right, path + ".Right");
        SameShape(left.Product, right.Product, path + ".Product");
        SameShape(left.Waste, right.Waste, path + ".Waste");
    }

    private static void SameSwap(
        Solver4SwapDetails? left,
        Solver4SwapDetails? right,
        string path)
    {
        if (left is null || right is null)
        {
            Assert.True(left is null && right is null, $"{path}：交换起点明细存在性不一致");
            return;
        }

        Assert.Equal(left.Axis, right.Axis, $"{path}：轴不一致");
        Assert.Equal(left.LeftKind, right.LeftKind, $"{path}：左半证据不一致");
        Assert.Equal(left.RightKind, right.RightKind, $"{path}：右半证据不一致");

        SameShape(left.Operand, right.Operand, path + ".Operand");
        SameShape(left.LeftHalf, right.LeftHalf, path + ".LeftHalf");
        SameShape(left.RightHalf, right.RightHalf, path + ".RightHalf");
        SameShape(left.LeftStart, right.LeftStart, path + ".LeftStart");
        SameShape(left.RightStart, right.RightStart, path + ".RightStart");
        SameShape(left.Product, right.Product, path + ".Product");
        SameShape(left.Waste, right.Waste, path + ".Waste");
    }

    private static void SameHalfAssembly(
        HalfAssemblyDetails? left,
        HalfAssemblyDetails? right,
        string path)
    {
        if (left is null || right is null)
        {
            Assert.True(
                left is null && right is null,
                $"{path}：半边装配明细存在性不一致");

            return;
        }

        Assert.Equal(left.Axis, right.Axis, $"{path}：轴不一致");
        Assert.Equal(left.HalfWidth, right.HalfWidth, $"{path}：半边宽度不一致");
        Assert.Equal(left.Direction, right.Direction, $"{path}：方向不一致");
        Assert.Equal(left.FinalRotation, right.FinalRotation, $"{path}：回转量不一致");

        SameRecipe(left.LeftRecipe, right.LeftRecipe, path + ".LeftRecipe");
        SameRecipe(left.RightRecipe, right.RightRecipe, path + ".RightRecipe");
        SameShape(left.LeftInput, right.LeftInput, path + ".LeftInput");
        SameShape(left.RightInput, right.RightInput, path + ".RightInput");
        SameShape(left.LeftHalf, right.LeftHalf, path + ".LeftHalf");
        SameShape(left.RightHalf, right.RightHalf, path + ".RightHalf");
        SameShape(left.Product, right.Product, path + ".Product");
        SameShape(left.Waste, right.Waste, path + ".Waste");
    }

    #endregion
}
