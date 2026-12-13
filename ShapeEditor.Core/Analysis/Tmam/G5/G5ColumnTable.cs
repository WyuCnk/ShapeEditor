using System.Globalization;
using System.Text;
using System.Text.Json;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/*
 * 列条件表（阶段 B 的 2.0 表）：一行看【一列 + 它的三个邻列】，输出「这一列拆哪几格」。
 *
 * 与层表的关系（docs/g5-column-table-schema.md）：
 *   层表：一行看【整层四列】，输出「拆哪几列」；
 *   列表：一行看【一列 + 邻列】，输出「这一列拆哪几格」。
 *
 * 本文件只负责【表 + 一层之内的求值】：
 *   · 解析 q2 / q13 两张表（兼容旧的「一行一列」与新的「一行多列（columns）」两种写法）；
 *   · 按 order 分组成链：continue 命中并入掩码继续、非 continue 命中结束本层；
 *   · 同源分支（同 order 组）同生共死：组内全部命中才生效，一起并入掩码，否则整组作废；
 *   · 角色 → 绝对象限的映射、五层窗口 key、enable 位、strip 折叠成本层掩码、
 *     条件语言（类型 / 支撑标记 / 已拆 / any / all / not）。
 *
 * 整层语义（首命中即停 / continue 并集 / enable-zero 剪枝 / L4 后 L3q0 支撑定向重算 /
 * denyRules）仍由 G5Evaluator.EvaluateStripHybrid 这个 driver 承载，列表只替换
 * 「一层的规则链」这一步，从而保证与层表共用同一套 driver。
 */

/// <summary>列条件表的四个角色（schema 第 1 节）。</summary>
public enum G5ColumnRole
{
    /// <summary>本列。</summary>
    Self = 0,

    /// <summary>朝 q0 侧邻列。</summary>
    NearQ0 = 1,

    /// <summary>背 q0 侧邻列。</summary>
    FarQ0 = 2,

    /// <summary>对角列 <c>(q+2) mod 4</c>。</summary>
    Opposite = 3
}

/// <summary>角色工具：角色名、角色 → 绝对象限的映射（schema 第 1 节的表）。</summary>
public static class G5ColumnRoles
{
    /// <summary>角色名（下标 = <see cref="G5ColumnRole"/>）。</summary>
    public static readonly string[] Names = { "self", "nearQ0", "farQ0", "opposite" };

    /*
     * 每个列（行下标 = 列号 q0..q3）在四个角色上的绝对象限：
     *   q0: self q0 / nearQ0 q1 / farQ0 q3 / opposite q2
     *   q1: self q1 / nearQ0 q0 / farQ0 q2 / opposite q3
     *   q2: self q2 / nearQ0 q1 / farQ0 q3 / opposite q0
     *   q3: self q3 / nearQ0 q0 / farQ0 q2 / opposite q1
     */
    private static readonly int[,] Quadrants =
    {
        { 0, 1, 3, 2 },
        { 1, 0, 2, 3 },
        { 2, 1, 3, 0 },
        { 3, 0, 2, 1 }
    };

    /// <summary>角色在本列上对应的绝对象限。</summary>
    public static int Quadrant(int column, G5ColumnRole role)
    {
        return Quadrants[column & 3, (int)role];
    }

    /// <summary>列号 → <c>q0</c> … <c>q3</c>。</summary>
    public static string ColumnName(int column)
    {
        return "q" + column.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>解析 <c>q0</c> … <c>q3</c>。</summary>
    public static bool TryParseColumn(string? text, out int column)
    {
        column = -1;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string value = text.Trim();

        if (value.Length != 2 || value[0] is not ('q' or 'Q') ||
            !char.IsAsciiDigit(value[1]))
        {
            return false;
        }

        int parsed = value[1] - '0';

        if (parsed > 3)
        {
            return false;
        }

        column = parsed;

        return true;
    }

    /// <summary>解析角色名（大小写不敏感）。</summary>
    public static bool TryParseRole(string? text, out G5ColumnRole role)
    {
        role = G5ColumnRole.Self;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        switch (text.Trim().ToLowerInvariant())
        {
            case "self":
            case "本列":
                role = G5ColumnRole.Self;
                return true;

            case "nearq0":
            case "near":
            case "朝q0":
                role = G5ColumnRole.NearQ0;
                return true;

            case "farq0":
            case "far":
            case "背q0":
                role = G5ColumnRole.FarQ0;
                return true;

            case "opposite":
            case "diag":
            case "对角":
                role = G5ColumnRole.Opposite;
                return true;

            default:
                return false;
        }
    }

    /// <summary>支撑标记的镜像翻转：左 ↔ 右、对角左 ↔ 对角右。</summary>
    public static int FlipFlag(int flag)
    {
        return flag ^ 1;
    }
}

/// <summary>
/// 列条件表的一条条件（schema 第 4 节）。
///
/// <para><b>为什么不用 <see cref="G5InlinePredicate"/></b>：列条件的 <c>at</c> 是
/// 「角色 + 相对层」，同一个条件在不同列上落到不同象限；镜像列还要把支撑标记翻转。
/// 这两件事都不能在解析期固定下来，所以单独实现。</para>
/// </summary>
public sealed class G5ColumnCondition
{
    private enum Kind
    {
        Cell,
        Flag,
        Stripped,
        Any,
        All,
        Not,
        Ref
    }

    private readonly Kind _kind;
    private readonly IReadOnlyList<G5ColumnCondition> _children;
    private readonly string _layerText;
    private readonly bool _relativeLayer;
    private readonly int _layerValue;
    private readonly G5ColumnRole _role;
    private readonly G5CellPattern _value;
    private readonly int _flag;
    private readonly bool _flagValue;
    private readonly bool _negate;
    private readonly string _refId;

    private G5ColumnCondition(
        Kind kind,
        IReadOnlyList<G5ColumnCondition>? children,
        string layerText,
        bool relativeLayer,
        int layerValue,
        G5ColumnRole role,
        G5CellPattern value,
        int flag,
        bool flagValue,
        bool negate,
        string refId = "")
    {
        _kind = kind;
        _children = children ?? Array.Empty<G5ColumnCondition>();
        _layerText = layerText;
        _relativeLayer = relativeLayer;
        _layerValue = layerValue;
        _role = role;
        _value = value;
        _flag = flag;
        _flagValue = flagValue;
        _negate = negate;
        _refId = refId;
    }

    /// <summary>条件文本（column-stats 的 pred_text）。</summary>
    public string Text => _kind switch
    {
        Kind.Any => "any(" + string.Join(" | ", _children.Select(child => child.Text)) + ")",
        Kind.All => "all(" + string.Join(" & ", _children.Select(child => child.Text)) + ")",
        Kind.Not => "not(" + _children[0].Text + ")",
        Kind.Ref => _refId,
        Kind.Flag => $"{_layerText}.{G5ColumnRoles.Names[(int)_role]}" +
                    $".{G5SupportFlags.FlagName(_flag)}={(_flagValue ? 1 : 0)}",
        Kind.Stripped => $"{_layerText}.{G5ColumnRoles.Names[(int)_role]}" +
                         $"{(_negate ? "≠" : "=")}stripped",
        _ => $"{_layerText}.{G5ColumnRoles.Names[(int)_role]}" +
             $"{(_negate ? "≠" : "=")}{G5Patterns.CellChar(_value)}"
    };

    /// <summary>条件树里引用的谓词编号（列条件表正常应已展开，这里只作兼容）。</summary>
    public IEnumerable<string> ReferencedIds
    {
        get
        {
            if (_kind == Kind.Ref)
            {
                yield return _refId;
                yield break;
            }

            foreach (G5ColumnCondition child in _children)
            {
                foreach (string id in child.ReferencedIds)
                {
                    yield return id;
                }
            }
        }
    }

