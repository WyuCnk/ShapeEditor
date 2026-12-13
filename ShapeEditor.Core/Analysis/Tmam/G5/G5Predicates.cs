using System.Globalization;
using System.Text;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>
/// 谓词求值上下文：本层 + 当前拆除状态 + 预计算。
///
/// <para><b>类型一律取原图</b>（拆块只把格子置空，不改原图的类型表），
/// 谓词里「已拆」走单独的 <c>stripped</c> 断言，所以同一份条件表在任何拆除
/// 深度下的语义都是确定的。</para>
/// </summary>
public sealed class G5EvalContext
{
    public G5EvalContext(
        ShapeDocument shape,
        G5Precompute? pre,
        int layer,
        IReadOnlyList<bool>? enable,
        G5Hybrid? hybrid,
        G5PredicateEvaluator? predicateEvaluator = null,
        G5SupportFlags[,]? supports = null)
    {
        Shape = shape;
        Pre = pre;
        Layer = layer;
        PredicateEvaluator = predicateEvaluator;
        SupportsOverride = supports;

        var enableBits = new bool[shape.PartCount];

        if (enable is not null)
        {
            for (int part = 0; part < enableBits.Length && part < enable.Count; part++)
            {
                enableBits[part] = enable[part];
            }
        }

        Enable = enableBits;
        Hybrid = hybrid;
    }

    /// <summary>原图。</summary>
    public ShapeDocument Shape { get; }

    /// <summary>预计算（I0 的整图伪层没有）。</summary>
    public G5Precompute? Pre { get; }

    /// <summary>当前层（0 起）；<c>-1</c> = 整图伪层（I0）。</summary>
    public int Layer { get; }

    /// <summary>当前 enable（四象限「上方已被拆」）。</summary>
    public bool[] Enable { get; }

    /// <summary>当前 hybrid（= stack；null = 还没拆任何东西）。<c>stripped</c> 谓词查的就是它。</summary>
    public G5Hybrid? Hybrid { get; }

    /// <summary>谓词库求值器（内联条件引用 P 编号时用；I0 伪层可为 null）。</summary>
    public G5PredicateEvaluator? PredicateEvaluator { get; }

    /// <summary>I2 动态重算的支撑标记；null = 用 <see cref="Pre"/> 的初始值。</summary>
    public G5SupportFlags[,]? SupportsOverride { get; }

    /// <summary>当前应使用的支撑标记。</summary>
    public G5SupportFlags Support(int layer, int part)
    {
        if (SupportsOverride is not null &&
            layer >= 0 && layer < SupportsOverride.GetLength(0) &&
            part >= 0 && part < SupportsOverride.GetLength(1))
        {
            return SupportsOverride[layer, part];
        }

        return Pre?.Support(layer, part) ?? default;
    }

    /// <summary>该格是否已被拆（在 hybrid 里）。</summary>
    public bool IsStripped(int layer, int part)
    {
        return Hybrid is not null && Hybrid.Contains(layer, part);
    }

    /// <summary>整图伪层上下文（I0）。</summary>
    public static G5EvalContext WholeShape(ShapeDocument shape)
    {
        return new G5EvalContext(shape, null, -1, null, null);
    }
}

