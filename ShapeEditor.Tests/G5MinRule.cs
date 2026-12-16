using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Tests;

/// <summary>
/// 拆 hybrid 的最小规则求解（<c>--g5 minrule</c>）。
///
/// <para>数据来自 <c>--g5 spans</c>。分组 = (列, 层, 类型)，列只有 q1 折叠组与 q2。</para>
///
/// <para><b>筛选（不是特征）</b>：spans 已按 hit iteration ∈ {I2,I3,I4} 过滤、只落被评估过的层；
/// 本列 enable=1（记录行 enable nibble 的 self 位）在训练时再滤一次。</para>
///
/// <para><b>特征（87 维）</b>：类型 20（四角色 × L0..L4）、支撑 64（四角色 × L1..L4 × 4 flag，
/// 直接取记录行里引擎实际用的 64 位）、同层其他象限 enable 3。</para>
///
/// <para><b>模型</b>：每组学一个<b>有序规则列表</b>（优先级链，命中第一条即返回）：
/// 每条规则是若干原子（feature = value）的交集；未命中任何规则 ⇒ 不拆。
/// 每条规则在整组数据上必须是纯正例（不碰任何反例），用 RIPPER 风格顺序覆盖贪心求得。</para>
/// </summary>
internal static class G5MinRule
{
    private const int Layers = 5;
    private const int Roles = 4;

    private const int TypeFeatures = Roles * Layers;          // 20
    private const int SupportLayers = 4;                       // L1..L4
    private const int SupportFeatures = Roles * SupportLayers * 4; // 64
    private const int EnableFeatures = Roles - 1;              // 3（非 self）
    private const int FeatureCount = TypeFeatures + SupportFeatures + EnableFeatures; // 87

    private const int AtomCount = TypeFeatures * 4 + SupportFeatures * 2 + EnableFeatures * 2; // 214（单值原子）


    private static readonly string[] RoleNames = { "self", "nearQ0", "farQ0", "opposite" };

    private static readonly string[] FlagNames = { "left", "right", "diagLeft", "diagRight" };

    private static readonly string[] TypeNames = { "empty", "pin", "shape", "crystal" };

    /// <summary>实验开关：特征里的类型/支撑按「层初始化之后」的图形取（顶部连续非晶体非空层清空）。</summary>
    private static bool _postInit;

    /// <summary>试验：生长时允许类型特征取多值原子（1..15 的取值集合）。</summary>
    private static bool _valueSets;

    /// <summary>实验开关：同一组内按 (shape, enable, supports) 去重（重复样本只保留一条）。</summary>
    private static bool _dedupe;

    /// <summary>压缩合并时允许两条规则在几个特征上不同（默认 2）。</summary>
    private static int _mergeDiffs = 2;

    /// <summary>检查：post-init 特征（初始化后 shape + enable + supports）相同的正反例冲突。</summary>
    private static bool _checkPostInitConflicts;

    public static bool TryRun(string[] args, int start, out int exitCode)
    {
        exitCode = 0;

        string spansDir = "artifacts/g5/spans";
        string outDir = "artifacts/g5/rules";
        string onlyGroup = string.Empty;
        int maxAtoms = 24;
        bool compress = true;
        bool postInit = false;
        bool dedupe = false;
        bool checkConflicts = false;
        bool poolTypes = false;
        bool valueSets = false;
        int mergeDiffs = 2;

        try
        {
            for (int i = start; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--spans":
                        spansDir = Next(args, ref i);
                        break;
                    case "--out":
                        outDir = Next(args, ref i);
                        break;
                    case "--group":
                        onlyGroup = Next(args, ref i);
                        break;
                    case "--max-atoms":
                        maxAtoms = ParseInt(Next(args, ref i), maxAtoms);
                        break;
                    case "--no-compress":
                        compress = false;
                        break;
                    case "--post-init":
                        postInit = true;
                        break;
                    case "--dedupe":
                        dedupe = true;
                        break;
                    case "--merge-diffs":
                        mergeDiffs = ParseInt(Next(args, ref i), mergeDiffs);
                        break;
                    case "--check-postinit-conflicts":
                        checkConflicts = true;
                        break;
                    case "--pool-types":
                        poolTypes = true;
                        break;
                    case "--value-sets":
                        valueSets = true;
                        break;
                    default:
                        Console.WriteLine("minrule 未知参数：" + args[i]);
                        PrintUsage();
                        exitCode = 1;
                        return true;
                }
            }
        }
        catch (FormatException exception)
        {
            Console.WriteLine("参数错误：" + exception.Message);
            PrintUsage();
            exitCode = 1;
            return true;
        }

        spansDir = Resolve(spansDir);
        outDir = Resolve(outDir);

        if (!Directory.Exists(spansDir))
        {
            Console.WriteLine("找不到阶段 C 产物目录：" + spansDir);
            exitCode = 1;
            return true;
        }

        Directory.CreateDirectory(outDir);

        var groups = new List<Group>();

