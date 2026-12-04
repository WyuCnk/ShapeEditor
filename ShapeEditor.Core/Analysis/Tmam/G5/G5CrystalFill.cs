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
/// <item><b>竖直蔓延</b>：某空位可填，且正上方相邻格是<b>本次填进去的晶体</b> ⇒ 填；</item>
/// <item><b>同层连通</b>：与本次已填晶体同层连通（左右环邻接 q±1，路径上全部可填）的空位 ⇒ 也填；</item>
/// <item>无条件去掉最底层、整体下移一层，在新顶层 q2 再填 1 颗（不可填 ⇒ 失败）。</item>
/// </list>
///
/// <para>①② 对所有象限生效（不再只对主列 q2）：从已填晶体出发做连通填充，
/// 竖直只往下、同层向<b>左右两个方向</b>（q−1 / q+1，环邻接）扩散；
/// 非主列（如 q3 / q1）填上以后也会继续往下长。</para>
///
/// <para>「可填」= 原 6 条禁填条件（非空 / 四邻原生晶体 / 下方全空 / 顶针上方 / 晶体上下空位）。
/// 横向蔓延的目的格按<b>左右两个环邻接</b>算四邻（q1 旁边的 q0 是原生晶体就填不了）；
/// 竖直蔓延保持原口径（环邻接只认 q3 ↔ q0 接缝）。
/// 同层连通只在<b>原本有内容的层</b>上扩散：文档顶层可能只是一层用来起头的空层，
/// 起始种子不往旁边的空层里横向铺开。</para>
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

        int count = 1;

        // 本次填进去的晶体（只有它们能触发蔓延；原生晶体不算）。
        var filled = new bool[layers, shape.PartCount];
        filled[top, part] = true;

        // ② 连通填充：从已填晶体出发，竖直只往下，同层向左右两个环邻接方向扩散。
        //     用队列而不是按列向下扫：q3 / q1 这类非主列填上以后，也要能继续往下蔓延
        //     （旧实现只把「正上方是本次晶体」用在 q2 上，所以其他象限会漏填）。
        var queue = new Queue<(int Layer, int Part)>();
        queue.Enqueue((top, part));

        while (queue.Count > 0)
        {
            (int layer, int currentPart) = queue.Dequeue();

            // 规则 1：竖直蔓延——正上方就是本次填进去的晶体 ⇒ 当前空位可填就填。
            // 对所有象限生效；只蔓延到 L1，L0 不填。
            TryFill(layer - 1, currentPart);

            // 规则 2：同层连通——向左右两侧的环邻接（q±1）扩散（路径上全部可填）。
            // 原本没有内容的层不横向铺开：文档顶层可能只是起始种子的落脚点。
            if (!shape.IsLayerEmpty(layer))
            {
                int parts = shape.PartCount;

                TryFill(layer, (currentPart + parts - 1) % parts, lateral: true);
                TryFill(layer, (currentPart + 1) % parts, lateral: true);
            }
        }

        // 填一格并把它放进队列，让后续蔓延从这颗新晶体继续。
        // L0 不填（layer >= 1）；已填 / 非空 / 不可填都不填。
        // lateral：横向蔓延时目的格左右两侧的环邻接都要检查原生晶体。
        void TryFill(int layer, int index, bool lateral = false)
        {
            if (layer < 1 || layer >= layers ||
                index < 0 || index >= shape.PartCount ||
                filled[layer, index] ||
                result[layer, index].Type != CellType.Empty ||
                !CanFill(native, result, layer, index, lateral))
            {
                return;
            }

            result[layer, index] = Crystal();
            filled[layer, index] = true;
            count++;
            queue.Enqueue((layer, index));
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

    /// <summary>6 条禁填条件（任一命中即不可填）。</summary>
    /// <param name="lateral">
    /// true = 横向蔓延：目的格的<b>左右两个</b>环邻接都算进「四邻」；
    /// false = 竖直蔓延 / 起始种子：保持原口径（环邻接只认 q3 ↔ q0 接缝）。
    /// </param>
    public static bool CanFill(
        bool[,] native,
        ShapeDocument current,
        int layer,
        int part,
        bool lateral = false)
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
        foreach (int neighbour in Neighbours(current, layer, part, lateral))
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
    /// 四邻：上下（同象限、相邻层）+ <b>环邻接</b>。
    ///
    /// <para><paramref name="bothRingSides"/> = false 时环邻接只认 q3 ↔ q0 接缝
    /// （与原实现一致，主列竖直蔓延不会因为同层 q1 有原生晶体而被挡）；
    /// true 时左右两个环邻接都算（横向蔓延用，目的格两侧都要检查原生晶体）。</para>
    /// </summary>
    private static IEnumerable<int> Neighbours(
        ShapeDocument shape,
        int layer,
        int part,
        bool bothRingSides)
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

        if (parts <= 1)
        {
            yield break;
        }

        if (!bothRingSides)
        {
            // 原口径：环邻接只认 q3 ↔ q0 这一条接缝。
            if (part == parts - 1)
            {
                yield return layer * parts;
            }
            else if (part == 0)
            {
                yield return layer * parts + (parts - 1);
            }

            yield break;
        }

        // 横向蔓延：同层左右各一个象限（q±1），两侧都可能是原生晶体。
        int left = (part + parts - 1) % parts;
        int right = (part + 1) % parts;

        yield return layer * parts + left;

        if (right != left)
        {
            yield return layer * parts + right;
        }
    }

    /// <summary>晶体格子。</summary>
    private static ShapeCell Crystal()
    {
        return ShapeCell.Crystal('r');
    }
}
