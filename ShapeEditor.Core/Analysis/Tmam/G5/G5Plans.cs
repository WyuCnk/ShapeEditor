using System.Text;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>
/// 规则的一个<b>顶层谓词项</b>：字符串谓词 id（如 <c>P41</c>）或内联条件
/// （<c>at/value/any/all/not</c> 整体算一项，不拆进去）。
///
/// <para>条件表 JSON 的 <c>predicates</c> 数组允许字符串与对象混排；这里保留原始顺序，
/// 供 <c>--prefix-redundancy</c> 按下标报告。</para>
/// </summary>
public readonly struct G5RuleTerm
{
    private G5RuleTerm(string? id, G5InlinePredicate? inline)
    {
        Id = id;
        Inline = inline;
    }

    /// <summary>字符串谓词 id（内联项时为 null）。</summary>
    public string? Id { get; }

    /// <summary>内联谓词（字符串项时为 null）。</summary>
    public G5InlinePredicate? Inline { get; }

    /// <summary>是否是内联谓词。</summary>
    public bool IsInline => Inline is not null;

    /// <summary>紧凑文本（报告用）：谓词 id 或内联条件的紧凑写法。</summary>
    public string Text => Inline?.Text ?? Id ?? string.Empty;

    /// <summary>字符串谓词项。</summary>
    public static G5RuleTerm Predicate(string id)
    {
        return new G5RuleTerm(id, null);
    }

    /// <summary>内联条件项。</summary>
    public static G5RuleTerm InlinePredicate(G5InlinePredicate inline)
    {
        return new G5RuleTerm(null, inline);
    }
}

/// <summary>
/// 一条规则（方案 §2.4）：局部键 + 外部谓词（AND）+ 动作。
/// </summary>
public sealed class G5Rule
{
    public G5Rule(
        int order,
        G5LocalKey? key,
        IReadOnlyList<string>? predicates,
        G5Action? action,
        string? note,
        string? group = null,
        bool continueAfterHit = false,
        IReadOnlyList<G5InlinePredicate>? inlinePredicates = null,
        IReadOnlyList<G5RuleTerm>? terms = null)
    {
        Order = order;
        Key = key ?? G5LocalKey.Any;
        Predicates = predicates is null ? Array.Empty<string>() : ToArray(predicates);
        InlinePredicates = inlinePredicates is null
            ? Array.Empty<G5InlinePredicate>()
            : ToArray(inlinePredicates);
        Terms = terms is null
            ? BuildTerms(Predicates, InlinePredicates)
            : ToArray(terms);
        Action = action ?? G5Action.Keep;
        Note = note ?? string.Empty;
        Group = string.IsNullOrWhiteSpace(group) ? null : group.Trim();
        ContinueAfterHit = continueAfterHit;
    }

    /// <summary>规则号（数组顺序即优先级；<see cref="Order"/> 只用于显示与核对）。</summary>
    public int Order { get; }

    /// <summary>局部键。</summary>
    public G5LocalKey Key { get; }

    /// <summary>依赖的谓词编号（全部 AND）。</summary>
    public IReadOnlyList<string> Predicates { get; }

    /// <summary>内联谓词条件（顶层全部 AND；内部可 any / all）。</summary>
    public IReadOnlyList<G5InlinePredicate> InlinePredicates { get; }

    /// <summary>
    /// 顶层谓词项（保持条件表 JSON 里的原始顺序；程序内构造时 =
    /// <see cref="Predicates"/> 后接 <see cref="InlinePredicates"/>）。
    /// </summary>
    public IReadOnlyList<G5RuleTerm> Terms { get; }

    /// <summary>命中后的动作。</summary>
    public G5Action Action { get; }

    /// <summary>说明（实验迭代用）。</summary>
    public string Note { get; }

    /// <summary>
    /// OR 组名（可空）。同组规则<b>全部求值</b>，命中动作按位或（strip 掩码并集）；
    /// 组之间仍按顺序。没有 group 的规则保持「第一条命中生效」。
    /// </summary>
    public string? Group { get; }

    /// <summary>
    /// 命中后是否<b>继续</b>看同层后面的规则（<c>"continue": true</c>）。
    /// 默认 false = 原行为「第一条生效」；同组里只要有命中规则带 continue 就继续。
    /// </summary>
    public bool ContinueAfterHit { get; }

