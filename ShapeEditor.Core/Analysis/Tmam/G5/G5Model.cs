using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/*
 * TMAM-G5 实验框架的数据模型（docs/tmam-g5-experiment-plan.md v2）。
 *
 * 三条硬约束：
 *   1. 只在 ShapeDocument / 对象模型上工作，**不做 ulong 化**；
 *   2. 条件全部数据驱动（conditions.json），求值器里不写死任何拆块条件；
 *   3. 复用现有判据（Swappable.Test），不改 Solver4 / ShapePhysics 的判定语义。
 *
 * 术语（与方案文档 §1 / §2 一致）：
 *   层           layer 0 = 最低层（与 ShapeDocument 一致）
 *   hybrid       顶部连续的、不含晶体的非空层
 *   swapOnly     原图去掉 hybrid 后剩下的图形
 *   局部键       本层四象限类型 + enable + 支撑标记 + 主水晶塔相关位 + 顶层晶体掩码
 *   谓词         P01.. 具名外部断言（位置 + 类型），做 AND 守卫
 *   动作         strip:4bit / keep / reject
 */

/// <summary>G5 的 iteration 编号（理论卷 V 相变地图 + 方案 §3）。</summary>
public enum G5Iteration
{
    /// <summary>
    /// I0 简单图形（无晶体）：稳定 ⇒ 可做，不稳定 ⇒ 不可做；
    /// 两种情况都<b>直接结束</b>，不进 I1–I5。
    /// </summary>
    I0 = 0,

    /// <summary>I1 初始可交换：原图两半直接可交换 ⇒ 可做。</summary>
    I1 = 1,

    /// <summary>I2 拆 hybrid：层初始化 + 从上到下逐层查表 + AC 校验。</summary>
    I2 = 2,

    /// <summary>I3 拆 + 填充晶体（本轮未实现）。</summary>
    I3 = 3,

    /// <summary>I4 拆 + 抬升 + 填充（本轮未实现）。</summary>
    I4 = 4,

    /// <summary>I5 兜底：4,872 个特殊图形（本轮未实现）。</summary>
    I5 = 5
}

/// <summary>iteration 的枚举工具。</summary>
public static class G5Iterations
{
    /// <summary>按 I0 → I5 的顺序。</summary>
    public static readonly G5Iteration[] All =
    {
        G5Iteration.I0,
        G5Iteration.I1,
        G5Iteration.I2,
        G5Iteration.I3,
        G5Iteration.I4,
        G5Iteration.I5
    };

    /// <summary>显示名：<c>I0</c> … <c>I5</c>。</summary>
    public static string Name(this G5Iteration iteration)
    {
        return "I" + ((int)iteration).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 是否已经有实现：I0（简单图形）/ I1（初始可交换）/ I2（拆 hybrid）/
    /// I3–I4（管线）/ I5（特殊集固定链）都已接上。
    /// </summary>
    public static bool IsImplemented(this G5Iteration iteration)
    {
        return iteration is G5Iteration.I0 or G5Iteration.I1 or G5Iteration.I2 or
            G5Iteration.I3 or G5Iteration.I4 or G5Iteration.I5;
    }

    /// <summary>
    /// 是否是<b>固定判据</b>的 iteration（不看条件表、不进层表）：
    /// I0 判简单图形，I1 判原图两半可交换，I5 跑特殊集固定链。
    /// </summary>
    public static bool IsFixed(this G5Iteration iteration)
    {
        return iteration is G5Iteration.I0 or G5Iteration.I1 or G5Iteration.I5;
    }

    /// <summary>是否是<b>表驱动</b>的 iteration（目前只有 I2：按层查表拆 hybrid）。</summary>
    public static bool IsTableDriven(this G5Iteration iteration)
    {
        return iteration == G5Iteration.I2;
    }

    /// <summary>解析 <c>I0</c> … <c>I5</c>。</summary>
    public static bool TryParse(string? text, out G5Iteration iteration)
    {
        iteration = G5Iteration.I0;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string value = text.Trim().ToUpperInvariant();

        if (value.Length != 2 || value[0] != 'I' || value[1] is < '0' or > '5')
        {
            return false;
        }

        iteration = (G5Iteration)(value[1] - '0');

        return true;
    }
}

/// <summary>动作类别（方案 §2.2）。</summary>
public enum G5ActionKind
{
    /// <summary>本层不拆（进入下一层）。</summary>
    Keep,

    /// <summary>拆掉掩码里的象限（允许强制连带）。</summary>
    Strip,