    /// <summary>供「自镜像」检查用的签名（可把支撑标记翻过来）。</summary>
    public string Signature(bool flip)
    {
        switch (_kind)
        {
            case Kind.Any:
                return "any(" + string.Join(",",
                    _children.Select(child => child.Signature(flip)).OrderBy(x => x, StringComparer.Ordinal)) + ")";

            case Kind.All:
                return "all(" + string.Join(",",
                    _children.Select(child => child.Signature(flip)).OrderBy(x => x, StringComparer.Ordinal)) + ")";

            case Kind.Not:
                return "not(" + _children[0].Signature(flip) + ")";

            case Kind.Ref:
                return "ref:" + _refId;

            case Kind.Flag:
                int flag = flip ? G5ColumnRoles.FlipFlag(_flag) : _flag;

                return $"{_layerText}.{(int)_role}.f{flag}.{_flagValue}";

            case Kind.Stripped:
                return $"{_layerText}.{(int)_role}.stripped.{_negate}";

            default:
                return $"{_layerText}.{(int)_role}.t{(int)_value}.{_negate}";
        }
    }

    /// <summary>从 JSON 解析一条条件（字符串 = 谓词编号，对象 = 条件 / any / all / not）。</summary>
    public static G5ColumnCondition Parse(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            string? id = element.GetString()?.Trim();

            if (string.IsNullOrEmpty(id))
            {
                throw new FormatException("列条件里引用的谓词编号不能为空。");
            }

            return new G5ColumnCondition(
                Kind.Ref, null, string.Empty, false, 0, G5ColumnRole.Self,
                G5CellPattern.Any, 0, false, false, id);
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException(
                "列条件必须是对象（或谓词编号字符串），例如 " +
                "{ \"at\": { \"layer\": \"L\", \"role\": \"self\" }, \"value\": \"shape\" }。");
        }

        if (element.TryGetProperty("any", out JsonElement anySection))
        {
            return ParseGroup(Kind.Any, anySection);
        }

        if (element.TryGetProperty("all", out JsonElement allSection))
        {
            return ParseGroup(Kind.All, allSection);
        }

        if (element.TryGetProperty("not", out JsonElement notSection))
        {
            return new G5ColumnCondition(
                Kind.Not,
                new[] { Parse(notSection) },
                string.Empty, false, 0, G5ColumnRole.Self,
                G5CellPattern.Any, 0, false, false);
        }

        if (!element.TryGetProperty("at", out JsonElement atSection) ||
            atSection.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException(
                "列条件缺少 at 对象（例如 { \"layer\": \"L\", \"role\": \"self\" }）。");
        }

        string layerText = G5Json.ReadString(atSection, "layer") ?? "L";

        TryParseLayer(layerText, out bool relative, out int layerValue);

        if (!G5ColumnRoles.TryParseRole(
                G5Json.ReadString(atSection, "role"), out G5ColumnRole role))
        {
            throw new FormatException(
                $"列条件的 at.role \"{G5Json.ReadString(atSection, "role")}\" 不认识" +
                "（应为 self / nearQ0 / farQ0 / opposite）。");
        }

        bool negate = IsTrue(G5Json.ReadString(element, "negate"));

        // stripped：{ "at": {...}, "stripped": true } 或 value = stripped
        string? strippedText = G5Json.ReadString(element, "stripped");
        string token = (G5Json.ReadString(element, "value") ?? string.Empty)
            .Trim().ToLowerInvariant();

        if (IsTrue(strippedText) || token is "stripped" or "已拆" or "被拆")
        {
            return new G5ColumnCondition(
                Kind.Stripped, null, layerText, relative, layerValue, role,
                G5CellPattern.Empty, 0, false, negate);
        }

        string? flagText = G5Json.ReadString(element, "flag");

        if (!string.IsNullOrEmpty(flagText))
        {
            if (!G5SupportFlags.TryParseFlag(flagText, out int flag))
            {
                throw new FormatException(
                    $"列条件的 flag \"{flagText}\" 不认识" +
                    "（应为 left / right / diagLeft / diagRight）。");
            }

            bool flagValue = true;

            string? flagValueText = G5Json.ReadString(element, "value");

            if (!string.IsNullOrEmpty(flagValueText))
            {
                flagValue = ParseBool(flagValueText);
            }

            return new G5ColumnCondition(
                Kind.Flag, null, layerText, relative, layerValue, role,
                G5CellPattern.Empty, flag, flagValue, negate);
        }

        return new G5ColumnCondition(
            Kind.Cell, null, layerText, relative, layerValue, role,
            ParseCellPattern(token), 0, false, negate);
    }

    /// <summary>在当前求值上下文里判定（角色按本行的列换算成绝对象限）。</summary>
    internal bool Holds(G5EvalContext context, G5ColumnRow row)
    {
        switch (_kind)
        {
            case Kind.Any:
                foreach (G5ColumnCondition child in _children)
                {
                    if (child.Holds(context, row))
                    {
                        return true;
                    }
                }

                return false;

            case Kind.All:
                foreach (G5ColumnCondition child in _children)
                {
                    if (!child.Holds(context, row))
                    {
                        return false;
                    }
                }

                return true;

            case Kind.Not:
                return !_children[0].Holds(context, row);

            case Kind.Ref:
                return context.PredicateEvaluator is not null &&
                       context.PredicateEvaluator.Evaluate(_refId, context, out bool refValue, out _) &&
                       refValue;

            default:
                return HoldsLeaf(context, row);
        }
    }

    private bool HoldsLeaf(G5EvalContext context, G5ColumnRow row)
    {
        int layer = _relativeLayer ? row.Rule.Layer + _layerValue : _layerValue;
        int quadrant = row.ConditionQuadrant((int)_role);

        switch (_kind)
        {
            case Kind.Flag:
                int flag = row.SwapFlags ? G5ColumnRoles.FlipFlag(_flag) : _flag;
                bool support = context.Support(layer, quadrant)[flag];

                return support == _flagValue;

            case Kind.Stripped:
                bool stripped = context.IsStripped(layer, quadrant);

                return _negate ? !stripped : stripped;

            default:
                G5CellPattern actual = layer < 0 || layer >= context.Shape.LayerCount
                    ? G5CellPattern.Empty
                    : G5Patterns.FromCell(context.Shape[layer, quadrant].Type);

                bool equal = actual == _value;

                return _negate ? !equal : equal;
        }
    }

    private static G5ColumnCondition ParseGroup(Kind kind, JsonElement section)
    {
        if (section.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException(
                $"列条件的 {kind.ToString().ToLowerInvariant()} 必须是数组。");
        }

        var children = new List<G5ColumnCondition>();

        foreach (JsonElement item in section.EnumerateArray())
        {
            children.Add(Parse(item));
        }

        if (children.Count == 0)
        {
            throw new FormatException(
                $"列条件的 {kind.ToString().ToLowerInvariant()} 不能为空。");
        }

        return new G5ColumnCondition(
            kind, children, string.Empty, false, 0, G5ColumnRole.Self,
            G5CellPattern.Any, 0, false, false);
    }

    /// <summary>解析层写法：<c>L</c> / <c>L-1</c> / <c>L+1</c> / <c>L3</c>（与层表一致）。</summary>
    private static void TryParseLayer(string text, out bool relative, out int value)
    {
        relative = true;
        value = 0;

        string raw = text.Trim();

        if (raw.Length == 0)
        {
            throw new FormatException("列条件的 at.layer 为空。");
        }

        if (raw is "L" or "l")
        {
            return;
        }

        string digits = raw[0] is 'L' or 'l' ? raw[1..].Trim() : raw;

        if (digits.Length == 0)
        {
            throw new FormatException($"列条件的 at.layer \"{raw}\" 缺少层号。");
        }

        if (digits[0] is '+' or '-')
        {
            if (!int.TryParse(digits, NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out value))
            {
                throw new FormatException($"列条件的 at.layer \"{raw}\" 不是整数。");
            }

            return;
        }

        if (!int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            throw new FormatException($"列条件的 at.layer \"{raw}\" 不是整数。");
        }

        relative = false;
    }

