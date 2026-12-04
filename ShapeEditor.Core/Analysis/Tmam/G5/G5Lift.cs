using System.Text.Json;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>
/// 一条抬升条件：绝对层上的 cellType 断言，或「该格是否可填」（fillable），都可否定。
/// </summary>
public sealed class G5LiftCondition
{
    public G5LiftCondition(int layer, int part, G5CellPattern value, bool negate)
    {
        Layer = layer;
        Part = part;
        Value = value;
        Negate = negate;
    }

    /// <summary>fillable 条件：复用 <see cref="G5CrystalFill.CanFill"/> 判定该格能否填晶体。</summary>
    public G5LiftCondition(int layer, int part, bool negate)
    {
        Layer = layer;
        Part = part;
        Value = G5CellPattern.Empty;
        Negate = negate;
        IsFillable = true;
    }

    /// <summary>绝对层号（0 起）。</summary>
    public int Layer { get; }

    /// <summary>象限。</summary>
    public int Part { get; }

    /// <summary>期望的格子类型（fillable 条件时无意义）。</summary>
    public G5CellPattern Value { get; }

    /// <summary>是否取反。</summary>
    public bool Negate { get; }

    /// <summary>是否是 fillable 条件（而不是 cellType 断言）。</summary>
    public bool IsFillable { get; }

    /// <summary>条件的显示文本。</summary>
    public string Text => IsFillable
        ? $"L{Layer}q{Part} {(Negate ? "≠" : "=")} fillable"
        : $"L{Layer}q{Part} {(Negate ? "≠" : "=")} {G5Patterns.CellChar(Value)}";

    /// <summary>该条件在图形上是否成立。</summary>
    public bool Holds(ShapeDocument shape)
    {
        if (Layer < 0 || Layer >= shape.LayerCount ||
            Part < 0 || Part >= shape.PartCount)
        {
            return false;
        }

        // fillable：直接复用填充晶体的同一套 6 条禁填规则 + 环邻接，不另写一份判定。
        if (IsFillable)
        {
            bool fillable = G5CrystalFill.CanFill(shape, Layer, Part);

            return Negate ? !fillable : fillable;
        }

        G5CellPattern actual = G5Patterns.FromCell(shape[Layer, Part].Type);

        bool equal = actual == Value;

        return Negate ? !equal : equal;
    }
}

/// <summary>抬升规则里的一次单块移动：象限 + 源层 → 目标层。</summary>
public sealed class G5LiftMove
{
    public G5LiftMove(int part, int from, int to)
    {
        Part = part;
        From = from;
        To = to;
    }

    /// <summary>象限。</summary>
    public int Part { get; }

    /// <summary>源层。</summary>
    public int From { get; }

    /// <summary>目标层。</summary>
    public int To { get; }

    /// <summary>移动文本（<c>q0:1to2</c>）。</summary>
    public string Text => $"q{Part}:{From}to{To}";
}

/// <summary>抬升动作：只移动点名的单块。</summary>
public sealed class G5LiftAction
{
    public G5LiftAction(IReadOnlyList<G5LiftMove>? moves)
    {
        Moves = moves ?? Array.Empty<G5LiftMove>();
    }

    /// <summary>要移动的块。</summary>
    public IReadOnlyList<G5LiftMove> Moves { get; }

    /// <summary>动作文本（<c>lift{q0:1to2, q3:1to2}</c>）。</summary>
    public string Text => "lift{" + string.Join(", ", Moves.Select(move => move.Text)) + "}";
}

/// <summary>一条抬升规则：conditions（AND）+ 抬升动作。</summary>
public sealed class G5LiftRule
{
    public G5LiftRule(
        int order,
        IReadOnlyList<G5LiftCondition>? conditions,
        G5LiftAction? action,
        string? note)
    {
        Order = order;
        Conditions = conditions ?? Array.Empty<G5LiftCondition>();
        Action = action ?? new G5LiftAction(null);
        Note = note ?? string.Empty;
    }

    /// <summary>规则号（数组顺序即优先级）。</summary>
    public int Order { get; }

    /// <summary>条件（全部 AND）。</summary>
    public IReadOnlyList<G5LiftCondition> Conditions { get; }

    /// <summary>抬升动作。</summary>
    public G5LiftAction Action { get; }

    /// <summary>说明。</summary>
    public string Note { get; }