    /// <summary>本图形不可做。</summary>
    Reject,

    /// <summary>把已拆块还回前态（从 hybrid 移出）。</summary>
    Deny
}

/// <summary>
/// 一条动作：<c>strip:4bit</c> / <c>keep</c> / <c>reject</c>。
///
/// <para>掩码位 <c>bit q</c> = 象限 q（与 ShapeDocument 的 part 下标一致），
/// 所以 <c>strip:0110</c> 等价于 <c>mask = 0b0110 = 6</c>。</para>
/// </summary>
public sealed class G5Action
{
    /// <summary>不拆。</summary>
    public static G5Action Keep { get; } = new(G5ActionKind.Keep, 0);

    /// <summary>判不可做。</summary>
    public static G5Action Reject { get; } = new(G5ActionKind.Reject, 0);

    private G5Action(G5ActionKind kind, int mask)
    {
        Kind = kind;
        Mask = mask & 0xF;
    }

    public G5ActionKind Kind { get; }

    /// <summary>strip 掩码（4 位，bit q = 象限 q）；其它动作恒为 0。</summary>
    public int Mask { get; }

    /// <summary>拆掉的象限数。</summary>
    public int StrippedCount =>
        Kind == G5ActionKind.Strip ? BitOperations.PopCount((uint)Mask) : 0;

    /// <summary>deny 掉的象限数。</summary>
    public int DeniedCount =>
        Kind == G5ActionKind.Deny ? BitOperations.PopCount((uint)Mask) : 0;

    /// <summary>是否真的会拆东西。</summary>
    public bool StripsAnything => Kind == G5ActionKind.Strip && Mask != 0;

    /// <summary>归一化文本：<c>keep</c> / <c>reject</c> / <c>strip:0110</c>。</summary>
    public string Text
    {
        get
        {
            switch (Kind)
            {
                case G5ActionKind.Keep:
                    return "keep";

                case G5ActionKind.Reject:
                    return "reject";

                case G5ActionKind.Deny:
                    var denyBuilder = new StringBuilder("deny:");

                    for (int quadrant = 0; quadrant < 4; quadrant++)
                    {
                        denyBuilder.Append((Mask & (1 << quadrant)) != 0 ? '1' : '0');
                    }

                    return denyBuilder.ToString();

                default:
                    var builder = new StringBuilder("strip:");

                    for (int quadrant = 0; quadrant < 4; quadrant++)
                    {
                        builder.Append((Mask & (1 << quadrant)) != 0 ? '1' : '0');
                    }

                    return builder.ToString();
            }
        }
    }

    /// <summary>构造一个 strip 动作。</summary>
    public static G5Action Strip(int mask)
    {
        return new G5Action(G5ActionKind.Strip, mask);
    }

    /// <summary>构造一个 deny 动作。</summary>
    public static G5Action Deny(int mask)
    {
        return new G5Action(G5ActionKind.Deny, mask);
    }

    /// <summary>解析动作文本。</summary>
    public static G5Action Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new FormatException("动作不能为空（应为 keep / reject / strip:0110）。");
        }

        string value = text.Trim();

        if (value.Equals("keep", StringComparison.OrdinalIgnoreCase))
        {
            return Keep;
        }

        if (value.Equals("reject", StringComparison.OrdinalIgnoreCase))
        {
            return Reject;
        }

        if (value.StartsWith("strip:", StringComparison.OrdinalIgnoreCase))
        {
            return Strip(ParseMask(value["strip:".Length..]));
        }

        if (value.StartsWith("deny:", StringComparison.OrdinalIgnoreCase))
        {
            return Deny(ParseMask(value["deny:".Length..]));
        }

        throw new FormatException(
            $"无法识别的动作 \"{text}\"（应为 keep / reject / strip:0110 / deny:0110）。");
    }

    /// <summary>
    /// 解析掩码：4 位 <c>0/1</c> 串（第一位 = 象限 0）、十进制或 <c>0x</c> 十六进制。
    /// </summary>
    public static int ParseMask(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new FormatException("strip 掩码不能为空（例如 strip:0110）。");
        }

        string value = text.Trim();

        if (value.Length == 4 &&
            value[0] is '0' or '1' &&
            value[1] is '0' or '1' &&
            value[2] is '0' or '1' &&
            value[3] is '0' or '1')
        {
            int mask = 0;

            for (int quadrant = 0; quadrant < 4; quadrant++)
            {
                if (value[quadrant] == '1')
                {
                    mask |= 1 << quadrant;
                }
            }

            return mask;
        }

        bool hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);

        string digits = hex ? value[2..] : value;

        int parsedMask;

        bool parsed = hex
            ? int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out parsedMask)
            : int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedMask);

        if (!parsed || parsedMask is < 0 or > 0xF)
        {
            throw new FormatException(
                $"无法识别的 strip 掩码 \"{text}\"（应为 4 位 0/1 串、十进制或 0x 十六进制，范围 0–15）。");
        }

        return parsedMask;
    }

    public override string ToString()
    {
        return Text;
    }
}

