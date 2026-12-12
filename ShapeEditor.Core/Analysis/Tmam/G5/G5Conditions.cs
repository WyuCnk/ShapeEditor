using System.Text;
using System.Text.Json;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>
/// 谓词库的一条定义（方案 §2.4「谓词库」）：位置 + 类型断言。
///
/// <para>谓词与规则表分开维护：规则只引用编号，谓词库可以独立增删改。</para>
/// </summary>
public sealed class G5PredicateDef
{
    public G5PredicateDef(
        string id,
        string kind,
        IReadOnlyDictionary<string, string>? args,
        string? note,
        bool negate = false)
    {
        Id = id;
        Kind = kind;
        Args = args is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(args, StringComparer.Ordinal);
        Note = note ?? string.Empty;
        Negate = negate;
    }

    /// <summary>编号 <c>P01</c> …</summary>
    public string Id { get; }

    /// <summary>
    /// 断言类型：<c>cellType</c> / <c>stripped</c> / <c>support</c> /
    /// <c>tower</c> / <c>swappable</c>。
    /// </summary>
    public string Kind { get; }

    /// <summary>参数（<c>at</c> / <c>value</c> / <c>flag</c> / <c>quant</c>）。</summary>
    public IReadOnlyDictionary<string, string> Args { get; }

    /// <summary>说明。</summary>
    public string Note { get; }

    /// <summary>是否对求值结果取反（<c>"negate": true</c>）。</summary>
    public bool Negate { get; }

    /// <summary>取参数（缺省返回 <paramref name="fallback"/>）。</summary>
    public string Arg(string name, string fallback = "")
    {
        return Args.TryGetValue(name, out string? value) ? value : fallback;
    }

    /// <summary>谓词文本（写进 run.log 的谓词表）。</summary>
    public string Describe()
    {
        var builder = new StringBuilder();

        builder.Append(Id).Append(' ').Append(Kind);
        builder.Append('(');

        bool first = true;

        foreach (KeyValuePair<string, string> pair in Args)
        {
            if (!first)
            {
                builder.Append(',');
            }

            builder.Append(pair.Key).Append('=').Append(pair.Value);
            first = false;
        }

        builder.Append(')');

        if (Negate)
        {
            builder.Append(" negate");
        }

        if (Note.Length > 0)
        {
            builder.Append("  // ").Append(Note);
        }

        return builder.ToString();
    }
}

/// <summary>
/// 整个 <c>conditions.json</c>：迭代分组 + 谓词库。
///
/// <para>文件结构见 <see cref="BaselineJson"/>（R1 起点）。</para>
/// </summary>
public sealed class G5ConditionSet
{
    private readonly Dictionary<G5Iteration, G5IterationPlan> _iterations;
    private readonly Dictionary<string, G5PredicateDef> _predicates;
    private readonly List<G5PredicateDef> _predicateOrder;

    public G5ConditionSet(
        string name,
        string baseVersion,
        IReadOnlyDictionary<G5Iteration, G5IterationPlan>? iterations,
        IReadOnlyDictionary<string, G5PredicateDef>? predicates,
        string? sourceJson)
    {
        Name = name;
        BaseVersion = baseVersion;

        _iterations = iterations is null
            ? new Dictionary<G5Iteration, G5IterationPlan>()
            : new Dictionary<G5Iteration, G5IterationPlan>(iterations);

        _predicates = predicates is null
            ? new Dictionary<string, G5PredicateDef>(StringComparer.Ordinal)
            : new Dictionary<string, G5PredicateDef>(predicates, StringComparer.Ordinal);

        _predicateOrder = new List<G5PredicateDef>(_predicates.Values);

        _predicateOrder.Sort((left, right) => string.CompareOrdinal(left.Id, right.Id));

        foreach (G5IterationPlan plan in _iterations.Values)
        {
            foreach (G5LayerPlan layerPlan in plan.Layers.Values)
            {
                ValidateInlineReferences(layerPlan, layerPlan.Rules);
                ValidateInlineReferences(layerPlan, layerPlan.DenyRules);
            }
        }

        SourceJson = sourceJson;
    }

    private void ValidateInlineReferences(G5LayerPlan layerPlan, IReadOnlyList<G5Rule> rules)
    {
        foreach (G5Rule rule in rules)
        {
            foreach (G5InlinePredicate predicate in rule.InlinePredicates)
            {
                foreach (string id in predicate.ReferencedIds)
                {
                    if (!_predicates.ContainsKey(id))
                    {
                        throw new FormatException(
                            $"内联谓词引用了不存在的谓词 \"{id}\"" +
                            $"（层 {layerPlan.LayerKey} 规则 order={rule.Order}）。");
                    }
                }
            }
        }
    }

    /// <summary>本轮名字（例如 <c>G5-R1</c>）。</summary>
    public string Name { get; }

