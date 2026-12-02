using System.IO;
using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Tests;

/// <summary>
/// 半边白名单（数据集 <c>halves.bin</c>）的单元测试。
///
/// <para>覆盖：bin 读取与规格、key 归一化（左右翻转 / 朝向）、
/// 命中 ⇒ 可造、未命中 ⇒ 不可造、以及白名单路径下顶层真实 Cut + Exchange 回放仍然通过。</para>
/// </summary>
internal static class HalfWhitelistTests
{
    /// <summary>读 bin：条数 / 规格正确；文件缺失与空表都报错。</summary>
    public static void LoadReadsBinAndValidates()
    {
        string directory = CreateTempDirectory(nameof(LoadReadsBinAndValidates));

        try
        {
            var config = new ShapeConfig(4, 4);

            ulong first = ExpectedKey(config, "T...", "T...");
            ulong second = ExpectedKey(config, "P...", "c...");

            string path = Path.Combine(directory, "halves.bin");

            using (var writer = new ShapeSetBinWriter(
                       path,
                       config,
                       ShapeSetFlags.Sorted | ShapeSetFlags.Unique))
            {
                writer.Write(first);
                writer.Write(second);
            }

            HalfWhitelist whitelist = HalfWhitelist.Load(path);

            Assert.Equal(2, whitelist.Count, "白名单条数不对");
            Assert.Equal(4, whitelist.Config.Layer, "白名单层数不对");
            Assert.Equal(4, whitelist.Config.Part, "白名单象限数不对");

            ShapeDocument hit = HalfFromColumns(config, 0, "T...", "T...");
            ShapeDocument miss = HalfFromColumns(config, 0, "T...", ".T..");

            Assert.True(whitelist.Contains(hit, 0), "表里的半边没有命中");
            Assert.False(whitelist.Contains(miss, 0), "表外的半边不应命中");

            Assert.Equal(1L, whitelist.Hits, "命中计数不对");
            Assert.Equal(1L, whitelist.Misses, "未命中计数不对");

            whitelist.ResetCounters();
            Assert.Equal(0L, whitelist.Hits, "计数没有清零");

            Assert.Throws<FileNotFoundException>(
                () => HalfWhitelist.Load(Path.Combine(directory, "missing.bin")),
                "文件缺失时没有报错");

            string emptyPath = Path.Combine(directory, "empty.bin");

            using (var writer = new ShapeSetBinWriter(
                       emptyPath,
                       config,
                       ShapeSetFlags.Sorted | ShapeSetFlags.Unique))
            {
                // 故意不写任何记录。
            }

            Assert.Throws<InvalidDataException>(
                () => HalfWhitelist.Load(emptyPath),
                "空表没有报错");
        }
        finally
        {
            TryDelete(directory);
        }
    }

    /// <summary>
    /// key 与「左右翻转」和「半边朝向」无关：
    /// <c>EquivalentHalveValue</c> 把两列的左右顺序归一化，<c>start = 2</c> 会先转回 q0/q1。
    /// </summary>
    public static void KeyIgnoresMirrorAndOrientation()
    {
        var config = new ShapeConfig(4, 4);

        string left = "T.c.";
        string right = "P.T.";

        ulong key = ExpectedKey(config, left, right);

        Assert.Equal(
            key,
            KeyOfHalf(config, HalfFromColumns(config, 0, left, right), 0, "mirror-left"),
            "左半边 key 与自算值不一致");

        Assert.Equal(
            key,
            KeyOfHalf(config, HalfFromColumns(config, 0, right, left), 0, "mirror-right"),
            "两列交换后 key 变了（EquivalentHalveValue 应取翻转最小值）");

        // 同一个半边放在 q2/q3：先转回 q0/q1 再归一化，key 必须相同。
        ShapeDocument target = ShapeFromColumns(config, "....", "....", left, right);

        ShapeDocument rightHalf = ShapeOps.Project(target, 2, 2);

        Assert.Equal(
            key,
            KeyOfHalf(config, rightHalf, 2, "start-2"),
            "start = 2 的半边没有转回 q0/q1 再归一化");

        Assert.NotEqual(
            key,
            ExpectedKey(config, "T.c.", "T.c."),
            "不同的半边算出了同一个 key");

        HalfWhitelist whitelist = LoadTemporary(config, "layer-mismatch", key);

        Assert.Throws<InvalidOperationException>(
            () => whitelist.KeyOf(
                ShapeFromColumns(new ShapeConfig(5, 4), "T....", "T....", ".....", "....."),
                0),
            "层数不一致时没有报错");
    }

