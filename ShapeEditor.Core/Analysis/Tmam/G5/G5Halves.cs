using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>一个方向上的半边判定（左半 / 右半是否都在白名单里）。</summary>
public sealed class G5HalfDirection
{
    public G5HalfDirection(int start, string left, string right, bool leftOk, bool rightOk)
    {
        Start = start;
        Left = left;
        Right = right;
        LeftOk = leftOk;
        RightOk = rightOk;
    }

    /// <summary>左半的起始象限（0 或 1）。</summary>
    public int Start { get; }

    /// <summary>左半内容（两象限，层从低到高）。</summary>
    public string Left { get; }

    /// <summary>右半内容。</summary>
    public string Right { get; }

    /// <summary>左半是否命中白名单。</summary>
    public bool LeftOk { get; }

    /// <summary>右半是否命中白名单。</summary>
    public bool RightOk { get; }

    /// <summary>这个方向是否成立（两半都命中）。</summary>
    public bool Ok => LeftOk && RightOk;

    /// <summary>说明文本。</summary>
    public string Text =>
        $"方向{Start + 1}（q{Start}q{(Start + 1) % 4} | q{(Start + 2) % 4}q{(Start + 3) % 4}）：" +
        $"左 {Left} {(LeftOk ? "命中" : "未命中")}，右 {Right} {(RightOk ? "命中" : "未命中")}";
}

/// <summary>两方向半边白名单的判定结果。</summary>
public sealed class G5HalfResult
{
    public G5HalfResult(IReadOnlyList<G5HalfDirection> directions)
    {
        Directions = directions;
    }

    /// <summary>两个方向。</summary>
    public IReadOnlyList<G5HalfDirection> Directions { get; }

    /// <summary>任一方向成立 ⇒ 可交换。</summary>
    public bool IsAc => Directions.Any(direction => direction.Ok);

    /// <summary>命中的方向（没有返回 null）。</summary>
    public G5HalfDirection? Hit => Directions.FirstOrDefault(direction => direction.Ok);

    /// <summary>说明文本（两方向 + 结论）。</summary>
    public string Text =>
        string.Join("；", Directions.Select(direction => direction.Text)) +
        (IsAc ? " ⇒ 可交换（半边白名单命中）" : " ⇒ 不可交换");
}

/// <summary>
/// 半边白名单判定（I3 / I4 的成功判据）：把图形按两个方向拆成两半，
/// 任一方向上「两半都在 halves.bin 白名单里」⇒ 可交换。
///
/// <para>方向 1：q0q1 | q2q3；方向 2：q1q2 | q3q0。</para>
///
/// <para>白名单查询复用 <see cref="HalfWhitelist.Contains"/>（内部会按 start 旋转回 q0q1 再归一化），
/// 不另写编码。</para>
/// </summary>
public static class G5Halves
{
    /// <summary>
    /// 快速判定「任一方向的两半都在白名单里」，不构造方向对象 / 文本。
    /// 直接对完整图形查两个半边，供 I2 的 AC 校验热路径用。
    /// </summary>
    public static bool IsAc(ShapeDocument shape, HalfWhitelist whitelist)
    {
        ShapeDocument padded = Pad(shape, whitelist.Config.Layer, whitelist.Config.Part);

        int parts = padded.PartCount;

        foreach (int start in new[] { 0, 1 })
        {
            if (whitelist.ContainsHalf(padded, start % parts) &&
                whitelist.ContainsHalf(padded, (start + 2) % parts))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>2bit 编码版的 AC 快速判定（图形已是白名单尺寸，不再补层）。</summary>
    public static bool IsAcValue(ulong value, HalfWhitelist whitelist)
    {
        int parts = whitelist.Config.Part;

        foreach (int start in new[] { 0, 1 })
        {
            if (whitelist.ContainsHalfValue(value, start % parts) &&
                whitelist.ContainsHalfValue(value, (start + 2) % parts))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>用白名单对象判定（会自动把层数补齐到白名单的规格）。</summary>
    public static G5HalfResult Check(ShapeDocument shape, HalfWhitelist whitelist)
    {
        ShapeDocument padded = Pad(shape, whitelist.Config.Layer, whitelist.Config.Part);

        return Check(padded, (half, start) => whitelist.Contains(half, start));
    }

    /// <summary>用任意「查表」函数判定（测试 / 工具用）。</summary>
    public static G5HalfResult Check(
        ShapeDocument shape,
        Func<ShapeDocument, int, bool> contains)
    {
        var directions = new List<G5HalfDirection>(2);

        foreach (int start in new[] { 0, 1 })
        {
            int parts = shape.PartCount;

            ShapeDocument left = Extract(shape, start);
            ShapeDocument right = Extract(shape, (start + 2) % parts);

            directions.Add(new G5HalfDirection(
                start,
                Describe(left, start),
                Describe(right, (start + 2) % parts),
                contains(left, start % parts),
                contains(right, (start + 2) % parts)));
        }

        return new G5HalfResult(directions);
    }

    /// <summary>抽出一半（只保留 <paramref name="start"/> 起的两个象限，其余置空）。</summary>
    public static ShapeDocument Extract(ShapeDocument shape, int start)
    {
        var half = new ShapeDocument(shape.LayerCount, shape.PartCount);

        for (int layer = 0; layer < shape.LayerCount; layer++)
        {
            for (int offset = 0; offset < 2; offset++)
            {
                int part = (start + offset) % shape.PartCount;

                half[layer, part] = shape[layer, part].Clone();
            }
        }

        return half;
    }

    /// <summary>半边内容的紧凑文本：每层两个字符，层从低到高，用 <c>/</c> 分隔。</summary>
    public static string Describe(ShapeDocument half, int start)
    {
        var parts = new List<string>(half.LayerCount);

        for (int layer = 0; layer < half.LayerCount; layer++)
        {
            parts.Add(
                G5ShapeDiff.Char(half[layer, start % half.PartCount].Type).ToString() +
                G5ShapeDiff.Char(half[layer, (start + 1) % half.PartCount].Type));
        }

        return string.Join("/", parts);
    }

    /// <summary>把层数补齐到 <paramref name="layers"/>（补在顶部，内容保持在底部）。</summary>
    public static ShapeDocument Pad(ShapeDocument shape, int layers, int parts)
    {
        if (shape.LayerCount == layers && shape.PartCount == parts)
        {
            return shape;
        }

        var padded = new ShapeDocument(Math.Max(layers, shape.LayerCount), parts);

        for (int layer = 0; layer < shape.LayerCount; layer++)
        {
            for (int part = 0; part < Math.Min(parts, shape.PartCount); part++)
            {
                padded[layer, part] = shape[layer, part].Clone();
            }
        }

        return padded;
    }
}
