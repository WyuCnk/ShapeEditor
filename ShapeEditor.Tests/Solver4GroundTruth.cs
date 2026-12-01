using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;

namespace ShapeEditor.Tests;

/// <summary>
/// 小层数全枚举 + 暴力 BFS 对照（不是测试项）。
///
/// <para><b>枚举</b>：4qNl 的全部 <c>4^(4N)</c> 个格子组合就是 ulong 的
/// <c>0 … 4^(4N)−1</c>（每格 2 bit：00 空 / 01 针 / 10 普通 / 11 晶体），
/// 与 <see cref="ShapeBridge"/> 的位编码一一对应，不需要额外解码。</para>
///
/// <para><b>BFS</b>：从「基础料」（第 0 层铺满的 1 层普通图形）出发，反复应用
/// 真实物理操作，直到不动点。操作集合是
/// <see cref="ShapePhysics.Cut"/>（半切）、<see cref="ShapeExchange.Exchange"/>（交换）、
/// <see cref="ShapePhysics.Stack"/>（堆叠）、<see cref="ShapePhysics.Pin"/>（顶针）、
/// <see cref="ShapePhysics.Crystallize"/>（结晶）与旋转。</para>
///
/// <para>两条对搜索规模的限制（报告里如实写明）：
/// 交换通过「切出来的两半做按位或」闭合（与 Merge 语义完全一致，因为两半列不重叠）；
/// 堆叠的上料只取「内容全在第 0 层」的可达图形（理论 V：末端 Stack 可约化为逐层基础料）。</para>
/// </summary>
internal static class Solver4GroundTruth
{
    private static readonly string ArtifactDir =
        Path.GetFullPath(
            Path.Combine(
                AppContext.BaseDirectory,
                "..", "..", "..", "..",
                "artifacts", "solver4"));

    public static int RunEnumeration(
        Solver4Probe.RunOptions options,
        Action<string> trace)
    {
        int layers = options.Layers > 0 ? options.Layers : 2;

        var config = new ShapeConfig(layers, 4);

        long total = 1L << (8 * layers);

        int stride = Math.Max(1, options.Stride);

        long sampled = (total + stride - 1) / stride;

        trace(
            $"4q{layers}l 全枚举：{total:N0} 个组合；" +
            (stride > 1
                ? $"按步长 {stride} 抽样 {sampled:N0} 条（均匀覆盖全空间）"
                : "全量") +
            $"；线程 {options.Threads}");

        byte[]? reachable = null;

        if (options.Bfs)
        {
            var watch = Stopwatch.StartNew();

            reachable = BuildBfs(config, trace, options.BfsAtoms, out string abort);

            watch.Stop();

            trace(
                $"BFS 完成：可达 {(reachable is null ? 0 : CountOnes(reachable)):N0} 个；" +
                $"用时 {watch.Elapsed.TotalSeconds:F1}s" +
                (string.IsNullOrEmpty(abort) ? string.Empty : $"；中止原因：{abort}"));
        }

        int code = Solver4Probe.ProcessShapes(
            sampled,
            index => (ulong)(index * stride),
            config,
            options,
            trace,
            out byte[] verdicts);

        if (reachable is not null)
        {
            Compare(config, sampled, stride, verdicts, reachable, trace);
        }

        WriteSummary(
            layers,
            sampled,
            stride,
            verdicts,
            reachable,
            Path.Combine(ArtifactDir, $"enumerate-4q{layers}l.txt"),
            trace);

        return code;
    }

    #region 对照

    private static void Compare(
        ShapeConfig config,
        long total,
        int stride,
        byte[] verdicts,
        byte[] reachable,
        Action<string> trace)
    {
        long bothYes = 0;
        long bothNo = 0;
        long solverOnly = 0;
        long bfsOnly = 0;

        var solverOnlySamples = new List<string>();
        var bfsOnlySamples = new List<string>();

        for (long index = 0; index < total; index++)
        {
            ulong value = (ulong)(index * stride);

            bool solved = verdicts[index] / 8 == (int)Solver4Outcome.Solved;
            bool reached = reachable[value] != 0;

            if (solved && reached)
            {
                bothYes++;
            }
            else if (!solved && !reached)
            {
                bothNo++;
            }
            else if (solved)
            {
                solverOnly++;

                if (solverOnlySamples.Count < 30)
                {
                    solverOnlySamples.Add(Describe(config, value));
                }
            }
            else
            {
                bfsOnly++;

                if (bfsOnlySamples.Count < 30)
                {
                    bfsOnlySamples.Add(Describe(config, value));
                }
            }
        }

        trace(string.Empty);
        trace("== Solver4 × 暴力 BFS 列联表 ==");
        trace($"  都判可做            {bothYes:N0}");
        trace($"  都判不可做          {bothNo:N0}");
        trace($"  Solver4 可做 / BFS 不可达 {solverOnly:N0}");
        trace($"  Solver4 不可做 / BFS 可达 {bfsOnly:N0}");

        if (solverOnlySamples.Count > 0)
        {
            trace("  —— Solver4 可做但 BFS 不可达（前 30 例，顶层在前）——");

            foreach (string sample in solverOnlySamples)
            {
                trace("    " + sample);
            }
        }

        if (bfsOnlySamples.Count > 0)
        {
            trace("  —— Solver4 不可做但 BFS 可达（前 30 例，顶层在前）——");

            foreach (string sample in bfsOnlySamples)
            {
                trace("    " + sample);
            }
        }
    }