    /// <summary>
    /// 命中 ⇒ 可造；未命中 ⇒ 不可造。两条都用真实 Solver4 + 外层 Replay 验证，
    /// 确认白名单只换判定、不跳过顶层 Cut / Exchange 回放。
    /// </summary>
    public static void HitAndMissDriveSolver()
    {
        var config = new ShapeConfig(4, 4);

        // 4q4l 单层内容：q0/q1 是 (T,T)，q2/q3 是 (P,P)，两个半边的 key 不同。
        ShapeDocument target = ShapeFromColumns(config, "T...", "T...", "P...", "P...");

        Solver4Verdict baseline = Solver4.Solve(
            target,
            new Solver4Options { BuildHalfRecipes = false });

        Assert.True(
            baseline.IsSolved,
            "语料本身不可解，测试没有意义：" + baseline.Outcome + "/" + baseline.Reason);

        ulong leftKey = ExpectedKey(config, "T...", "T...");
        ulong rightKey = ExpectedKey(config, "P...", "P...");

        Assert.NotEqual(leftKey, rightKey, "两个半边的 key 相同，测试没有意义");

        HalfWhitelist both = LoadTemporary(
            config,
            nameof(HitAndMissDriveSolver) + "-both",
            leftKey,
            rightKey);

        Solver4Verdict solved = Solver4.Solve(
            target,
            new Solver4Options
            {
                BuildHalfRecipes = false,
                Halves = both
            });

        Assert.True(solved.IsSolved, "白名单命中却判不可造：" + solved.Reason);
        Assert.True(solved.Recipe is not null, "命中后没有配方");
        Assert.True(
            Replay.Verify(solved.Recipe!, target, out IReadOnlyList<string> errors),
            "白名单路径的顶层 Cut / Exchange 回放失败：" + string.Join("；", errors));

        Assert.True(both.Hits > 0, "白名单一次都没有命中");

        // 只给左半边：右半边不在表里 ⇒ 不可造。
        HalfWhitelist leftOnly = LoadTemporary(
            config,
            nameof(HitAndMissDriveSolver) + "-left",
            leftKey);

        Solver4Verdict unsolvable = Solver4.Solve(
            target,
            new Solver4Options
            {
                BuildHalfRecipes = false,
                Halves = leftOnly
            });

        Assert.False(unsolvable.IsSolved, "右半边不在白名单里却仍然判可造");
        Assert.Equal(
            Solver4Outcome.Unsolvable,
            unsolvable.Outcome,
            "未命中白名单时应直接判不可造，实际 " + unsolvable.Outcome);
        Assert.True(leftOnly.Misses > 0, "白名单没有记录未命中");
    }

    /// <summary>
    /// 白名单路径在构造模式（<see cref="Solver4Options.BuildHalfRecipes"/> = true）下
    /// 仍然给出可回放的顶层交换配方。
    /// </summary>
    public static void WhitelistWorksWithoutRecipeMode()
    {
        var config = new ShapeConfig(4, 4);

        ShapeDocument target = ShapeFromColumns(config, "T...", "T...", "P...", "P...");

        HalfWhitelist whitelist = LoadTemporary(
            config,
            nameof(WhitelistWorksWithoutRecipeMode),
            ExpectedKey(config, "T...", "T..."),
            ExpectedKey(config, "P...", "P..."));

        Solver4Verdict verdict = Solver4.Solve(
            target,
            new Solver4Options
            {
                BuildHalfRecipes = true,
                Halves = whitelist
            });

        Assert.True(verdict.IsSolved, "白名单命中（构造模式）却判不可造：" + verdict.Reason);
        Assert.True(
            Replay.Verify(verdict.Recipe!, target, out IReadOnlyList<string> errors),
            "构造模式的顶层回放失败：" + string.Join("；", errors));
    }

    // ---------------- 工具 ----------------

    /// <summary>按生产公式自算 key：4qHl 编码 + EquivalentHalveValue。</summary>
    private static ulong ExpectedKey(
        ShapeConfig config,
        string left,
        string right)
    {
        ShapeDocument half = HalfFromColumns(config, 0, left, right);

        ulong value = ShapeBridge.ToValue(half, config);

        return ShapeValueOps.EquivalentHalveValue(
            value,
            config,
            new ShapeMasks(config));
    }

    private static ulong KeyOfHalf(
        ShapeConfig config,
        ShapeDocument half,
        int start,
        string name)
    {
        HalfWhitelist whitelist = LoadTemporary(config, "key-" + name, 0UL);
        return whitelist.KeyOf(half, start);
    }

    private static HalfWhitelist LoadTemporary(
        ShapeConfig config,
        string name,
        params ulong[] keys)
    {
        string directory = CreateTempDirectory(name);

        try
        {
            string path = Path.Combine(directory, "halves.bin");

            using (var writer = new ShapeSetBinWriter(
                       path,
                       config,
                       ShapeSetFlags.Sorted | ShapeSetFlags.Unique))
            {
                foreach (ulong key in keys)
                {
                    writer.Write(key);
                }
            }

            return HalfWhitelist.Load(path);
        }
        finally
        {
            TryDelete(directory);
        }
    }

    private static ShapeDocument HalfFromColumns(
        ShapeConfig config,
        int start,
        string left,
        string right)
    {
        var document = new ShapeDocument(config.Layer, config.Part);

        for (int layer = 0; layer < config.Layer; layer++)
        {
            document[layer, ShapeOps.Wrap(start, config.Part)] = Cell(left[layer]);
            document[layer, ShapeOps.Wrap(start + 1, config.Part)] = Cell(right[layer]);
        }

        return document;
    }

    private static ShapeDocument ShapeFromColumns(
        ShapeConfig config,
        params string[] columns)
    {
        var document = new ShapeDocument(config.Layer, config.Part);

        for (int part = 0; part < columns.Length && part < config.Part; part++)
        {
            for (int layer = 0; layer < config.Layer; layer++)
            {
                document[layer, part] = Cell(columns[part][layer]);
            }
        }

        return document;
    }

    private static ShapeCell Cell(char code) => code switch
    {
        '.' => ShapeCell.Empty(),
        'P' => ShapeCell.Pin(),
        'c' => ShapeCell.Crystal('r'),
        _ => ShapeCell.Shape('C', 'u')
    };

    private static string CreateTempDirectory(string name)
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "shapeeditor-halfwhitelist",
            $"{name}-{Guid.NewGuid():N}");

        Directory.CreateDirectory(directory);

        return directory;
    }

    private static void TryDelete(string directory)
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
