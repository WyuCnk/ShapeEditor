using System.IO;
using ShapeEditor.Core;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Engine;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;
using ShapeEditor.Core.Services;
using ShapeEditor.Core.Storage;
using PhysicsCollapseMode = ShapeEditor.Core.Physics.CollapseMode;

namespace ShapeEditor.Tests;

/// <summary>
/// P0 迁移的日常测试：ShapeBridge 往返 + ShapeSetStore 兼容性 + 小样本校准确认。
///
/// 全量差分（743 万次）与 4q4l 全量搜索放在探针里：
///   SHAPE_MIGRATION_P0=calibrate / search / compat
/// 见 MigrationP0Probe。
/// </summary>
internal static class MigrationP0Tests
{
    /// <summary>4 象限 4 层：旧项目 p4_l4 数据集。</summary>
    public static readonly ShapeConfig Config4x4 = new(4, 4);

    /// <summary>旧项目已跑出的数据目录（只读）。</summary>
    public const string OldDataDir =
        @"E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l4\grouped";

    public const string OldCornersPath = OldDataDir + @"\corners.bin";
    public const string OldHalvesPath = OldDataDir + @"\halves.bin";
    public const string OldShapesPath = OldDataDir + @"\unswappable-shapes.bin";

    /// <summary>
    /// 已有回放样例（4 象限，层数=冒号段数）。
    /// 全部取自仓库里已有的测试/文档用例，不是新造的数据。
    /// </summary>
    public static readonly string[] ReplaySamples =
    [
        "--P-P-P-:CuP---Cu:--P-CuCu:crP---Cu:crCu----",
        "crCu----:CuCu----:--Cu----:CuCu----:--------:crcr----:P-cr----:Cucr----",
        "crCucrcr:CuCu----:--Cu----:CuCu----:--------:crcr----:P-cr----:Cucr----",
        "CucrCu--:CuCuCu--:Cucrcr--:P-Cu----:Cucr----",
        "CucrCu--:P-CuCu--:CuCuCu--:Cu--P---:CucrCu--",
        "crCu--Cu:CuCu--Cu:crCu--cr:CuP-----:crCu----",
        "crCu--Cu:CuCu--P-:CuCu--Cu:--P---Cu:crCu--Cu",
        "CuCu----:P-------:CuCu----:Cu------:Cucr----",
        "crCuCu--:crcrcr--:CuCu----:crcr----:P-cr----:Cucr----",
        "CuP-P-P-:--Cu--P-:--P---P-:------P-:crCu--Cu",
    ];

    #region 任务 1.5：ShapeBridge

    /// <summary>
    /// ① 1000 个随机 ulong → ToDocument → ToValue 必须等于原值。
    /// </summary>
    public static void BridgeValueRoundTrip()
    {
        ShapeMasks masks = new(Config4x4);
        var random = new Random(20261130);

        for (int i = 0; i < 1000; i++)
        {
            ulong value = NextValue(random, masks.TotalMask);

            ShapeDocument document =
                ShapeBridge.ToDocument(value, Config4x4);

            Assert.Equal(Config4x4.Layer, document.LayerCount);
            Assert.Equal(Config4x4.Part, document.PartCount);

            ulong back = ShapeBridge.ToValue(document, Config4x4);

            Assert.Equal(
                value,
                back,
                $"第 {i} 个随机值往返不一致：{value:X16} -> {back:X16}");
        }

        // 额外：64 位全随机时，只有 4q4l 有效位域（32 bit）能被表示，
        // 其余高位必须被丢弃而不是污染结果。
        for (int i = 0; i < 100; i++)
        {
            ulong raw = ((ulong)(uint)random.NextInt64() << 32)
                | (uint)random.NextInt64();

            ulong back = ShapeBridge.ToValue(
                ShapeBridge.ToDocument(raw, Config4x4),
                Config4x4);

            Assert.Equal(raw & masks.TotalMask, back);
        }
    }

