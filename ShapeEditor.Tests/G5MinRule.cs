using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;
using ShapeEditor.Core.Analysis.Tmam.G5;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Tests;

/// <summary>
/// TMAM-G5 阶段 D：求最小区分规则（<c>--g5 minrule</c>）。
///
/// <para>输入是阶段 C 的 54 个分组 TSV（<c>--g5 spans</c> 的产物）。每个 (列, 层, 类型) 分组里，
/// 正例 = 要拆，反例 = 不拆。按 <c>docs/tmam-g5-min-rule-ilp.md</c>：</para>
/// <list type="bullet">
///   <item>反例数 0 ⇒ 恒真，写成常数；正例数 0 ⇒ 恒假，该组不需要规则。</item>
///   <item>两类都有 ⇒ 候选条件只能是「特征在正例上的公共取值」，求最小集合覆盖。</item>
///   <item>覆盖不出来 ⇒ 记为「不可分对」，打印代表图形与缺的特征。</item>
/// </list>
///
/// <para>特征：四种角色 × 五层的类型（20 个）+ 四种角色在本行层的四个支撑标记（16 个）。</para>
/// </summary>
internal static class G5MinRule
{
    private const int Layers = 5;
    private const int Roles = 4;
    private const int TypeFeatures = Roles * Layers;
    private const int SupportFeatures = Roles * Layers * 4;
    private const int EnableFeatures = Roles * Layers;
    private const int SeenFeatures = Layers;

    private const int FeatureCount = TypeFeatures + SupportFeatures + EnableFeatures + SeenFeatures;

    private static readonly ShapeConfig Config = new(5, 4);

    private static G5ConditionSet _set = G5ConditionSet.Parse("{}");

    private static G5ColumnTableSet? _columnTable;

    private static readonly string[] RoleNames = { "self", "nearQ0", "farQ0", "opposite" };

    private static readonly string[] FlagNames = { "left", "right", "diagLeft", "diagRight" };

    private static readonly string[] TypeNames = { "empty", "pin", "shape", "crystal" };