/// <summary>
/// 谓词库求值器（方案 §2.4「谓词求值：P01.. 从谓词库定义解析（位置 + 类型断言），全部 AND」）。
///
/// <para>支持的 <c>kind</c>：</para>
/// <list type="table">
/// <item>
///   <term><c>cellType</c></term>
///   <description><c>at</c>=位置，<c>value</c>=<c>empty</c>|<c>pin</c>|<c>crystal</c>|<c>shape</c>，
///   <c>quant</c>=<c>any</c>|<c>all</c>（<c>at</c> 的象限为 <c>*</c> 时有效）。越界层视为空。</description>
/// </item>
/// <item>
///   <term><c>stripped</c></term>
///   <description><c>at</c>=位置，<c>value</c>=<c>true</c>|<c>false</c>。越界层视为未拆。</description>
/// </item>
/// <item>
///   <term><c>enable</c></term>
///   <description><c>at</c>=位置（只取象限），<c>value</c>=<c>true</c>|<c>false</c>。
///   读当前层的「上方已拆」位（<c>enable</c>），与 <c>stripped</c> 不同：
///   <c>stripped</c> 问「这一格有没有被拆掉」，<c>enable</c> 问「这一格上方有没有被拆过」。</description>
/// </item>
/// <item>
///   <term><c>support</c></term>
///   <description><c>at</c>=位置，<c>flag</c>=<c>left</c>|<c>right</c>|<c>diagLeft</c>|<c>diagRight</c>，
///   <c>value</c>=<c>true</c>|<c>false</c>。需要预计算（I0 伪层不可用）。</description>
/// </item>
/// <item>
///   <term><c>tower</c></term>
///   <description><c>at</c>=位置，<c>value</c>=<c>mainCrystal</c>|<c>main</c>|<c>none</c>。</description>
/// </item>
/// <item>
///   <term><c>swappable</c></term>
///   <description><c>at</c>=<c>*</c>（整图），<c>value</c>=<c>ac</c>（默认，可交换且非空）|<c>swappable</c>。</description>
/// </item>
/// </list>
///
/// <para>位置写法：<c>L</c> 本层、<c>L-1</c>/<c>L+1</c> 相对层、<c>L3</c> 绝对层号（0 起）；
/// 象限写 <c>q0</c>…<c>q3</c> 或 <c>q*</c>（配合 <c>quant</c>），例如
/// <c>"at": "L-1:q2"</c>、<c>"at": "L+1:*"</c>。</para>
/// </summary>
public sealed class G5PredicateEvaluator
{
    private readonly G5ConditionSet _set;

    public G5PredicateEvaluator(G5ConditionSet set)
    {
        _set = set;
    }

    /// <summary>谓词条数。</summary>
    public int Count => _set.PredicateOrder.Count;

    /// <summary>谓词库（按编号排序）。</summary>
    public IReadOnlyList<G5PredicateDef> Definitions => _set.PredicateOrder;

    /// <summary>
    /// 求值一条谓词。返回 false 表示<b>谓词定义本身有问题</b>（例如位置写错），
    /// 此时 <paramref name="value"/> = false，错误信息在 <paramref name="error"/>。
    /// </summary>
    public bool Evaluate(
        string id,
        G5EvalContext context,
        out bool value,
        out string error)
    {
        value = false;
        error = string.Empty;

        G5PredicateDef? definition = _set.Predicate(id);

        if (definition is null)
        {
            error = $"谓词 \"{id}\" 不在谓词库里";
            return false;
        }

        bool ok;

        switch (definition.Kind)
        {
            case "cellType":
                ok = EvaluateCellType(definition, context, out value, out error);
                break;

            case "stripped":
                ok = EvaluateStripped(definition, context, out value, out error);
                break;

            case "enable":
                ok = EvaluateEnable(definition, context, out value, out error);
                break;

            case "support":
                ok = EvaluateSupport(definition, context, out value, out error);
                break;

            case "tower":
                ok = EvaluateTower(definition, context, out value, out error);
                break;

            case "swappable":
                ok = EvaluateSwappable(definition, context, out value, out error);
                break;

            default:
                error =
                    $"谓词 \"{id}\" 的 kind \"{definition.Kind}\" 不认识" +
                    "（支持 cellType / stripped / support / tower / swappable）";
                return false;
        }

        if (!ok)
        {
            return false;
        }

        // "negate": true ⇒ 对结果取反（断言不成立时该谓词为真）。
        if (definition.Negate)
        {
            value = !value;
        }

        return true;
    }