    private static string Describe(ShapeConfig config, ulong value)
    {
        ShapeDocument document = ShapeBridge.ToDocument(value, config);

        return ShapeBridge.ToShortCode(value, config) +
               "  " + Solver4Text.DescribeTopDown(document);
    }

    #endregion

    #region BFS

    /// <summary>BFS 可达位图；索引 = ulong 值。中止时返回目前已求出的部分。</summary>
    private static byte[]? BuildBfs(
        ShapeConfig config,
        Action<string> trace,
        bool cornerSeeds,
        out string abort)
    {
        abort = string.Empty;

        long total = 1L << (8 * config.Layer);

        var reachable = new byte[total];

        var all = new List<ulong>();
        var set = new HashSet<ulong>();

        var westHalves = new List<ulong>();
        var westSet = new HashSet<ulong>();
        var eastHalves = new List<ulong>();
        var eastSet = new HashSet<ulong>();
        var feeds = new List<ulong>();
        var feedSet = new HashSet<ulong>();

        var work = new Queue<ulong>();

        var watch = Stopwatch.StartNew();

        const int MaxStates = 4_000_000;
        const double MaxSeconds = 900;

        Add(FullBase(config));

        /*
         * BFS-B：把「角」（单象限）也算进基础料——理论 I/II 的建模里
         * 角是原子构造单位（角工序），等价于允许把一层基础料四分。
         * BFS-A（默认）不假设这一点，用来观察「角原子」到底影响多少判定。
         */
        if (cornerSeeds)
        {
            for (int part = 0; part < config.Part; part++)
            {
                Add(2UL << (2 * part));
            }
        }

        // 空图形也视为可达（一次切割/交换就可能什么都不剩）。
        Add(0);

        int steps = 0;

        while (work.Count > 0)
        {
            ulong value = work.Dequeue();
            steps++;

            if ((steps & 0xFFF) == 0)
            {
                if (all.Count > MaxStates || watch.Elapsed.TotalSeconds > MaxSeconds)
                {
                    abort = all.Count > MaxStates
                        ? $"状态数超过 {MaxStates:N0}"
                        : $"超过 {MaxSeconds:F0}s";

                    return reachable;
                }
            }

            ShapeDocument document = ShapeBridge.ToDocument(value, config);

            // 旋转
            for (int k = 1; k < config.Part; k++)
            {
                Add(RotateBits(value, k, config));
            }

            // 半切
            CutResult cut = ShapePhysics.Cut(document);

            if (cut.Success && cut.West is not null && cut.East is not null)
            {
                ulong west = ShapeBridge.ToValue(cut.West, config);
                ulong east = ShapeBridge.ToValue(cut.East, config);

                Add(west);
                Add(east);

                // 交换闭合：交换的两路输出都是「东半 | 西半」。
                if (eastSet.Add(east))
                {
                    eastHalves.Add(east);

                    for (int index = 0; index < westHalves.Count; index++)
                    {
                        Add(east | westHalves[index]);
                    }
                }

                if (westSet.Add(west))
                {
                    westHalves.Add(west);

                    for (int index = 0; index < eastHalves.Count; index++)
                    {
                        Add(eastHalves[index] | west);
                    }
                }
            }

            // 顶针
            ShapeDocument? pinned = ShapePhysics.Pin(document).Document;

            if (pinned is not null)
            {
                Add(ShapeBridge.ToValue(pinned, config));
            }

            /*
             * 结晶（空图形没有可结晶的输入，跳过）。
             *
             * 结晶机填的是「图形自己的格子」，所以这里按内容高度（而不是平台高度）
             * 结晶，否则会把上面那些空层也填满——那是 Core 里已知的全局化简化。
             */
            if (value != 0)
            {
                ShapeDocument trimmed = Trim(document, config);

                ShapeDocument? crystallized =
                    ShapePhysics.Crystallize(trimmed, 'r').Document;

                if (crystallized is not null)
                {
                    Add(ShapeBridge.ToValue(crystallized, config));
                }
            }

            // 堆叠：本图形作下料，遍历全部上料
            for (int index = 0; index < feeds.Count; index++)
            {
                Add(StackOf(document, feeds[index], config));
            }

            // 本图形本身就是上料时，遍历全部下料
            if (IsFeed(value, config) && feedSet.Add(value))
            {
                feeds.Add(value);

                for (int index = 0; index < all.Count; index++)
                {
                    Add(StackOf(
                        ShapeBridge.ToDocument(all[index], config),
                        value,
                        config));
                }
            }
        }

        trace($"BFS 展开 {all.Count:N0} 个状态（{steps:N0} 次出队）。");

        return reachable;

        void Add(ulong value)
        {
            if (reachable[value] != 0)
            {
                return;
            }

            reachable[value] = 1;
            all.Add(value);

            if (set.Add(value))
            {
                work.Enqueue(value);
            }
        }
    }