    /// <summary>条件是否全部成立。</summary>
    public bool Matches(ShapeDocument shape)
    {
        foreach (G5LiftCondition condition in Conditions)
        {
            if (!condition.Holds(shape))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>规则文本。</summary>
    public string Describe()
    {
        return $"order={Order} {Action.Text} if " +
               string.Join(" ∧ ", Conditions.Select(condition => condition.Text)) +
               (Note.Length == 0 ? string.Empty : "  // " + Note);
    }
}

/// <summary>抬升表（I4 独立于 I2 的层表）。</summary>
public sealed class G5LiftPlan
{
    public G5LiftPlan(IReadOnlyList<G5LiftRule>? rules)
    {
        Rules = rules ?? Array.Empty<G5LiftRule>();
    }

    /// <summary>有序规则表。</summary>
    public IReadOnlyList<G5LiftRule> Rules { get; }

    /// <summary>是否空表。</summary>
    public bool IsBlank => Rules.Count == 0;

    /// <summary>空表。</summary>
    public static G5LiftPlan Empty { get; } = new(null);

    /// <summary>从 iteration 的 <c>rules</c> 数组解析（I4 用）。</summary>
    public static G5LiftPlan Parse(JsonElement element)
    {
        var rules = new List<G5LiftRule>();

        if (element.ValueKind != JsonValueKind.Array)
        {
            return Empty;
        }

        int position = 0;

        foreach (JsonElement item in element.EnumerateArray())
        {
            position++;

            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException($"抬升规则 #{position} 必须是对象。");
            }

            int order = position;

            if (item.TryGetProperty("order", out JsonElement orderSection) &&
                orderSection.ValueKind == JsonValueKind.Number)
            {
                order = orderSection.GetInt32();
            }

            var conditions = new List<G5LiftCondition>();

            if (item.TryGetProperty("conditions", out JsonElement conditionSection) &&
                conditionSection.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement condition in conditionSection.EnumerateArray())
                {
                    conditions.Add(ParseCondition(condition));
                }
            }

            G5LiftAction action = ParseAction(item);

            rules.Add(new G5LiftRule(
                order,
                conditions,
                action,
                G5Json.ReadString(item, "note")));
        }

        return new G5LiftPlan(rules);
    }

    private static G5LiftCondition ParseCondition(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("抬升条件必须是对象（例如 { \"at\": \"L0:q0\", \"value\": \"empty\" }）。");
        }

        string? at = G5Json.ReadString(element, "at");

        if (string.IsNullOrWhiteSpace(at))
        {
            throw new FormatException("抬升条件缺少 at。");
        }

        if (!TryParseAt(at!, out int layer, out int part))
        {
            throw new FormatException(
                $"抬升条件的 at \"{at}\" 应写成 绝对层:象限（例如 L0:q0）。");
        }

        string valueText = G5Json.ReadString(element, "value") ?? "empty";

        string? negateText = G5Json.ReadString(element, "negate");

        bool negate = !string.IsNullOrWhiteSpace(negateText) &&
                      negateText.Trim().ToLowerInvariant() is "true" or "1" or "yes" or "是";

        // fillable：位置能否填晶体（可 negate 表示不可填）。
        if (valueText.Trim().ToLowerInvariant() is "fillable" or "可填" or "能填")
        {
            return new G5LiftCondition(layer, part, negate);
        }

        string token = valueText.Trim().ToLowerInvariant() switch
        {
            "empty" or "空" => ".",
            "pin" or "针" or "顶针" => "P",
            "crystal" or "晶体" => "c",
            "shape" or "普通" or "普通块" => "T",
            _ => valueText.Trim()
        };

        if (token.Length == 0)
        {
            throw new FormatException($"抬升条件的 value \"{valueText}\" 不认识。");
        }

        G5CellPattern value = G5Patterns.ParseCell(token[0]);

        return new G5LiftCondition(layer, part, value, negate);
    }

    private static G5LiftAction ParseAction(JsonElement rule)
    {
        var moves = new List<G5LiftMove>();

        if (!rule.TryGetProperty("action", out JsonElement action) ||
            action.ValueKind != JsonValueKind.Object ||
            !action.TryGetProperty("lift", out JsonElement lift) ||
            lift.ValueKind != JsonValueKind.Object)
        {
            return new G5LiftAction(moves);
        }

        foreach (JsonProperty property in lift.EnumerateObject())
        {
            if (!TryParsePart(property.Name, out int part))
            {
                throw new FormatException(
                    $"抬升动作的键 \"{property.Name}\" 应写成 q0 … q3。");
            }

            string? text = property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString()
                : property.Value.ToString();

            if (!TryParseMove(text, out int from, out int to))
            {
                throw new FormatException(
                    $"抬升动作的值 \"{text}\" 应写成 源层to目标层（例如 1to2 / 0to3 / 01to23）。");
            }

            moves.Add(new G5LiftMove(part, from, to));
        }

        return new G5LiftAction(moves);
    }

    private static bool TryParseAt(string text, out int layer, out int part)
    {
        layer = -1;
        part = -1;

        string value = text.Trim();
        int colon = value.IndexOf(':');

        if (colon <= 0 || colon == value.Length - 1)
        {
            return false;
        }

        string layerText = value[..colon].Trim();
        string partText = value[(colon + 1)..].Trim();

        if (layerText.Length < 2 || layerText[0] is not ('L' or 'l') ||
            !int.TryParse(layerText[1..], out layer))
        {
            return false;
        }

        return TryParsePart(partText, out part);
    }

    private static bool TryParsePart(string text, out int part)
    {
        part = -1;

        string value = text.Trim();

        if (value.Length < 2 || value[0] is not ('q' or 'Q') ||
            !int.TryParse(value[1..], out part))
        {
            return false;
        }

        return part >= 0;
    }

    private static bool TryParseMove(string? text, out int from, out int to)
    {
        from = -1;
        to = -1;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string value = text.Trim();

        int marker = value.IndexOf("to", StringComparison.OrdinalIgnoreCase);

        if (marker <= 0)
        {
            return false;
        }

        string fromText = value[..marker];
        string toText = value[(marker + 2)..];

        // 单个源层 → 单个目标层（1to2）；也接受成对的 01to23（0→2、1→3 取第一个源/目标）。
        if (!int.TryParse(fromText[..1], out from) || !int.TryParse(toText[..1], out to))
        {
            return false;
        }

        return true;
    }
}