/// <summary>局部键里的单格类型约束（4 象限各一个）。</summary>
public enum G5CellPattern
{
    /// <summary>任意（不参与比较）。</summary>
    Any,

    /// <summary>空。</summary>
    Empty,

    /// <summary>顶针。</summary>
    Pin,

    /// <summary>晶体。</summary>
    Crystal,

    /// <summary>普通形状块。</summary>
    Shape
}

/// <summary>局部键里的单比特约束。</summary>
public enum G5BitPattern
{
    Any,
    True,
    False
}

/// <summary>类型约束与 <see cref="ShapeCell"/> 的互转。</summary>
public static class G5Patterns
{
    /// <summary>把 CellType 映射成类型约束。</summary>
    public static G5CellPattern FromCell(CellType type)
    {
        return type switch
        {
            CellType.Empty => G5CellPattern.Empty,
            CellType.Pin => G5CellPattern.Pin,
            CellType.Crystal => G5CellPattern.Crystal,
            _ => G5CellPattern.Shape
        };
    }

    /// <summary>
    /// 解析类型字符：<c>T</c> 普通 / <c>c</c> 晶体 / <c>P</c> 针 / <c>.</c> 空 / <c>*</c> 任意。
    ///
    /// <para>除 <c>'P'</c> 以外的其它大写字母（例如 <c>'C'</c>）也当普通块：
    /// 短代码里 <c>c</c> 是晶体、<c>Cu</c> 是普通块，所以大小写在键里必须区分，
    /// 大写字母统一按「普通块」处理。</para>
    /// </summary>
    public static G5CellPattern ParseCell(char value)
    {
        if (value is '*' or '?')
        {
            return G5CellPattern.Any;
        }

        if (value is '.' or '-')
        {
            return G5CellPattern.Empty;
        }

        if (value is 'P' or 'p')
        {
            return G5CellPattern.Pin;
        }

        if (value == 'c')
        {
            return G5CellPattern.Crystal;
        }

        if (value is >= 'A' and <= 'Z')
        {
            return G5CellPattern.Shape;
        }

        throw new FormatException(
            $"无法识别的类型字符 '{value}'（应为 T / c / P / . / *）。");
    }

    /// <summary>类型约束的显示字符。</summary>
    public static char CellChar(G5CellPattern pattern)
    {
        return pattern switch
        {
            G5CellPattern.Any => '*',
            G5CellPattern.Empty => '.',
            G5CellPattern.Pin => 'P',
            G5CellPattern.Crystal => 'c',
            _ => 'T'
        };
    }

    /// <summary>解析单比特：<c>1</c> 真 / <c>0</c> 假 / <c>*</c> 任意。</summary>
    public static G5BitPattern ParseBit(char value)
    {
        return value switch
        {
            '*' or '?' => G5BitPattern.Any,
            '1' or 'T' or 't' => G5BitPattern.True,
            '0' or 'F' or 'f' => G5BitPattern.False,
            _ => throw new FormatException(
                $"无法识别的比特字符 '{value}'（应为 1 / 0 / *）。")
        };
    }

    /// <summary>单比特的显示字符。</summary>
    public static char BitChar(G5BitPattern pattern)
    {
        return pattern switch
        {
            G5BitPattern.Any => '*',
            G5BitPattern.True => '1',
            _ => '0'
        };
    }

    /// <summary>单比特约束是否命中。</summary>
    public static bool Matches(G5BitPattern pattern, bool value)
    {
        return pattern switch
        {
            G5BitPattern.Any => true,
            G5BitPattern.True => value,
            _ => !value
        };
    }
}