    /// <summary>
    /// 求值谓词库里全部谓词，按编号顺序返回 <c>0/1</c> 串
    /// （failures.csv 的 <c>predicateBits</c> 列）。
    ///
    /// <para>定义写错的谓词按 0 计，错误信息放进 <paramref name="errors"/>，由调用方写进 run.log。</para>
    /// </summary>
    public string BitString(
        G5EvalContext context,
        IReadOnlyDictionary<string, bool>? overrides,
        out IReadOnlyList<string> errors)
    {
        var bits = new StringBuilder(_set.PredicateOrder.Count);
        var collected = new List<string>();

        foreach (G5PredicateDef definition in _set.PredicateOrder)
        {
            if (overrides is not null && overrides.TryGetValue(definition.Id, out bool forced))
            {
                bits.Append(forced ? '1' : '0');
                continue;
            }

            if (!Evaluate(definition.Id, context, out bool value, out string error))
            {
                bits.Append('0');
                collected.Add(error);
                continue;
            }

            bits.Append(value ? '1' : '0');
        }

        errors = collected;

        return bits.ToString();
    }

    /// <summary>谓词库表文本（run.log / summary.md 里解释 predicateBits 的位序）。</summary>
    public string DescribeLibrary()
    {
        if (_set.PredicateOrder.Count == 0)
        {
            return "谓词库为空（predicateBits 为空串）";
        }

        var builder = new StringBuilder();

        for (int position = 0; position < _set.PredicateOrder.Count; position++)
        {
            if (position > 0)
            {
                builder.Append('\n');
            }

            builder.Append($"  bit{position} = {_set.PredicateOrder[position].Describe()}");
        }

        return builder.ToString();
    }

    /// <summary>
    /// 条件表自检：规则引用了不存在的谓词、层键不像 <c>L4</c>、给固定判据的 iteration
    /// 写了层表、给未实现的 iteration 写了内容……都作为「警告」返回
    /// （不抛异常：条件表是实验变量，写错了要让人看见而不是崩掉）。
    /// </summary>
    public static IReadOnlyList<string> Validate(G5ConditionSet set)
    {
        var warnings = new List<string>();

        foreach (KeyValuePair<G5Iteration, G5IterationPlan> pair in set.Iterations)
        {
            G5Iteration iteration = pair.Key;
            G5IterationPlan plan = pair.Value;

            foreach (KeyValuePair<string, G5LayerPlan> layerPair in plan.Layers)
            {
                string layerKey = layerPair.Key;

                if (!IsValidLayerKey(layerKey))
                {
                    warnings.Add(
                        $"{iteration.Name()} 的层键 \"{layerKey}\" 不像 L4 / L0。");
                }

                if (iteration.IsFixed())
                {
                    warnings.Add(
                        $"{iteration.Name()} 是固定判据（不看条件表），" +
                        $"层表 \"{layerKey}\" 会被忽略。");
                }

                // 组名必须连续出现（同组规则是一个连续块）。
                var seenGroups = new HashSet<string>(StringComparer.Ordinal);
                string? previousGroup = null;

                foreach (G5Rule rule in layerPair.Value.Rules)
                {
                    if (rule.Group is null)
                    {
                        previousGroup = null;
                        continue;
                    }

                    bool contiguous = string.Equals(previousGroup, rule.Group, StringComparison.Ordinal);

                    if (!contiguous && seenGroups.Contains(rule.Group))
                    {
                        warnings.Add(
                            $"{iteration.Name()} {layerKey} 的组 \"{rule.Group}\" 不是连续块" +
                            "（后面的同名规则会被当成另一组）。");
                    }

                    seenGroups.Add(rule.Group);
                    previousGroup = rule.Group;
                }

                foreach (G5Rule rule in layerPair.Value.Rules)
                {
                    foreach (string predicate in rule.Predicates)
                    {
                        if (set.Predicate(predicate) is null)
                        {
                            warnings.Add(
                                $"{iteration.Name()} {layerKey} 规则 order={rule.Order} " +
                                $"引用了不存在的谓词 \"{predicate}\"。");
                        }
                    }
                }
            }

            if (!iteration.IsImplemented() && !plan.IsBlank)
            {
                warnings.Add(
                    $"{iteration.Name()} 还没实现，但条件表里已经有内容（本轮会被忽略）。");
            }
        }

        return warnings;
    }

