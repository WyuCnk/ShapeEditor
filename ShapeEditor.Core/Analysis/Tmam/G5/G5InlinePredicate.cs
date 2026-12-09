using System.Globalization;
using System.Text.Json;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>
/// I2 规则里的内联谓词条件：<c>at</c> + <c>value</c>（可 <c>negate</c>），
/// 或者 <c>any</c> / <c>all</c> / <c>not</c> 组（可嵌套）。
///
/// <para><c>at</c> 支持绝对层 <c>L4:q0</c>，也支持相对层 <c>L</c> / <c>L-1</c> / <c>L+1</c>。
/// 越界层按空处理（与谓词库的 cellType 口径一致）。</para>
///
/// <para><c>value</c>：<c>empty</c> / <c>shape</c> / <c>pin</c> / <c>crystal</c> /
/// <c>fillable</c>；fillable 复用 <see cref="G5CrystalFill.CanFill"/>。</para>
/// </summary>
public sealed class G5InlinePredicate
{
    private enum Kind
    {
        Cell,
        Any,
        All,
        Not,
        Ref
    }

    private readonly Kind _kind;
    private readonly IReadOnlyList<G5InlinePredicate> _children;
    private readonly string _at;
    private readonly G5CellPattern _value;
    private readonly bool _negate;
    private readonly bool _fillable;
    private readonly bool _stripped;
    private readonly string _refId;

    private G5InlinePredicate(
        Kind kind,
        IReadOnlyList<G5InlinePredicate>? children,
        string at,
        G5CellPattern value,
        bool negate,
        bool fillable,
        bool stripped = false,
        string refId = "")
    {
        _kind = kind;
        _children = children ?? Array.Empty<G5InlinePredicate>();
        _at = at;
        _value = value;
        _negate = negate;
        _fillable = fillable;
        _stripped = stripped;
        _refId = refId;
    }

    /// <summary>条件的显示文本。</summary>
    public string Text => _kind switch
    {
        Kind.Any => "any(" + string.Join(" | ", _children.Select(child => child.Text)) + ")",
        Kind.All => "all(" + string.Join(" & ", _children.Select(child => child.Text)) + ")",
        Kind.Not => "not(" + _children[0].Text + ")",
        Kind.Ref => _refId,
        _ => $"{_at} {(_negate ? "≠" : "=")} " +
             (_stripped
                 ? "stripped"
                 : _fillable
                     ? "fillable"
                     : G5Patterns.CellChar(_value).ToString())
    };

    /// <summary>该条件树里引用的所有 P 编号（去重前）。</summary>
    public IEnumerable<string> ReferencedIds
    {
        get
        {
            if (_kind == Kind.Ref)
            {
                yield return _refId;
                yield break;
            }

            foreach (G5InlinePredicate child in _children)
            {
                foreach (string id in child.ReferencedIds)
                {
                    yield return id;
                }
            }
        }
    }

    /// <summary>从 JSON 解析（支持字符串 P 编号 / any / all / not / 简单条件）。</summary>
    public static G5InlinePredicate Parse(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            string? id = element.GetString()?.Trim();

            if (string.IsNullOrEmpty(id))
            {
                throw new FormatException("内联谓词引用的 P 编号不能为空。");
            }

            return new G5InlinePredicate(
                Kind.Ref,
                null,
                string.Empty,
                G5CellPattern.Any,
                negate: false,
                fillable: false,
                refId: id);
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException(
                "内联谓词必须是对象或 P 编号字符串（例如 { \"at\": \"L0:q0\", \"value\": \"empty\" } / \"P10\"）。");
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
            if (notSection.ValueKind is not (JsonValueKind.Object or JsonValueKind.String))
            {
                throw new FormatException(
                    "内联谓词的 not 必须是对象或 P 编号字符串（例如 { \"not\": { \"all\": [...] } } / { \"not\": \"P10\" }）。");
            }

            return new G5InlinePredicate(
                Kind.Not,
                new[] { Parse(notSection) },
                string.Empty,
                G5CellPattern.Any,
                negate: false,
                fillable: false);
        }

        string? at = G5Json.ReadString(element, "at");

        if (string.IsNullOrWhiteSpace(at))
        {
            throw new FormatException("内联谓词缺少 at（例如 L0:q0 / L-1:q2）。");
        }

        string valueText = G5Json.ReadString(element, "value") ?? "empty";

        string? negateText = G5Json.ReadString(element, "negate");

        bool negate = !string.IsNullOrWhiteSpace(negateText) &&
                      negateText.Trim().ToLowerInvariant() is "true" or "1" or "yes" or "是";

        string token = valueText.Trim().ToLowerInvariant();