    /// <summary>对应的方案版本（例如 <c>tmam-g5-v2</c>）。</summary>
    public string BaseVersion { get; }

    /// <summary>iteration → 条件表。</summary>
    public IReadOnlyDictionary<G5Iteration, G5IterationPlan> Iterations => _iterations;

    /// <summary>谓词库（编号 → 定义）。</summary>
    public IReadOnlyDictionary<string, G5PredicateDef> Predicates => _predicates;

    /// <summary>谓词库按编号排序的视图（predicateBits 的顺序）。</summary>
    public IReadOnlyList<G5PredicateDef> PredicateOrder => _predicateOrder;

    /// <summary>原始 JSON 文本（写回 <c>conditions.json</c> 用；由 Parse 填充）。</summary>
    public string? SourceJson { get; }

    /// <summary>取某个 iteration 的表；未配置返回 null。</summary>
    public G5IterationPlan? Plan(G5Iteration iteration)
    {
        return _iterations.TryGetValue(iteration, out G5IterationPlan? plan)
            ? plan
            : null;
    }

    /// <summary>取某条谓词定义。</summary>
    public G5PredicateDef? Predicate(string id)
    {
        return _predicates.TryGetValue(id, out G5PredicateDef? definition)
            ? definition
            : null;
    }

    /// <summary>规则条数合计。</summary>
    public int RuleCount
    {
        get
        {
            int count = 0;

            foreach (G5IterationPlan plan in _iterations.Values)
            {
                count += plan.RuleCount;
            }

            return count;
        }
    }

    /// <summary>键位数合计。</summary>
    public int KeyBitWidth
    {
        get
        {
            int width = 0;

            foreach (G5IterationPlan plan in _iterations.Values)
            {
                width += plan.KeyBitWidth;
            }

            return width;
        }
    }