    /// <summary>
    /// ② 短代码往返：code → FromShortCode → ToShortCode 逐字符相等。
    /// </summary>
    public static void BridgeShortCodeRoundTrip()
    {
        ShapeMasks masks = new(Config4x4);
        var random = new Random(20261131);

        for (int i = 0; i < 1000; i++)
        {
            ulong value = NextValue(random, masks.TotalMask);

            string code = ShapeBridge.ToShortCode(value, Config4x4);
            ulong parsed = ShapeBridge.FromShortCode(code, Config4x4);
            string again = ShapeBridge.ToShortCode(parsed, Config4x4);

            Assert.Equal(value, parsed, $"第 {i} 个随机值短代码解析不一致");
            Assert.Equal(code, again, $"第 {i} 个随机值短代码往返不一致");
        }

        // 10 个已有回放样例：把颜色归一化成 ulong 能表示的默认色
        // （普通形状 u、晶体 r）之后，短路往返必须逐字符相等。
        foreach (string sample in ReplaySamples)
        {
            var config = SampleConfig(sample);

            var parser = new ShortCodeParser();
            ParseResult parsed = parser.Parse(
                sample,
                config.Layer,
                config.Part);

            Assert.True(parsed.Success, parsed.Error ?? sample);

            ulong value = ShapeBridge.ToValue(parsed.Document!, config);

            string code = ShapeBridge.ToShortCode(value, config);
            ulong round = ShapeBridge.FromShortCode(code, config);
            string again = ShapeBridge.ToShortCode(round, config);

            Assert.Equal(value, round, sample);
            Assert.Equal(code, again, sample);
        }
    }

    /// <summary>
    /// ③ 10 个已有回放样例：转换后图形与我们的短代码表示逐格一致。
    ///
    /// ulong 不存颜色，所以逐格比较的是「结构」：
    /// 两边的超短代码（每位一个格子，只描述结构）必须完全相同。
    /// </summary>
    public static void BridgeReplaySamplesMatchCells()
    {
        var parser = new ShortCodeParser();
        var exporter = new ShortCodeExporter();

        foreach (string sample in ReplaySamples)
        {
            var config = SampleConfig(sample);

            ParseResult parsed = parser.Parse(
                sample,
                config.Layer,
                config.Part);

            Assert.True(parsed.Success, parsed.Error ?? sample);

            ShapeDocument expected = parsed.Document!;

            ShapeDocument actual = ShapeBridge.ToDocument(
                ShapeBridge.FromShortCode(sample, config),
                config);

            for (int layer = 0; layer < config.Layer; layer++)
            {
                for (int part = 0; part < config.Part; part++)
                {
                    Assert.Equal(
                        expected[layer, part].Type,
                        actual[layer, part].Type,
                        $"{sample} 的 ({layer},{part}) 结构不一致");
                }
            }

            string expectedCells = exporter.Export(
                expected,
                ShortCodeFormat.Super);

            string actualCells = exporter.Export(
                actual,
                ShortCodeFormat.Super);

            Assert.Equal(expectedCells, actualCells, sample);
        }
    }

    #endregion

    #region 任务 4/5：ShapeSetStore 兼容性

    /// <summary>
    /// 硬门禁：旧项目的三个 bin 用我们的 reader 读出后，
    /// 数量、顺序、内容必须与旧格式完全一致。
    /// </summary>
    public static void OldBinsAreReadBackCompatible()
    {
        AssertOldBin(OldCornersPath, 152, unique: true);
        AssertOldBin(OldHalvesPath, 8148, unique: true);
        AssertOldBin(OldShapesPath, 2_002_457, unique: true);

        // 4q4l 的 unswappable-shapes.bin 里，含晶体的子集 = 1,858,615
        // （旧项目 compare 时用 OnlyCrystal 过滤后的交集数量）。
        Assert.Equal(1_858_615L, CountCrystalEntries(OldShapesPath));
    }

    /// <summary>
    /// 两套 reader 读同一文件 → 序列完全相同（含顺序）。
    /// 第二套 reader 是测试里按文件格式规范独立实现的最小读取器，
    /// 不复用 ShapeEditor.Core.Storage 的代码。
    /// </summary>
    public static void TwoReadersProduceSameSequence()
    {
        foreach (string path in new[]
                 {
                     OldCornersPath,
                     OldHalvesPath,
                     OldShapesPath,
                 })
        {
            using var ours = new ShapeSetBinReader(path);
            using var spec = new SpecBinReader(path);

            Assert.Equal(spec.Layer, ours.Config.Layer, path);
            Assert.Equal(spec.Part, ours.Config.Part, path);
            Assert.Equal(spec.Count, ours.Header.Count, path);
            Assert.Equal(spec.Flags, (int)ours.Header.Flags, path);

            using IEnumerator<ulong> left = spec.ReadAll().GetEnumerator();
            using IEnumerator<ulong> right = ours.ReadAll().GetEnumerator();

            long index = 0;

            while (left.MoveNext())
            {
                Assert.True(right.MoveNext(), $"{path} 第 {index} 项：我们的 reader 提前结束");
                Assert.Equal(left.Current, right.Current, $"{path} 第 {index} 项不一致");
                index++;
            }

            Assert.False(right.MoveNext(), $"{path} 我们的 reader 多出内容");
            Assert.Equal(spec.Count, index, path);
        }
    }