    /// <summary>层键是否合法（<c>L4</c> / <c>L0</c>）。</summary>
    public static bool IsValidLayerKey(string layerKey)
    {
        if (string.IsNullOrEmpty(layerKey) || layerKey.Length < 2)
        {
            return false;
        }

        if (layerKey[0] is not ('L' or 'l'))
        {
            return false;
        }

        for (int index = 1; index < layerKey.Length; index++)
        {
            if (!char.IsAsciiDigit(layerKey[index]))
            {
                return false;
            }
        }

        return layerKey.Length > 1;
    }

    private static bool EvaluateCellType(
        G5PredicateDef definition,
        G5EvalContext context,
        out bool value,
        out string error)
    {
        value = false;

        if (!TryParseAt(definition.Arg("at"), context, out int layer, out int part,
                out bool allParts, out error))
        {
            return false;
        }

        string expectedText = definition.Arg("value", "empty");

        G5CellPattern expected;

        try
        {
            expected = G5Patterns.ParseCell(ParseTypeChar(expectedText));
        }
        catch (FormatException exception)
        {
            error = exception.Message;
            return false;
        }

        if (expected == G5CellPattern.Any)
        {
            error = "cellType 的 value 不能是「任意」（要写具体的 empty / pin / crystal / shape）";
            return false;
        }

        bool all = IsAll(definition, allParts);

        bool result = all;

        foreach (int quadrant in Quadrants(part, allParts, context.Shape.PartCount))
        {
            bool matched = ActualCell(context, layer, quadrant) == expected;

            result = all ? result && matched : result || matched;
        }

        value = result;

        return true;
    }

    private static bool EvaluateStripped(
        G5PredicateDef definition,
        G5EvalContext context,
        out bool value,
        out string error)
    {
        value = false;

        if (!TryParseAt(definition.Arg("at"), context, out int layer, out int part,
                out bool allParts, out error))
        {
            return false;
        }

        if (!TryParseBool(definition.Arg("value", "true"), out bool expected, out error))
        {
            return false;
        }

        bool all = IsAll(definition, allParts);

        bool result = all;

        foreach (int quadrant in Quadrants(part, allParts, context.Shape.PartCount))
        {
            bool actual = context.IsStripped(layer, quadrant);

            result = all ? result && actual == expected : result || actual == expected;
        }

        value = result;

        return true;
    }

    /// <summary>
    /// <c>enable</c> 谓词：读当前层的「上方已拆」位。
    /// 注意与 <c>stripped</c> 的区别：<c>stripped</c> 问「这一格被拆掉了吗」，
    /// <c>enable</c> 问「这一格上方（上一层）被拆过吗」。
    /// </summary>
    private static bool EvaluateEnable(
        G5PredicateDef definition,
        G5EvalContext context,
        out bool value,
        out string error)
    {
        value = false;

        if (!TryParseAt(definition.Arg("at"), context, out _, out int part,
                out bool allParts, out error))
        {
            return false;
        }

        if (!TryParseBool(definition.Arg("value", "true"), out bool expected, out error))
        {
            return false;
        }

        bool all = IsAll(definition, allParts);

        bool result = all;

        foreach (int quadrant in Quadrants(part, allParts, context.Shape.PartCount))
        {
            bool actual = quadrant >= 0 && quadrant < context.Enable.Length &&
                          context.Enable[quadrant];

            result = all ? result && actual == expected : result || actual == expected;
        }

        value = result;

        return true;
    }

    private static bool EvaluateSupport(
        G5PredicateDef definition,
        G5EvalContext context,
        out bool value,
        out string error)
    {
        value = false;

        if (context.Pre is null)
        {
            error = "support 谓词需要预计算（I0 的整图伪层不能用）";
            return false;
        }

        if (!TryParseAt(definition.Arg("at"), context, out int layer, out int part,
                out bool allParts, out error))
        {
            return false;
        }

        if (!G5SupportFlags.TryParseFlag(definition.Arg("flag"), out int flag))
        {
            error = "support 谓词的 flag 应为 left / right / diagLeft / diagRight";
            return false;
        }

        if (!TryParseBool(definition.Arg("value", "true"), out bool expected, out error))
        {
            return false;
        }

        bool all = IsAll(definition, allParts);

        bool result = all;

        foreach (int quadrant in Quadrants(part, allParts, context.Shape.PartCount))
        {
            bool actual = context.Support(layer, quadrant)[flag];

            result = all ? result && actual == expected : result || actual == expected;
        }

        value = result;

        return true;
    }