    /// <summary>从文件读条件表（同时保留原始文本）。</summary>
    public static G5ConditionSet Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"找不到条件表：{path}", path);
        }

        string json = File.ReadAllText(path, Encoding.UTF8);

        return Parse(json);
    }

    /// <summary>内置的 R1 基线条件表。</summary>
    public static G5ConditionSet Baseline()
    {
        return Parse(BaselineJson);
    }

    /// <summary>从 JSON 文本解析条件表。</summary>
    public static G5ConditionSet Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("条件表为空。");
        }

        var options = new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        };

        using JsonDocument document = JsonDocument.Parse(json, options);

        JsonElement root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("条件表根节点必须是对象。");
        }

        string name = G5Json.ReadString(root, "name") ?? "未命名";
        string baseVersion = G5Json.ReadString(root, "baseVersion") ?? "tmam-g5-v2";

        var predicates = new Dictionary<string, G5PredicateDef>(StringComparer.Ordinal);

        if (root.TryGetProperty("predicates", out JsonElement predicateSection) &&
            predicateSection.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in predicateSection.EnumerateObject())
            {
                predicates[property.Name] = ParsePredicate(property.Name, property.Value);
            }
        }

        var iterations = new Dictionary<G5Iteration, G5IterationPlan>();

        JsonElement iterationSection = default;

        bool hasIterations =
            root.TryGetProperty("iteration", out iterationSection) ||
            root.TryGetProperty("iterations", out iterationSection);

        if (hasIterations && iterationSection.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in iterationSection.EnumerateObject())
            {
                if (!G5Iterations.TryParse(property.Name, out G5Iteration iteration))
                {
                    throw new FormatException(
                        $"无法识别的 iteration 名 \"{property.Name}\"（应为 I0 … I4）。");
                }

                iterations[iteration] = ParseIteration(iteration, property.Value);
            }
        }

        return new G5ConditionSet(name, baseVersion, iterations, predicates, json);
    }

    private static G5IterationPlan ParseIteration(
        G5Iteration iteration,
        JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Null)
        {
            return new G5IterationPlan(iteration, null, null, null);
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException($"iteration {iteration.Name()} 必须是对象。");
        }

        var layers = new Dictionary<string, G5LayerPlan>(StringComparer.Ordinal);

        if (element.TryGetProperty("layers", out JsonElement layerSection) &&
            layerSection.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in layerSection.EnumerateObject())
            {
                layers[property.Name] = ParseLayer(property.Name, property.Value);
            }
        }

        G5SlotPlan slots = G5SlotPlan.Empty;

        if (element.TryGetProperty("slots", out JsonElement slotSection) &&
            slotSection.ValueKind == JsonValueKind.Object)
        {
            slots = new G5SlotPlan(
                G5Json.ReadString(slotSection, "S1"),
                G5Json.ReadString(slotSection, "S2"));
        }

        // I4 的抬升表：iteration 级别自己的 "rules"（与 layers 里的层表无关）。
        G5LiftPlan liftPlan = element.TryGetProperty("rules", out JsonElement liftSection) &&
                              liftSection.ValueKind == JsonValueKind.Array
            ? G5LiftPlan.Parse(liftSection)
            : G5LiftPlan.Empty;

        return new G5IterationPlan(
            iteration,
            layers,
            slots,
            G5Json.ReadString(element, "note"),
            liftPlan);
    }

    private static G5LayerPlan ParseLayer(string layerKey, JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Null)
        {
            return G5LayerPlan.Empty(layerKey);
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException($"层表 \"{layerKey}\" 必须是对象。");
        }

        var rules = new List<G5Rule>();

        if (element.TryGetProperty("rules", out JsonElement ruleSection) &&
            ruleSection.ValueKind == JsonValueKind.Array)
        {
            int position = 0;

            foreach (JsonElement item in ruleSection.EnumerateArray())
            {
                position++;
                rules.Add(ParseRule(item, position, layerKey));
            }
        }

        G5Action defaultAction = G5Action.Keep;

        string? defaultText = G5Json.ReadString(element, "default");

        if (!string.IsNullOrEmpty(defaultText))
        {
            defaultAction = G5Action.Parse(defaultText);
        }

        var denyRules = new List<G5Rule>();

        if (element.TryGetProperty("denyRules", out JsonElement denySection) &&
            denySection.ValueKind == JsonValueKind.Array)
        {
            int position = 0;

            foreach (JsonElement item in denySection.EnumerateArray())
            {
                position++;
                denyRules.Add(ParseDenyRule(item, position, layerKey));
            }
        }

        return new G5LayerPlan(layerKey, rules, defaultAction, denyRules);
    }

    /// <summary>解析层里的 denyRules：conditions 是内联条件 AND；action 必须是 deny:mask。</summary>
    private static G5Rule ParseDenyRule(JsonElement element, int position, string layerKey)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException($"deny 规则 #{position}（层 {layerKey}）必须是对象。");
        }

        int order = position;

        if (element.TryGetProperty("order", out JsonElement orderSection) &&
            orderSection.ValueKind == JsonValueKind.Number)
        {
            order = orderSection.GetInt32();
        }

        string? actionText = G5Json.ReadString(element, "action");

        G5Action action = G5Action.Parse(actionText);

        if (action.Kind != G5ActionKind.Deny)
        {
            throw new FormatException(
                $"deny 规则 #{position}（层 {layerKey}）的 action 必须是 deny:mask。");
        }

        var conditions = new List<G5InlinePredicate>();

        if (element.TryGetProperty("conditions", out JsonElement conditionSection) &&
            conditionSection.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in conditionSection.EnumerateArray())
            {
                conditions.Add(G5InlinePredicate.Parse(item));
            }
        }

        return new G5Rule(
            order,
            null,
            null,
            action,
            G5Json.ReadString(element, "note"),
            G5Json.ReadString(element, "group"),
            continueAfterHit: false,
            conditions);
    }

    private static G5Rule ParseRule(JsonElement element, int position, string layerKey)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException($"规则 #{position}（层 {layerKey}）必须是对象。");
        }

        int order = position;

        if (element.TryGetProperty("order", out JsonElement orderSection) &&
            orderSection.ValueKind == JsonValueKind.Number)
        {
            order = orderSection.GetInt32();
        }

        G5LocalKey key = element.TryGetProperty("key", out JsonElement keySection)
            ? G5LocalKey.Parse(keySection)
            : G5LocalKey.Any;

        var predicates = new List<string>();
        var inlinePredicates = new List<G5InlinePredicate>();
        var terms = new List<G5RuleTerm>();

        if (element.TryGetProperty("predicates", out JsonElement predicateSection) &&
            predicateSection.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in predicateSection.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    string? id = item.GetString();

                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        predicates.Add(id.Trim());
                        terms.Add(G5RuleTerm.Predicate(id.Trim()));
                    }

                    continue;
                }

                if (item.ValueKind == JsonValueKind.Object)
                {
                    G5InlinePredicate inline = G5InlinePredicate.Parse(item);

                    inlinePredicates.Add(inline);
                    terms.Add(G5RuleTerm.InlinePredicate(inline));
                    continue;
                }

                throw new FormatException(
                    $"规则 #{position}（层 {layerKey}）的 predicates 里只能是字符串 id 或内联条件对象。");
            }
        }

        G5Action action = G5Action.Parse(G5Json.ReadString(element, "action") ?? "keep");

        return new G5Rule(
            order,
            key,
            predicates,
            action,
            G5Json.ReadString(element, "note"),
            G5Json.ReadString(element, "group"),
            IsTrue(G5Json.ReadString(element, "continue")),
            inlinePredicates,
            terms);
    }

    /// <summary>把 JSON 里的 true / 1 / yes / 是 认成 true。</summary>
    private static bool IsTrue(string? text)
    {
        return !string.IsNullOrWhiteSpace(text) &&
               text.Trim().ToLowerInvariant() is "true" or "1" or "yes" or "是";
    }

    private static G5PredicateDef ParsePredicate(string id, JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException($"谓词 \"{id}\" 必须是对象。");
        }

        string kind = G5Json.ReadString(element, "kind") ??
                      throw new FormatException($"谓词 \"{id}\" 缺少 kind。");

        var args = new Dictionary<string, string>(StringComparer.Ordinal);

        if (element.TryGetProperty("args", out JsonElement argSection) &&
            argSection.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in argSection.EnumerateObject())
            {
                args[property.Name] = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString() ?? string.Empty
                    : property.Value.ToString();
            }
        }

        bool negate = IsTrue(G5Json.ReadString(element, "negate"));

        return new G5PredicateDef(
            id,
            kind.Trim(),
            args,
            G5Json.ReadString(element, "note"),
            negate);
    }

    /// <summary>表规模报告（run.log / summary.md 用）。</summary>
    public string DescribeScale()
    {
        var builder = new StringBuilder();

        builder.Append($"条件表 {Name}（baseVersion {BaseVersion}）：");
        builder.Append($"规则 {RuleCount} 条，键位宽合计 {KeyBitWidth} bit，");
        builder.Append($"谓词 {PredicateOrder.Count} 条。");

        foreach (G5Iteration iteration in G5Iterations.All)
        {
            G5IterationPlan? plan = Plan(iteration);

            builder.Append('\n').Append("  ");

            if (iteration == G5Iteration.I5)
            {
                builder.Append(iteration.Name()).Append("：特殊集固定链（无层表，只对 5 层 × 4 象限生效）");
                continue;
            }

            if (iteration.IsFixed())
            {
                builder.Append(iteration.Name()).Append("：固定判据（无层表）");
                continue;
            }

            if (iteration is G5Iteration.I3 or G5Iteration.I4)
            {
                G5Pipeline pipeline = iteration == G5Iteration.I3
                    ? G5Pipeline.I3
                    : G5Pipeline.I4;

                builder.Append(iteration.Name())
                    .Append("：管线 ")
                    .Append(string.Join(" → ", pipeline.StageNames))
                    .Append("（已实现）");

                continue;
            }

            if (plan is null)
            {
                builder.Append(iteration.Name()).Append("：未配置");
                continue;
            }

            builder.Append(plan.DescribeScale());
        }

        return builder.ToString();
    }

    /// <summary>
    /// R1 基线条件表（内置）：
    /// I0/I1/I5 是固定判据 / 固定链（无层表），I2 五层表全空（default keep），I3–I4 空。
    ///
    /// <para>谓词库放了 4 条常用断言，R1 里没有被任何规则引用，
    /// 只用来把 <c>predicateBits</c> 记进失败清单（下一轮挑谓词时直接看分布）。</para>
    /// </summary>
    public const string BaselineJson = """
{
  "name": "G5-R1",
  "baseVersion": "tmam-g5-v2",
  "note": "R1 基线：I0 简单图形 / I1 初始可交换 / I5 特殊集固定链是固定判据，I2 五层表全空（default keep），I3-I4 管线未配置",
  "predicates": {
    "P01": { "kind": "cellType", "args": { "at": "L+1:*", "value": "empty", "quant": "any" }, "note": "本层上方至少一象限为空" },
    "P02": { "kind": "cellType", "args": { "at": "L+1:*", "value": "empty", "quant": "all" }, "note": "本层上方全空" },
    "P03": { "kind": "tower", "args": { "at": "L:*", "value": "mainCrystal" }, "note": "本层含主水晶塔象限的块" },
    "P04": { "kind": "support", "args": { "at": "L:*", "flag": "left", "value": "true" }, "note": "本层存在带左支撑标记的块" }
  },
  "iteration": {
    "I0": {
      "note": "简单图形（无晶体）：稳定 => 可做，不稳定 => 不可做；两种情况都直接结束，不进 I1-I5"
    },
    "I1": {
      "note": "初始可交换：原图两半直接可交换 => 可做"
    },
    "I2": {
      "note": "层初始化 + 从上到下拆（R1 规则表全空，预期大量失败）",
      "layers": {
        "L4": { "rules": [], "default": "keep" },
        "L3": { "rules": [], "default": "keep" },
        "L2": { "rules": [], "default": "keep" },
        "L1": { "rules": [], "default": "keep" },
        "L0": { "rules": [], "default": "keep" }
      },
      "slots": { "S1": null, "S2": null }
    },
    "I3": {},
    "I4": {},
    "I5": {
      "note": "特殊集固定链（G5Special）：只对 5 层 × 4 象限生效"
    }
  }
}
""";
}