    public static bool TryRun(string[] args, int start, out int exitCode)
    {
        exitCode = 0;

        string spansDir = "artifacts/g5/spans";
        string outDir = "artifacts/g5/rules";
        string conditions = "tables/conditions-columns-folded.json";
        string layerTable = "tables/conditions-r184.json";
        string onlyGroup = string.Empty;
        string diagHex = string.Empty;
        int maxNegatives = 2_000_000;
        int maxPositives = 0;
        int maxConditions = 8;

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
                    case "--conditions":
                        conditions = Next(args, ref i);
                        break;
                    case "--layer-table":
                        layerTable = Next(args, ref i);
                        break;
                    case "--group":
                        onlyGroup = Next(args, ref i);
                        break;
                    case "--max-neg":
                        maxNegatives = ParseInt(Next(args, ref i), maxNegatives);
                        break;
                    case "--max-pos":
                        maxPositives = ParseInt(Next(args, ref i), maxPositives);
                        break;
                    case "--max-conditions":
                        maxConditions = ParseInt(Next(args, ref i), maxConditions);
                        break;
                    case "--diag":
                        diagHex = Next(args, ref i);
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

        // 训练特征里的「上方已拆」位要靠引擎现算，所以这里要装同一套表。
        _set = G5ConditionSet.Load(Resolve(layerTable));
        _columnTable = G5ColumnTableSet.Parse(
            File.ReadAllText(Resolve(conditions), Encoding.UTF8),
            G5ColumnEvalMode.Direct);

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
            int layerCount = col == 1 ? 5 : 4;

            for (int layer = 0; layer < layerCount; layer++)
            {
                for (int type = 1; type <= 3; type++)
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

        Console.WriteLine($"阶段 D：{groups.Count} 个分组；spans={spansDir}");
        Console.WriteLine($"  参数 maxNeg={maxNegatives:N0} maxPos={(maxPositives > 0 ? maxPositives.ToString("N0", CultureInfo.InvariantCulture) : "不限")} maxConditions={maxConditions}");

        long constantTrue = 0;
        long constantFalse = 0;
        long separated = 0;
        long unseparable = 0;

        var rules = new List<string>();
        var featureRows = new List<string>();
        var unseparableRows = new List<string>();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        if (diagHex.Length > 0)
        {
            ulong diagValue = Convert.ToUInt64(diagHex, 16);
            var diagValues = new int[FeatureCount];

            foreach (string probe in new[] { "q1_L1_t1", "q1_L2_t2", "q1_L2_t3", "q1_L3_t2", "q1_L3_t3", "q2_L2_t1", "q2_L3_t2" })
            {
                int pc = probe[1] - '0';
                int pl = probe[4] - '0';

                Extract(diagValue, pc, pl, diagValues);
                Console.WriteLine($"  diag {probe}: seen=[{string.Join(",", diagValues[120..125])}] enable-self<L={diagValues[100 + 0 * 5 + 0]}.. {diagValues[100 + 0 * 5 + 1]},{diagValues[100 + 0 * 5 + 2]},{diagValues[100 + 0 * 5 + 3]},{diagValues[100 + 0 * 5 + 4]}]");
            }

            exitCode = 0;
            return true;
        }

        var sizeMap = LoadGroupSizes(Path.Combine(spansDir, "group-sizes.tsv"));

        foreach (Group group in groups)
        {
            if (onlyGroup.Length > 0 && !string.Equals(group.Name, onlyGroup, StringComparison.Ordinal))
            {
                continue;
            }

            long positives = sizeMap.TryGetValue(group.Name, out (long Pos, long Neg) size)
                ? size.Pos
                : CountLines(group.Positive);
            long negatives = sizeMap.TryGetValue(group.Name, out size)
                ? size.Neg
                : CountLines(group.Negative);

            if (positives == 0 && negatives == 0)
            {
                continue;
            }

            if (negatives == 0)
            {
                constantTrue++;
                rules.Add(FormatRule(group, 1, "（恒真）本组全部要拆", positives, 0, 0));
                featureRows.Add(FeatureJson(group, "constant-true", Array.Empty<int>(), Array.Empty<uint>()));
                continue;
            }

            if (positives == 0)
            {
                constantFalse++;
                continue;
            }

            Solve(group, positives, negatives, maxPositives, maxNegatives, maxConditions, rules, featureRows, unseparableRows, ref separated, ref unseparable);

            Console.WriteLine(
                $"  {group.Name}：正 {positives:N0} / 反 {negatives:N0} 处理完，用时 {watch.Elapsed.TotalMinutes:N1} 分钟");
        }

        watch.Stop();

        string rulesPath = Path.Combine(outDir, "strip-rules.tsv");
        File.WriteAllLines(rulesPath, Prepend("group\trule\tconditions\tpositives\tnegatives_excluded\tconditions_used\tover_limit", rules), new UTF8Encoding(false));

        string featuresPath = Path.Combine(outDir, "strip-rules.jsonl");
        File.WriteAllLines(featuresPath, featureRows, new UTF8Encoding(false));

        string unseparablePath = Path.Combine(outDir, "unseparable.tsv");
        File.WriteAllLines(unseparablePath, Prepend("group\tshape\treason", unseparableRows), new UTF8Encoding(false));

        Console.WriteLine();
        Console.WriteLine("== 阶段 D 结果 ==");
        Console.WriteLine($"  分组 {groups.Count}；恒真 {constantTrue}；恒假 {constantFalse}；需区分且求出规则 {separated}；不可分 {unseparable}");
        Console.WriteLine($"  用时 {watch.Elapsed.TotalMinutes:N1} 分钟");
        Console.WriteLine($"  规则表 {rulesPath}");
        Console.WriteLine($"  不可分表 {unseparablePath}");

        exitCode = unseparable == 0 ? 0 : 2;
        return true;
    }

    private static void Solve(
        Group group,
        long positives,
        long negatives,
        int maxPositives,
        int maxNegatives,
        int maxConditions,
        List<string> rules,
        List<string> featureRows,
        List<string> unseparableRows,
        ref long separated,
        ref long unseparable)
    {
        // 读入本组样本：正例全量、反例按上限采样。最大组正例 7500 万 ≈ 600 MB。
        var phaseWatch = System.Diagnostics.Stopwatch.StartNew();
        var random = new Random(12345);
        var positiveList = new List<ulong>();
        int positiveIndex = 0;

        foreach (ulong shape in ReadShapes(group.Positive))
        {
            if (maxPositives <= 0 || positiveList.Count < maxPositives)
            {
                positiveList.Add(shape);
            }
            else
            {
                int choice = random.Next(positiveIndex + 1);

                if (choice < maxPositives)
                {
                    positiveList[choice] = shape;
                }
            }

            positiveIndex++;
        }

        ulong[] positiveShapes = positiveList.ToArray();
        positiveList.Clear();
        Console.WriteLine($"    [{group.Name}] read-pos {positiveShapes.Length:N0} in {phaseWatch.Elapsed.TotalSeconds:N1}s");

        var negativeList = new List<ulong>();
        int negativeIndex = 0;

        foreach (ulong shape in ReadShapes(group.Negative))
        {
            if (maxNegatives <= 0 || negativeList.Count < maxNegatives)
            {
                negativeList.Add(shape);
            }
            else
            {
                int choice = random.Next(negativeIndex + 1);

                if (choice < maxNegatives)
                {
                    negativeList[choice] = shape;
                }
            }

            negativeIndex++;
        }

        ulong[] negativeShapes = negativeList.ToArray();
        negativeList.Clear();
        Console.WriteLine($"    [{group.Name}] read-neg {negativeShapes.Length:N0} in {phaseWatch.Elapsed.TotalSeconds:N1}s");

        // ① 正例上的公共取值：每个特征一条候选条件。
        // 用简单重载的 Parallel.For（带 localInit 的重载实测只吃到 2.5 核）；
        // 加锁只在某特征出现「还没见过的取值」时发生，几乎为零。
        var allowed = new uint[FeatureCount];
        object gate = new();

        Parallel.For(
            0,
            positiveShapes.Length,
            i =>
            {
                Span<int> values = stackalloc int[FeatureCount];
                Extract(positiveShapes[i], group.Column, group.Layer, values);

                for (int f = 0; f < FeatureCount; f++)
                {
                    uint bit = 1u << values[f];

                    if ((allowed[f] & bit) == 0)
                    {
                        lock (gate)
                        {
                            allowed[f] |= bit;
                        }
                    }
                }
            });

        positiveShapes = Array.Empty<ulong>();
        Console.WriteLine($"    [{group.Name}] allowed in {phaseWatch.Elapsed.TotalSeconds:N1}s");

        // ② 反例上每个特征能排除谁：先并行求每条反例的特征值，再串行建位图
        int count = negativeShapes.Length;

        if (count == 0)
        {
            return;
        }

        var negativeValues = new byte[count * FeatureCount];

        Parallel.For(
            0,
            count,
            i =>
            {
                Span<int> values = stackalloc int[FeatureCount];
                Extract(negativeShapes[i], group.Column, group.Layer, values);
                int offset = i * FeatureCount;

                for (int f = 0; f < FeatureCount; f++)
                {
                    negativeValues[offset + f] = (byte)values[f];
                }
            });

        int words = (count + 63) / 64;
        Console.WriteLine($"    [{group.Name}] neg-values in {phaseWatch.Elapsed.TotalSeconds:N1}s");
        var exclusion = new ulong[FeatureCount][];

        for (int f = 0; f < FeatureCount; f++)
        {
            exclusion[f] = new ulong[words];
        }

        for (int i = 0; i < count; i++)
        {
            int offset = i * FeatureCount;

            for (int f = 0; f < FeatureCount; f++)
            {
                if (((allowed[f] >> negativeValues[offset + f]) & 1u) == 0)
                {
                    exclusion[f][i >> 6] |= 1UL << (i & 63);
                }
            }
        }

        Console.WriteLine($"    [{group.Name}] exclusion in {phaseWatch.Elapsed.TotalSeconds:N1}s");

        // ③ 贪心集合覆盖：每次挑排除最多「未覆盖反例」的特征
        int fullWords = words;
        var uncovered = new ulong[fullWords];

        for (int word = 0; word < fullWords; word++)
        {
            uncovered[word] = ulong.MaxValue;
        }

        if ((count & 63) != 0)
        {
            uncovered[fullWords - 1] &= (1UL << (count & 63)) - 1;
        }

        var selected = new List<int>();
        var remaining = count;

        while (remaining > 0)
        {
            int best = -1;
            long bestGain = 0;

            for (int f = 0; f < FeatureCount; f++)
            {
                long gain = 0;

                for (int word = 0; word < fullWords; word++)
                {
                    gain += BitOperations.PopCount(exclusion[f][word] & uncovered[word]);
                }

                if (gain > bestGain)
                {
                    bestGain = gain;
                    best = f;
                }
            }

            if (best < 0 || bestGain == 0)
            {
                // 存在一个反例，它在所有特征上都落在正例取值范围内 ⇒ 不可分对。
                int witnessIndex = -1;

                for (int word = 0; word < fullWords && witnessIndex < 0; word++)
                {
                    if (uncovered[word] != 0)
                    {
                        witnessIndex = word * 64 + BitOperations.TrailingZeroCount(uncovered[word]);
                    }
                }

                ulong witness = witnessIndex >= 0 && witnessIndex < negativeShapes.Length
                    ? negativeShapes[witnessIndex]
                    : 0UL;

                unseparableRows.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{group.Name}\t{witness:x16}\t特征不足：该反例在全部特征上都落在正例取值范围内"));

                unseparable++;
                return;
            }

            selected.Add(best);

            for (int word = 0; word < fullWords; word++)
            {
                uncovered[word] &= ~exclusion[best][word];
            }

            remaining = 0;

            for (int word = 0; word < fullWords; word++)
            {
                remaining += BitOperations.PopCount(uncovered[word]);
            }

            if (selected.Count >= maxConditions && remaining > 0)
            {
                break;
            }
        }

        bool overLimit = remaining > 0;
        string text = Describe(selected, allowed);

        if (overLimit)
        {
            unseparableRows.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{group.Name}\t-\t条件数超限：{selected.Count} 个条件仍未排除全部反例（剩余 {remaining:N0}）"));

            unseparable++;
            return;
        }

        separated++;
        rules.Add(FormatRule(group, 1, $"({text})", positives, count, selected.Count));
        featureRows.Add(FeatureJson(group, "conditions", selected.ToArray(), allowed));
    }

    /// <summary>找一个与反例特征值完全相同的正例（不可分对的可读证据）。</summary>
    private static ulong FindPartner(string positivePath, ulong witness, int column, int rowLayer)
    {
        Span<int> witnessValues = stackalloc int[FeatureCount];
        Extract(witness, column, rowLayer, witnessValues);

        Span<int> values = stackalloc int[FeatureCount];

        foreach (ulong shape in ReadShapes(positivePath))
        {
            Extract(shape, column, rowLayer, values);

            bool same = true;

            for (int f = 0; f < FeatureCount; f++)
            {
                if (values[f] != witnessValues[f])
                {
                    same = false;
                    break;
                }
            }

            if (same)
            {
                return shape;
            }
        }

        return 0;
    }

    private static ulong FindUncovered(ulong[] uncovered, string path)    {
        for (int word = 0; word < uncovered.Length; word++)
        {
            ulong value = uncovered[word];

            if (value == 0)
            {
                continue;
            }

            int offset = BitOperations.TrailingZeroCount(value);
            int target = word * 64 + offset;
            int seen = 0;

            foreach (ulong shape in ReadShapes(path))
            {
                if (seen++ == target)
                {
                    return shape;
                }
            }

            return 0;
        }

        return 0;
    }

    private static string Describe(List<int> selected, uint[] allowed)
    {
        var parts = new List<string>(selected.Count);

        foreach (int feature in selected)
        {
            if (feature < TypeFeatures)
            {
                int role = feature / Layers;
                int layer = feature % Layers;
                var names = new List<string>();

                for (int value = 0; value < 4; value++)
                {
                    if ((allowed[feature] >> value & 1u) != 0)
                    {
                        names.Add(TypeNames[value]);
                    }
                }

                parts.Add($"{RoleNames[role]}@L{layer}∈{{{string.Join('|', names)}}}");
            }
            else if (feature < TypeFeatures + SupportFeatures)
            {
                int offset = feature - TypeFeatures;
                int role = offset / (Layers * 4);
                int rest = offset % (Layers * 4);
                int layer = rest / 4;
                int flag = rest % 4;
                string value = (allowed[feature] & 2u) != 0 ? "真" : "假";

                parts.Add($"{RoleNames[role]}@L{layer}.{FlagNames[flag]}={value}");
            }
            else if (feature < TypeFeatures + SupportFeatures + EnableFeatures)
            {
                int offset = feature - TypeFeatures - SupportFeatures;
                int role = offset / Layers;
                int layer = offset % Layers;
                string value = (allowed[feature] & 2u) != 0 ? "已拆" : "未拆";

                parts.Add($"{RoleNames[role]}@L{layer}上方={value}");
            }
            else
            {
                int layer = feature - TypeFeatures - SupportFeatures - EnableFeatures;
                string value = (allowed[feature] & 2u) != 0 ? "是" : "否";

                parts.Add($"L{layer}被评估={value}");
            }
        }

        return string.Join(" 且 ", parts);
    }

    /// <summary>结构化输出一条规则（一行 JSON），供阶段 E 建表脚本消费。</summary>
    private static string FeatureJson(Group group, string mode, int[] selected, uint[] allowed)
    {
        var builder = new StringBuilder();
        builder.Append("{\"group\":\"").Append(group.Name)
            .Append("\",\"column\":").Append(group.Column.ToString(CultureInfo.InvariantCulture))
            .Append(",\"layer\":").Append(group.Layer.ToString(CultureInfo.InvariantCulture))
            .Append(",\"type\":").Append(group.Type.ToString(CultureInfo.InvariantCulture))
            .Append(",\"mode\":\"").Append(mode)
            .Append("\",\"features\":[");

        for (int i = 0; i < selected.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            int feature = selected[i];

            if (feature < TypeFeatures)
            {
                int role = feature / Layers;
                int layer = feature % Layers;

                builder.Append("{\"kind\":\"type\",\"role\":\"").Append(RoleNames[role])
                    .Append("\",\"layer\":").Append(layer.ToString(CultureInfo.InvariantCulture))
                    .Append(",\"values\":[");

                bool first = true;

                for (int value = 0; value < 4; value++)
                {
                    if (((allowed[feature] >> value) & 1u) == 0)
                    {
                        continue;
                    }

                    if (!first)
                    {
                        builder.Append(',');
                    }

                    first = false;
                    builder.Append('"').Append(TypeNames[value]).Append('"');
                }

                builder.Append("]}");
            }
            else if (feature < TypeFeatures + SupportFeatures)
            {
                int offset = feature - TypeFeatures;
                int role = offset / (Layers * 4);
                int rest = offset % (Layers * 4);
                int layer = rest / 4;
                int flag = rest % 4;

                builder.Append("{\"kind\":\"support\",\"role\":\"").Append(RoleNames[role])
                    .Append("\",\"layer\":").Append(layer.ToString(CultureInfo.InvariantCulture))
                    .Append(",\"flag\":\"").Append(FlagNames[flag])
                    .Append("\",\"value\":").Append((allowed[feature] & 2u) != 0 ? "true" : "false")
                    .Append('}');
            }
            else if (feature < TypeFeatures + SupportFeatures + EnableFeatures)
            {
                int offset = feature - TypeFeatures - SupportFeatures;
                int role = offset / Layers;
                int layer = offset % Layers;

                builder.Append("{\"kind\":\"enable\",\"role\":\"").Append(RoleNames[role])
                    .Append("\",\"layer\":").Append(layer.ToString(CultureInfo.InvariantCulture))
                    .Append(",\"value\":").Append((allowed[feature] & 2u) != 0 ? "true" : "false")
                    .Append('}');
            }
            else
            {
                int layer = feature - TypeFeatures - SupportFeatures - EnableFeatures;

                builder.Append("{\"kind\":\"seen\",\"layer\":").Append(layer.ToString(CultureInfo.InvariantCulture))
                    .Append(",\"value\":").Append((allowed[feature] & 2u) != 0 ? "true" : "false")
                    .Append('}');
            }
        }

        builder.Append("]}");
        return builder.ToString();
    }

    private static string FormatRule(        Group group,
        int rule,
        string conditions,
        long positives,
        long excluded,
        int used)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{group.Name}\t{rule}\t{conditions}\t{positives}\t{excluded}\t{used}\t{(used > 6 ? "是" : "否")}");
    }

