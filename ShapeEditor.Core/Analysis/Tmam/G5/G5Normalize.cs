using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>
/// 规范化（旋转）：把「最高晶体所在的象限」转到 q0，再开始分析。
///
/// <para><b>为什么</b>：不做规范化，同一个图案旋转 90° 会得到不同的局部键，
/// 条件表会膨胀约 4 倍（旧框架也是先做这一步再分析）。</para>
///
/// <para><b>约定</b>：<see cref="ShapeOps.Rotate"/> 顺时针转 k 个象限，
/// <c>Rotate(v, k)[p] = v[(p − k) mod n]</c>；所以把 q=c 的晶体转到 q0 需要
/// <c>k = (n − c) mod n</c>，转回来就是 <c>Rotate(canonical, −k)</c>。</para>
///
/// <para><b>输入输出</b>：分析全程在 canonical 上做；日志里的 hex / shortCode 仍是原图，
/// 需要展示的图形用 <see cref="FromCanonical"/> 旋回原方向。</para>
/// </summary>
public static class G5Normalize
{
    /// <summary>镜像：在 canonical 坐标里交换 q1 / q3，层与类型不变。</summary>
    public static ShapeDocument Mirror(ShapeDocument shape)
    {
        var result = new ShapeDocument(shape.LayerCount, shape.PartCount);

        for (int layer = 0; layer < shape.LayerCount; layer++)
        {
            for (int part = 0; part < shape.PartCount; part++)
            {
                int source = part switch
                {
                    1 => 3,
                    3 => 1,
                    _ => part
                };

                result[layer, part] = shape[layer, source].Clone();
            }
        }

        return result;
    }

    /// <summary>两个图形逐格类型是否相同（层数/象限数也要相同）。</summary>
    public static bool SameStructure(ShapeDocument left, ShapeDocument right)
    {
        if (left.LayerCount != right.LayerCount ||
            left.PartCount != right.PartCount)
        {
            return false;
        }

        for (int layer = 0; layer < left.LayerCount; layer++)
        {
            for (int part = 0; part < left.PartCount; part++)
            {
                if (left[layer, part].Type != right[layer, part].Type)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>最高晶体所在象限（同 <see cref="G5Precompute"/> 的口径）；没有晶体返回 null。</summary>
    public static int? HighestCrystalPart(ShapeDocument shape)
    {
        for (int layer = shape.LayerCount - 1; layer >= 0; layer--)
        {
            for (int part = 0; part < shape.PartCount; part++)
            {
                if (shape[layer, part].Type == CellType.Crystal)
                {
                    return part;
                }
            }
        }

        return null;
    }

    /// <summary>让「最高晶体所在象限」落到 q0 的旋转角（0 = 已经是规范化方向）。</summary>
    public static int ComputeRotation(ShapeDocument shape)
    {
        int? part = HighestCrystalPart(shape);

        if (part is null)
        {
            return 0;
        }

        int parts = shape.PartCount;

        return ((parts - part.Value) % parts + parts) % parts;
    }

    /// <summary>规范化：返回 canonical 图形，并给出用过的旋转角。</summary>
    public static ShapeDocument ToCanonical(ShapeDocument shape, out int rotation)
    {
        rotation = ComputeRotation(shape);

        return rotation == 0 ? shape.Clone() : ShapeOps.Rotate(shape, rotation);
    }

    /// <summary>把 canonical 图形旋回原方向。</summary>
    public static ShapeDocument FromCanonical(ShapeDocument canonical, int rotation)
    {
        return rotation == 0 ? canonical.Clone() : ShapeOps.Rotate(canonical, -rotation);
    }

    /// <summary>
    /// 局部键事实旋回原方向：canonical 的 q p 对应原图的 q (p − rotation)，
    /// 所以原图 q 的事实 = canonical 的 q (q + rotation)。
    ///
    /// <para>tower 两个位是「层内存在性」，与象限编号无关，不需要旋转。</para>
    /// </summary>
    public static G5KeyFacts RotateFacts(G5KeyFacts facts, int rotation, int parts)
    {
        if (rotation % parts == 0 || facts.PartCount == 0)
        {
            return facts;
        }

        int steps = ((rotation % parts) + parts) % parts;

        var types = new CellType[facts.PartCount];
        var enable = new bool[facts.Enable.Count];
        var supports = new bool[facts.Supports.Count];

        for (int quadrant = 0; quadrant < facts.PartCount; quadrant++)
        {
            int source = (quadrant + steps) % facts.PartCount;

            types[quadrant] = facts.Types[source];
            enable[quadrant] = facts.Enable[source];
            supports[quadrant] = facts.Supports[source];
        }

        bool[]? topCrystal = null;

        if (facts.TopCrystal is not null)
        {
            topCrystal = new bool[facts.TopCrystal.Count];

            for (int quadrant = 0; quadrant < topCrystal.Length; quadrant++)
            {
                topCrystal[quadrant] = facts.TopCrystal[(quadrant + steps) % topCrystal.Length];
            }
        }

        return new G5KeyFacts(facts.Layer, types, enable, supports, facts.Towers, topCrystal);
    }
}