    private static void AssertOldBin(string path, long expectedCount, bool unique)
    {
        Assert.True(File.Exists(path), $"缺少旧项目数据文件：{path}");

        using var reader = new ShapeSetBinReader(path);

        Assert.Equal(expectedCount, reader.Header.Count, path);
        Assert.Equal("SZ2SET01", ShapeSetHeader.Magic);

        long count = 0;
        ulong last = 0;
        bool first = true;

        foreach (ulong value in reader.ReadAll())
        {
            if (!first && unique)
            {
                Assert.True(
                    value > last,
                    $"{path} 第 {count} 项没有严格递增：{last:X16} -> {value:X16}");
            }

            last = value;
            first = false;
            count++;
        }

        Assert.Equal(expectedCount, count, path);
    }

    private static long CountCrystalEntries(string path)
    {
        ShapeMasks masks = new(Config4x4);

        long count = 0;

        using var reader = new ShapeSetBinReader(path);

        foreach (ulong value in reader.ReadAll())
        {
            if (BitShapeOps.GetMaskFast(value, Config4x4, masks).Crystal != 0)
            {
                count++;
            }
        }

        return count;
    }

    #endregion

    #region 六个高风险点（逐例）

    /// <summary>
    /// 任务书 §2.3 的高风险点逐例核对：引擎结果必须等于 ShapePhysics 基准，
    /// 并且等于文档里写明的期望形态。
    ///
    /// ① 落点：悬空片落到本列最低空位，不穿过已落格/固定格；
    /// ② 下落中新产生的侧向接触不合并：下落片经过静止塔旁边时不许被合并而提前停住；
    /// ③ 顶针删整组：顶层晶体沿晶体网络（环形水平 + 竖直）整组消失；
    /// ④ 针按删前底层掩码补：整组被删后，原底格仍换来一枚针；
    /// ⑤ 半破跨缝整组删：跨切割线的晶体组整组删除，单侧晶体保留；
    /// ⑥ 交换拼合后不再结算：不属于引擎（见 PhysicsBaselineAlignTests.ExchangeDoesNotSettleAfterMerge）。
    /// </summary>
    public static void RiskPointsMatchPhysics()
    {
        var config = Config4x4;

        // ① + ②：p0 的悬空片要落到第 0 层，路过 p1 的静止塔（第 0/1 层）时不得合并。
        CheckCollapse(
            config,
            "--Cu----:--Cu----:--------:Cu------",
            "CuCu----:--Cu----");

        // ③ + ④：p0 四层竖直晶体，顶层晶体触顶 -> 整组删；底格仍按删前掩码补针。
        CheckPin(
            config,
            "cr------:cr------:cr------:cr------",
            "P-------");

        // ⑤：第 2 层 p1/p2 是跨缝晶体组（整组删）；
        //     第 0 层 p0 是西侧单侧晶体、第 0 层 p2 是东侧单侧晶体（都贴地，保留）。
        CheckCut(
            config,
            "cr--cr--:--------:--crcr--:--------",
            west: "cr------",
            east: "----cr--");
    }

    private static void CheckCollapse(
        ShapeConfig config,
        string code,
        string expected)
    {
        ulong value = ShapeBridge.FromShortCode(code, config);
        int layers = Math.Max(1, ShapeValueOps.LayersOf(value, config));
        ShapeDocument document = ShapeBridge.ToDocument(value, config, layers);

        ulong expectedValue = ShapeBridge.FromShortCode(expected, config);

        foreach ((ShapeEngine engine, PhysicsCollapseMode mode) in new[]
                 {
                     (ShapeEngine.Grouped(config), PhysicsCollapseMode.IncludeCycles),
                     (ShapeEngine.Simplified(config), PhysicsCollapseMode.FloorOnly),
                 })
        {
            ulong reference = ShapeBridge.ToValue(
                ShapePhysics.Collapse(document, mode).Document!,
                config);

            ulong actual = engine.CollapseValue(value);

            Assert.Equal(reference, actual, $"{code} 坍落与基准不一致");
            Assert.Equal(expectedValue, actual, $"{code} 坍落期望形态不对");
        }
    }

    private static void CheckPin(
        ShapeConfig config,
        string code,
        string expected)
    {
        ulong value = ShapeBridge.FromShortCode(code, config);
        ShapeDocument document = ShapeBridge.ToDocument(value, config);

        ulong expectedValue = ShapeBridge.FromShortCode(expected, config);

        foreach ((ShapeEngine engine, PhysicsCollapseMode mode) in new[]
                 {
                     (ShapeEngine.Grouped(config), PhysicsCollapseMode.IncludeCycles),
                     (ShapeEngine.Simplified(config), PhysicsCollapseMode.FloorOnly),
                 })
        {
            ulong reference = ShapeBridge.ToValue(
                ShapePhysics.Pin(document, mode).Document!,
                config);

            ulong actual = engine.PinValue(value);

            Assert.Equal(reference, actual, $"{code} 顶针与基准不一致");
            Assert.Equal(expectedValue, actual, $"{code} 顶针期望形态不对");
        }
    }