/// <summary>
/// 局部键：<b>只看本层</b>的位模式（方案 §2.4 的「局部键」）。
///
/// <code>
/// types      4 个类型约束（T 普通 / c 晶体 / P 针 / . 空 / * 任意）  = 0–8 bit
/// enable     4 个「上方已拆」位（1/0/*）                            = 0–4 bit
/// supports   4 个支撑标记位（左 / 右 / 对角左 / 对角右 的层内存在性）= 0–4 bit
/// tower      2 个主水晶塔相关位（本层含主水晶塔象限块 / 本层含主象限块）= 0–2 bit
/// topCrystal 4 个顶层晶体位（仅顶层使用，缺省 = 不参与比较）          = 0–4 bit
/// </code>
///
/// <para>键只管本层；跨层的断言交给谓词（<c>P01..</c>）做 AND 守卫，
/// 这样键宽保持在 12–16 位，表规模不会爆。</para>
///
/// <para>缺省字段 = 全任意（<c>*</c>），所以 <c>"key": {}</c> 是「任意本层」。</para>
/// </summary>
public sealed class G5LocalKey
{
    /// <summary>全任意键。</summary>
    public static G5LocalKey Any { get; } = new(
        Array.Empty<G5CellPattern>(),
        Array.Empty<G5BitPattern>(),
        Array.Empty<G5BitPattern>(),
        Array.Empty<G5BitPattern>(),
        null);

    private readonly G5CellPattern[] _types;
    private readonly G5BitPattern[] _enable;
    private readonly G5BitPattern[] _supports;
    private readonly G5BitPattern[] _towers;
    private readonly G5BitPattern[]? _topCrystal;

    public G5LocalKey(
        IReadOnlyList<G5CellPattern>? types,
        IReadOnlyList<G5BitPattern>? enable,
        IReadOnlyList<G5BitPattern>? supports,
        IReadOnlyList<G5BitPattern>? towers,
        IReadOnlyList<G5BitPattern>? topCrystal)
    {
        _types = Pad(types, 4, G5CellPattern.Any);
        _enable = Pad(enable, 4, G5BitPattern.Any);
        _supports = Pad(supports, 4, G5BitPattern.Any);
        _towers = Pad(towers, 2, G5BitPattern.Any);
        _topCrystal = topCrystal is null ? null : Pad(topCrystal, 4, G5BitPattern.Any);
    }

    /// <summary>四象限类型约束。</summary>
    public IReadOnlyList<G5CellPattern> Types => _types;

    /// <summary>四象限「上方已拆」约束。</summary>
    public IReadOnlyList<G5BitPattern> Enable => _enable;

    /// <summary>四个支撑标记的层内存在性约束（左 / 右 / 对角左 / 对角右）。</summary>
    public IReadOnlyList<G5BitPattern> Supports => _supports;

    /// <summary>主水晶塔相关位（主水晶塔象限 / 主象限）。</summary>
    public IReadOnlyList<G5BitPattern> Towers => _towers;

    /// <summary>顶层晶体掩码约束；<c>null</c> = 不参与比较。</summary>
    public IReadOnlyList<G5BitPattern>? TopCrystal => _topCrystal;

    /// <summary>参与比较的位数（表宽度 / 电路位宽）。</summary>
    public int BitWidth
    {
        get
        {
            int width = 0;

            foreach (G5CellPattern pattern in _types)
            {
                if (pattern != G5CellPattern.Any)
                {
                    width += 2;
                }
            }

            width += CountConstrained(_enable);
            width += CountConstrained(_supports);
            width += CountConstrained(_towers);

            if (_topCrystal is not null)
            {
                width += CountConstrained(_topCrystal);
            }

            return width;
        }
    }

    /// <summary>键文本（写进 failures.csv 的 localKey / 日志）。</summary>
    public string Text
    {
        get
        {
            var builder = new StringBuilder();

            builder.Append("types=");

            foreach (G5CellPattern pattern in _types)
            {
                builder.Append(G5Patterns.CellChar(pattern));
            }

            builder.Append(";enable=");

            foreach (G5BitPattern pattern in _enable)
            {
                builder.Append(G5Patterns.BitChar(pattern));
            }

            builder.Append(";supports=");

            foreach (G5BitPattern pattern in _supports)
            {
                builder.Append(G5Patterns.BitChar(pattern));
            }

            builder.Append(";tower=");

            foreach (G5BitPattern pattern in _towers)
            {
                builder.Append(G5Patterns.BitChar(pattern));
            }

            if (_topCrystal is not null)
            {
                builder.Append(";topCrystal=");

                foreach (G5BitPattern pattern in _topCrystal)
                {
                    builder.Append(G5Patterns.BitChar(pattern));
                }
            }

            return builder.ToString();
        }
    }

