using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>填充晶体的结果。</summary>
public sealed class G5CrystalFillResult
{
    public G5CrystalFillResult(
        bool success,
        ShapeDocument shape,
        int filledCount,
        string note,
        string error)
    {
        Success = success;
        Shape = shape;
        FilledCount = filledCount;
        Note = note;
        Error = error;
    }

    /// <summary>是否成功（顶层 / 新顶层 q2 不可填 ⇒ 失败）。</summary>
    public bool Success { get; }

    /// <summary>填充后的图形（失败时返回原图副本）。</summary>
    public ShapeDocument Shape { get; }

    /// <summary>填了几颗晶体。</summary>
    public int FilledCount { get; }

    /// <summary>说明。</summary>
    public string Note { get; }

    /// <summary>失败原因。</summary>
    public string Error { get; }

    /// <summary>失败结果。</summary>
    public static G5CrystalFillResult Fail(ShapeDocument shape, string error)
    {
        return new G5CrystalFillResult(false, shape.Clone(), 0, error, error);
    }
}

/// <summary>
/// 填充晶体（I3 / I4 共用，写死不可配置）。
///
/// <para>算法（用户确认版）：</para>
/// <list type="number">
/// <item>顶层 q2：不可填 ⇒ 失败；可填 ⇒ 填 1 颗；</item>
/// <item>往下逐层（到 L1，L0 不填）：该象限空 且 正上方是<b>本次填进去的晶体</b> ⇒ 填；</item>
/// <item>环邻接：在最下面那层已填层上，q3 空且可填 ⇒ 填 1 颗（q3 与 q0 相邻）；</item>
/// <item>无条件去掉最底层、整体下移一层，在新顶层 q2 再填 1 颗（不可填 ⇒ 失败）。</item>
/// </list>
///
/// <para>「可填」= 原 6 条禁填条件（非空 / 四邻原生晶体 / 下方全空 / 顶针上方 / 晶体上下空位）。</para>
/// </summary>
public static class G5CrystalFill
{
    /// <summary>在 <paramref name="part"/> 列上按算法填晶体。</summary>
    public static G5CrystalFillResult Fill(ShapeDocument shape, int part)
    {
        if (part < 0 || part >= shape.PartCount)
        {
            return G5CrystalFillResult.Fail(shape, $"象限 q{part} 越界。");
        }

        int layers = shape.LayerCount;

        if (HighestNonEmptyLayer(shape) < 0)
        {
            return G5CrystalFillResult.Fail(shape, "空图没法填充。");
        }

        // ① 从「文档顶层」开始（即使那层现在是空的，也先填一颗）。
        int top = layers - 1;

        var result = shape.Clone();
        var filled = new bool[layers, shape.PartCount];

        // 原生晶体（只有原图里的晶体才算；本次填的不算）
        var native = new bool[layers, shape.PartCount];

        for (int layer = 0; layer < layers; layer++)
        {
            for (int index = 0; index < shape.PartCount; index++)
            {
                native[layer, index] = shape[layer, index].Type == CellType.Crystal;
            }
        }

        // ① 顶层 q2
        if (!CanFill(native, result, top, part))
        {
            return G5CrystalFillResult.Fail(shape, $"顶层 z{top} q{part} 不可填。");
        }

        result[top, part] = Crystal();
        filled[top, part] = true;

        int count = 1;

        // ② 往下逐层（到 L1，L0 不填）
        for (int layer = top - 1; layer >= 1; layer--)
        {
            if (result[layer, part].Type != CellType.Empty ||
                !filled[layer + 1, part] ||
                !CanFill(native, result, layer, part))
            {
                continue;
            }

            result[layer, part] = Crystal();
            filled[layer, part] = true;
            count++;
        }

        // ②b 环邻接：最下面那层「原本就有内容」的已填层，q3 空且可填 ⇒ 填 1 颗
        for (int layer = 1; layer <= top; layer++)
        {
            if (!filled[layer, part] || shape.IsLayerEmpty(layer))
            {
                continue;
            }

            int neighbour = (part + 1) % shape.PartCount;

            if (result[layer, neighbour].Type == CellType.Empty &&
                CanFill(native, result, layer, neighbour))
            {
                result[layer, neighbour] = Crystal();
                filled[layer, neighbour] = true;
                count++;
                break;
            }
        }

        // ③ 去掉最底层、整体下移一层，在新顶层再填 1 颗（原生晶体网格一起下移）
        var shiftedNative = new bool[layers, shape.PartCount];

        for (int layer = 0; layer < layers - 1; layer++)
        {
            for (int index = 0; index < shape.PartCount; index++)
            {
                shiftedNative[layer, index] = native[layer + 1, index];
            }
        }

        var shifted = new ShapeDocument(layers, shape.PartCount);

        for (int layer = 0; layer < layers - 1; layer++)
        {
            for (int index = 0; index < shape.PartCount; index++)
            {
                shifted[layer, index] = result[layer + 1, index].Clone();
            }
        }

        int newTop = layers - 1;

        if (!CanFill(shiftedNative, shifted, newTop, part))
        {
            return G5CrystalFillResult.Fail(shape, $"下移后的新顶层 z{newTop} q{part} 不可填。");
        }

        shifted[newTop, part] = Crystal();
        count++;

        return new G5CrystalFillResult(
            true,
            shifted,
            count,
            $"填充晶体：列 q{part}，共 {count} 格（顶层填、下移后再填）。",
            string.Empty);
    }