    private static bool EvaluateTower(
        G5PredicateDef definition,
        G5EvalContext context,
        out bool value,
        out string error)
    {
        value = false;

        if (context.Pre is null)
        {
            error = "tower 谓词需要预计算（I0 的整图伪层不能用）";
            return false;
        }

        if (!TryParseAt(definition.Arg("at"), context, out int layer, out int part,
                out bool allParts, out error))
        {
            return false;
        }

        string mode = definition.Arg("value", "mainCrystal").Trim().ToLowerInvariant();

        bool knownMode = mode is "maincrystal" or "main_crystal" or "crystal" or "main" or "none";

        if (!knownMode)
        {
            error = "tower 谓词的 value 应为 mainCrystal / main / none";
            return false;
        }

        bool all = IsAll(definition, allParts);

        bool result = all;

        foreach (int quadrant in Quadrants(part, allParts, context.Shape.PartCount))
        {
            bool matched = mode switch
            {
                "maincrystal" or "main_crystal" or "crystal" =>
                    context.Pre.MainCrystalTowerPart == quadrant &&
                    CellAt(context, layer, quadrant) is not CellType.Empty,

                "main" =>
                    context.Pre.MainPart == quadrant &&
                    CellAt(context, layer, quadrant) is not CellType.Empty,

                _ =>
                    context.Pre.MainPart != quadrant &&
                    context.Pre.MainCrystalTowerPart != quadrant
            };

            result = all ? result && matched : result || matched;
        }

        value = result;

        return true;
    }

    private static bool EvaluateSwappable(
        G5PredicateDef definition,
        G5EvalContext context,
        out bool value,
        out string error)
    {
        value = false;
        error = string.Empty;

        string mode = definition.Arg("value", "ac").Trim().ToLowerInvariant();

        switch (mode)
        {
            case "ac":
                value = G5Judge.IsAc(context.Shape);
                return true;

            case "swappable":
                value = G5Judge.IsSwappable(context.Shape);
                return true;

            default:
                error = "swappable 谓词的 value 应为 ac / swappable";
                return false;
        }
    }

    /// <summary>把谓词参数里的类型写法转成键用的单字符。</summary>
    private static char ParseTypeChar(string text)
    {
        return text.Trim().ToLowerInvariant() switch
        {
            "empty" or "空" => '.',
            "pin" or "针" or "顶针" => 'P',
            "crystal" or "晶体" => 'c',
            "shape" or "普通" or "普通块" => 'T',
            _ => text.Trim().Length == 1
                ? text.Trim()[0]
                : throw new FormatException(
                    $"cellType 的 value \"{text}\" 不认识（应为 empty / pin / crystal / shape）。")
        };
    }

    private static bool IsAll(G5PredicateDef definition, bool allParts)
    {
        if (!allParts)
        {
            return false;
        }

        return definition.Arg("quant", "any").Trim().ToLowerInvariant() is "all" or "全";
    }

    private static IEnumerable<int> Quadrants(int part, bool allParts, int partCount)
    {
        if (!allParts)
        {
            yield return part;
            yield break;
        }

        for (int quadrant = 0; quadrant < partCount; quadrant++)
        {
            yield return quadrant;
        }
    }

    private static G5CellPattern ActualCell(G5EvalContext context, int layer, int part)
    {
        if (layer < 0 || layer >= context.Shape.LayerCount)
        {
            // 越界层按空处理（「顶层上方」当作空）。
            return G5CellPattern.Empty;
        }

        if (part < 0 || part >= context.Shape.PartCount)
        {
            return G5CellPattern.Empty;
        }

        return G5Patterns.FromCell(context.Shape[layer, part].Type);
    }