        for (int col = 1; col <= 3; col++)
        {
            int firstLayer = col == 2 ? 1 : 0;
            int layerCount = col == 2 ? 4 : 5;

            for (int layer = firstLayer; layer < firstLayer + layerCount; layer++)
            {
                if (poolTypes)
                {
                    var pos = new List<string>();
                    var neg = new List<string>();
                    for (int type = 0; type <= 3; type++)
                    {
                        string p = Path.Combine(spansDir, $"q{col}_L{layer}_t{type}_pos.tsv");
                        string ng = Path.Combine(spansDir, $"q{col}_L{layer}_t{type}_neg.tsv");
                        if (File.Exists(p))
                        {
                            pos.Add(p);
                        }

                        if (File.Exists(ng))
                        {
                            neg.Add(ng);
                        }
                    }

                    if (pos.Count == 0 && neg.Count == 0)
                    {
                        continue;
                    }

                    groups.Add(new Group(col, layer, -1, pos.ToArray(), neg.ToArray()));
                    continue;
                }

                for (int type = 0; type <= 3; type++)
                {
                    string positive = Path.Combine(spansDir, $"q{col}_L{layer}_t{type}_pos.tsv");
                    string negative = Path.Combine(spansDir, $"q{col}_L{layer}_t{type}_neg.tsv");

                    if (!File.Exists(positive) && !File.Exists(negative))
                    {
                        continue;
                    }

                    groups.Add(new Group(col, layer, type, positive, negative));
                }
            }
        }

        Console.WriteLine($"拆 hybrid 最小规则（有序规则列表）：{groups.Count} 个分组（q1/q2/q3，不折叠）；spans={spansDir}");
        Console.WriteLine($"  特征 {FeatureCount} 维；原子 {AtomCount} 个；每组一条优先级链（命中第一条即返回）");
        Console.WriteLine($"  筛选：本列 enable=1；maxAtoms={maxAtoms}；postInit 特征={postInit}；dedupe={dedupe}；mergeDiffs={mergeDiffs}");
        _postInit = postInit;
        _valueSets = valueSets;
        _dedupe = dedupe;
        _checkPostInitConflicts = checkConflicts;
        _mergeDiffs = mergeDiffs;

        var ruleLines = new List<string>();
        var tsvLines = new List<string>();
        var unseparableLines = new List<string>();
        var summaryLines = new List<string>();

        long constantTrue = 0;
        long constantFalse = 0;
        long withRules = 0;
        long unseparable = 0;

        var watch = System.Diagnostics.Stopwatch.StartNew();

        foreach (Group group in groups)
        {
            if (onlyGroup.Length > 0 && !string.Equals(group.Name, onlyGroup, StringComparison.Ordinal))
            {
                continue;
            }

            SolveGroup(
                group,
                maxAtoms,
                compress,
                ruleLines,
                tsvLines,
                unseparableLines,
                summaryLines,
                ref constantTrue,
                ref constantFalse,
                ref withRules,
                ref unseparable);

            Console.WriteLine($"  {group.Name}：用时 {watch.Elapsed.TotalMinutes:N1} 分钟");
        }

        watch.Stop();

        string jsonlPath = Path.Combine(outDir, "strip-rules.jsonl");
        File.WriteAllLines(jsonlPath, ruleLines, new UTF8Encoding(false));

        string tsvPath = Path.Combine(outDir, "strip-rules.tsv");
        File.WriteAllLines(
            tsvPath,
            Prepend("group\trule\tatoms\tnew_positives\tconditions", tsvLines),
            new UTF8Encoding(false));

        string unseparablePath = Path.Combine(outDir, "unseparable.tsv");
        File.WriteAllLines(
            unseparablePath,
            Prepend("group\tshape\treason", unseparableLines),
            new UTF8Encoding(false));

        string summaryPath = Path.Combine(outDir, "group-summary.tsv");
        File.WriteAllLines(
            summaryPath,
            Prepend("group\tpositives\tnegatives\tconclusion\trules", summaryLines),
            new UTF8Encoding(false));

        Console.WriteLine();
        Console.WriteLine("== 阶段 D 结果 ==");
        Console.WriteLine($"  恒真 {constantTrue}；恒假 {constantFalse}；需区分且求出规则 {withRules}；不可分 {unseparable}");
        Console.WriteLine($"  用时 {watch.Elapsed.TotalMinutes:N1} 分钟；规则 {ruleLines.Count} 条");
        Console.WriteLine($"  规则表 {jsonlPath}");
        Console.WriteLine($"  不可分表 {unseparablePath}");

