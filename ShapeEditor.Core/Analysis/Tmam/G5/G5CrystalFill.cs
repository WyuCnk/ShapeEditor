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
        string error,
        int fillableCount = 0,
        int visitedCount = 0,
        int secondFillableCount = 0)
    {
        Success = success;
        Shape = shape;
        FilledCount = filledCount;
        Note = note;
        Error = error;
        FillableCount = fillableCount;
        VisitedCount = visitedCount;
        SecondFillableCount = secondFillableCount;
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

    /// <summary>填充前静态标记为可填的格数（诊断用）。</summary>
    public int FillableCount { get; }

    /// <summary>BFS 访问过的格数（诊断用）。</summary>
    public int VisitedCount { get; }

    /// <summary>下移后重新静态标记的可填格数（诊断用）。</summary>
    public int SecondFillableCount { get; }

    /// <summary>失败结果。</summary>
    public static G5CrystalFillResult Fail(ShapeDocument shape, string error)
    {
        return new G5CrystalFillResult(false, shape.Clone(), 0, error, error);
    }
}

/// <summary>
/// 填充晶体（I3 / I4 共用，写死不可配置）。
///
/// <para>算法（用户确认的静态标记版）：</para>
/// <list type="number">
/// <item><b>静态标记</b>：在输入图形上对每个空位用 6 条禁填规则判一次，
///   得到 <c>fillable[L,q]</c>；四邻统一 = 上下同象限 + 左右两个环邻接（q±1）。
///   native 只取**输入图形**里的晶体，本次填的不算；</item>
/// <item><b>BFS 填充</b>：从文档最顶层 q2 出发，起点必须 fillable；
///   沿 4 邻接扩展，只填 fillable 且尚未填过的格；同层横向扩展只在
///   「输入图形原本非空的层」上发生（顶层空层只落起始一颗）；只填到 L1，L0 永不填；</item>
/// <item><b>下移后再标记</b>：无条件去掉最底层、整体下移一层；
///   对下移后的图形重新做一遍静态标记，在新顶层 q2 检查 fillable，
///   可填就填一颗，否则失败。</item>
/// <item><b>后处理</b>：最终结果里 L1q / L3q 都是本次填充、L2q 为空 ⇒ 撤销 L3q
///   （只处理 L3，不级联；原生晶体不算「本次填充」）。</item>
/// </list>
///
/// <para><b>关键约束</b>：fillable 只在填充前、下移后各算一次；
/// 填充过程中不再重算，BFS 只走标记好的格子。</para>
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
        int parts = shape.PartCount;

        if (HighestNonEmptyLayer(shape) < 0)
        {
            return G5CrystalFillResult.Fail(shape, "空图没法填充。");
        }

        int top = layers - 1;

        ShapeDocument result = shape.Clone();

        // ① 原生晶体：只取输入图形自身的晶体，本次填的不算。
        bool[,] native = NativeCrystals(shape);

        // ① 静态标记：填充前算一次，之后不再重算。
        bool[,] fillable = ComputeFillable(shape, native);

        int firstFillableCount = Count(fillable);

        if (!fillable[top, part])
        {
            return new G5CrystalFillResult(
                false,
                shape.Clone(),
                0,
                $"顶层 z{top} q{part} 不可填。",
                $"顶层 z{top} q{part} 不可填。",
                firstFillableCount);
        }

        result[top, part] = Crystal();

        var filled = new bool[layers, parts];
        filled[top, part] = true;

        int count = 1;
        int visited = 1;

        var queue = new Queue<(int Layer, int Part)>();
        queue.Enqueue((top, part));

        // ② BFS：只沿 4 邻接走；只填静态标记为 fillable 的格子。
        while (queue.Count > 0)
        {
            (int layer, int currentPart) = queue.Dequeue();

            foreach ((int nextLayer, int nextPart) in Neighbours(layer, currentPart, layers, parts))
            {
                // 只填到 L1；起点在顶层，向上越界直接跳过。
                if (nextLayer < 1 || nextLayer >= layers)
                {
                    continue;
                }

                // 同层横向扩散只在输入图形原本非空的层上发生。
                if (nextLayer == layer && shape.IsLayerEmpty(layer))
                {
                    continue;
                }

                if (filled[nextLayer, nextPart] || !fillable[nextLayer, nextPart])
                {
                    continue;
                }

                filled[nextLayer, nextPart] = true;
                result[nextLayer, nextPart] = Crystal();
                count++;
                visited++;
                queue.Enqueue((nextLayer, nextPart));
            }
        }

        // ④ 后处理（下移前坐标）：L1q / L3q 都是本次填充、L2q 为空 ⇒ 撤销 L3q。
        //    只处理 L3，不级联；原生晶体不算「本次填充」。
        int undone = 0;

        if (layers >= 4)
        {
            for (int index = 0; index < parts; index++)
            {
                if (filled[1, index] &&
                    result[2, index].Type == CellType.Empty &&
                    filled[3, index])
                {
                    result[3, index] = ShapeCell.Empty();
                    filled[3, index] = false;
                    count--;
                    undone++;
                }
            }
        }

        // ③ 去掉最底层、整体下移一层；原生晶体网格一起下移。
        var shiftedNative = new bool[layers, parts];

        for (int layer = 0; layer < layers - 1; layer++)
        {
            for (int index = 0; index < parts; index++)
            {
                shiftedNative[layer, index] = native[layer + 1, index];
            }
        }

        var shifted = new ShapeDocument(layers, parts);

        for (int layer = 0; layer < layers - 1; layer++)
        {
            for (int index = 0; index < parts; index++)
            {
                shifted[layer, index] = result[layer + 1, index].Clone();
            }
        }

        // ③ 对下移后的图形重新做一遍静态标记，再检查新顶层 q2。
        bool[,] secondFillable = ComputeFillable(shifted, shiftedNative);

        int secondFillableCount = Count(secondFillable);

        int newTop = layers - 1;

        if (!secondFillable[newTop, part])
        {
            return new G5CrystalFillResult(
                false,
                shape.Clone(),
                0,
                $"下移后的新顶层 z{newTop} q{part} 不可填。",
                $"下移后的新顶层 z{newTop} q{part} 不可填。",
                firstFillableCount,
                visited,
                secondFillableCount);
        }

        shifted[newTop, part] = Crystal();
        count++;

        string undoTail = undone == 0 ? string.Empty : $"；后处理撤销 {undone} 颗";

        return new G5CrystalFillResult(
            true,
            shifted,
            count,
            $"填充晶体：列 q{part}，共 {count} 格（顶层填、BFS、下移后再填；" +
            $"静态可填 {firstFillableCount}/{secondFillableCount}；BFS 访问 {visited} 格" +
            undoTail + "）。",
            string.Empty,
            firstFillableCount,
            visited,
            secondFillableCount);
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

    /// <summary>
    /// 单格可填判定（抬升条件 <c>fillable</c> 用）：<c>native</c> 取<b>当前图形自身的晶体</b>。
    /// 抬升阶段没有单独的「原图」，所以原生晶体就是此刻图上的晶体；
    /// 禁填规则仍走 <see cref="CanFill(bool[,], ShapeDocument, int, int)"/> 那一份。
    /// </summary>
    public static bool CanFill(ShapeDocument shape, int layer, int part)
    {
        return CanFill(NativeCrystals(shape), shape, layer, part);
    }

    /// <summary>图形自身的晶体掩码（native：原图里的晶体，不含本次填充的）。</summary>
    private static bool[,] NativeCrystals(ShapeDocument shape)
    {
        var native = new bool[shape.LayerCount, shape.PartCount];

        for (int layer = 0; layer < shape.LayerCount; layer++)
        {
            for (int part = 0; part < shape.PartCount; part++)
            {
                native[layer, part] = shape[layer, part].Type == CellType.Crystal;
            }
        }

        return native;
    }

    /// <summary>对整个图形做一次静态可填标记（填充前 / 下移后各一次）。</summary>
    private static bool[,] ComputeFillable(ShapeDocument shape, bool[,] native)
    {
        var fillable = new bool[shape.LayerCount, shape.PartCount];

        for (int layer = 0; layer < shape.LayerCount; layer++)
        {
            for (int part = 0; part < shape.PartCount; part++)
            {
                fillable[layer, part] = CanFill(native, shape, layer, part);
            }
        }

        return fillable;
    }

    private static int Count(bool[,] values)
    {
        int count = 0;

        foreach (bool value in values)
        {
            if (value)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// 6 条禁填条件（任一命中即不可填）。
    ///
    /// <para>四邻统一为「上下同象限 + 左右两个环邻接（q±1）」，
    /// 不再区分横向 / 竖直两套口径。</para>
    /// </summary>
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
        foreach ((int neighbourLayer, int neighbourPart) in
                 Neighbours(layer, part, current.LayerCount, current.PartCount))
        {
            if (native[neighbourLayer, neighbourPart])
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

        // ④b 顶针禁填传播（参考 BitFloodFillService.CannotFloodFill）：
        //     从 X-1 往下找第一个非空格 Y；Y 是顶针、且 Y-1 是普通/晶体 ⇒ X 禁填。
        //     顶针下方是顶针/空的不算。
        for (int other = layer - 1; other >= 0; other--)
        {
            CellType type = current[other, part].Type;

            if (type == CellType.Empty)
            {
                continue;
            }

            if (type == CellType.Pin &&
                other - 1 >= 0 &&
                current[other - 1, part].Type is CellType.Shape or CellType.Crystal)
            {
                return false;
            }

            break;
        }

        // ⑤ 晶体在下方两格（layer-2），中间（layer-1）是空 ⇒ 禁填 layer
        //    （晶体 Y、Y+1 为空 ⇒ Y+2 及更高都不能填；对目标 X：native[X-2] && X-1 为空）。
        if (layer - 2 >= 0 &&
            native[layer - 2, part] &&
            current[layer - 1, part].Type == CellType.Empty)
        {
            return false;
        }

        // ⑥ 晶体在上方两格（layer+2），中间（layer+1）是空 ⇒ 禁填 layer
        //    （晶体 Y、Y-1 为空 ⇒ Y-2 及更低都不能填；对目标 X：native[X+2] && X+1 为空）。
        if (layer + 2 < current.LayerCount &&
            native[layer + 2, part] &&
            current[layer + 1, part].Type == CellType.Empty)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// 四邻：上下（同象限、相邻层）+ 左右两个环邻接（q±1）。
    ///
    /// <para>统一口径：上下左右都算，不再分 lateral / seam 两套。</para>
    /// </summary>
    private static IEnumerable<(int Layer, int Part)> Neighbours(
        int layer,
        int part,
        int layers,
        int parts)
    {
        foreach (int offset in new[] { -1, 1 })
        {
            int other = layer + offset;

            if (other >= 0 && other < layers)
            {
                yield return (other, part);
            }
        }

        if (parts <= 1)
        {
            yield break;
        }

        int left = (part + parts - 1) % parts;
        int right = (part + 1) % parts;

        yield return (layer, left);

        if (right != left)
        {
            yield return (layer, right);
        }
    }

    /// <summary>晶体格子。</summary>
    private static ShapeCell Crystal()
    {
        return ShapeCell.Crystal('r');
    }
}
