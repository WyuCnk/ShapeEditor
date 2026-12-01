using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;

namespace ShapeEditor.Core.Analysis.Tmam;

/// <summary>
/// <c>minimal_start</c>（理论 II §4，参考实现 <c>prefix_closure.minimal_start</c>）：
/// 把目标削减成「两半各自都能稳定」的最小交换起点。
///
/// <para>
/// 输入为目标与切向（0/1），输出是「每列只保留 <c>heights[q]</c> 层」的前缀形状；
/// 返回 null 表示该切向不可用（某列缺支撑、或两列都没有晶体见证）。
/// </para>
///
/// <para>
/// 削掉的层由调用方在交换之后用真实的逐层 <see cref="ShapePhysics.Stack"/> 追加回来。
/// </para>
/// </summary>
internal static class Solver4MinimalStart
{
    private const int Empty = 0;
    private const int Plain = 1;
    private const int Pin = 2;
    private const int Crystal = 3;

    /// <summary>
    /// 按切向求最小交换起点；不可用返回 null。
    ///
    /// <para><paramref name="optionalTop"/> 对应参考实现的
    /// <c>minimal_start(..., optional_top=True)</c>：模板最高层的普通格可以
    /// 不被前缀闭包覆盖（它会在交换之后由 <c>_family_recipe</c> 的 Pin 尾部处理）。
    /// 参考实现判断的是 <c>z == rules.height - 1</c>；因为带 optional_top 的调用
    /// 一律传五层模板，这里用文档自身层数减一，两者在五层下完全一致。</para>
    /// </summary>
    public static ShapeDocument? Build(
        ShapeDocument target,
        int start,
        bool optionalTop = false)
    {
        int parts = target.PartCount;
        int layers = target.LayerCount;

        if (parts != 4 || !ShapeSignature.AllColumnsLegal(target, out _))
        {
            return null;
        }

        var columns = new int[parts][];

        for (int q = 0; q < parts; q++)
        {
            var column = new int[layers];

            for (int z = 0; z < layers; z++)
            {
                column[z] = KindOf(target[z, q]);
            }

            columns[q] = column;
        }

        var heights = new int[parts];

        for (int q = 0; q < parts; q++)
        {
            for (int z = layers - 1; z >= 0; z--)
            {
                if (columns[q][z] == Crystal)
                {
                    heights[q] = z + 1;
                    break;
                }
            }
        }

        if (heights.All(h => h == 0))
        {
            return BuildGroundOnly(target);
        }

        int s = ((start % parts) + parts) % parts;
        var pairs = new[] { (s, (s + 1) % parts), ((s + 2) % parts, (s + 3) % parts) };

        foreach ((int q, int r) in pairs)
        {
            foreach ((int wq, int wr) in CrystalWitnesses(columns[q], columns[r]))
            {
                if (heights[q] >= wq || heights[r] >= wr)
                {
                    continue;
                }

                if (wq == 6 && wr == 6)
                {
                    return null;
                }

                if (wq <= 5)
                {
                    heights[q] = Math.Max(heights[q], wq);
                }

                if (wr <= 5)
                {
                    heights[r] = Math.Max(heights[r], wr);
                }
            }
        }

        for (int z = layers - 1; z >= 0; z--)
        {
            var row = new int[parts];

            for (int q = 0; q < parts; q++)
            {
                int cell = columns[q][z];

                if (cell == Empty || cell == Crystal)
                {
                    continue;
                }

                bool supported = z == 0 || columns[q][z - 1] != Empty;

                row[q] = (cell == Pin ? 3 : 1) + (supported ? 1 : 0);
            }

            var plainPairs = pairs
                .Where(p => columns[p.Item1][z] != Crystal && columns[p.Item2][z] != Crystal)
                .ToArray();

            foreach ((int q, int r) in plainPairs)
            {
                heights[q] = PlainAnchorHeight(heights[q], heights[r], z + 1, row[q], row[r]);
                heights[r] = PlainAnchorHeight(heights[r], heights[q], z + 1, row[r], row[q]);
            }

            var delta = new int[parts];

            for (int q = 0; q < parts; q++)
            {
                delta[q] = heights[q] <= z ? row[q] : 0;
            }

            if (!(optionalTop && z == layers - 1))
            {
                for (int q = 0; q < parts; q++)
                {
                    heights[q] = AdvanceStackHeight(
                        heights[q],
                        z + 1,
                        delta[q],
                        delta[(q + 3) % parts],
                        delta[(q + 1) % parts],
                        delta[(q + 2) % parts]);
                }
            }

            foreach ((int q, int r) in plainPairs)
            {
                if (PlainSupportMissing(heights[q], z + 1, row[q], row[r]) ||
                    PlainSupportMissing(heights[r], z + 1, row[r], row[q]))
                {
                    return null;
                }
            }
        }

        var result = new ShapeDocument(layers, parts);

        for (int q = 0; q < parts; q++)
        {
            for (int z = 0; z < layers && z < heights[q]; z++)
            {
                result[z, q] = target[z, q].Clone();
            }
        }

        return result;
    }