    /// <summary>规则文本。</summary>
    public string Describe()
    {
        var predicates = new List<string>();

        foreach (G5RuleTerm term in Terms)
        {
            predicates.Add(term.Text);
        }

        string predicateText = predicates.Count == 0
            ? "-"
            : string.Join("+", predicates);

        return $"order={Order}" +
               (Group is null ? string.Empty : $" group={Group}") +
               (ContinueAfterHit ? " continue" : string.Empty) +
               $" key[{Key.Text}] preds[{predicateText}] action={Action.Text}" +
               (Note.Length == 0 ? string.Empty : " note=" + Note);
    }

    private static T[] ToArray<T>(IReadOnlyList<T> source)
    {
        var result = new T[source.Count];

        for (int index = 0; index < source.Count; index++)
        {
            result[index] = source[index];
        }

        return result;
    }

    private static G5RuleTerm[] BuildTerms(
        IReadOnlyList<string> predicates,
        IReadOnlyList<G5InlinePredicate> inlinePredicates)
    {
        var terms = new G5RuleTerm[predicates.Count + inlinePredicates.Count];

        for (int index = 0; index < predicates.Count; index++)
        {
            terms[index] = G5RuleTerm.Predicate(predicates[index]);
        }

        for (int index = 0; index < inlinePredicates.Count; index++)
        {
            terms[predicates.Count + index] = G5RuleTerm.InlinePredicate(inlinePredicates[index]);
        }

        return terms;
    }
}

/// <summary>
/// 一层的规则表：<b>数组顺序即优先级</b>，第一条「键 + 谓词」都命中的规则生效；
/// 都不命中则用 <see cref="Default"/>。
/// </summary>
public sealed class G5LayerPlan
{
    public G5LayerPlan(
        string layerKey,
        IReadOnlyList<G5Rule>? rules,
        G5Action? defaultValue,
        IReadOnlyList<G5Rule>? denyRules = null)
    {
        LayerKey = layerKey;
        Rules = rules is null ? Array.Empty<G5Rule>() : ToArray(rules);
        Default = defaultValue ?? G5Action.Keep;
        DenyRules = denyRules is null ? Array.Empty<G5Rule>() : ToArray(denyRules);
    }

    /// <summary>层键：<c>L4</c> … <c>L0</c>，或者 I0 的整图伪层 <c>L*</c>。</summary>
    public string LayerKey { get; }

    /// <summary>有序规则表。</summary>
    public IReadOnlyList<G5Rule> Rules { get; }

    /// <summary>deny 规则表（strip 循环结束后执行；第一条命中即停）。</summary>
    public IReadOnlyList<G5Rule> DenyRules { get; }

    /// <summary>默认动作（R1 里全是 keep）。</summary>
    public G5Action Default { get; }

    /// <summary>表是否为空。</summary>
    public bool IsEmpty => Rules.Count == 0;

    /// <summary>键位数合计（表规模指标之一）。</summary>
    public int KeyBitWidth
    {
        get
        {
            int width = 0;

            foreach (G5Rule rule in Rules)
            {
                width += rule.Key.BitWidth;
            }

            return width;
        }
    }

    /// <summary>空表（default keep）。</summary>
    public static G5LayerPlan Empty(string layerKey)
    {
        return new G5LayerPlan(layerKey, null, null);
    }

    private static G5Rule[] ToArray(IReadOnlyList<G5Rule> source)
    {
        var result = new G5Rule[source.Count];

        for (int index = 0; index < source.Count; index++)
        {
            result[index] = source[index];
        }

        return result;
    }
}

/// <summary>
/// 预留槽位（方案 §2.3）：S1 多层条件槽、S2 跨层 deny 槽。
/// 空（<c>null</c>）= 本轮不用。
/// </summary>
public sealed class G5SlotPlan
{
    public G5SlotPlan(string? s1, string? s2)
    {
        S1 = Normalize(s1);
        S2 = Normalize(s2);
    }

    /// <summary>S1：多层条件槽（例如「咸鱼条件」这种要看多层结构的判断）。</summary>
    public string? S1 { get; }

    /// <summary>S2：跨层 deny 槽（塞不进单层的 deny 规则）。</summary>
    public string? S2 { get; }

    /// <summary>两个槽都空。</summary>
    public bool IsEmpty => S1 is null && S2 is null;

    /// <summary>空槽位。</summary>
    public static G5SlotPlan Empty { get; } = new(null, null);