    private static IEnumerable<string> Prepend(string header, IEnumerable<string> rows)
    {
        yield return header;

        foreach (string row in rows)
        {
            yield return row;
        }
    }

    private static IEnumerable<ulong> ReadShapes(string path)
    {
        if (!File.Exists(path))
        {
            yield break;
        }

        foreach (string line in File.ReadLines(path, Encoding.UTF8))
        {
            int tab = line.IndexOf('\t');

            if (tab <= 0)
            {
                continue;
            }

            if (ulong.TryParse(
                line.AsSpan(0, tab),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out ulong shape))
            {
                yield return shape;
            }
        }
    }

    /// <summary>从阶段 C 的 group-sizes.tsv 取各组的正/反例数，省掉再扫一遍大文件。</summary>
    private static Dictionary<string, (long Pos, long Neg)> LoadGroupSizes(string path)
    {
        var map = new Dictionary<string, (long Pos, long Neg)>();

        if (!File.Exists(path))
        {
            return map;
        }

        foreach (string line in File.ReadLines(path, Encoding.UTF8))
        {
            if (line.Length == 0 || line.StartsWith("column", StringComparison.Ordinal))
            {
                continue;
            }

            string[] parts = line.Split('\t');

            if (parts.Length < 5)
            {
                continue;
            }

            string key = $"{parts[0]}_{parts[1]}_t{parts[2]}";
            long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out long positive);
            long.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out long negative);
            map[key] = (positive, negative);
        }

        return map;
    }

    private static long CountLines(string path)    {
        if (!File.Exists(path))
        {
            return 0;
        }

        long count = 0;

        using var reader = new StreamReader(path, Encoding.UTF8);

        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// 取一个图形的特征值：四种角色 × 五层的类型（0..3）+ 四种角色在本行层的四个支撑标记（0/1）。
    /// 图形已按 canonical 落盘（阶段 C 保证），这里直接按位取。
    /// </summary>
    private static void Extract(ulong shape, int column, int rowLayer, Span<int> values)
    {
        values.Clear();

        // canonical 旋转直接在 ulong 位层面做：最高晶体所在象限旋到 q0（与 G5Normalize 同口径）。
        ulong canonicalValue = CanonicalizeValue(shape);
        ShapeDocument canonical = ShapeBridge.ToDocument(canonicalValue, Config);

        for (int role = 0; role < Roles; role++)
        {
            int quadrant = Quadrant(column, role);

            for (int layer = 0; layer < Layers; layer++)
            {
                int index = layer * 4 + quadrant;
                values[role * Layers + layer] = (int)((canonicalValue >> (index * 2)) & 3UL);
            }
        }

        G5SupportFlags[,] supports = G5Precompute.ComputeSupports(canonical);

        for (int role = 0; role < Roles; role++)
        {
            int quadrant = Quadrant(column, role);

            for (int layer = 0; layer < Layers; layer++)
            {
                G5SupportFlags flags = supports[layer, quadrant];

                for (int flag = 0; flag < 4; flag++)
                {
                    values[TypeFeatures + role * Layers * 4 + layer * 4 + flag] = flags[flag] ? 1 : 0;
                }
            }
        }

        // 「上方已拆」：只保留规则自身层的那一位（= 引擎 key.enable 能表达的动态事实；
        // 更低层拿的是未来状态，表里写不出来，直接置 0 不参与候选）。
        int packed = CollectMasks(canonical, out int seen);

        for (int role = 0; role < Roles; role++)
        {
            int quadrant = Quadrant(column, role);

            // 与引擎一致：enable 初值 true，只对「实际被评估过的层」逐层 &= 掩码位
            // （空层、层初始化直接并入 hybrid 的顶层不参与），所以是 AND 不是 OR。
            bool above = true;

            for (int layer = Layers - 1; layer >= 0; layer--)
            {
                int index = TypeFeatures + SupportFeatures + role * Layers + layer;

                values[index] = layer >= rowLayer && above ? 1 : 0;

                if ((seen & (1 << layer)) != 0)
                {
                    above = above && ((packed >> (layer * 4)) & (1 << quadrant)) != 0;
                }
            }
        }

        // 该层是否真的被评估过（I2 在层初始化就 AC 的图形不进逐层循环，所有标签为 0）。
        for (int layer = 0; layer < Layers; layer++)
        {
            values[TypeFeatures + SupportFeatures + EnableFeatures + layer] =
                layer >= rowLayer && (seen & (1 << layer)) != 0 ? 1 : 0;
        }
    }

    /// <summary>把图形旋到 canonical（最高晶体所在象限 → q0）：与 G5Normalize.ToCanonical 等价。</summary>
    private static ulong CanonicalizeValue(ulong value)
    {
        int crystalPart = -1;

        for (int layer = Layers - 1; layer >= 0 && crystalPart < 0; layer--)
        {
            for (int part = 0; part < 4; part++)
            {
                int index = layer * 4 + part;

                if (((value >> (index * 2)) & 3UL) == 3UL)
                {
                    crystalPart = part;
                    break;
                }
            }
        }

        if (crystalPart <= 0)
        {
            return value;
        }

        int rotation = 4 - crystalPart;
        ulong result = 0;

        for (int layer = 0; layer < Layers; layer++)
        {
            for (int part = 0; part < 4; part++)
            {
                int oldIndex = layer * 4 + part;
                int newIndex = layer * 4 + ((part + rotation) & 3);
                result |= ((value >> (oldIndex * 2)) & 3UL) << (newIndex * 2);
            }
        }

        return result;
    }

    [ThreadStatic]
    private static int _packedMasks;

    [ThreadStatic]
    private static int _seenLayers;

    private static readonly Action<G5LayerDecision> RecordMask = decision =>
    {
        int layer = decision.Layer;

        if (layer < 0 || layer >= 5)
        {
            return;
        }

        _seenLayers |= 1 << layer;
        _packedMasks |= (decision.Mask & 0xF) << (layer * 4);
    };

    private static int CollectMasks(ShapeDocument document, out int seen)
    {
        _packedMasks = 0;
        _seenLayers = 0;

        G5Evaluator.Shared.Solve(
            document,
            _set,
            halves: null,
            diagnostics: false,
            G5FillMode.Fast,
            layerDecision: RecordMask,
            columnTable: _columnTable);

        seen = _seenLayers;
        return _packedMasks;
    }

    /// <summary>角色 → 绝对象限（与列条件表 schema 的 roles.map 一致）。</summary>
    private static int Quadrant(int column, int role)
    {
        return column switch
        {
            1 => role switch { 0 => 1, 1 => 0, 2 => 2, _ => 3 },
            2 => role switch { 0 => 2, 1 => 1, 2 => 3, _ => 0 },
            _ => role switch { 0 => 3, 1 => 0, 2 => 2, _ => 1 },
        };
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
            "[--max-neg N] [--max-conditions N]");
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