        if (token is "stripped" or "已拆" or "被拆")
        {
            TryResolveCell(at!, 0, out _, out _);

            return new G5InlinePredicate(
                Kind.Cell,
                null,
                at!.Trim(),
                G5CellPattern.Empty,
                negate,
                fillable: false,
                stripped: true);
        }

        if (token is "fillable" or "可填" or "能填")
        {
            // 先校验 at 写法，避免到求值时才报错。
            TryResolveCell(at!, 0, out _, out _);

            return new G5InlinePredicate(
                Kind.Cell,
                null,
                at!.Trim(),
                G5CellPattern.Empty,
                negate,
                fillable: true);
        }

        string cellToken = token switch
        {
            "empty" or "空" => ".",
            "pin" or "针" or "顶针" => "P",
            "crystal" or "晶体" => "c",
            "shape" or "普通" or "普通块" => "T",
            _ => valueText.Trim()
        };

        if (cellToken.Length == 0)
        {
            throw new FormatException($"内联谓词的 value \"{valueText}\" 不认识。");
        }

        G5CellPattern value = G5Patterns.ParseCell(cellToken[0]);

        TryResolveCell(at!, 0, out _, out _);

        return new G5InlinePredicate(
            Kind.Cell,
            null,
            at!.Trim(),
            value,
            negate,
            fillable: false);
    }

    private static G5InlinePredicate ParseGroup(Kind kind, JsonElement section)
    {
        if (section.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException($"内联谓词的 {kind.ToString().ToLowerInvariant()} 必须是数组。");
        }

        var children = new List<G5InlinePredicate>();

        foreach (JsonElement item in section.EnumerateArray())
        {
            children.Add(Parse(item));
        }

        if (children.Count == 0)
        {
            throw new FormatException($"内联谓词的 {kind.ToString().ToLowerInvariant()} 不能为空。");
        }

        return new G5InlinePredicate(
            kind,
            children,
            string.Empty,
            G5CellPattern.Any,
            negate: false,
            fillable: false);
    }

    /// <summary>在当前求值上下文里判断条件是否成立。</summary>
    public bool Holds(G5EvalContext context)
    {
        switch (_kind)
        {
            case Kind.Any:
                foreach (G5InlinePredicate child in _children)
                {
                    if (child.Holds(context))
                    {
                        return true;
                    }
                }

                return false;

            case Kind.All:
                foreach (G5InlinePredicate child in _children)
                {
                    if (!child.Holds(context))
                    {
                        return false;
                    }
                }

                return true;

            case Kind.Not:
                return !_children[0].Holds(context);

            case Kind.Ref:
                return context.PredicateEvaluator is not null &&
                       context.PredicateEvaluator.Evaluate(
                           _refId, context, out bool refValue, out _) &&
                       refValue;

            default:
                return HoldsCell(context);
        }
    }

    private bool HoldsCell(G5EvalContext context)
    {
        if (!TryResolveCell(_at, context.Layer, out int layer, out int part))
        {
            return false;
        }

        if (_stripped)
        {
            bool stripped = context.IsStripped(layer, part);

            return _negate ? !stripped : stripped;
        }

        if (_fillable)
        {
            bool fillable = layer >= 0 && layer < context.Shape.LayerCount &&
                            G5CrystalFill.CanFill(context.Shape, layer, part);

            return _negate ? !fillable : fillable;
        }

        G5CellPattern actual = layer < 0 || layer >= context.Shape.LayerCount
            ? G5CellPattern.Empty
            : G5Patterns.FromCell(context.Shape[layer, part].Type);

        bool equal = actual == _value;

        return _negate ? !equal : equal;
    }

    /// <summary>
    /// 解析 <c>at</c>：绝对层 <c>L4</c>，或相对层 <c>L</c> / <c>L-1</c> / <c>L+1</c>。
    /// currentLayer 只对相对写法有意义。
    /// </summary>
    private static bool TryResolveCell(
        string at,
        int currentLayer,
        out int layer,
        out int part)
    {
        layer = -1;
        part = -1;

        string value = at.Trim();
        int colon = value.IndexOf(':');

        if (colon <= 0 || colon == value.Length - 1)
        {
            return false;
        }

        string layerText = value[..colon].Trim();
        string partText = value[(colon + 1)..].Trim();

        if (layerText.Length < 1 || layerText[0] is not ('L' or 'l'))
        {
            return false;
        }

        string suffix = layerText[1..].Trim();

        if (suffix.Length == 0)
        {
            layer = currentLayer;
        }
        else if (suffix[0] is '+' or '-')
        {
            if (!int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delta))
            {
                return false;
            }

            layer = currentLayer + delta;
        }
        else if (!int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out layer))
        {
            return false;
        }

        if (partText.Length < 2 || partText[0] is not ('q' or 'Q') ||
            !int.TryParse(partText[1..], out part))
        {
            return false;
        }

        return part >= 0;
    }
}