    private static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string value = text.Trim();

        return value.Equals("null", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("none", StringComparison.OrdinalIgnoreCase)
            ? null
            : value;
    }
}

/// <summary>
/// 一个 iteration 的条件表：各层规则表 + 两个预留槽位。
///
/// <para><b>空表</b>的含义按 iteration 的类别区分：</para>
/// <list type="bullet">
/// <item><b>I0 / I1（固定判据）</b>：本来就不看层表，空表是正常的；</item>
/// <item><b>I2（表驱动）</b>：空表 = 未配置，求值器会记 not-implemented；</item>
/// <item><b>I3–I5</b>：空表 = 未实现。</item>
/// </list>
/// </summary>
public sealed class G5IterationPlan
{
    public G5IterationPlan(
        G5Iteration iteration,
        IReadOnlyDictionary<string, G5LayerPlan>? layers,
        G5SlotPlan? slots,
        string? note,
        G5LiftPlan? liftPlan = null)
    {
        Iteration = iteration;
        Layers = layers is null
            ? new Dictionary<string, G5LayerPlan>(StringComparer.Ordinal)
            : new Dictionary<string, G5LayerPlan>(layers, StringComparer.Ordinal);
        Slots = slots ?? G5SlotPlan.Empty;
        Note = note ?? string.Empty;
        LiftPlan = liftPlan ?? G5LiftPlan.Empty;
    }

    /// <summary>本表的 iteration。</summary>
    public G5Iteration Iteration { get; }

    /// <summary>层键 → 层表；缺失的层等同「空表（default keep）」。</summary>
    public IReadOnlyDictionary<string, G5LayerPlan> Layers { get; }

    /// <summary>预留槽位。</summary>
    public G5SlotPlan Slots { get; }

    /// <summary>说明。</summary>
    public string Note { get; }

    /// <summary>
    /// 是否没有内容（既没有层表，也没有槽位内容）。
    /// 对 I0/I1 无所谓；对 I2 表示未配置；对 I3–I5 表示未实现。
    /// </summary>
    public bool IsBlank => Layers.Count == 0 && Slots.IsEmpty && LiftPlan.IsBlank;

    /// <summary>抬升表（I4 用；其它 iteration 为空）。</summary>
    public G5LiftPlan LiftPlan { get; }

    /// <summary>规则条数合计。</summary>
    public int RuleCount
    {
        get
        {
            int count = 0;

            foreach (G5LayerPlan plan in Layers.Values)
            {
                count += plan.Rules.Count;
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

            foreach (G5LayerPlan plan in Layers.Values)
            {
                width += plan.KeyBitWidth;
            }

            return width;
        }
    }

    /// <summary>取某一层的表；不存在返回 null。</summary>
    public G5LayerPlan? Layer(string layerKey)
    {
        return Layers.TryGetValue(layerKey, out G5LayerPlan? plan) ? plan : null;
    }

    /// <summary>取某一层的表；不存在返回空表（default keep）。</summary>
    public G5LayerPlan LayerOrDefault(string layerKey)
    {
        return Layer(layerKey) ?? G5LayerPlan.Empty(layerKey);
    }

    /// <summary>表规模的一行文本。</summary>
    public string DescribeScale()
    {
        var builder = new StringBuilder();

        builder.Append($"{Iteration.Name()}：");

        if (Iteration.IsFixed())
        {
            builder.Append("固定判据（无层表）");
            return builder.ToString();
        }

        if (IsBlank)
        {
            builder.Append(Iteration.IsImplemented() ? "未配置（空表）" : "未实现（空表）");
            return builder.ToString();
        }

        var layers = new List<string>();

        foreach (KeyValuePair<string, G5LayerPlan> pair in Layers
                     .OrderByDescending(pair => pair.Key, StringComparer.Ordinal))
        {
            layers.Add($"{pair.Key}:{pair.Value.Rules.Count}条/{pair.Value.KeyBitWidth}bit");
        }

        builder.Append(layers.Count == 0 ? "（无层表）" : string.Join(" ", layers));

        if (!Iteration.IsImplemented())
        {
            builder.Append("（求值器未实现，条件表不会执行）");
        }

        if (!Slots.IsEmpty)
        {
            builder.Append($" 槽位 S1={Slots.S1 ?? "-"} S2={Slots.S2 ?? "-"}");
        }

        return builder.ToString();
    }
}