    private static G5CellPattern ParseCellPattern(string token)
    {
        return token switch
        {
            "empty" or "空" => G5CellPattern.Empty,
            "pin" or "针" or "顶针" => G5CellPattern.Pin,
            "crystal" or "晶体" => G5CellPattern.Crystal,
            "shape" or "普通" or "普通块" => G5CellPattern.Shape,
            _ => token.Length > 0
                ? G5Patterns.ParseCell(token[0])
                : throw new FormatException("列条件的 value 为空（应为 empty / pin / crystal / shape）。")
        };
    }

    private static bool ParseBool(string text)
    {
        return text.Trim().ToLowerInvariant() is "true" or "1" or "yes" or "是";
    }

    private static bool IsTrue(string? text)
    {
        return !string.IsNullOrWhiteSpace(text) &&
               text.Trim().ToLowerInvariant() is "true" or "1" or "yes" or "是";
    }
}

/// <summary>镜像展开方式（schema 的 <c>mirror</c> 字段）。</summary>
public enum G5ColumnMirror
{
    /// <summary>不展开（一行一列）。</summary>
    None = 0,

    /// <summary>
    /// <c>role-swap</c>：同源多列折叠（<c>columns: ["q1","q3"]</c>）。
    ///
    /// <para>镜像列与字面列是<b>同一个绝对断言</b>：条件里的角色按
    /// <c>self ↔ opposite</c>（<c>nearQ0</c> / <c>farQ0</c> 不动）换名，支撑标记
    /// <b>不翻</b>。因为 q3 的角色映射本身就把 <c>self/opposite</c> 换到了 q1/q3，
    /// 换名之后落到的绝对象限与字面列完全一致。</para>
    /// </summary>
    RoleSwap = 1,

    /// <summary>
    /// <c>flag-swap</c>：跨规则的镜像孪生（<c>self/opposite</c> 不变，支撑标记
    /// left↔right / diagLeft↔diagRight 翻转）。当前表里没有行使用，保留兼容。
    /// </summary>
    FlagSwap = 2
}

/// <summary>折叠后的一条列规则（统计单位：column-stats 一行）。</summary>
public sealed class G5ColumnRule
{
    internal G5ColumnRule(
        string id,
        string source,
        string ruleId,
        int branchIndex,
        int branchCount,
        int baseColumn,
        IReadOnlyList<int> columns,
        G5ColumnMirror mirror,
        int layer,
        string layerKey,
        int order,
        bool continueAfterHit,
        IReadOnlyList<string> typeWindows,
        IReadOnlyList<string> enableBits,
        IReadOnlyList<G5ColumnCondition> conditions,
        string strip,
        string? group,
        string note,
        int[] windowLayers)
    {
        Id = id;
        Source = source;
        RuleId = ruleId;
        BranchIndex = branchIndex;
        BranchCount = branchCount;
        BaseColumn = baseColumn;
        Columns = columns;
        Mirror = mirror;
        Layer = layer;
        LayerKey = layerKey;
        Order = order;
        Continue = continueAfterHit;
        TypeWindows = typeWindows;
        EnableBits = enableBits;
        Conditions = conditions;
        Strip = strip;
        Group = group;
        Note = note;
        WindowLayers = windowLayers;

        int stripSlot = IndexOfLayer(windowLayers, layer);
        StripBit = stripSlot >= 0 && strip[stripSlot] == '1';

        int maskUnion = 0;

        foreach (int column in columns)
        {
            if (StripBit)
            {
                maskUnion |= 1 << column;
            }
        }

        MaskUnion = maskUnion;

        // 给 ChainHit 用的合成规则（日志 / ruleHit 回调只需要 order / group / 动作文本）。
        Synthetic = new G5Rule(
            order,
            null,
            null,
            maskUnion != 0 ? G5Action.Strip(maskUnion) : G5Action.Keep,
            note,
            group,
            continueAfterHit);
    }

    /// <summary>表内唯一 id（<c>q1.L4.10</c> / <c>q13.L4.10</c>）。</summary>
    public string Id { get; }

    /// <summary>来源标注：<c>层#order/列</c>（折叠行是字面列那一条）。</summary>
    public string Source { get; }

    /// <summary>来源层规则：<c>层#order</c>。</summary>
    public string RuleId { get; }

    /// <summary>同源分支序号（1 起）。</summary>
    public int BranchIndex { get; }

    /// <summary>同源分支总数。</summary>
    public int BranchCount { get; }

    /// <summary>字面列（条件按这一列的角色名书写）。</summary>
    public int BaseColumn { get; }

    /// <summary>作用列（1..3 个；折叠行是 <c>[q1, q3]</c>）。</summary>
    public IReadOnlyList<int> Columns { get; }

    /// <summary>镜像展开方式。</summary>
    public G5ColumnMirror Mirror { get; }

    /// <summary>本行管的层（0 起）。</summary>
    public int Layer { get; }

    /// <summary>层键（<c>L4</c> …）。</summary>
    public string LayerKey { get; }

    /// <summary>层内优先级（= 源规则的 order）。</summary>
    public int Order { get; }

    /// <summary>命中后是否继续看后面的组。</summary>
    public bool Continue { get; }

    /// <summary>四个角色的五层类型窗口（顺序 = <see cref="WindowLayers"/>）。</summary>
    public IReadOnlyList<string> TypeWindows { get; }

    /// <summary>四个角色的 enable 位（<c>1</c> / <c>0</c> / <c>*</c>）。</summary>
    public IReadOnlyList<string> EnableBits { get; }

    /// <summary>条件（全部为真才算命中）。</summary>
    public IReadOnlyList<G5ColumnCondition> Conditions { get; }

    /// <summary>本列五格掩码（<c>1....</c>）。</summary>
    public string Strip { get; }

    /// <summary>可读分组（C00 / C01a …）。</summary>
    public string? Group { get; }

    /// <summary>说明。</summary>
    public string? Note { get; }

    /// <summary>五层窗口的层号顺序（默认 <c>L4 … L0</c>）。</summary>
    public int[] WindowLayers { get; }

    /// <summary>本行层上是否置位（strip 在这一层拆本列）。</summary>
    public bool StripBit { get; }

    /// <summary>本行在<b>所有作用列</b>上的象限掩码并集（日志用）。</summary>
    public int MaskUnion { get; }

    /// <summary>给 <see cref="G5Evaluator.ChainHit"/> 用的合成规则。</summary>
    internal G5Rule Synthetic { get; }

    /// <summary>
    /// 条件是否<b>自镜像</b>：把支撑标记整体翻过来（左↔右、对角左↔对角右）后，
    /// 条件集合逐条不变。只有自镜像条件才能用 <see cref="G5ColumnMirror.FlagSwap"/> 展开，
    /// 否则镜像列会检查到另一组格子（见 load 时的自检警告）。
    /// </summary>
    public bool IsSelfMirror
    {
        get
        {
            var forward = new List<string>();
            var flipped = new List<string>();

            foreach (G5ColumnCondition condition in Conditions)
            {
                forward.Add(condition.Signature(flip: false));
                flipped.Add(condition.Signature(flip: true));
            }

            forward.Sort(StringComparer.Ordinal);
            flipped.Sort(StringComparer.Ordinal);

            return forward.SequenceEqual(flipped);
        }
    }

    /// <summary>本行作用的列名文本（<c>q1</c> / <c>q1+q3</c>；column-stats 用）。</summary>
    public string ColumnText => string.Join(
        "+",
        Columns.Select(G5ColumnRoles.ColumnName));

