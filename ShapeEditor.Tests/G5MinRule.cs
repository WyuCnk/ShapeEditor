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

    private const int AtomCount = TypeFeatures * 4 + SupportFeatures * 2 + EnableFeatures * 2; // 214

    private static readonly string[] RoleNames = { "self", "nearQ0", "farQ0", "opposite" };

    private static readonly string[] FlagNames = { "left", "right", "diagLeft", "diagRight" };

    private static readonly string[] TypeNames = { "empty", "pin", "shape", "crystal" };

    public static bool TryRun(string[] args, int start, out int exitCode)
    {
        exitCode = 0;

        string spansDir = "artifacts/g5/spans";
        string outDir = "artifacts/g5/rules";
        string onlyGroup = string.Empty;
        int maxAtoms = 24;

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
        Console.WriteLine($"  筛选：本列 enable=1；maxAtoms={maxAtoms}");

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

        int positives = ReadFile(group.Positive, selfQuadrant, shapes, supports, enables);
        int negStart = shapes.Count;

        int negatives = ReadFile(group.Negative, selfQuadrant, shapes, supports, enables);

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
            EmitRule(group, 1, Array.Empty<(int, int)>(), positives, ruleLines, tsvLines);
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

        while (remainingCount > 0 && !failed)
        {
            var covered = new ulong[words];

            for (int w = 0; w < words; w++)
            {
                covered[w] = w == words - 1 ? lastMask : ulong.MaxValue;
            }

            var atoms = new List<(int Feature, int Value)>();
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

                    for (int v = 0; v < domain; v++)
                    {
                        ulong[] atom = atomBits[AtomOffset(f) + v];

                        long candPos = 0;
                        long candTotal = 0;
                        long candRem = 0;

                        for (int w = 0; w < words; w++)
                        {
                            ulong c = covered[w] & atom[w];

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
                                (f == bestFeature && v < bestValue))))
                        {
                            bestGain = gain;
                            bestFeature = f;
                            bestValue = v;
                        }
                    }
                }

                if (bestFeature < 0)
                {
                    break;
                }

                ulong[] chosen = atomBits[AtomOffset(bestFeature) + bestValue];

                for (int w = 0; w < words; w++)
                {
                    covered[w] &= chosen[w];
                }

                usedFeature[bestFeature] = true;
                atoms.Add((bestFeature, bestValue));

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

                        c &= atomBits[AtomOffset(atoms[j].Feature) + atoms[j].Value][w];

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

                foreach ((int feature, int value) in atoms)
                {
                    c &= atomBits[AtomOffset(feature) + value][w];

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
            EmitRule(group, ruleIndex, atoms, rulePositives, ruleLines, tsvLines);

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

        withRules++;
        summaryLines.Add($"{group.Name}\t{positives}\t{negatives}\t需区分\t{ruleIndex}");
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
        IReadOnlyList<(int Feature, int Value)> atoms,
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

        for (int i = 0; i < atoms.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            int feature = atoms[i].Feature;
            int value = atoms[i].Value;

            if (feature < TypeFeatures)
            {
                int role = feature / Layers;
                int layer = feature % Layers;

                builder.Append("{\"kind\":\"type\",\"role\":\"").Append(RoleNames[role])
                    .Append("\",\"layer\":").Append(layer.ToString(CultureInfo.InvariantCulture))
                    .Append(",\"value\":\"").Append(TypeNames[value]).Append("\"}");
            }
            else if (feature < TypeFeatures + SupportFeatures)
            {
                int offset = feature - TypeFeatures;
                int role = offset / (SupportLayers * 4);
                int rest = offset % (SupportLayers * 4);
                int layer = rest / 4 + 1;
                int flag = rest % 4;

                builder.Append("{\"kind\":\"support\",\"role\":\"").Append(RoleNames[role])
                    .Append("\",\"layer\":").Append(layer.ToString(CultureInfo.InvariantCulture))
                    .Append(",\"flag\":\"").Append(FlagNames[flag])
                    .Append("\",\"value\":").Append(value == 1 ? "true" : "false")
                    .Append('}');
            }
            else
            {
                int role = feature - TypeFeatures - SupportFeatures + 1;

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
            $"{group.Name}\t{ruleIndex}\t{atoms.Count}\t{positives}\t{Describe(group, atoms)}"));
    }

    private static string Describe(Group group, IReadOnlyList<(int Feature, int Value)> atoms)
    {
        var parts = new List<string>(atoms.Count)
        {
            $"self@L{group.Layer}.type={TypeNames[group.Type]}",
        };

        foreach ((int feature, int value) in atoms)
        {
            parts.Add(DescribeAtom(feature, value));
        }

        return string.Join(" 且 ", parts);
    }

    private static string DescribeAtom(int feature, int value)
    {
        if (feature < TypeFeatures)
        {
            return $"{RoleNames[feature / Layers]}@L{feature % Layers}.type={TypeNames[value]}";
        }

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
        {
            Column = column;
            Layer = layer;
            Type = type;
            Positive = positive;
            Negative = negative;
        }

        public int Column { get; }

        public int Layer { get; }

        public int Type { get; }

        public string Positive { get; }

        public string Negative { get; }

        public string Name => $"q{Column}_L{Layer}_t{Type}";
    }
}