    // ---------------- 参考实现的五个小函数 ----------------

    /// <summary><c>_unsupported</c>。</summary>
    private static bool Unsupported(bool pin, bool plain, bool nearAnchor, bool farAnchor, bool bridge)
        => pin || (plain && !nearAnchor && !(farAnchor && bridge));

    /// <summary><c>addition_needs_lower</c>：状态 1/2 普通格、3/4 针，2 与 4 有直接下挡。</summary>
    private static bool AdditionNeedsLower(int cell, int left, int right, int opposite)
        => Unsupported(
            cell == 3,
            cell == 1,
            left == 2 || right == 2,
            opposite == 2,
            left == 1 || right == 1);

    /// <summary><c>advance_stack_height</c>。</summary>
    private static int AdvanceStackHeight(
        int height,
        int rowHeight,
        int cell,
        int left,
        int right,
        int opposite)
        => AdditionNeedsLower(cell, left, right, opposite) ? rowHeight : height;

    /// <summary><c>plain_anchor_height</c>。</summary>
    private static int PlainAnchorHeight(
        int height,
        int partnerHeight,
        int rowHeight,
        int cell,
        int partner)
        => height >= 0 && height < rowHeight && cell == 2 && partner == 1 && partnerHeight >= rowHeight
            ? rowHeight
            : height;

    /// <summary><c>plain_support_missing</c>。</summary>
    private static bool PlainSupportMissing(int height, int rowHeight, int cell, int partner)
        => height >= rowHeight && cell == 1 && partner != 2 && partner != 5;

    /// <summary><c>_crystal_witnesses</c>：每个含晶区间两列各自的最低支撑见证。</summary>
    private static List<(int Left, int Right)> CrystalWitnesses(int[] left, int[] right)
    {
        var thresholds = new List<(int, int)>();
        var witness = new[] { 6, 6 };
        bool linked = false;
        bool hasCrystal = false;

        for (int z = 0; z < left.Length; z++)
        {
            int a = left[z];
            int b = right[z];

            hasCrystal |= a == Crystal || b == Crystal;

            if (a != Empty && a != Pin)
            {
                if (z == 0 || left[z - 1] == Pin || (!linked && left[z - 1] != Empty))
                {
                    witness[0] = Math.Min(witness[0], z + 1);
                }
            }

            if (b != Empty && b != Pin)
            {
                if (z == 0 || right[z - 1] == Pin || (!linked && right[z - 1] != Empty))
                {
                    witness[1] = Math.Min(witness[1], z + 1);
                }
            }

            linked = z + 1 < left.Length &&
                ((a == Crystal && left[z + 1] == Crystal) || (b == Crystal && right[z + 1] == Crystal));

            if (!linked)
            {
                if (hasCrystal)
                {
                    thresholds.Add((witness[0], witness[1]));
                }

                witness = new[] { 6, 6 };
                hasCrystal = false;
            }
        }

        return thresholds;
    }

    // ---------------- 工具 ----------------

    private static int KindOf(ShapeCell cell) => cell.Type switch
    {
        CellType.Empty => Empty,
        CellType.Pin => Pin,
        CellType.Crystal => Crystal,
        _ => Plain
    };

    /// <summary>无晶体目标：只保留地面一层。</summary>
    private static ShapeDocument? BuildGroundOnly(ShapeDocument target)
    {
        if (!Solver4.InSupportClass(target))
        {
            return null;
        }

        var result = new ShapeDocument(target.LayerCount, target.PartCount);

        for (int q = 0; q < target.PartCount; q++)
        {
            if (target[0, q].Type != CellType.Empty)
            {
                result[0, q] = target[0, q].Clone();
            }
        }

        return result;
    }
}