    private static CellType CellAt(G5EvalContext context, int layer, int part)
    {
        if (layer < 0 || layer >= context.Shape.LayerCount ||
            part < 0 || part >= context.Shape.PartCount)
        {
            return CellType.Empty;
        }

        return context.Shape[layer, part].Type;
    }

    private static bool TryParseBool(string? text, out bool value, out string error)
    {
        value = false;
        error = string.Empty;

        switch (text?.Trim().ToLowerInvariant())
        {
            case "true":
            case "1":
            case "yes":
            case "是":
                value = true;
                return true;

            case "false":
            case "0":
            case "no":
            case "否":
                value = false;
                return true;

            default:
                error = $"布尔参数 \"{text}\" 不认识（应为 true / false）。";
                return false;
        }
    }

    /// <summary>解析 <c>at</c> 参数。</summary>
    private static bool TryParseAt(
        string? at,
        G5EvalContext context,
        out int layer,
        out int part,
        out bool allParts,
        out string error)
    {
        layer = -1;
        part = 0;
        allParts = false;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(at))
        {
            error = "缺少 at 参数（例如 \"L-1:q2\"）";
            return false;
        }

        string text = at.Trim();

        if (text is "*" or "整图")
        {
            layer = context.Layer;
            allParts = true;
            return true;
        }

        int colon = text.IndexOf(':');

        if (colon <= 0 || colon == text.Length - 1)
        {
            error = $"位置 \"{text}\" 应写成 层:象限（例如 \"L-1:q2\"）";
            return false;
        }

        string layerText = text[..colon].Trim();
        string partText = text[(colon + 1)..].Trim();

        if (!TryParseLayer(layerText, context, out layer, out error))
        {
            return false;
        }

        if (partText is "*" or "?" or "全")
        {
            allParts = true;
            return true;
        }

        if (partText.Length < 2 || partText[0] is not ('q' or 'Q' or 'p' or 'P'))
        {
            error = $"象限 \"{partText}\" 应写成 q0 … q3（或 q*）";
            return false;
        }

        if (!int.TryParse(
                partText[1..],
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out part))
        {
            error = $"象限 \"{partText}\" 的编号不是整数";
            return false;
        }

        if (part < 0 || part >= context.Shape.PartCount)
        {
            error = $"象限 q{part} 越界（本图 {context.Shape.PartCount} 象限）";
            return false;
        }

        return true;
    }

    /// <summary>解析层写法：<c>L</c> / <c>L+1</c> / <c>L-1</c> / <c>L3</c> / 裸数字。</summary>
    private static bool TryParseLayer(
        string text,
        G5EvalContext context,
        out int layer,
        out string error)
    {
        layer = context.Layer;
        error = string.Empty;

        if (text.Length == 0)
        {
            error = "层写法为空";
            return false;
        }

        if (text is "L" or "l")
        {
            return true;
        }

        string digits;

        if (text[0] is 'L' or 'l')
        {
            digits = text[1..].Trim();
        }
        else if (char.IsAsciiDigit(text[0]) || text[0] is '+' or '-')
        {
            digits = text;
        }
        else
        {
            error = $"层写法 \"{text}\" 不认识（应为 L / L-1 / L+1 / L3）";
            return false;
        }

        if (digits.Length == 0)
        {
            error = $"层写法 \"{text}\" 缺少层号";
            return false;
        }

        if (digits[0] is '+' or '-')
        {
            if (!int.TryParse(
                    digits,
                    NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture,
                    out int delta))
            {
                error = $"层偏移 \"{text}\" 不是整数";
                return false;
            }

            if (context.Layer < 0)
            {
                error = $"整图伪层不能用相对层写法 \"{text}\"";
                return false;
            }

            layer = context.Layer + delta;
            return true;
        }

        if (!int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out layer))
        {
            error = $"层号 \"{text}\" 不是整数";
            return false;
        }

        return true;
    }
}