    /// <summary>一条规则的文本摘要。</summary>
    public string Describe()
    {
        var builder = new StringBuilder();

        builder.Append($"{Id} {ColumnText} order={Order}")
            .Append(Continue ? " continue" : string.Empty)
            .Append(" key[")
            .Append(string.Join(",", G5ColumnRoles.Names.Select((role, index) =>
                role + "=" + TypeWindows[index] + "/" + EnableBits[index])))
            .Append("] preds[")
            .Append(Conditions.Count == 0
                ? "-"
                : string.Join("+", Conditions.Select(condition => condition.Text)))
            .Append($"] strip={Strip}");

        return builder.ToString();
    }

    internal static int IndexOfLayer(int[] windowLayers, int layer)
    {
        for (int index = 0; index < windowLayers.Length; index++)
        {
            if (windowLayers[index] == layer)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>
    /// 换一套作用列 / 镜像方式（<see cref="G5ColumnEvalMode.Mirror"/> 用）。
    /// 其它字段（条件、键、strip、order、continue）逐字保留。
    /// </summary>
    internal G5ColumnRule Retarget(IReadOnlyList<int> columns, G5ColumnMirror mirror)
    {
        return new G5ColumnRule(
            Id,
            Source,
            RuleId,
            BranchIndex,
            BranchCount,
            BaseColumn,
            columns,
            mirror,
            Layer,
            LayerKey,
            Order,
            Continue,
            TypeWindows,
            EnableBits,
            Conditions,
            Strip,
            Group,
            Note ?? string.Empty,
            WindowLayers);
    }
}

/// <summary>
/// 折叠规则在<b>某一列</b>上的求值视图：角色 → 绝对象限已固定，key 已展开成检查表。
/// </summary>
public sealed class G5ColumnRow
{
    private readonly int[] _quadrants;

    /// <summary>条件里的角色 → 绝对象限（role-swap 展开时已把 self/opposite 换名）。</summary>
    private readonly int[] _conditionQuadrants;

    private readonly int[] _typeLayers;
    private readonly int[] _typeQuadrants;
    private readonly G5CellPattern[] _typePatterns;

    private readonly int[] _enableQuadrants;
    private readonly bool[] _enableExpected;

    internal G5ColumnRow(G5ColumnRule rule, int column, bool mirror)
    {
        Rule = rule;
        Column = column;

        _quadrants = new int[G5ColumnRoles.Names.Length];

        for (int role = 0; role < _quadrants.Length; role++)
        {
            _quadrants[role] = G5ColumnRoles.Quadrant(column, (G5ColumnRole)role);
        }

        /*
         * 两种镜像展开（只在「列 != 字面列」时生效）：
         *   role-swap：角色 self↔opposite、nearQ0/farQ0 不动、flag 不翻
         *              ⇒ 与字面列是<b>同一条绝对断言</b>（同源多列折叠用）；
         *   flag-swap：角色不动、支撑标记 left↔right / diagLeft↔diagRight 翻转
         *              ⇒ 等价于「把图形镜像后用同一套规则求值」（跨规则镜像孪生 / 镜像后端用）。
         * 键（key.types / key.enable）与条件走同一套映射：机械转换里同源各列的键
         * 是同一个四象限约束的不同角色写法，只有换名之后才落到同一组格子。
         */
        SwapRoles = mirror && rule.Mirror == G5ColumnMirror.RoleSwap;
        SwapFlags = mirror && rule.Mirror == G5ColumnMirror.FlagSwap;

        _conditionQuadrants = new int[G5ColumnRoles.Names.Length];

        for (int role = 0; role < _conditionQuadrants.Length; role++)
        {
            _conditionQuadrants[role] = SwapRoles
                ? _quadrants[(int)SwapRole((G5ColumnRole)role)]
                : _quadrants[role];
        }

        var typeLayers = new List<int>();
        var typeQuadrants = new List<int>();
        var typePatterns = new List<G5CellPattern>();

        for (int role = 0; role < _quadrants.Length; role++)
        {
            string window = rule.TypeWindows[role];

            for (int slot = 0; slot < window.Length; slot++)
            {
                G5CellPattern pattern = G5Patterns.ParseCell(window[slot]);

                if (pattern == G5CellPattern.Any)
                {
                    continue;
                }

                typeLayers.Add(rule.WindowLayers[slot]);
                typeQuadrants.Add(_conditionQuadrants[role]);
                typePatterns.Add(pattern);
            }
        }

        _typeLayers = typeLayers.ToArray();
        _typeQuadrants = typeQuadrants.ToArray();
        _typePatterns = typePatterns.ToArray();

        var enableQuadrants = new List<int>();
        var enableExpected = new List<bool>();

        for (int role = 0; role < _quadrants.Length; role++)
        {
            string bits = rule.EnableBits[role];

            if (bits.Length == 0 || bits[0] == '*')
            {
                continue;
            }

            enableQuadrants.Add(_conditionQuadrants[role]);
            enableExpected.Add(bits[0] == '1');
        }

        _enableQuadrants = enableQuadrants.ToArray();
        _enableExpected = enableExpected.ToArray();
    }

    /// <summary>所属折叠规则。</summary>
    public G5ColumnRule Rule { get; }

    /// <summary>本视图的列（0..3；列表里只会是 q1/q2/q3）。</summary>
    public int Column { get; }

    /// <summary>镜像列是否翻转支撑标记（只有 <see cref="G5ColumnMirror.FlagSwap"/> 会）。</summary>
    public bool SwapFlags { get; }

    /// <summary>镜像列是否换角色名（<see cref="G5ColumnMirror.RoleSwap"/>）。</summary>
    public bool SwapRoles { get; }

    /// <summary>本视图在本层链里的位置（1 起，按 (order, 列) 排）。</summary>
    public int Position { get; internal set; }

    /// <summary>本视图在本层掩码上的贡献（0 或 <c>1 &lt;&lt; 列</c>）。</summary>
    public int MaskContribution => Rule.StripBit ? 1 << Column : 0;

    /// <summary>角色 → 绝对象限（键 / enable 用；role-swap 展开时已换名）。</summary>
    public int Quadrant(int role)
    {
        return _conditionQuadrants[role];
    }

    /// <summary>条件里的角色 → 绝对象限（与键同一套映射）。</summary>
    public int ConditionQuadrant(int role)
    {
        return _conditionQuadrants[role];
    }

    /// <summary>role-swap 的角色换名：self ↔ opposite，nearQ0 / farQ0 不动。</summary>
    private static G5ColumnRole SwapRole(G5ColumnRole role)
    {
        return role switch
        {
            G5ColumnRole.Self => G5ColumnRole.Opposite,
            G5ColumnRole.Opposite => G5ColumnRole.Self,
            _ => role
        };
    }

    /// <summary>只查键（key.types 五层窗口 + enable 位）；column-stats 的「前缀」口径要用它。</summary>
    public bool KeyMatches(G5EvalContext context)
    {
        ShapeDocument shape = context.Shape;

        for (int index = 0; index < _typePatterns.Length; index++)
        {
            int layer = _typeLayers[index];

            G5CellPattern actual = layer < 0 || layer >= shape.LayerCount
                ? G5CellPattern.Empty
                : G5Patterns.FromCell(shape[layer, _typeQuadrants[index]].Type);

            if (actual != _typePatterns[index])
            {
                return false;
            }
        }

        for (int index = 0; index < _enableExpected.Length; index++)
        {
            int quadrant = _enableQuadrants[index];
            bool value = quadrant < context.Enable.Length && context.Enable[quadrant];

            if (value != _enableExpected[index])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>键 + 条件全部成立（短路求值；正常求解路径用）。</summary>
    public bool Matches(G5EvalContext context)
    {
        if (!KeyMatches(context))
        {
            return false;
        }

        foreach (G5ColumnCondition condition in Rule.Conditions)
        {
            if (!condition.Holds(context, this))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 带插桩的判定：把每个顶层条件都求出来（不短路），供 column-stats 的
    /// <c>would_change</c> 复用（口径与 <c>--prefix-redundancy</c> 完全一致）。
    /// </summary>
    internal bool MatchesInstrumented(
        G5EvalContext context,
        G5ColumnStats? stats,
        bool prefixReached)
    {
        if (!KeyMatches(context))
        {
            return false;
        }

        int count = Rule.Conditions.Count;

        if (count == 0)
        {
            return true;
        }

        Span<bool> values = count <= 16 ? stackalloc bool[count] : new bool[count];

        bool all = true;

        for (int index = 0; index < count; index++)
        {
            values[index] = Rule.Conditions[index].Holds(context, this);
            all &= values[index];
        }

        // 口径：本规则的前缀没有命中（能走到这里）、键成立、非 continue、其它条件全成立、
        // 该条件为假 ⇒ 删掉它这条规则就会命中（与 G5RuleStats.RecordPrefixWouldChange 一致）。
        if (stats is not null && prefixReached && !Rule.Continue)
        {
            stats.RecordWouldChange(Rule.Id, values);
        }

        return all;
    }
}

/// <summary>同一个 order 的列规则组（同源分支：同生共死）。</summary>
public sealed class G5ColumnGroup
{
    internal G5ColumnGroup(int order, bool continueAfterHit, IReadOnlyList<G5ColumnRow> rows)
    {
        Order = order;
        Continue = continueAfterHit;
        Rows = rows;
    }

    /// <summary>层内优先级。</summary>
    public int Order { get; }

    /// <summary>命中后是否继续。</summary>
    public bool Continue { get; }

    /// <summary>组内的行（按列排序）。</summary>
    public IReadOnlyList<G5ColumnRow> Rows { get; }
}

/// <summary>一层的列规则链（按 order 升序的组）。</summary>
public sealed class G5ColumnLayerPlan
{
    internal G5ColumnLayerPlan(int layer, string layerKey, IReadOnlyList<G5ColumnGroup> groups)
    {
        Layer = layer;
        LayerKey = layerKey;
        Groups = groups;
    }

    /// <summary>层号。</summary>
    public int Layer { get; }

    /// <summary>层键。</summary>
    public string LayerKey { get; }

    /// <summary>按 order 升序的组。</summary>
    public IReadOnlyList<G5ColumnGroup> Groups { get; }

    /// <summary>规则行数合计。</summary>
    public int RowCount => Groups.Sum(group => group.Rows.Count);
}

/// <summary>
/// 列条件表的求值统计（<c>--column-stats</c>）：每条折叠规则的
/// 被求值 / 命中 / 被覆盖，以及每个顶层条件的 <c>would_change</c>。
///
/// <para><b>线程</b>：不是线程安全的；批量探针给每个工作线程一个实例，跑完由主线程合并。</para>
/// </summary>
public sealed class G5ColumnStats
{
    /// <summary>每条规则的计数数组：[evaluated, hit, covered, 谓词 0…n−1 的 would_change]。</summary>
    private readonly Dictionary<string, long[]> _counters = new(StringComparer.Ordinal);

    /// <summary>按表预分配（规则 id 唯一）。</summary>
    public void Ensure(G5ColumnTableSet table)
    {
        foreach (G5ColumnRule rule in table.Rules)
        {
            GetOrAdd(rule.Id, rule.Conditions.Count);
        }
    }

    /// <summary>记一次求值。</summary>
    public void Record(string ruleId, bool hit, bool covered)
    {
        long[] counters = GetOrAdd(ruleId, 0);

        counters[0]++;

        if (hit)
        {
            counters[1]++;
        }

        if (covered)
        {
            counters[2]++;
        }
    }

    /// <summary>记一条规则的前缀冗余（口径同 <see cref="G5RuleStats.RecordPrefixWouldChange"/>）。</summary>
    public void RecordWouldChange(string ruleId, ReadOnlySpan<bool> values)
    {
        if (values.IsEmpty)
        {
            return;
        }

        long[] counters = GetOrAdd(ruleId, values.Length);

        for (int index = 0; index < values.Length; index++)
        {
            if (values[index])
            {
                continue;
            }

            bool othersHold = true;

            for (int other = 0; other < values.Length && othersHold; other++)
            {
                if (other != index)
                {
                    othersHold = values[other];
                }
            }

            if (othersHold && 3 + index < counters.Length)
            {
                counters[3 + index]++;
            }
        }
    }

    /// <summary>被求值次数。</summary>
    public long Evaluated(string ruleId) => Read(ruleId, 0);

    /// <summary>命中次数。</summary>
    public long Hit(string ruleId) => Read(ruleId, 1);

    /// <summary>命中但对本层掩码没有增量（continue 并集已含）的次数。</summary>
    public long Covered(string ruleId) => Read(ruleId, 2);

    /// <summary>第 <paramref name="index"/> 个顶层条件的 would_change。</summary>
    public long WouldChange(string ruleId, int index) => Read(ruleId, 3 + index);

    /// <summary>合并另一个统计实例（同一规则的计数相加）。</summary>
    public void MergeFrom(G5ColumnStats other)
    {
        foreach (KeyValuePair<string, long[]> pair in other._counters)
        {
            long[] target = GetOrAdd(pair.Key, pair.Value.Length - 3);

            if (target.Length < pair.Value.Length)
            {
                Array.Resize(ref target, pair.Value.Length);
                _counters[pair.Key] = target;
            }

            for (int index = 0; index < pair.Value.Length; index++)
            {
                target[index] += pair.Value[index];
            }
        }
    }

    private long Read(string ruleId, int index)
    {
        if (!_counters.TryGetValue(ruleId, out long[]? counters) ||
            index < 0 || index >= counters.Length)
        {
            return 0;
        }

        return counters[index];
    }

    private long[] GetOrAdd(string ruleId, int predicateCount)
    {
        if (_counters.TryGetValue(ruleId, out long[]? counters))
        {
            if (predicateCount > 0 && counters.Length < 3 + predicateCount)
            {
                Array.Resize(ref counters, 3 + predicateCount);
                _counters[ruleId] = counters;
            }

            return counters;
        }

        counters = new long[3 + Math.Max(0, predicateCount)];
        _counters[ruleId] = counters;

        return counters;
    }
}

/// <summary>列条件表的求值后端（<c>--column-eval</c>）。</summary>
public enum G5ColumnEvalMode
{
    /// <summary>
    /// <c>direct</c>：q3 直接查表里 q3 的行（同源多列折叠用 role-swap）。
    /// 与层表一一对应，默认值。
    /// </summary>
    Direct = 0,

    /// <summary>
    /// <c>mirror</c>：只保留 q1（+q2）的行；q3 由「镜像图形 + 同一套 q1 规则」得到
    /// （展开成 flag-swap：角色名不变、支撑标记 left↔right / diagLeft↔diagRight 翻转、
    /// 角色映射用 q3 自己的那张表）。
    ///
    /// <para><b>风险</b>：层表在层内按 order 交错、非 continue 首命中即停。q1 规则与它的
    /// q3 孪生 order 不同，镜像后端会让 q3 的判定落在 q1 的 order 上，
    /// 因此未必与层表逐层掩码一致——这正是要用数据验证的地方。</para>
    /// </summary>
    Mirror = 1
}

/// <summary>
/// 整张列条件表（q2 + q13 两张子表合并成「一层的链」）。
///
/// <para>求值顺序（docs/g5-column-table-schema.md 第 5、6 节）：</para>
/// <list type="number">
/// <item>按 order 升序看组；同 order 的行是<b>同源分支</b>，必须同生共死；</item>
/// <item>组内全部行命中 ⇒ 命中：每行把 strip 在<b>本层</b>的那一格并进本列掩码，
///   并把这组的所有列一起并入；</item>
/// <item>组的 <c>continue</c> 为假 ⇒ 立即结束本层扫描；为真 ⇒ 继续看后面的组；</item>
/// <item>没命中 ⇒ 轮到下一个组（前缀语义由此自动成立）。</item>
/// </list>
/// </summary>
public sealed class G5ColumnTableSet
{
    /// <summary>schema 标识前缀。</summary>
    public const string SchemaPrefix = "g5-column-table";

    private readonly Dictionary<int, G5ColumnLayerPlan> _layers;
    private readonly G5ColumnRule[] _rules;

    private G5ColumnTableSet(
        string name,
        string source,
        string schema,
        G5ColumnEvalMode mode,
        IReadOnlyList<G5ColumnRule> rules,
        Dictionary<int, G5ColumnLayerPlan> layers,
        IReadOnlyList<string> warnings)
    {
        Name = name;
        Source = source;
        Schema = schema;
        Mode = mode;
        _rules = rules.ToArray();
        _layers = layers;
        Warnings = warnings;
    }

    /// <summary>表名。</summary>
    public string Name { get; }

    /// <summary>求值后端（direct / mirror）。</summary>
    public G5ColumnEvalMode Mode { get; }

    /// <summary>来源（<c>source</c> 字段）。</summary>
    public string Source { get; }

    /// <summary>schema 标识。</summary>
    public string Schema { get; }

    /// <summary>折叠后的全部规则（按 层顶→底、order、列 排序）。</summary>
    public IReadOnlyList<G5ColumnRule> Rules => _rules;

    /// <summary>载入 / 结构自检的警告（写进 run.log）。</summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>按层取链（没有就是空链）。</summary>
    public G5ColumnLayerPlan? LayerPlan(int layer)
    {
        return _layers.TryGetValue(layer, out G5ColumnLayerPlan? plan) ? plan : null;
    }

    /// <summary>所有层的链（层号降序）。</summary>
    public IEnumerable<G5ColumnLayerPlan> LayerPlans =>
        _layers.Values.OrderByDescending(plan => plan.Layer);

    /// <summary>规则行数合计。</summary>
    public int RowCount => _layers.Values.Sum(plan => plan.RowCount);

    /// <summary>JSON 文本是不是列条件表（有 <c>tables</c> 或 schema 前缀）。</summary>
    public static bool LooksLikeColumnTable(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json, JsonOptions());

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            JsonElement root = document.RootElement;

            if (root.TryGetProperty("schema", out JsonElement schema) &&
                schema.ValueKind == JsonValueKind.String &&
                (schema.GetString() ?? string.Empty).StartsWith(SchemaPrefix, StringComparison.Ordinal))
            {
                return true;
            }

            return root.TryGetProperty("tables", out JsonElement tables) &&
                   tables.ValueKind == JsonValueKind.Object &&
                   !root.TryGetProperty("iteration", out _) &&
                   !root.TryGetProperty("iterations", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>从文件读列条件表（<see cref="G5ColumnEvalMode.Direct"/>）。</summary>
    public static G5ColumnTableSet Load(string path)
    {
        return Load(path, G5ColumnEvalMode.Direct);
    }

    /// <summary>从文件读列条件表。</summary>
    public static G5ColumnTableSet Load(string path, G5ColumnEvalMode mode)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"找不到列条件表：{path}", path);
        }

        return Parse(File.ReadAllText(path, Encoding.UTF8), mode);
    }

    /// <summary>从 JSON 文本解析列条件表（<see cref="G5ColumnEvalMode.Direct"/>）。</summary>
    public static G5ColumnTableSet Parse(string json)
    {
        return Parse(json, G5ColumnEvalMode.Direct);
    }

    /// <summary>
    /// 从 JSON 文本解析列条件表（同时做结构自检）。
    ///
    /// <para><see cref="G5ColumnEvalMode.Mirror"/> 会把表<b>重定向</b>成「只存 q1（+q2）」：
    /// q3 的行整条丢弃，q1 的行展开成 q1 + q3 两列（flag-swap）。
    /// 这样同一个文件在两种后端下都能跑，便于直接对照。</para>
    /// </summary>
    public static G5ColumnTableSet Parse(string json, G5ColumnEvalMode mode)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("列条件表为空。");
        }

        using JsonDocument document = JsonDocument.Parse(json, JsonOptions());

        JsonElement root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("列条件表根节点必须是对象。");
        }

        string schema = G5Json.ReadString(root, "schema") ?? string.Empty;
        string name = G5Json.ReadString(root, "name") ?? "未命名列条件表";
        string source = G5Json.ReadString(root, "source") ?? string.Empty;

        int[] windowLayers = ParseWindowOrder(root);

        if (!root.TryGetProperty("tables", out JsonElement tables) ||
            tables.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("列条件表缺少 tables 对象（应有 q2 / q13 两张表）。");
        }

        var rules = new List<G5ColumnRule>();
        var warnings = new List<string>();

        foreach (JsonProperty tableProperty in tables.EnumerateObject())
        {
            JsonElement table = tableProperty.Value;

            var tableColumns = new List<int>();

            if (table.TryGetProperty("columns", out JsonElement columnSection) &&
                columnSection.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in columnSection.EnumerateArray())
                {
                    if (!G5ColumnRoles.TryParseColumn(item.GetString(), out int column))
                    {
                        throw new FormatException(
                            $"表 {tableProperty.Name} 的 columns 里有认不出的列 \"{item}\"。");
                    }

                    tableColumns.Add(column);
                }
            }

            if (!table.TryGetProperty("rules", out JsonElement ruleSection) ||
                ruleSection.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (JsonElement item in ruleSection.EnumerateArray())
            {
                G5ColumnRule rule = ParseRule(
                    item,
                    tableProperty.Name,
                    tableColumns,
                    windowLayers,
                    warnings);

                rules.Add(rule);
            }
        }

        // 稳定排序：层（顶→底）、order、字面列；不改任何语义。
        rules.Sort((left, right) =>
        {
            int compare = right.Layer.CompareTo(left.Layer);

            if (compare != 0)
            {
                return compare;
            }

            compare = left.Order.CompareTo(right.Order);

            return compare != 0 ? compare : left.BaseColumn.CompareTo(right.BaseColumn);
        });

        /*
         * mirror 后端：只留 q1（+q2），q3 由镜像展开生成。
         *   · q3 行整条丢弃（它的信息由 q1 行镜像得到）；
         *   · q1 行重定向成 [q1, q3] + flag-swap（角色名不变、支撑标记翻转）；
         *   · q2 行原样。
         * 这样同一个 JSON 在 direct / mirror 两个后端下都能跑，便于直接对照。
         */
        if (mode == G5ColumnEvalMode.Mirror)
        {
            var retargeted = new List<G5ColumnRule>(rules.Count);

            foreach (G5ColumnRule rule in rules)
            {
                if (rule.BaseColumn == 3)
                {
                    continue;
                }

                retargeted.Add(rule.BaseColumn == 1
                    ? rule.Retarget(new[] { 1, 3 }, G5ColumnMirror.FlagSwap)
                    : rule);
            }

            rules = retargeted;
        }

        // 每层展开成「按 (order, 列) 排的行」，再按 order 分组。
        var layers = new Dictionary<int, G5ColumnLayerPlan>();
        var rowsByLayer = new Dictionary<int, List<G5ColumnRow>>();

        foreach (G5ColumnRule rule in rules)
        {
            foreach (int column in rule.Columns)
            {
                bool mirror = column != rule.BaseColumn && rule.Mirror != G5ColumnMirror.None;
                var row = new G5ColumnRow(rule, column, mirror);

                if (!rowsByLayer.TryGetValue(rule.Layer, out List<G5ColumnRow>? list))
                {
                    list = new List<G5ColumnRow>();
                    rowsByLayer[rule.Layer] = list;
                }

                list.Add(row);
            }

            if (rule.Mirror == G5ColumnMirror.FlagSwap && mode == G5ColumnEvalMode.Direct &&
                !rule.IsSelfMirror)
            {
                warnings.Add(
                    $"折叠行 {rule.Id} 用 mirror=flag-swap，但条件不是自镜像" +
                    "（翻 left↔right / diagLeft↔diagRight 后会变）⇒ 镜像列可能与展开表不一致。");
            }
        }

        foreach (KeyValuePair<int, List<G5ColumnRow>> pair in rowsByLayer)
        {
            List<G5ColumnRow> rows = pair.Value;

            rows.Sort((left, right) =>
            {
                int compare = left.Rule.Order.CompareTo(right.Rule.Order);

                return compare != 0 ? compare : left.Column.CompareTo(right.Column);
            });

            var groups = new List<G5ColumnGroup>();

            foreach (G5ColumnRow row in rows)
            {
                if (groups.Count > 0 && groups[^1].Order == row.Rule.Order)
                {
                    var members = new List<G5ColumnRow>(groups[^1].Rows) { row };

                    if (groups[^1].Continue != row.Rule.Continue)
                    {
                        throw new FormatException(
                            $"{row.Rule.LayerKey} order={row.Rule.Order} 组里的 continue 不一致" +
                            "（同源分支必须同生共死）。");
                    }

                    if (!string.Equals(
                            groups[^1].Rows[0].Rule.RuleId,
                            row.Rule.RuleId,
                            StringComparison.Ordinal))
                    {
                        throw new FormatException(
                            $"{row.Rule.LayerKey} order={row.Rule.Order} 组里出现了两条不同的源规则" +
                            $"（{groups[^1].Rows[0].Rule.RuleId} / {row.Rule.RuleId}）；" +
                            "同一 order 的行必须来自同一条源规则。");
                    }

                    groups[^1] = new G5ColumnGroup(
                        row.Rule.Order,
                        row.Rule.Continue,
                        members);
                }
                else
                {
                    groups.Add(new G5ColumnGroup(
                        row.Rule.Order,
                        row.Rule.Continue,
                        new[] { row }));
                }
            }

            for (int index = 0; index < rows.Count; index++)
            {
                rows[index].Position = index + 1;
            }

            layers[pair.Key] = new G5ColumnLayerPlan(
                pair.Key,
                G5Evaluator.LayerKey(pair.Key),
                groups);
        }

        return new G5ColumnTableSet(name, source, schema, mode, rules, layers, warnings);
    }

    /// <summary>表规模的一行文本（run.log 用）。</summary>
    public string DescribeScale()
    {
        var builder = new StringBuilder();

        builder.Append($"列条件表 {Name}：折叠规则 {_rules.Length} 条，展开行 {RowCount} 行；");

        foreach (G5ColumnLayerPlan plan in LayerPlans)
        {
            builder.Append(' ').Append(plan.LayerKey).Append(':')
                .Append(plan.RowCount).Append('行');
        }

        return builder.ToString();
    }

    /// <summary>
    /// 求值<b>一层</b>的列规则链，返回与层表 <see cref="G5Evaluator.ChainHit"/> 等价的结果
    /// （动作 / 命中列表 / 咨询条数），供 driver 复用。
    /// </summary>
    internal G5Evaluator.ChainHit Evaluate(
        int layer,
        G5EvalContext context,
        G5ColumnStats? stats = null)
    {
        G5ColumnLayerPlan? plan = LayerPlan(layer);

        if (plan is null || plan.Groups.Count == 0)
        {
            return G5Evaluator.ChainHit.Default(G5Action.Keep);
        }

        int mask = 0;
        int consulted = 0;
        var hits = new List<(int Position, G5Rule Rule)>();

        foreach (G5ColumnGroup group in plan.Groups)
        {
            consulted += group.Rows.Count;

            G5ColumnRule rule = group.Rows[0].Rule;
            G5ColumnRow baseRow = FindBaseRow(group, rule);
            bool groupHit = true;

            for (int index = 0; index < group.Rows.Count; index++)
            {
                G5ColumnRow row = group.Rows[index];

                /*
                 * 同生共死：组内每一行都要成立，整组才生效。
                 * 统计只按「折叠后的一条规则」记一次：插桩路径只走字面列那一行
                 * （role-swap 展开后各列的条件真值相同），would_change 不会被列数翻倍。
                 */
                bool hit = stats is not null && ReferenceEquals(row, baseRow)
                    ? row.MatchesInstrumented(context, stats, prefixReached: true)
                    : row.Matches(context);

                if (!hit)
                {
                    groupHit = false;
                }
            }

            if (!groupHit)
            {
                stats?.Record(rule.Id, hit: false, covered: false);

                continue;
            }

            int before = mask;

            foreach (G5ColumnRow row in group.Rows)
            {
                mask |= row.MaskContribution;

                hits.Add((row.Position, row.Rule.Synthetic));
            }

            if (stats is not null)
            {
                int union = 0;

                foreach (G5ColumnRow row in group.Rows)
                {
                    union |= row.MaskContribution;
                }

                // 掩码位已被前面的 continue 组并满 ⇒ 命中但没有增量（口径同 rules-hit.tsv：
                // 只有 continue 规则可能被算成 covered，非 continue 命中会终止扫描）。
                bool covered = group.Continue && union != 0 && (union & ~before) == 0;

                stats.Record(rule.Id, hit: true, covered: covered);
            }

            if (!group.Continue)
            {
                break;
            }
        }

        G5Action action = mask != 0 ? G5Action.Strip(mask) : G5Action.Keep;

        return new G5Evaluator.ChainHit(hits, action, consulted, isReject: false);
    }

    /// <summary>
    /// 求值一层的<b>掩码</b>（4 位；bit q = 象限 q）。测试 / 诊断用，
    /// 与 <see cref="G5Evaluator.EvaluateLayerTable"/> 的掩码口径一致。
    /// </summary>
    public int EvaluateMask(int layer, G5EvalContext context)
    {
        G5Action action = Evaluate(layer, context).Action;

        return action.Kind == G5ActionKind.Strip ? action.Mask : 0;
    }

    /// <summary>组内「字面列」那一行（统计只按它插桩）。</summary>
    private static G5ColumnRow FindBaseRow(G5ColumnGroup group, G5ColumnRule rule)
    {
        foreach (G5ColumnRow row in group.Rows)
        {
            if (row.Column == rule.BaseColumn)
            {
                return row;
            }
        }

        return group.Rows[0];
    }

    private static G5ColumnRule ParseRule(
        JsonElement element,
        string tableName,
        IReadOnlyList<int> tableColumns,
        int[] windowLayers,
        List<string> warnings)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException($"列条件表的 {tableName}.rules 里只能出现对象。");
        }

