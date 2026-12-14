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

    private const int FeatureCount = TypeFeatures + SupportFeatures + EnableFeatures;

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
        int maxNegatives = 2_000_000;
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
                    case "--max-neg":
                        maxNegatives = ParseInt(Next(args, ref i), maxNegatives);
                        break;
                    case "--max-conditions":
                        maxConditions = ParseInt(Next(args, ref i), maxConditions);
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
        Console.WriteLine($"  参数 maxNeg={maxNegatives:N0} maxConditions={maxConditions}");

        long constantTrue = 0;
        long constantFalse = 0;
        long separated = 0;
        long unseparable = 0;

        var rules = new List<string>();
        var unseparableRows = new List<string>();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        foreach (Group group in groups)
        {
            long positives = CountLines(group.Positive);
            long negatives = CountLines(group.Negative);

            if (positives == 0 && negatives == 0)
            {
                continue;
            }

            if (negatives == 0)
            {
                constantTrue++;
                rules.Add(FormatRule(group, 1, "（恒真）本组全部要拆", positives, 0, 0));
                continue;
            }

            if (positives == 0)
            {
                constantFalse++;
                continue;
            }

            Solve(group, positives, negatives, maxNegatives, maxConditions, rules, unseparableRows, ref separated, ref unseparable);

            Console.WriteLine(
                $"  {group.Name}：正 {positives:N0} / 反 {negatives:N0} 处理完，用时 {watch.Elapsed.TotalMinutes:N1} 分钟");
        }

        watch.Stop();

        string rulesPath = Path.Combine(outDir, "strip-rules.tsv");
        File.WriteAllLines(rulesPath, Prepend("group\trule\tconditions\tpositives\tnegatives_excluded\tconditions_used\tover_limit", rules), new UTF8Encoding(false));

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
        int maxNegatives,
        int maxConditions,
        List<string> rules,
        List<string> unseparableRows,
        ref long separated,
        ref long unseparable)
    {
        // ① 正例上的公共取值：每个特征一条候选条件
        var allowed = new uint[FeatureCount];
        Span<int> values = stackalloc int[FeatureCount];

        foreach (ulong shape in ReadShapes(group.Positive))
        {
            Extract(shape, group.Column, group.Layer, values);

            for (int f = 0; f < FeatureCount; f++)
            {
                allowed[f] |= 1u << values[f];
            }
        }

        // ② 反例上每个特征能排除谁
        int capacity = maxNegatives;
        var exclusion = new ulong[FeatureCount][];
        int words = (capacity + 63) / 64;

        for (int f = 0; f < FeatureCount; f++)
        {
            exclusion[f] = new ulong[words];
        }

        var examples = new List<ulong>(Math.Min(capacity, 1024));
        int index = 0;

        foreach (ulong shape in ReadShapes(group.Negative))
        {
            if (index >= capacity)
            {
                break;
            }

            Extract(shape, group.Column, group.Layer, values);

            if (examples.Count < 64)
            {
                examples.Add(shape);
            }

            for (int f = 0; f < FeatureCount; f++)
            {
                if ((allowed[f] >> values[f] & 1u) == 0)
                {
                    exclusion[f][index >> 6] |= 1UL << (index & 63);
                }
            }

            index++;
        }

        int count = index;

        if (count == 0)
        {
            return;
        }

        // ③ 贪心集合覆盖：每次挑排除最多「未覆盖反例」的特征
        int fullWords = (count + 63) / 64;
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
                ulong witness = FindUncovered(uncovered, group.Negative);
                ulong partner = FindPartner(group.Positive, witness, group.Column, group.Layer);
                string reason = partner == 0
                    ? "特征不足：该反例在全部特征上都落在正例取值范围内"
                    : string.Create(
                        CultureInfo.InvariantCulture,
                        $"特征不足：与正例 {partner:x16} 在全部特征上取值相同");

                unseparableRows.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{group.Name}\t{witness:x16}\t{reason}"));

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
                // 条件数超限：仍继续求解（记录下来），但打上标记。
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
                string value = (allowed[feature] & 1u) != 0 ? "真" : "假";

                parts.Add($"{RoleNames[role]}@L{layer}.{FlagNames[flag]}={value}");
            }
            else
            {
                int offset = feature - TypeFeatures - SupportFeatures;
                int role = offset / Layers;
                int layer = offset % Layers;
                string value = (allowed[feature] & 1u) != 0 ? "已拆" : "未拆";

                parts.Add($"{RoleNames[role]}@L{layer}上方={value}");
            }
        }

        return string.Join(" 且 ", parts);
    }

    private static string FormatRule(
        Group group,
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

    private static long CountLines(string path)
    {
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

        for (int role = 0; role < Roles; role++)
        {
            int quadrant = Quadrant(column, role);

            for (int layer = 0; layer < Layers; layer++)
            {
                int index = layer * 4 + quadrant;
                values[role * Layers + layer] = (int)((shape >> (index * 2)) & 3UL);
            }
        }

        ShapeDocument document = ShapeBridge.ToDocument(shape, Config);
        G5SupportFlags[,] supports = G5Precompute.ComputeSupports(document);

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

        // 「上方已拆」：从顶层往下滚，本层看的是比它更高的层有没有拆过这一列。
        int packed = CollectMasks(document);

        for (int role = 0; role < Roles; role++)
        {
            int quadrant = Quadrant(column, role);
            bool above = false;

            for (int layer = Layers - 1; layer >= 0; layer--)
            {
                values[TypeFeatures + SupportFeatures + role * Layers + layer] = above ? 1 : 0;

                if (((packed >> (layer * 4)) & (1 << quadrant)) != 0)
                {
                    above = true;
                }
            }
        }
    }

    [ThreadStatic]
    private static int _packedMasks;

    private static readonly Action<G5LayerDecision> RecordMask = decision =>
    {
        int layer = decision.Layer;

        if (layer < 0 || layer >= 5)
        {
            return;
        }

        _packedMasks |= (decision.Mask & 0xF) << (layer * 4);
    };

    private static int CollectMasks(ShapeDocument document)
    {
        _packedMasks = 0;

        G5Evaluator.Shared.Solve(
            document,
            _set,
            halves: null,
            diagnostics: false,
            G5FillMode.Fast,
            layerDecision: RecordMask,
            columnTable: _columnTable);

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