    /// <summary>本层事实是否满足本键。</summary>
    public bool Matches(G5KeyFacts facts)
    {
        return Distance(facts) == 0;
    }

    /// <summary>
    /// 本层事实与本键的不匹配位数（只数**被约束**的位）。
    ///
    /// <para>用来做失败记录里的「最近规则」反事实提示：差 1–2 位的规则往往
    /// 就是下一轮要改的那条。</para>
    /// </summary>
    public int Distance(G5KeyFacts facts)
    {
        int distance = 0;

        for (int quadrant = 0; quadrant < _types.Length; quadrant++)
        {
            G5CellPattern pattern = _types[quadrant];

            if (pattern == G5CellPattern.Any)
            {
                continue;
            }

            if (quadrant >= facts.PartCount ||
                G5Patterns.FromCell(facts.Types[quadrant]) != pattern)
            {
                distance++;
            }
        }

        for (int quadrant = 0; quadrant < _enable.Length; quadrant++)
        {
            if (!G5Patterns.Matches(_enable[quadrant], EnableAt(facts, quadrant)))
            {
                distance++;
            }
        }

        for (int flag = 0; flag < _supports.Length; flag++)
        {
            if (!G5Patterns.Matches(_supports[flag], SupportAt(facts, flag)))
            {
                distance++;
            }
        }

        for (int bit = 0; bit < _towers.Length; bit++)
        {
            if (!G5Patterns.Matches(_towers[bit], TowerAt(facts, bit)))
            {
                distance++;
            }
        }

        if (_topCrystal is not null)
        {
            for (int quadrant = 0; quadrant < _topCrystal.Length; quadrant++)
            {
                bool value = facts.TopCrystal is not null &&
                             quadrant < facts.TopCrystal.Count &&
                             facts.TopCrystal[quadrant];

                if (!G5Patterns.Matches(_topCrystal[quadrant], value))
                {
                    distance++;
                }
            }
        }

        return distance;
    }

    /// <summary>从 JSON 解析局部键（缺省字段 = 任意）。</summary>
    public static G5LocalKey Parse(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Null)
        {
            return Any;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("局部键必须是对象，例如 \"key\": { \"types\": \"TT..\" }。");
        }

        return new G5LocalKey(
            ParseCells(G5Json.ReadString(element, "types"), 4),
            ParseBits(G5Json.ReadString(element, "enable"), 4),
            ParseBits(G5Json.ReadString(element, "supports"), 4),
            ParseBits(G5Json.ReadString(element, "tower"), 2),
            element.TryGetProperty("topCrystal", out JsonElement topCrystal) &&
            topCrystal.ValueKind != JsonValueKind.Null
                ? ParseBits(G5Json.ReadString(element, "topCrystal"), 4)
                : null);
    }

    private static bool EnableAt(G5KeyFacts facts, int quadrant)
    {
        return quadrant < facts.Enable.Count && facts.Enable[quadrant];
    }

    private static bool SupportAt(G5KeyFacts facts, int flag)
    {
        return flag < facts.Supports.Count && facts.Supports[flag];
    }

    private static bool TowerAt(G5KeyFacts facts, int bit)
    {
        return bit < facts.Towers.Count && facts.Towers[bit];
    }

    private static int CountConstrained(G5BitPattern[] patterns)
    {
        int count = 0;

        foreach (G5BitPattern pattern in patterns)
        {
            if (pattern != G5BitPattern.Any)
            {
                count++;
            }
        }

        return count;
    }

    private static G5CellPattern[] ParseCells(string? text, int expected)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Pad(null, expected, G5CellPattern.Any);
        }

        if (text.Length > expected)
        {
            throw new FormatException($"类型串 \"{text}\" 超过 {expected} 位。");
        }

        var result = new G5CellPattern[text.Length];

        for (int index = 0; index < text.Length; index++)
        {
            result[index] = G5Patterns.ParseCell(text[index]);
        }

        return Pad(result, expected, G5CellPattern.Any);
    }

    private static G5BitPattern[] ParseBits(string? text, int expected)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Pad(null, expected, G5BitPattern.Any);
        }

        if (text.Length > expected)
        {
            throw new FormatException($"比特串 \"{text}\" 超过 {expected} 位。");
        }

        var result = new G5BitPattern[text.Length];

        for (int index = 0; index < text.Length; index++)
        {
            result[index] = G5Patterns.ParseBit(text[index]);
        }

        return Pad(result, expected, G5BitPattern.Any);
    }

    private static T[] Pad<T>(IReadOnlyList<T>? source, int expected, T fill)
    {
        var result = new T[expected];

        for (int index = 0; index < expected; index++)
        {
            result[index] = source is not null && index < source.Count
                ? source[index]
                : fill;
        }

        return result;
    }
}