        exitCode = unseparable == 0 ? 0 : 2;
        return true;
    }

    private static void SolveGroup(
        Group group,
        int maxAtoms,
        bool compress,
        List<string> ruleLines,
        List<string> tsvLines,
        List<string> unseparableLines,
        List<string> summaryLines,
        ref long constantTrue,
        ref long constantFalse,
        ref long withRules,
        ref long unseparable)
    {
        int selfQuadrant = group.Column;

        var shapes = new List<ulong>();
        var supports = new List<ulong>();
        var enables = new List<byte>();

        int positives = 0;
        foreach (string positiveFile in group.PositiveFiles)
        {
            positives += ReadFile(positiveFile, selfQuadrant, shapes, supports, enables);
        }

        int negStart = shapes.Count;

        int negatives = 0;
        foreach (string negativeFile in group.NegativeFiles)
        {
            negatives += ReadFile(negativeFile, selfQuadrant, shapes, supports, enables);
        }

        if (_dedupe)
        {
            int beforePos = positives;
            int beforeNeg = negatives;
            (positives, negatives) = DedupeGroup(shapes, supports, enables, positives, negatives);

            if (beforePos != positives || beforeNeg != negatives)
            {
                Console.WriteLine(
                    $"    {group.Name}：去重 正 {beforePos}→{positives}，反 {beforeNeg}→{negatives}");
            }
        }

        if (_checkPostInitConflicts && positives > 0 && negatives > 0)
        {
            var positiveKeys = new HashSet<(ulong Shape, byte Enable, ulong Supports)>();

            for (int i = 0; i < positives; i++)
            {
                positiveKeys.Add((ClearInitLayers(shapes[i]), enables[i], supports[i]));
            }

            long conflicts = 0;
            ulong witness = 0;

            for (int i = positives; i < positives + negatives; i++)
            {
                if (positiveKeys.Contains((ClearInitLayers(shapes[i]), enables[i], supports[i])))
                {
                    conflicts++;

                    if (witness == 0)
                    {
                        witness = shapes[i];
                    }
                }
            }

            if (conflicts > 0)
            {
                Console.WriteLine(
                    $"    ！{group.Name}：post-init 特征冲突 {conflicts} 条（反例与正例初始化后特征完全相同），例 {witness:x16}");
            }
        }

        if (positives == 0 && negatives == 0)
        {
            summaryLines.Add($"{group.Name}\t0\t0\t空\t0");
            return;
        }

        if (positives == 0)
        {
            constantFalse++;
            summaryLines.Add($"{group.Name}\t0\t{negatives}\t恒假\t0");
            return;
        }

        if (negatives == 0)
        {
            constantTrue++;
            summaryLines.Add($"{group.Name}\t{positives}\t0\t恒真\t1");
            EmitRule(group, 1, Array.Empty<(int, uint)>(), positives, ruleLines, tsvLines);
            return;
        }

        int n = positives + negatives;
        int words = (n + 63) / 64;
        int posWords = (positives + 63) / 64;

        // 位置区间：正例 [0, positives)，反例 [positives, n)
        var posMask = new ulong[words];

        for (int w = 0; w < posWords; w++)
        {
            posMask[w] = ulong.MaxValue;
        }

        if (posWords > 0 && (positives & 63) != 0)
        {
            posMask[posWords - 1] &= (1UL << (positives & 63)) - 1;
        }

        var lastMask = n == 0 ? 0UL : (n & 63) == 0 ? ulong.MaxValue : (1UL << (n & 63)) - 1;

        // ① 原子位集：feature = value
        var atomBits = new ulong[AtomCount][];

        for (int a = 0; a < AtomCount; a++)
        {
            atomBits[a] = new ulong[words];
        }

        const int BuildChunk = 1 << 16;

        Parallel.For(0, (n + BuildChunk - 1) / BuildChunk, chunkIndex =>
        {
            int begin = chunkIndex * BuildChunk;
            int end = Math.Min(n, begin + BuildChunk);

            Span<int> values = stackalloc int[FeatureCount];

            for (int i = begin; i < end; i++)
            {
                Extract(shapes[i], enables[i], supports[i], group.Column, group.Layer, values);

                int word = i >> 6;
                ulong bit = 1UL << (i & 63);

                for (int f = 0; f < FeatureCount; f++)
                {
                    atomBits[AtomOffset(f) + values[f]][word] |= bit;
                }
            }
        });

        // ② 顺序覆盖：反复求「纯正例的合取规则」，覆盖完剩余正例
        var remaining = new ulong[words];

        for (int w = 0; w < posWords; w++)
        {
            remaining[w] = ulong.MaxValue;
        }

        if (posWords > 0 && (positives & 63) != 0)
        {
            remaining[posWords - 1] &= (1UL << (positives & 63)) - 1;
        }

        long remainingCount = positives;
        int ruleIndex = 0;
        bool failed = false;
        var learnedMasks = new List<uint[]>();

        while (remainingCount > 0 && !failed)
        {
            var covered = new ulong[words];

            for (int w = 0; w < words; w++)
            {
                covered[w] = w == words - 1 ? lastMask : ulong.MaxValue;
            }

            var atoms = new List<(int Feature, uint Mask)>();
            var usedFeature = new bool[FeatureCount];
            long coveredNeg = negatives;
            bool grown = false;

            while (coveredNeg > 0)
            {
                if (atoms.Count >= maxAtoms)
                {
                    break;
                }

                int bestFeature = -1;
                int bestValue = -1;
                uint bestMask = 0;
                double bestGain = double.NegativeInfinity;

                long coveredPos = 0;
                long coveredRem = 0;

                for (int w = 0; w < words; w++)
                {
                    if (covered[w] == 0)
                    {
                        continue;
                    }

                    coveredPos += BitOperations.PopCount(covered[w] & posMask[w]);
                    coveredRem += BitOperations.PopCount(covered[w] & remaining[w]);
                }

                for (int f = 0; f < FeatureCount; f++)
                {
                    if (usedFeature[f])
                    {
                        continue;
                    }

                    int domain = FeatureDomain(f);
                    int candidates = _valueSets && f < TypeFeatures ? 15 : domain;

                    for (int cv = 0; cv < candidates; cv++)
                    {
                        uint candMask = _valueSets && f < TypeFeatures ? (uint)(cv + 1) : 1u << cv;

                        long candPos = 0;
                        long candTotal = 0;
                        long candRem = 0;

                        for (int w = 0; w < words; w++)
                        {
                            ulong c = covered[w] & AtomBitsAt(atomBits, f, candMask, w);

                            if (c == 0)
                            {
                                continue;
                            }

                            candTotal += BitOperations.PopCount(c);
                            candPos += BitOperations.PopCount(c & posMask[w]);
                            candRem += BitOperations.PopCount(c & remaining[w]);
                        }

                        if (candRem == 0)
                        {
                            continue;
                        }

                        long candNeg = candTotal - candPos;

                        double p = candRem;
                        double ng = candNeg;
                        double r = coveredRem;
                        double curNeg = coveredNeg;

                        double gain = p * (Math.Log2((p) / (p + ng)) - Math.Log2(r / (r + curNeg)));

                        if (gain > bestGain + 1e-12 ||
                            (Math.Abs(gain - bestGain) <= 1e-12 && (bestFeature < 0 ||
                                f < bestFeature ||
                                (f == bestFeature && cv < bestValue))))
                        {
                            bestGain = gain;
                            bestFeature = f;
                            bestValue = cv;
                            bestMask = candMask;
                        }
                    }
                }

                if (bestFeature < 0)
                {
                    break;
                }

                for (int w = 0; w < words; w++)
                {
                    covered[w] &= AtomBitsAt(atomBits, bestFeature, bestMask, w);
                }

                usedFeature[bestFeature] = true;
                atoms.Add((bestFeature, bestMask));

                long total = 0;

                for (int w = 0; w < words; w++)
                {
                    total += BitOperations.PopCount(covered[w]);
                }

                coveredNeg = total - CountPositive(covered, posMask, words);
                grown = true;
            }

            if (!grown)
            {
                // 没有原子可用 ⇒ 特征不足
                int witness = FindNegative(covered, positives, words);
                unseparableLines.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{group.Name}\t{(witness >= 0 ? shapes[witness] : 0UL):x16}\t特征不足：无法构造纯正例合取"));
                unseparable++;
                failed = true;
                break;
            }

            if (coveredNeg > 0)
            {
                int witness = FindNegative(covered, positives, words);
                unseparableLines.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{group.Name}\t{(witness >= 0 ? shapes[witness] : 0UL):x16}\t条件数超限（{atoms.Count}）仍未排除全部反例"));
                unseparable++;
                failed = true;
                break;
            }

            // ③ 后向剪枝：去掉某个原子后规则仍纯正例 ⇒ 删掉它
            for (int index = atoms.Count - 1; index >= 0; index--)
            {
                long pos = 0;
                long neg = 0;

                for (int w = 0; w < words; w++)
                {
                    ulong c = w == words - 1 ? lastMask : ulong.MaxValue;

                    for (int j = 0; j < atoms.Count; j++)
                    {
                        if (j == index)
                        {
                            continue;
                        }

                        c &= AtomBitsAt(atomBits, atoms[j].Feature, atoms[j].Mask, w);

                        if (c == 0)
                        {
                            break;
                        }
                    }

                    if (c == 0)
                    {
                        continue;
                    }

                    long all = BitOperations.PopCount(c);
                    long p = BitOperations.PopCount(c & posMask[w]);
                    pos += p;
                    neg += all - p;
                }

                if (neg == 0 && pos > 0)
                {
                    atoms.RemoveAt(index);
                }
            }

            // ④ 用最终规则覆盖正例
            long rulePositives = 0;

            for (int w = 0; w < words; w++)
            {
                ulong c = w == words - 1 ? lastMask : ulong.MaxValue;

                foreach ((int feature, uint atomMask) in atoms)
                {
                    c &= AtomBitsAt(atomBits, feature, atomMask, w);

                    if (c == 0)
                    {
                        break;
                    }
                }

                rulePositives += BitOperations.PopCount(c & posMask[w]);

                if (c != 0)
                {
                    remaining[w] &= ~c;
                }
            }

            long remainingAfter = 0;

            for (int w = 0; w < words; w++)
            {
                remainingAfter += BitOperations.PopCount(remaining[w]);
            }

            ruleIndex++;
            learnedMasks.Add(MasksOf(atoms));

            if (remainingAfter >= remainingCount)
            {
                // 没有进展（理论上不该发生）
                unseparableLines.Add($"{group.Name}\t-\t顺序覆盖无进展");
                unseparable++;
                failed = true;
                break;
            }

            remainingCount = remainingAfter;
        }

        if (failed)
        {
            summaryLines.Add($"{group.Name}\t{positives}\t{negatives}\t不可分\t{ruleIndex}");
            return;
        }

        // ⑤ 压缩：删除被其它规则并集覆盖的规则 / 合并只在一个特征上不同的规则 /
        //    对规则做「去掉约束」的泛化。全部在组内做，且保证不碰反例、不丢正例。
        var finalMasks = learnedMasks;

        if (compress && learnedMasks.Count > 1)
        {
            finalMasks = CompressRules(
                learnedMasks,
                atomBits,
                posMask,
                words,
                lastMask,
                out long mergedCount,
                out long generalizedCount,
                out long droppedCount);

            if (mergedCount + generalizedCount + droppedCount > 0)
            {
                Console.WriteLine(
                    $"    {group.Name}：{learnedMasks.Count} → {finalMasks.Count} 条" +
                    $"（合并 {mergedCount}；泛化 {generalizedCount}；删冗余 {droppedCount}）");
            }
        }

        int emitted = 0;
        long totalCovered = 0;
        var unionCoverage = new ulong[words];

        foreach (uint[] masks in finalMasks)
        {
            ulong[] coverage = CoverageOf(masks, atomBits, words, lastMask);

            long rulePositives = 0;

            for (int w = 0; w < words; w++)
            {
                rulePositives += BitOperations.PopCount(coverage[w] & posMask[w]);
                unionCoverage[w] |= coverage[w];
            }

            if (rulePositives == 0)
            {
                // 压缩后变成不覆盖任何正例的死规则（纯但不命中样例）：丢掉
                continue;
            }

            emitted++;
            totalCovered += rulePositives;
            EmitRule(group, emitted, ConstraintList(masks), rulePositives, ruleLines, tsvLines);
        }

        // 自检：压缩后所有正例仍被规则覆盖
        long coveredPositives = 0;

        for (int w = 0; w < words; w++)
        {
            coveredPositives += BitOperations.PopCount(unionCoverage[w] & posMask[w]);
        }

        if (coveredPositives != positives)
        {
            Console.WriteLine(
                $"    ！{group.Name}：压缩后正例覆盖 {coveredPositives} / {positives}，已回退未压缩规则");
            Console.WriteLine("    回退原因：合并/泛化可能改变了覆盖集合");
            // 回退：重新按未压缩的规则输出（去掉刚写入的行）
            ruleLines.RemoveRange(ruleLines.Count - emitted, emitted);
            tsvLines.RemoveRange(tsvLines.Count - emitted, emitted);
            emitted = 0;

            foreach (uint[] masks in learnedMasks)
            {
                ulong[] coverage = CoverageOf(masks, atomBits, words, lastMask);
                long rulePositives = 0;

                for (int w = 0; w < words; w++)
                {
                    rulePositives += BitOperations.PopCount(coverage[w] & posMask[w]);
                }

                emitted++;
                EmitRule(group, emitted, ConstraintList(masks), rulePositives, ruleLines, tsvLines);
            }
        }

        withRules++;
        summaryLines.Add($"{group.Name}\t{positives}\t{negatives}\t需区分\t{emitted}");
    }

    // ---------- 规则压缩：位集工具 ----------

    private static int FullMask(int feature)
    {
        return (1 << FeatureDomain(feature)) - 1;
    }

    private static ulong AtomBitsAt(ulong[][] atomBits, int feature, uint mask, int word)
    {
        if (feature < TypeFeatures && _valueSets)
        {
            ulong bits = 0;

            for (int v = 0; v < 4; v++)
            {
                if ((mask & (1u << v)) != 0)
                {
                    bits |= atomBits[AtomOffset(feature) + v][word];
                }
            }

            return bits;
        }

        return atomBits[AtomOffset(feature) + BitOperations.TrailingZeroCount(mask)][word];
    }

    private static uint[] MasksOf(List<(int Feature, uint Mask)> atoms)
    {
        var masks = new uint[FeatureCount];

        for (int f = 0; f < FeatureCount; f++)
        {
            masks[f] = (uint)FullMask(f);
        }

        foreach ((int feature, uint mask) in atoms)
        {
            masks[feature] = mask;
        }

        return masks;
    }

    private static List<(int Feature, uint Mask)> ConstraintList(uint[] masks)
    {
        var result = new List<(int, uint)>();

        for (int f = 0; f < FeatureCount; f++)
        {
            if (masks[f] != (uint)FullMask(f))
            {
                result.Add((f, masks[f]));
            }
        }

        return result;
    }

    private static ulong[] CoverageOf(uint[] masks, ulong[][] atomBits, int words, ulong lastMask)
    {
        var coverage = new ulong[words];

        for (int w = 0; w < words; w++)
        {
            ulong c = w == words - 1 ? lastMask : ulong.MaxValue;

            for (int f = 0; f < FeatureCount && c != 0; f++)
            {
                uint mask = masks[f];

                if (mask == (uint)FullMask(f))
                {
                    continue;
                }

                int domain = FeatureDomain(f);
                ulong bits = 0;

                for (int v = 0; v < domain; v++)
                {
                    if ((mask & (1u << v)) != 0)
                    {
                        bits |= atomBits[AtomOffset(f) + v][w];
                    }
                }

                c &= bits;
            }

            coverage[w] = c;
        }

        return coverage;
    }

    private static bool IsPure(
        uint[] masks,
        ulong[][] atomBits,
        ulong[] posMask,
        int words,
        ulong lastMask)
    {
        for (int w = 0; w < words; w++)
        {
            ulong c = w == words - 1 ? lastMask : ulong.MaxValue;

            for (int f = 0; f < FeatureCount && c != 0; f++)
            {
                uint mask = masks[f];

                if (mask == (uint)FullMask(f))
                {
                    continue;
                }

                int domain = FeatureDomain(f);
                ulong bits = 0;

                for (int v = 0; v < domain; v++)
                {
                    if ((mask & (1u << v)) != 0)
                    {
                        bits |= atomBits[AtomOffset(f) + v][w];
                    }
                }

                c &= bits;
            }

            if ((c & ~posMask[w]) != 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 压缩一组有序规则（并集语义，规则顺序无关）：
    /// (a) 删掉被其它规则并集覆盖的冗余规则；
    /// (b) 合并只在 1 个特征上不同的两条规则（该特征取值的并集），要求仍纯正例；
    /// (c) 删掉规则中可去掉仍纯正例的约束（泛化）。
    /// 输出仍是若干纯正例合取，覆盖全部正例（不丢正例）。
    /// </summary>
    private static List<uint[]> CompressRules(
        List<uint[]> rules,
        ulong[][] atomBits,
        ulong[] posMask,
        int words,
        ulong lastMask,
        out long mergedCount,
        out long generalizedCount,
        out long droppedCount)
    {
        mergedCount = 0;
        generalizedCount = 0;
        droppedCount = 0;

        var list = new List<uint[]>(rules.Count);

        foreach (uint[] rule in rules)
        {
            list.Add((uint[])rule.Clone());
        }

        bool changed = true;
        int guard = 0;

        while (changed && guard < 128 && list.Count > 0)
        {
            changed = false;
            guard++;

            // (a) 删冗余（逐条删；冗余规则的覆盖一定被其余并集包含，删了不改变并集）
            var coverages = new List<ulong[]>(list.Count);

            foreach (uint[] masks in list)
            {
                coverages.Add(CoverageOf(masks, atomBits, words, lastMask));
            }

            bool dropped = true;

            while (dropped)
            {
                dropped = false;

                int count = list.Count;

                // 前后缀 OR，用来快速求「除 i 之外的并集」
                var prefix = new ulong[count][];
                var suffix = new ulong[count][];

                ulong[] running = new ulong[words];

                for (int i = 0; i < count; i++)
                {
                    prefix[i] = (ulong[])running.Clone();

                    for (int w = 0; w < words; w++)
                    {
                        running[w] |= coverages[i][w];
                    }
                }

                Array.Clear(running, 0, words);

                for (int i = count - 1; i >= 0; i--)
                {
                    suffix[i] = (ulong[])running.Clone();

                    for (int w = 0; w < words; w++)
                    {
                        running[w] |= coverages[i][w];
                    }
                }

                for (int i = 0; i < count && !dropped; i++)
                {
                    bool redundant = true;

                    for (int w = 0; w < words; w++)
                    {
                        if ((coverages[i][w] & ~(prefix[i][w] | suffix[i][w])) != 0)
                        {
                            redundant = false;
                            break;
                        }
                    }

                    if (redundant)
                    {
                        list.RemoveAt(i);
                        coverages.RemoveAt(i);
                        droppedCount++;
                        dropped = true;
                        changed = true;
                    }
                }
            }

            // (b) 合并：只在 1 个特征上不同（含「一方没有该约束」）→ 该特征取并集
            bool merged = true;

            while (merged)
            {
                merged = false;

                for (int i = 0; i < list.Count && !merged; i++)
                {
                    for (int j = i + 1; j < list.Count && !merged; j++)
                    {
                        int diffs = 0;

                        for (int f = 0; f < FeatureCount; f++)
                        {
                            if (list[i][f] != list[j][f])
                            {
                                diffs++;

                                if (diffs > _mergeDiffs)
                                {
                                    break;
                                }
                            }
                        }

                        if (diffs == 0 || diffs > _mergeDiffs)
                        {
                            continue;
                        }

                        var candidate = new uint[FeatureCount];

                        for (int f = 0; f < FeatureCount; f++)
                        {
                            candidate[f] = list[i][f] | list[j][f];
                        }

                        if (!IsPure(candidate, atomBits, posMask, words, lastMask))
                        {
                            continue;
                        }

                        list[i] = candidate;
                        list.RemoveAt(j);
                        mergedCount++;
                        merged = true;
                        changed = true;
                    }
                }
            }

            // (c) 泛化：去掉某条约束后仍纯正例 ⇒ 去掉
            for (int i = 0; i < list.Count; i++)
            {
                for (int f = 0; f < FeatureCount; f++)
                {
                    uint full = (uint)FullMask(f);

                    if (list[i][f] == full)
                    {
                        continue;
                    }

                    uint saved = list[i][f];
                    list[i][f] = full;

                    if (IsPure(list[i], atomBits, posMask, words, lastMask))
                    {
                        generalizedCount++;
                        changed = true;
                    }
                    else
                    {
                        list[i][f] = saved;
                    }
                }
            }
        }

        return list;
    }

    /// <summary>按 (shape, enable, supports) 去重；正例和反例各自去重（特征相同、标签不同不算重复）。</summary>
    private static (int Positives, int Negatives) DedupeGroup(
        List<ulong> shapes,
        List<ulong> supports,
        List<byte> enables,
        int positives,
        int negatives)
    {
        var seen = new HashSet<(ulong Shape, byte Enable, ulong Supports)>();
        int write = 0;

        for (int i = 0; i < positives; i++)
        {
            if (seen.Add((shapes[i], enables[i], supports[i])))
            {
                shapes[write] = shapes[i];
                supports[write] = supports[i];
                enables[write] = enables[i];
                write++;
            }
        }

        int newPositives = write;
        seen.Clear();

        for (int i = positives; i < positives + negatives; i++)
        {
            if (seen.Add((shapes[i], enables[i], supports[i])))
            {
                shapes[write] = shapes[i];
                supports[write] = supports[i];
                enables[write] = enables[i];
                write++;
            }
        }

        int newNegatives = write - newPositives;
        shapes.RemoveRange(write, shapes.Count - write);
        supports.RemoveRange(write, supports.Count - write);
        enables.RemoveRange(write, enables.Count - write);

        return (newPositives, newNegatives);
    }

    private static long CountPositive(ulong[] bits, ulong[] posMask, int words)
    {
        long count = 0;

        for (int w = 0; w < words; w++)
        {
            count += BitOperations.PopCount(bits[w] & posMask[w]);
        }

        return count;
    }

    private static int FindNegative(ulong[] covered, int positives, int words)
    {
        for (int w = 0; w < words; w++)
        {
            ulong value = covered[w];

            if (w == 0 && positives < 64)
            {
                value &= ~((1UL << positives) - 1);
            }
            else if (w < (positives + 63) / 64)
            {
                continue;
            }

            if (value != 0)
            {
                int bit = w * 64 + BitOperations.TrailingZeroCount(value);
                return bit >= positives ? bit : -1;
            }
        }

        return -1;
    }

    private static void EmitRule(
        Group group,
        int ruleIndex,
        IReadOnlyList<(int Feature, uint Mask)> constraints,
        long positives,
        List<string> ruleLines,
        List<string> tsvLines)
    {
        var builder = new StringBuilder();
        builder.Append("{\"group\":\"").Append(group.Name)
            .Append("\",\"column\":").Append(group.Column.ToString(CultureInfo.InvariantCulture))
            .Append(",\"layer\":").Append(group.Layer.ToString(CultureInfo.InvariantCulture))
            .Append(",\"type\":").Append(group.Type.ToString(CultureInfo.InvariantCulture))
            .Append(",\"rule\":").Append(ruleIndex.ToString(CultureInfo.InvariantCulture))
            .Append(",\"atoms\":[");

        for (int i = 0; i < constraints.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            int feature = constraints[i].Feature;
            uint mask = constraints[i].Mask;

            if (feature < TypeFeatures)
            {
                int role = feature / Layers;
                int layer = feature % Layers;

                builder.Append("{\"kind\":\"type\",\"role\":\"").Append(RoleNames[role])
                    .Append("\",\"layer\":").Append(layer.ToString(CultureInfo.InvariantCulture));

                if (BitOperations.PopCount(mask) == 1)
                {
                    builder.Append(",\"value\":\"").Append(TypeNames[BitOperations.TrailingZeroCount(mask)]).Append("\"}");
                }
                else
                {
                    builder.Append(",\"values\":[");

                    bool first = true;

                    for (int v = 0; v < 4; v++)
                    {
                        if ((mask & (1u << v)) == 0)
                        {
                            continue;
                        }

                        if (!first)
                        {
                            builder.Append(',');
                        }

                        first = false;
                        builder.Append('"').Append(TypeNames[v]).Append('"');
                    }

                    builder.Append("]}");
                }
            }
            else if (feature < TypeFeatures + SupportFeatures)
            {
                int offset = feature - TypeFeatures;
                int role = offset / (SupportLayers * 4);
                int rest = offset % (SupportLayers * 4);
                int layer = rest / 4 + 1;
                int flag = rest % 4;
                int value = BitOperations.TrailingZeroCount(mask);

                builder.Append("{\"kind\":\"support\",\"role\":\"").Append(RoleNames[role])
                    .Append("\",\"layer\":").Append(layer.ToString(CultureInfo.InvariantCulture))
                    .Append(",\"flag\":\"").Append(FlagNames[flag])
                    .Append("\",\"value\":").Append(value == 1 ? "true" : "false")
                    .Append('}');
            }
            else
            {
                int role = feature - TypeFeatures - SupportFeatures + 1;
                int value = BitOperations.TrailingZeroCount(mask);

                builder.Append("{\"kind\":\"enable\",\"role\":\"").Append(RoleNames[role])
                    .Append("\",\"layer\":").Append(group.Layer.ToString(CultureInfo.InvariantCulture))
                    .Append(",\"value\":").Append(value == 1 ? "true" : "false")
                    .Append('}');
            }
        }

        builder.Append("]}");
        ruleLines.Add(builder.ToString());

        tsvLines.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"{group.Name}\t{ruleIndex}\t{constraints.Count}\t{positives}\t{Describe(group, constraints)}"));
    }

    private static string Describe(Group group, IReadOnlyList<(int Feature, uint Mask)> constraints)
    {
        var parts = new List<string>(constraints.Count)
        {
            group.Type >= 0
                ? $"self@L{group.Layer}.type={TypeNames[group.Type]}"
                : $"self@L{group.Layer}.type=*",
        };

        foreach ((int feature, uint mask) in constraints)
        {
            parts.Add(DescribeAtom(feature, mask));
        }

        return string.Join(" 且 ", parts);
    }

    private static string DescribeAtom(int feature, uint mask)
    {
        if (feature < TypeFeatures)
        {
            string name = $"{RoleNames[feature / Layers]}@L{feature % Layers}.type";

            if (BitOperations.PopCount(mask) == 1)
            {
                return $"{name}={TypeNames[BitOperations.TrailingZeroCount(mask)]}";
            }

            var values = new List<string>();

            for (int v = 0; v < 4; v++)
            {
                if ((mask & (1u << v)) != 0)
                {
                    values.Add(TypeNames[v]);
                }
            }

            return $"{name}∈{{{string.Join(",", values)}}}";
        }

        int value = BitOperations.TrailingZeroCount(mask);

        if (feature < TypeFeatures + SupportFeatures)
        {
            int offset = feature - TypeFeatures;
            int role = offset / (SupportLayers * 4);
            int rest = offset % (SupportLayers * 4);
            return $"{RoleNames[role]}@L{rest / 4 + 1}.{FlagNames[rest % 4]}={(value == 1 ? "真" : "假")}";
        }

        int enableRole = feature - TypeFeatures - SupportFeatures + 1;
        return $"{RoleNames[enableRole]}@本层上方={(value == 1 ? "已拆" : "未拆")}";
    }

    private static int ReadFile(
        string path,
        int selfQuadrant,
        List<ulong> shapes,
        List<ulong> supports,
        List<byte> enables)
    {
        int count = 0;

        if (!File.Exists(path))
        {
            return 0;
        }

        foreach (string line in File.ReadLines(path, Encoding.UTF8))
        {
            if (!TryParseRecord(line, out ulong shape, out byte enable, out ulong supportBits))
            {
                continue;
            }

            if (((enable >> selfQuadrant) & 1) == 0)
            {
                continue;
            }

            shapes.Add(shape);
            enables.Add(enable);
            supports.Add(supportBits);
            count++;
        }

        return count;
    }

    private static bool TryParseRecord(
        string line,
        out ulong shape,
        out byte enable,
        out ulong supports)
    {
        shape = 0;
        enable = 0;
        supports = 0;

        // shape \t label \t type \t enable(hex) \t supports(hex16)
        int tab1 = line.IndexOf('\t');

        if (tab1 <= 0)
        {
            return false;
        }

        int tab2 = line.IndexOf('\t', tab1 + 1);

        if (tab2 < 0)
        {
            return false;
        }

        int tab3 = line.IndexOf('\t', tab2 + 1);

        if (tab3 < 0)
        {
            return false;
        }

        int tab4 = line.IndexOf('\t', tab3 + 1);

        if (tab4 < 0 || tab4 + 1 >= line.Length)
        {
            return false;
        }

        if (!ulong.TryParse(
            line.AsSpan(0, tab1),
            NumberStyles.HexNumber,
            CultureInfo.InvariantCulture,
            out shape))
        {
            return false;
        }

        if (!byte.TryParse(
            line.AsSpan(tab3 + 1, tab4 - tab3 - 1),
            NumberStyles.HexNumber,
            CultureInfo.InvariantCulture,
            out enable))
        {
            return false;
        }

        if (!ulong.TryParse(
            line.AsSpan(tab4 + 1).Trim(),
            NumberStyles.HexNumber,
            CultureInfo.InvariantCulture,
            out supports))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// 清掉层初始化（顶部连续、非空、不含晶体的层）——与 G5Precompute 的 hybrid 初值一致。
    /// 每层 4 象限 × 2bit = 8 bit。
    /// </summary>
    private static ulong ClearInitLayers(ulong shape)
    {
        for (int layer = Layers - 1; layer >= 0; layer--)
        {
            int shift = layer * 8;
            int byteValue = (int)((shape >> shift) & 0xFF);

            if (byteValue == 0)
            {
                break;
            }

            bool crystal = false;

            for (int q = 0; q < 4; q++)
            {
                if (((byteValue >> (q * 2)) & 3) == 3)
                {
                    crystal = true;
                    break;
                }
            }

            if (crystal)
            {
                break;
            }

            shape &= ~(0xFFUL << shift);
        }

        return shape;
    }

    /// <summary>取一条记录的 87 维特征值（shape 已是 canonical 方向）。</summary>
    private static void Extract(
        ulong shape,
        byte enableNibble,
        ulong supportBits,
        int column,
        int rowLayer,
        Span<int> values)
    {
        values.Clear();

        if (_postInit)
        {
            shape = ClearInitLayers(shape);
        }

        for (int role = 0; role < Roles; role++)
        {
            int quadrant = Quadrant(column, role);

            for (int layer = 0; layer < Layers; layer++)
            {
                int index = layer * 4 + quadrant;
                values[role * Layers + layer] = (int)((shape >> (index * 2)) & 3UL);
            }
        }

        for (int role = 0; role < Roles; role++)
        {
            int quadrant = Quadrant(column, role);

            for (int layer = 1; layer <= 4; layer++)
            {
                int baseIndex = TypeFeatures + role * (SupportLayers * 4) + (layer - 1) * 4;
                int sourceBase = quadrant * 16 + (layer - 1) * 4;

                for (int flag = 0; flag < 4; flag++)
                {
                    values[baseIndex + flag] = (int)((supportBits >> (sourceBase + flag)) & 1UL);
                }
            }
        }

        for (int role = 1; role < Roles; role++)
        {
            int quadrant = Quadrant(column, role);
            values[TypeFeatures + SupportFeatures + (role - 1)] = (enableNibble >> quadrant) & 1;
        }
    }

    private static int FeatureDomain(int feature)
    {
        return feature < TypeFeatures ? 4 : 2;
    }

    private static int AtomOffset(int feature)
    {
        if (feature < TypeFeatures)
        {
            return feature * 4;
        }

        if (feature < TypeFeatures + SupportFeatures)
        {
            return TypeFeatures * 4 + (feature - TypeFeatures) * 2;
        }

        return TypeFeatures * 4 + SupportFeatures * 2 + (feature - TypeFeatures - SupportFeatures) * 2;
    }

    private static int Quadrant(int column, int role)
    {
        return column switch
        {
            1 => role switch { 0 => 1, 1 => 0, 2 => 2, _ => 3 },
            2 => role switch { 0 => 2, 1 => 1, 2 => 3, _ => 0 },
            _ => role switch { 0 => 3, 1 => 0, 2 => 2, _ => 1 },
        };
    }

    private static IEnumerable<string> Prepend(string header, IEnumerable<string> rows)
    {
        yield return header;

        foreach (string row in rows)
        {
            yield return row;
        }
    }

    private static string Next(string[] args, ref int i)
    {
        if (i + 1 >= args.Length)
        {
            throw new FormatException(args[i] + " 需要一个值。");
        }

        return args[++i];
    }

    private static int ParseInt(string text, int fallback)
    {
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : fallback;
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            "用法：ShapeEditor.Tests --g5 minrule --spans <阶段C目录> --out <目录> " +
            "[--max-atoms N] [--group q1_L4_t1]");
    }

    private static string Resolve(string path)
    {
        return Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(RepoRoot, path));
    }

    private static string RepoRoot
    {
        get
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);

            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(directory.FullName, "ShapeEditor.Core")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            return Directory.GetCurrentDirectory();
        }
    }

    private sealed class Group
    {
        public Group(int column, int layer, int type, string positive, string negative)
            : this(column, layer, type, new[] { positive }, new[] { negative })
        {
        }

        public Group(int column, int layer, int type, string[] positives, string[] negatives)
        {
            Column = column;
            Layer = layer;
            Type = type;
            PositiveFiles = positives;
            NegativeFiles = negatives;
        }

        public int Column { get; }

        public int Layer { get; }

        /// <summary>类型；-1 = 同层四类型池化。</summary>
        public int Type { get; }

        public string[] PositiveFiles { get; }

        public string[] NegativeFiles { get; }

        public string Name => Type >= 0 ? $"q{Column}_L{Layer}_t{Type}" : $"q{Column}_L{Layer}_pool";
    }
}
