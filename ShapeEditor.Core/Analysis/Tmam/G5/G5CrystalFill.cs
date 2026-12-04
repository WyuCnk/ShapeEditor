using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>填充晶体的结果。</summary>
public sealed class G5CrystalFillResult
{
    public G5CrystalFillResult(ShapeDocument shape, int filledCount, IReadOnlyList<string>? notes)
    {
        Shape = shape;
        FilledCount = filledCount;
        Notes = notes ?? Array.Empty<string>();
    }

    /// <summary>填充后（并去掉最底层）的图形。</summary>
    public ShapeDocument Shape { get; }

    /// <summary>实际填了几格。</summary>
    public int FilledCount { get; }

    /// <summary>说明。</summary>
    public IReadOnlyList<string> Notes { get; }
}

/// <summary>
/// 填充晶体（<b>写死，不配置</b>）：从【主水晶塔象限】= 顶晶的对角象限开始，从上往下逐层填，
/// 每个位置按 6 条禁填条件判断（任一命中即不填），填完去掉最底层。
///
/// <para>原理：能填的都填，消掉间隙、减少不稳定结构。</para>
///
/// <list type="number">
/// <item>不为空的位置不能填；</item>
/// <item>上下左右有相邻<b>原生</b>晶体（原图里的晶体，不含本次填的）的位置不能填；</item>
/// <item>下方全为空的位置不能填（不能凭空造悬空晶体）；</item>
/// <item>若「非顶针非空的块」上方相邻为顶针，则该顶针<b>上方</b>均不能填；</item>
/// <item>若原生晶体上方相邻为空，则该空<b>上方</b>均不能填；</item>
/// <item>若原生晶体下方相邻为空，则该空<b>下方</b>均不能填。</item>
/// </list>
///
/// <para><b>坐标</b>：本方法在 canonical（规范化）图形上调用；<paramref name="part"/> 是
/// <see cref="G5Precompute.MainCrystalTowerPart"/>（canonical 下恒为 q2）。</para>
/// </summary>
public static class G5CrystalFill
{
    /// <summary>填充晶体的颜色占位（判定只看格子类型，颜色不参与）。</summary>
    public const char FillColor = 'r';

    /// <summary>
    /// 在 <paramref name="part"/> 列上从上往下填晶体，返回「填完并去掉最底层」的图形。
    /// </summary>
    public static G5CrystalFillResult Fill(ShapeDocument shape, int part, int topLayer)
    {
        int layers = shape.LayerCount;
        int parts = shape.PartCount;

        if (part < 0 || part >= parts || layers <= 0)
        {
            return new G5CrystalFillResult(
                shape.Clone(),
                0,
                new[] { "填充晶体：列越界，跳过。" });
        }

        int top = Math.Min(topLayer, layers - 1);

        // ── 条件 4/5/6 的纵向禁填区间（只看原图的原生格子）
        int banAboveFrom = int.MaxValue; // 层号 >= banAboveFrom 一律不能填
        int banBelowUntil = -1;          // 层号 <= banBelowUntil 一律不能填

        for (int layer = 0; layer <= top; layer++)
        {
            CellType cell = shape[layer, part].Type;

            // 条件 4：非顶针非空的块，上方相邻是顶针 ⇒ 该顶针上方均不能填
            if (cell is CellType.Shape or CellType.Crystal &&
                layer + 1 <= top &&
                shape[layer + 1, part].Type == CellType.Pin)
            {
                banAboveFrom = Math.Min(banAboveFrom, layer + 2);
            }

            // 条件 5：原生晶体，上方相邻为空 ⇒ 该空上方均不能填
            if (cell == CellType.Crystal &&
                (layer + 1 > top || shape[layer + 1, part].Type == CellType.Empty))
            {
                banAboveFrom = Math.Min(banAboveFrom, layer + 2);
            }

            // 条件 6：原生晶体，下方相邻为空 ⇒ 该空下方均不能填
            if (cell == CellType.Crystal &&
                (layer - 1 < 0 || shape[layer - 1, part].Type == CellType.Empty))
            {
                banBelowUntil = Math.Max(banBelowUntil, layer - 2);
            }
        }

        ShapeDocument result = shape.Clone();

        int filled = 0;

        for (int layer = top; layer >= 0; layer--)
        {
            // 条件 1：不为空的位置不能填
            if (shape[layer, part].Type != CellType.Empty)
            {
                continue;
            }

            // 条件 4/5/6
            if (layer >= banAboveFrom || layer <= banBelowUntil)
            {
                continue;
            }

            // 条件 2：上下左右有相邻原生晶体
            if (HasAdjacentNativeCrystal(shape, layer, part))
            {
                continue;
            }

            // 条件 3：下方全为空
            if (ColumnBelowAllEmpty(shape, layer, part))
            {
                continue;
            }

            result[layer, part] = ShapeCell.Crystal(FillColor);
            filled++;
        }

        // 填完去掉最底层：只移除**本次填在 z0 的晶体**（不碰前态原有的块，
        // 否则前态会被破坏，后面堆 stack 就对不上目标）。
        int removedBottom = 0;

        for (int column = 0; column < parts; column++)
        {
            if (shape[0, column].Type != CellType.Empty)
            {
                continue;
            }

            if (result[0, column].Type == CellType.Crystal)
            {
                result[0, column] = ShapeCell.Empty();
                removedBottom++;
            }
        }

        var notes = new List<string>
        {
            $"填充晶体：列 q{part}，填 {filled} 格；去掉最底层 {removedBottom} 格。"
        };

        return new G5CrystalFillResult(result, filled, notes);
    }

    /// <summary>条件 2：上下左右是否有相邻的原生晶体。</summary>
    private static bool HasAdjacentNativeCrystal(ShapeDocument shape, int layer, int part)
    {
        if (LayerCellIsCrystal(shape, layer + 1, part) ||
            LayerCellIsCrystal(shape, layer - 1, part))
        {
            return true;
        }

        int parts = shape.PartCount;

        int left = ((part - 1) % parts + parts) % parts;
        int right = (part + 1) % parts;

        return LayerCellIsCrystal(shape, layer, left) ||
               LayerCellIsCrystal(shape, layer, right);
    }

    private static bool LayerCellIsCrystal(ShapeDocument shape, int layer, int part)
    {
        if (layer < 0 || layer >= shape.LayerCount)
        {
            return false;
        }

        return shape[layer, part].Type == CellType.Crystal;
    }

    /// <summary>条件 3：该列下方（同象限，层 0..layer−1）是不是全为空。</summary>
    private static bool ColumnBelowAllEmpty(ShapeDocument shape, int layer, int part)
    {
        for (int below = 0; below < layer; below++)
        {
            if (shape[below, part].Type != CellType.Empty)
            {
                return false;
            }
        }

        return true;
    }
}