    private static void CheckCut(
        ShapeConfig config,
        string code,
        string west,
        string east)
    {
        ulong value = ShapeBridge.FromShortCode(code, config);
        ShapeDocument document = ShapeBridge.ToDocument(value, config);

        ulong westExpected = ShapeBridge.FromShortCode(west, config);
        ulong eastExpected = ShapeBridge.FromShortCode(east, config);

        int half = config.Part / 2;

        foreach ((ShapeEngine engine, PhysicsCollapseMode mode) in new[]
                 {
                     (ShapeEngine.Grouped(config), PhysicsCollapseMode.IncludeCycles),
                     (ShapeEngine.Simplified(config), PhysicsCollapseMode.FloorOnly),
                 })
        {
            CutResult cut = ShapePhysics.Cut(document, mode);

            ulong westReference = ShapeBridge.ToValue(cut.West!, config);
            ulong eastReference = ShapeBridge.ToValue(cut.East!, config);

            ulong westActual = engine.CutValue(value);
            ulong eastActual = ShapeValueOps.RotateValue(
                engine.CutValue(ShapeValueOps.RotateValue(value, half, config)),
                -half,
                config);

            Assert.Equal(westReference, westActual, $"{code} 西半与基准不一致");
            Assert.Equal(eastReference, eastActual, $"{code} 东半与基准不一致");
            Assert.Equal(westExpected, westActual, $"{code} 西半期望形态不对");
            Assert.Equal(eastExpected, eastActual, $"{code} 东半期望形态不对");
        }
    }

    #endregion

    #region 小样本校准（全量在探针里跑）

    /// <summary>
    /// 用每份语料的前 2000 项跑一遍四个操作 + 三个派生量，
    /// 保证日常测试也能抓住校准回退。
    /// </summary>
    public static void CalibrationSmokeTestPasses()
    {
        var corpus = new List<(string File, long Limit)>
        {
            (OldCornersPath, 152),
            (OldHalvesPath, 2000),
            (OldShapesPath, 2000),
        };

        MigrationP0Calibration.Result result =
            MigrationP0Calibration.Run(
                corpus,
                parallel: false,
                collectDiffs: 5);

        Assert.Equal(0L, result.DifferenceCount, result.Describe());
    }

    #endregion

    #region 工具

    private static ulong NextValue(Random random, ulong mask)
    {
        ulong raw = ((ulong)(uint)random.NextInt64() << 32)
            | (uint)random.NextInt64();

        return raw & mask;
    }

    private static ShapeConfig SampleConfig(string sample)
    {
        int layers = sample.Split(':').Length;
        int widest = 0;

        foreach (string layer in sample.Split(':'))
        {
            widest = Math.Max(widest, layer.Length / 2);
        }

        return new ShapeConfig(layers, widest);
    }

    /// <summary>
    /// 按旧项目文件格式规范独立实现的最小读取器（用于两套 reader 对读）。
    /// 格式：Magic(8) "SZ2SET01" + Version(4) + Layer(4) + Part(4)
    ///       + Count(8) + Flags(4) + Reserved(4) + Count * UInt64。
    /// </summary>
    private sealed class SpecBinReader : IDisposable
    {
        private readonly FileStream _stream;
        private readonly BinaryReader _reader;

        public int Version { get; }
        public int Layer { get; }
        public int Part { get; }
        public long Count { get; }
        public int Flags { get; }

        public SpecBinReader(string path)
        {
            _stream = File.OpenRead(path);
            _reader = new BinaryReader(_stream);

            string magic = System.Text.Encoding.ASCII.GetString(
                _reader.ReadBytes(8));

            if (magic != "SZ2SET01")
                throw new InvalidDataException($"magic 不对：{magic}");

            Version = _reader.ReadInt32();
            Layer = _reader.ReadInt32();
            Part = _reader.ReadInt32();
            Count = _reader.ReadInt64();
            Flags = _reader.ReadInt32();
            _ = _reader.ReadInt32();
        }

        public IEnumerable<ulong> ReadAll()
        {
            for (long i = 0; i < Count; i++)
            {
                yield return _reader.ReadUInt64();
            }
        }

        public void Dispose()
        {
            _reader.Dispose();
            _stream.Dispose();
        }
    }

    #endregion
}