/// <summary>一次抬升的执行结果。</summary>
public sealed class G5LiftResult
{
    public G5LiftResult(
        ShapeDocument shape,
        bool matched,
        G5LiftRule? rule,
        string stage,
        string note,
        int moves)
    {
        Shape = shape;
        Matched = matched;
        Rule = rule;
        Stage = stage;
        Note = note;
        Moves = moves;
    }

    /// <summary>抬升后的图形。</summary>
    public ShapeDocument Shape { get; }

    /// <summary>是否有规则命中。</summary>
    public bool Matched { get; }

    /// <summary>命中的规则。</summary>
    public G5LiftRule? Rule { get; }

    /// <summary>失败阶段（<c>lift@qN</c>）；成功时为空串。</summary>
    public string Stage { get; }

    /// <summary>说明。</summary>
    public string Note { get; }

    /// <summary>移动了几块。</summary>
    public int Moves { get; }
}

/// <summary>
/// 抬升执行器：按顺序找第一条条件全成立（AND）的规则，**只移动点名的单块**
/// （源层 → 目标层）；不做额外的目标空检查（条件本身就是判定）。
///
/// <para>失败阶段：源块不存在 / 层或象限越界 ⇒ <c>lift@qN</c>；没有规则命中 ⇒ <c>lift</c>。</para>
///
/// <para>抬升是「移动格子」这一步本身（ShapePhysics 没有 lift 原语）；
/// 抬升后不做稳定性预判，交给后续真实物理步骤（填充 / 顶针 / 堆叠 / 比对）暴露。</para>
/// </summary>
public static class G5Lifter
{
    /// <summary>执行抬升。</summary>
    public static G5LiftResult Apply(ShapeDocument shape, G5LiftPlan? plan)
    {
        if (plan is null || plan.IsBlank)
        {
            return new G5LiftResult(
                shape.Clone(),
                false,
                null,
                "lift",
                "没有抬升规则（空表）。",
                0);
        }

        foreach (G5LiftRule rule in plan.Rules)
        {
            if (!rule.Matches(shape))
            {
                continue;
            }

            ShapeDocument result = shape.Clone();

            int moved = 0;

            foreach (G5LiftMove move in rule.Action.Moves)
            {
                if (move.Part < 0 || move.Part >= shape.PartCount ||
                    move.From < 0 || move.From >= shape.LayerCount ||
                    move.To < 0 || move.To >= shape.LayerCount)
                {
                    return new G5LiftResult(
                        shape.Clone(),
                        true,
                        rule,
                        $"lift@q{move.Part}",
                        $"抬升越界：q{move.Part} {move.From}to{move.To}（层数 {shape.LayerCount}）。",
                        0);
                }

                if (shape[move.From, move.Part].Type == CellType.Empty)
                {
                    return new G5LiftResult(
                        shape.Clone(),
                        true,
                        rule,
                        $"lift@q{move.Part}",
                        $"抬升失败：q{move.Part} 的源层 L{move.From} 是空的。",
                        0);
                }

                result[move.To, move.Part] = result[move.From, move.Part].Clone();
                result[move.From, move.Part] = ShapeCell.Empty();
                moved++;
            }

            return new G5LiftResult(
                result,
                true,
                rule,
                string.Empty,
                $"抬升命中 order={rule.Order}：{rule.Action.Text}（{moved} 块）。",
                moved);
        }

        return new G5LiftResult(
            shape.Clone(),
            false,
            null,
            "lift",
            "没有抬升规则命中。",
            0);
    }
}