        string id = G5Json.ReadString(element, "id") ?? string.Empty;

        if (id.Length == 0)
        {
            throw new FormatException($"列条件表的 {tableName} 里有一条规则缺少 id。");
        }

        string layerKey = G5Json.ReadString(element, "layer") ?? string.Empty;

        if (!TryParseLayerKey(layerKey, out int layer))
        {
            throw new FormatException($"规则 {id} 的 layer \"{layerKey}\" 不像 L4 / L0。");
        }

        int order = 1;

        if (element.TryGetProperty("order", out JsonElement orderSection) &&
            orderSection.ValueKind == JsonValueKind.Number)
        {
            order = orderSection.GetInt32();
        }

        bool continueAfterHit = IsTrue(G5Json.ReadString(element, "continue"));

        // 列：新写法 columns（1..n）+ column（字面列），旧写法只有 column。
        var columns = new List<int>();

        if (element.TryGetProperty("columns", out JsonElement columnSection) &&
            columnSection.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in columnSection.EnumerateArray())
            {
                if (!G5ColumnRoles.TryParseColumn(item.GetString(), out int column))
                {
                    throw new FormatException($"规则 {id} 的 columns 里有认不出的列 \"{item}\"。");
                }

                columns.Add(column);
            }
        }

        int baseColumn;

        if (!G5ColumnRoles.TryParseColumn(
                G5Json.ReadString(element, "column"), out baseColumn))
        {
            if (columns.Count == 0)
            {
                throw new FormatException(
                    $"规则 {id} 缺少 column / columns（应为 q1 / q2 / q3）。");
            }

            baseColumn = columns[0];
        }

        if (columns.Count == 0)
        {
            columns.Add(baseColumn);
        }

        if (!columns.Contains(baseColumn))
        {
            throw new FormatException(
                $"规则 {id} 的 column {G5ColumnRoles.ColumnName(baseColumn)} " +
                "不在 columns 里。");
        }

        if (tableColumns.Count > 0)
        {
            foreach (int column in columns)
            {
                if (!tableColumns.Contains(column))
                {
                    throw new FormatException(
                        $"规则 {id} 的列 {G5ColumnRoles.ColumnName(column)} " +
                        $"不在表 {tableName} 的 columns 里。");
                }
            }
        }

        G5ColumnMirror mirror = G5ColumnMirror.None;

        string? mirrorText = G5Json.ReadString(element, "mirror");

        if (!string.IsNullOrWhiteSpace(mirrorText))
        {
            mirror = mirrorText.Trim().ToLowerInvariant() switch
            {
                "role-swap" or "roleswap" or "same" or "identity" => G5ColumnMirror.RoleSwap,
                "flag-swap" or "flagswap" => G5ColumnMirror.FlagSwap,
                "none" or "null" => G5ColumnMirror.None,
                _ => throw new FormatException(
                    $"规则 {id} 的 mirror \"{mirrorText}\" 不认识（应为 role-swap / flag-swap）。")
            };
        }

        // 镜像展开只对「一行多列」有意义。
        if (mirror != G5ColumnMirror.None && columns.Count < 2)
        {
            mirror = G5ColumnMirror.None;
        }

        string strip = G5Json.ReadString(element, "strip") ?? string.Empty;

        if (strip.Length != windowLayers.Length)
        {
            throw new FormatException(
                $"规则 {id} 的 strip \"{strip}\" 不是 {windowLayers.Length} 位" +
                "（L4 L3 L2 L1 L0）。");
        }

        if (G5ColumnRule.IndexOfLayer(windowLayers, layer) < 0)
        {
            throw new FormatException(
                $"规则 {id} 的 layer {layerKey} 不在 typeWindowOrder 里。");
        }

        var typeWindows = new string[G5ColumnRoles.Names.Length];
        var enableBits = new string[G5ColumnRoles.Names.Length];

        if (!element.TryGetProperty("key", out JsonElement keySection) ||
            keySection.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException($"规则 {id} 缺少 key 对象。");
        }

        if (!keySection.TryGetProperty("types", out JsonElement typesSection) ||
            typesSection.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException($"规则 {id} 的 key 缺少 types 对象（四个角色各一个窗口）。");
        }

        JsonElement enableSection = default;

        bool hasEnable = keySection.TryGetProperty("enable", out enableSection) &&
                         enableSection.ValueKind == JsonValueKind.Object;

        for (int role = 0; role < typeWindows.Length; role++)
        {
            string roleName = G5ColumnRoles.Names[role];
            string window = G5Json.ReadString(typesSection, roleName) ?? string.Empty;

            // 缺省 / 空串 = 全任意（与层表的「缺省字段 = 任意」一致）。
            if (window.Length == 0)
            {
                window = new string('*', windowLayers.Length);
            }

            if (window.Length != windowLayers.Length)
            {
                throw new FormatException(
                    $"规则 {id} 的 key.types.{roleName} \"{window}\" 不是 " +
                    $"{windowLayers.Length} 位。");
            }

            typeWindows[role] = window;

            string bits = hasEnable ? G5Json.ReadString(enableSection, roleName) ?? "*" : "*";

            if (bits.Length == 0)
            {
                bits = "*";
            }

            enableBits[role] = bits[..1];
        }

        var conditions = new List<G5ColumnCondition>();

        if (element.TryGetProperty("conditions", out JsonElement conditionSection) &&
            conditionSection.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in conditionSection.EnumerateArray())
            {
                conditions.Add(G5ColumnCondition.Parse(item));
            }
        }

        int branchIndex = 1;
        int branchCount = columns.Count;

        if (element.TryGetProperty("branch", out JsonElement branchSection) &&
            branchSection.ValueKind == JsonValueKind.Object)
        {
            if (branchSection.TryGetProperty("index", out JsonElement indexSection) &&
                indexSection.ValueKind == JsonValueKind.Number)
            {
                branchIndex = indexSection.GetInt32();
            }

            if (branchSection.TryGetProperty("count", out JsonElement countSection) &&
                countSection.ValueKind == JsonValueKind.Number)
            {
                branchCount = countSection.GetInt32();
            }
        }

        if (branchCount != columns.Count)
        {
            warnings.Add(
                $"规则 {id} 的 branch.count={branchCount} 与 columns 数 {columns.Count} 不一致" +
                "（机械转换里两者应相等）。");
        }

        int stripSlot = G5ColumnRule.IndexOfLayer(windowLayers, layer);

        for (int slot = 0; slot < strip.Length; slot++)
        {
            if (strip[slot] == '1' && slot != stripSlot)
            {
                warnings.Add(
                    $"规则 {id} 的 strip \"{strip}\" 在非本行层（{layerKey}）上置位；" +
                    "本层掩码只会用到本行层那一格。");
            }
        }

        return new G5ColumnRule(
            id,
            G5Json.ReadString(element, "source") ?? string.Empty,
            G5Json.ReadString(element, "ruleId") ?? string.Empty,
            branchIndex,
            branchCount,
            baseColumn,
            columns,
            mirror,
            layer,
            layerKey,
            order,
            continueAfterHit,
            typeWindows,
            enableBits,
            conditions,
            strip,
            G5Json.ReadString(element, "group"),
            G5Json.ReadString(element, "note") ?? string.Empty,
            windowLayers);
    }

    private static int[] ParseWindowOrder(JsonElement root)
    {
        var layers = new List<int>();

        if (root.TryGetProperty("typeWindowOrder", out JsonElement section) &&
            section.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in section.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String ||
                    !TryParseLayerKey(item.GetString() ?? string.Empty, out int layer))
                {
                    throw new FormatException(
                        "typeWindowOrder 里只能出现 L4 / L3 / L2 / L1 / L0。");
                }

                layers.Add(layer);
            }
        }

        if (layers.Count == 0)
        {
            layers.AddRange(new[] { 4, 3, 2, 1, 0 });
        }

        return layers.ToArray();
    }

    private static bool TryParseLayerKey(string text, out int layer)
    {
        layer = -1;

        if (text.Length < 2 || text[0] is not ('L' or 'l'))
        {
            return false;
        }

        if (!int.TryParse(text[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out layer))
        {
            return false;
        }

        return layer is >= 0 and < 5;
    }

    private static bool IsTrue(string? text)
    {
        return !string.IsNullOrWhiteSpace(text) &&
               text.Trim().ToLowerInvariant() is "true" or "1" or "yes" or "是";
    }

    private static JsonDocumentOptions JsonOptions()
    {
        return new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        };
    }
}