    /// <summary>最高非空层（没有返回 −1）。</summary>
    public static int HighestNonEmptyLayer(ShapeDocument shape)
    {
        for (int layer = shape.LayerCount - 1; layer >= 0; layer--)
        {
            if (!shape.IsLayerEmpty(layer))
            {
                return layer;
            }
        }

        return -1;
    }

    /// <summary>6 条禁填条件（任一命中即不可填）。</summary>
    public static bool CanFill(
        bool[,] native,
        ShapeDocument current,
        int layer,
        int part)
    {
        if (layer < 0 || layer >= current.LayerCount ||
            part < 0 || part >= current.PartCount)
        {
            return false;
        }

        // ① 非空
        if (current[layer, part].Type != CellType.Empty)
        {
            return false;
        }

        // ② 四邻有原生晶体（原图里就是晶体，不是我们填的）
        foreach (int neighbour in Neighbours(current, layer, part))
        {
            if (native[neighbour / current.PartCount, neighbour % current.PartCount])
            {
                return false;
            }
        }

        // ③ 下方全是空
        bool belowEmpty = true;

        for (int other = layer - 1; other >= 0; other--)
        {
            if (current[other, part].Type != CellType.Empty)
            {
                belowEmpty = false;
                break;
            }
        }

        if (belowEmpty)
        {
            return false;
        }

        // ④ 正上方是顶针 ⇒ 不能再填（顶针上方禁填）
        if (layer + 1 < current.LayerCount &&
            current[layer + 1, part].Type == CellType.Pin)
        {
            return false;
        }

        // ⑤ 正上方是**原生**晶体、再上面是空 ⇒ 晶体上方空位禁填
        //    （本次填进去的晶体不算：填充本来就要贴着它们往下走）
        if (layer + 1 < current.LayerCount &&
            native[layer + 1, part] &&
            layer + 2 < current.LayerCount &&
            current[layer + 2, part].Type == CellType.Empty)
        {
            return false;
        }

        // ⑥ 正下方是**原生**晶体、再下面是空 ⇒ 晶体下方空位禁填
        if (layer - 1 >= 0 &&
            native[layer - 1, part] &&
            layer - 2 >= 0 &&
            current[layer - 2, part].Type == CellType.Empty)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// 四邻：上下（同象限、相邻层）+ <b>环邻接 q3 ↔ q0</b>（象限环的接缝）。
    /// </summary>
    private static IEnumerable<int> Neighbours(ShapeDocument shape, int layer, int part)
    {
        int parts = shape.PartCount;

        foreach (int offset in new[] { -1, 1 })
        {
            int other = layer + offset;

            if (other >= 0 && other < shape.LayerCount)
            {
                yield return other * parts + part;
            }
        }

        // 环邻接：q3 的左右邻居里有 q0，q0 的左右邻居里有 q3。
        if (part == parts - 1)
        {
            yield return layer * parts;
        }
        else if (part == 0)
        {
            yield return layer * parts + (parts - 1);
        }
    }

    /// <summary>晶体格子。</summary>
    private static ShapeCell Crystal()
    {
        return ShapeCell.Crystal('r');
    }
}