/// <summary>JSON 小工具（读字符串 / 数组，缺失返回 null）。</summary>
internal static class G5Json
{
    /// <summary>读字段并归一化为字符串（数组也接受，元素逐个拼接）。</summary>
    public static string? ReadString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value) ||
            value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            var builder = new StringBuilder();

            foreach (JsonElement item in value.EnumerateArray())
            {
                builder.Append(item.ValueKind == JsonValueKind.String
                    ? item.GetString()
                    : item.ToString());
            }

            return builder.ToString();
        }

        return value.ToString();
    }
}

/// <summary>
/// 一层的查表事实（由 <see cref="G5Precompute"/> 与本层状态算出）。
/// </summary>
public sealed class G5KeyFacts
{
    private readonly CellType[] _types;
    private readonly bool[] _enable;
    private readonly bool[] _supports;
    private readonly bool[] _towers;
    private readonly bool[]? _topCrystal;

    public G5KeyFacts(
        int layer,
        IReadOnlyList<CellType>? types,
        IReadOnlyList<bool>? enable,
        IReadOnlyList<bool>? supports,
        IReadOnlyList<bool>? towers,
        IReadOnlyList<bool>? topCrystal)
    {
        Layer = layer;
        _types = ToArray(types);
        _enable = ToArray(enable);
        _supports = ToArray(supports);
        _towers = ToArray(towers);
        _topCrystal = topCrystal is null ? null : ToArray(topCrystal);
    }

    /// <summary>层号（0 起）；<c>-1</c> = 整图伪层（I0 的 <c>L*</c>）。</summary>
    public int Layer { get; }

    /// <summary>本层象限数（伪层为 0）。</summary>
    public int PartCount => _types.Length;

    /// <summary>四象限类型。</summary>
    public IReadOnlyList<CellType> Types => _types;

    /// <summary>四象限「上方已拆」。</summary>
    public IReadOnlyList<bool> Enable => _enable;

    /// <summary>四个支撑标记的层内存在性（左 / 右 / 对角左 / 对角右）。</summary>
    public IReadOnlyList<bool> Supports => _supports;

    /// <summary>主水晶塔相关位（主水晶塔象限 / 主象限）。</summary>
    public IReadOnlyList<bool> Towers => _towers;

    /// <summary>顶层晶体掩码（仅顶层非 null）。</summary>
    public IReadOnlyList<bool>? TopCrystal => _topCrystal;

    /// <summary>整图伪层（I0）。</summary>
    public static G5KeyFacts Pseudo { get; } = new(-1, null, null, null, null, null);

    /// <summary>本层事实文本（写进 failures.csv 的 localKey 列）。</summary>
    public string Text
    {
        get
        {
            var builder = new StringBuilder();

            builder.Append("types=");

            foreach (CellType type in _types)
            {
                builder.Append(G5Patterns.CellChar(G5Patterns.FromCell(type)));
            }

            builder.Append(";enable=");

            foreach (bool value in _enable)
            {
                builder.Append(value ? '1' : '0');
            }

            builder.Append(";supports=");

            foreach (bool value in _supports)
            {
                builder.Append(value ? '1' : '0');
            }

            builder.Append(";tower=");

            foreach (bool value in _towers)
            {
                builder.Append(value ? '1' : '0');
            }

            if (_topCrystal is not null)
            {
                builder.Append(";topCrystal=");

                foreach (bool value in _topCrystal)
                {
                    builder.Append(value ? '1' : '0');
                }
            }

            return builder.ToString();
        }
    }

    /// <summary>把象限 q 的类型换成另一类（反事实 / 测试用）。</summary>
    public G5KeyFacts WithType(int quadrant, CellType type)
    {
        var types = (CellType[])_types.Clone();

        if (quadrant >= 0 && quadrant < types.Length)
        {
            types[quadrant] = type;
        }

        return new G5KeyFacts(Layer, types, _enable, _supports, _towers, _topCrystal);
    }

    private static T[] ToArray<T>(IReadOnlyList<T>? source)
    {
        if (source is null)
        {
            return Array.Empty<T>();
        }

        var result = new T[source.Count];

        for (int index = 0; index < source.Count; index++)
        {
            result[index] = source[index];
        }

        return result;
    }
}