    private static ulong StackOf(
        ShapeDocument baseShape,
        ulong topValue,
        ShapeConfig config)
    {
        ShapeDocument top = ShapeBridge.ToDocument(topValue, config);

        ShapeDocument? stacked = ShapePhysics
            .Stack(baseShape, top, config.Layer)
            .Document;

        return stacked is null ? 0 : ShapeBridge.ToValue(stacked, config);
    }

    /// <summary>基础料：第 0 层四象限铺满普通格。</summary>
    private static ulong FullBase(ShapeConfig config)
    {
        ulong value = 0;

        for (int part = 0; part < config.Part; part++)
        {
            value |= 2UL << (2 * part);
        }

        return value;
    }

    /// <summary>按内容高度截断（至少 1 层）。</summary>
    private static ShapeDocument Trim(ShapeDocument shape, ShapeConfig config)
    {
        int content = 1;

        for (int layer = shape.LayerCount - 1; layer >= 0; layer--)
        {
            bool any = false;

            for (int part = 0; part < shape.PartCount; part++)
            {
                if (shape[layer, part].Type != CellType.Empty)
                {
                    any = true;
                    break;
                }
            }

            if (any)
            {
                content = layer + 1;
                break;
            }
        }

        return shape.Resize(content, config.Part);
    }

    /// <summary>是否只占用第 0 层（可作为「逐层基础上料」）。</summary>
    private static bool IsFeed(ulong value, ShapeConfig config)
    {
        if (value == 0)
        {
            return false;
        }

        ulong mask = (1UL << (2 * config.Part)) - 1;

        return (value & ~mask) == 0;
    }

    /// <summary>每个象限内 2 bit 一组做环形移位（纯几何，不涉及物理）。</summary>
    private static ulong RotateBits(
        ulong value,
        int steps,
        ShapeConfig config)
    {
        int layerBits = 2 * config.Part;

        ulong layerMask = (1UL << layerBits) - 1;

        ulong result = 0;

        int shift = steps * 2;

        for (int layer = 0; layer < config.Layer; layer++)
        {
            ulong chunk = (value >> (layer * layerBits)) & layerMask;

            ulong rotated = ((chunk << shift) | (chunk >> (layerBits - shift))) & layerMask;

            result |= rotated << (layer * layerBits);
        }

        return result;
    }

    private static long CountOnes(byte[] values)
    {
        long count = 0;

        foreach (byte value in values)
        {
            if (value != 0)
            {
                count++;
            }
        }

        return count;
    }

    #endregion

    #region 汇总文件

    private static void WriteSummary(
        int layers,
        long total,
        int stride,
        byte[] verdicts,
        byte[]? reachable,
        string path,
        Action<string> trace)
    {
        var builder = new StringBuilder();

        builder.AppendLine($"4q{layers}l 全枚举 {total:N0} 条（步长 {stride}）");

        var counts = new long[8];

        long unsolvedReachable = 0;

        for (long index = 0; index < total; index++)
        {
            int outcome = verdicts[index] / 8;

            counts[outcome]++;

            if (reachable is not null &&
                reachable[(ulong)(index * stride)] != 0 &&
                outcome != 0)
            {
                unsolvedReachable++;
            }
        }

        builder.AppendLine($"可制作 {counts[0]:N0}");
        builder.AppendLine($"不可制作 {counts[1]:N0}");
        builder.AppendLine($"半形未证明 {counts[2]:N0}");
        builder.AppendLine($"回放失败 {counts[3]:N0}");
        builder.AppendLine($"超出范围 {counts[4]:N0}");

        if (reachable is not null)
        {
            builder.AppendLine($"BFS 可达但 Solver4 判不可制作 {unsolvedReachable:N0}");
        }

        Directory.CreateDirectory(ArtifactDir);

        File.WriteAllText(
            path,
            builder.ToString(),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        trace($"汇总写入 {path}");
    }

    #endregion
}
