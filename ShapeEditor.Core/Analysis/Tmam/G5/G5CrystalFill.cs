using System.Text;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>填充实现选择：旧通用 fill / 4q5l 打表 FastFill。</summary>
public enum G5FillMode
{
    Old,
    Fast
}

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
        int secondFillableCount = 0,
        string? connectivity = null,
        string? supplement = null)
    {
        Success = success;
        Shape = shape;
        FilledCount = filledCount;
        Note = note;
        Error = error;
        FillableCount = fillableCount;
        VisitedCount = visitedCount;
        SecondFillableCount = secondFillableCount;
        ConnectivityNote = connectivity ?? string.Empty;
        SupplementNote = supplement ?? string.Empty;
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

    /// <summary>FastFill 连通性检查的诊断文本（旧 Fill 为空）。</summary>
    public string ConnectivityNote { get; }

    /// <summary>FastFill q2 L1 补充填充的诊断文本（未触发为空）。</summary>
    public string SupplementNote { get; }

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
    private static readonly int[] SideParts = { 1, 3 };

    /// <summary>
    /// 4q5l 打表版 FastFill：不做去底层 / 下移，直接用绝对层号；
    /// q0 只走 L1→L2，q1/q3 走 L1→L3，q2 从 L4→L1。旧 <see cref="Fill"/> 保留作对照。
    /// </summary>
    public static G5CrystalFillResult FastFill(ShapeDocument shape, int part = 2)
    {
        return FastFillCore(shape, part, trace: null);
    }

    /// <summary>FastFill 的逐格诊断文本（单图形调试用）。</summary>
    public static string FastFillTrace(ShapeDocument shape, int part = 2)
    {
        var trace = new List<string>();

        FastFillCore(shape, part, trace);

        return string.Join(Environment.NewLine, trace);
    }

    private static G5CrystalFillResult FastFillCore(
        ShapeDocument shape,
        int part,
        List<string>? trace)
    {
        void Log(string line)
        {
            trace?.Add(line);
        }

        if (shape.LayerCount != 5 || shape.PartCount != 4)
        {
            return G5CrystalFillResult.Fail(
                shape,
                $"FastFill 只支持 4q5l（当前 {shape.PartCount}q{shape.LayerCount}l）。");
        }

        if (part != 2)
        {
            return G5CrystalFillResult.Fail(
                shape,
                $"FastFill 只支持主列 q2（当前 q{part}）。");
        }

        ShapeDocument result = shape.Clone();

        var filledQ = new bool[5, 4];

        int count = 0;

        // q0：只处理 L1 → L2，且带表里的两条新前提；q0 没有 L3 规则。
        {
            const int index = 0;

            bool l1Empty = result[1, index].Type == CellType.Empty;
            bool l1LeftC = IsCrystal(shape, 1, index - 1);
            bool l1RightC = IsCrystal(shape, 1, index + 1);
            bool l1Pin = result[0, index].Type == CellType.Pin;
            bool l1Prereq =
                result[2, index].Type == CellType.Shape ||
                result[3, index].Type == CellType.Shape;
            bool l1Fill = l1Empty && !l1LeftC && !l1RightC && l1Pin && l1Prereq;

            Log(
                $"q0 L1: empty={l1Empty}, 左邻原生c={l1LeftC}, 右邻原生c={l1RightC}, " +
                $"L0=P={l1Pin}, L2/L3=T={l1Prereq} ⇒ {(l1Fill ? "填" : "不填")}");

            if (l1Fill)
            {
                result[1, index] = Crystal();
                filledQ[1, index] = true;
                count++;
            }

            bool l2Empty = result[2, index].Type == CellType.Empty;
            bool l2LeftC = IsCrystal(shape, 2, index - 1);
            bool l2RightC = IsCrystal(shape, 2, index + 1);
            bool l2FillSupport = filledQ[1, index];
            bool l2ShapePin =
                result[1, index].Type == CellType.Shape &&
                result[0, index].Type == CellType.Pin;
            bool l2PinPin =
                result[0, index].Type == CellType.Pin &&
                result[1, index].Type == CellType.Pin;
            bool l2EmptyShape =
                result[0, index].Type == CellType.Empty &&
                result[1, index].Type == CellType.Shape;
            bool l2Prereq = result[3, index].Type == CellType.Shape;
            bool l2Fill =
                l2Empty && !l2LeftC && !l2RightC &&
                (l2FillSupport || l2ShapePin || l2PinPin || l2EmptyShape) &&
                l2Prereq;

            Log(
                $"q0 L2: empty={l2Empty}, 左邻原生c={l2LeftC}, 右邻原生c={l2RightC}, " +
                $"L1填={l2FillSupport}, T+P={l2ShapePin}, P+P={l2PinPin}, 空+T={l2EmptyShape}, " +
                $"L3=T={l2Prereq} ⇒ {(l2Fill ? "填" : "不填")}");

            if (l2Fill)
            {
                result[2, index] = Crystal();
                filledQ[2, index] = true;
                count++;
            }
        }

        // q1 / q3：保持原表 L1 → L2 → L3（从下往上）；L0 永不填。
        foreach (int index in SideParts)
        {
            // L1qx
            bool l1Empty = result[1, index].Type == CellType.Empty;
            bool l1LeftC = IsCrystal(shape, 1, index - 1);
            bool l1RightC = IsCrystal(shape, 1, index + 1);
            bool l1Pin = result[0, index].Type == CellType.Pin;
            bool l1Fill = l1Empty && !l1LeftC && !l1RightC && l1Pin;

            Log(
                $"L1q{index}: empty={l1Empty}, 左邻原生c={l1LeftC}, 右邻原生c={l1RightC}, " +
                $"L0=P={l1Pin} ⇒ {(l1Fill ? "填" : "不填")}");

            if (l1Fill)
            {
                result[1, index] = Crystal();
                filledQ[1, index] = true;
                count++;
            }

            // L2qx
            bool l2Empty = result[2, index].Type == CellType.Empty;
            bool l2LeftC = IsCrystal(shape, 2, index - 1);
            bool l2RightC = IsCrystal(shape, 2, index + 1);

            bool l2FillSupport = filledQ[1, index];
            bool l2ShapePin =
                result[1, index].Type == CellType.Shape &&
                result[0, index].Type == CellType.Pin;
            bool l2PinPin =
                result[0, index].Type == CellType.Pin &&
                result[1, index].Type == CellType.Pin;
            bool l2EmptyShape =
                result[0, index].Type == CellType.Empty &&
                result[1, index].Type == CellType.Shape;

            bool l2Fill =
                l2Empty && !l2LeftC && !l2RightC &&
                (l2FillSupport || l2ShapePin || l2PinPin || l2EmptyShape);

            Log(
                $"L2q{index}: empty={l2Empty}, 左邻原生c={l2LeftC}, 右邻原生c={l2RightC}, " +
                $"L1填={l2FillSupport}, T+P={l2ShapePin}, P+P={l2PinPin}, 空+T={l2EmptyShape} " +
                $"⇒ {(l2Fill ? "填" : "不填")}");

            if (l2Fill)
            {
                result[2, index] = Crystal();
                filledQ[2, index] = true;
                count++;
            }

            // L3qx
            bool l3BranchFilled = filledQ[2, index];
            bool l3BranchTTP =
                result[2, index].Type == CellType.Shape &&
                result[1, index].Type == CellType.Shape &&
                result[0, index].Type == CellType.Pin;
            bool l3BranchTPP =
                result[2, index].Type == CellType.Shape &&
                result[1, index].Type == CellType.Pin &&
                result[0, index].Type == CellType.Pin;
            bool l3BranchPPP =
                result[2, index].Type == CellType.Pin &&
                result[1, index].Type == CellType.Pin &&
                result[0, index].Type == CellType.Pin;
            bool l3BranchTTEmpty =
                result[2, index].Type == CellType.Shape &&
                result[1, index].Type == CellType.Shape &&
                result[0, index].Type == CellType.Empty;
            bool l3BranchTEmptyEmpty =
                result[2, index].Type == CellType.Shape &&
                result[1, index].Type == CellType.Empty &&
                result[0, index].Type == CellType.Empty;
            bool l3BranchTCP =
                result[2, index].Type == CellType.Shape &&
                result[1, index].Type == CellType.Crystal &&
                result[0, index].Type == CellType.Pin;
            bool l3BranchTEmptyP =
                result[2, index].Type == CellType.Shape &&
                result[1, index].Type == CellType.Empty &&
                result[0, index].Type == CellType.Pin;

            bool l3Support =
                l3BranchFilled ||
                l3BranchTTP ||
                l3BranchTPP ||
                l3BranchPPP ||
                l3BranchTTEmpty ||
                l3BranchTEmptyEmpty ||
                l3BranchTCP ||
                l3BranchTEmptyP;

            bool l3Empty = result[3, index].Type == CellType.Empty;
            bool l3LeftC = IsCrystal(shape, 3, index - 1);
            bool l3RightC = IsCrystal(shape, 3, index + 1);
            bool l3LeftBelowC = IsCrystal(shape, 2, index - 1);
            bool l3RightBelowC = IsCrystal(shape, 2, index + 1);
            bool l3Fill =
                l3Empty && !l3LeftC && !l3RightC &&
                !l3LeftBelowC && !l3RightBelowC && l3Support;

            Log(
                $"L3q{index}: empty={l3Empty}, L3左/右原生c={l3LeftC}/{l3RightC}, " +
                $"L2左/右原生c={l3LeftBelowC}/{l3RightBelowC}, L2填={l3BranchFilled}, " +
                $"分支 TTP={l3BranchTTP} TPP={l3BranchTPP} PPP={l3BranchPPP} " +
                $"TT空={l3BranchTTEmpty} T空空={l3BranchTEmptyEmpty} " +
                $"TcP={l3BranchTCP} T空P={l3BranchTEmptyP}, 总支撑={l3Support} " +
                $"⇒ {(l3Fill ? "填" : "不填")}");

            if (l3Fill)
            {
                result[3, index] = Crystal();
                filledQ[3, index] = true;
                count++;
            }
        }

        // q2：L4 → L3 → L2 → L1（从上往下）。
        bool q2L4Empty = result[4, 2].Type == CellType.Empty;
        bool q2L4LeftC = IsCrystal(shape, 4, 1);
        bool q2L4RightC = IsCrystal(shape, 4, 3);
        bool q2L4Fill = q2L4Empty && !q2L4LeftC && !q2L4RightC;

        Log(
            $"q2 L4: empty={q2L4Empty}, 左/右原生c={q2L4LeftC}/{q2L4RightC} " +
            $"⇒ {(q2L4Fill ? "填" : "不填")}");

        if (q2L4Fill)
        {
            result[4, 2] = Crystal();
            filledQ[4, 2] = true;
            count++;
        }

        for (int layer = 3; layer >= 1; layer--)
        {
            int above = layer + 1;

            bool q2Empty = result[layer, 2].Type == CellType.Empty;
            bool q2LeftC = IsCrystal(shape, layer, 1);
            bool q2RightC = IsCrystal(shape, layer, 3);
            bool q2AboveFilled = filledQ[above, 2];
            bool q2Fill = q2Empty && !q2LeftC && !q2RightC && q2AboveFilled;

            Log(
                $"q2 L{layer}: empty={q2Empty}, 左/右原生c={q2LeftC}/{q2RightC}, " +
                $"上层 q2 填={q2AboveFilled} ⇒ {(q2Fill ? "填" : "不填")}");

            if (q2Fill)
            {
                result[layer, 2] = Crystal();
                filledQ[layer, 2] = true;
                count++;
            }
        }

        // q2 列填完后，对 q2 L1 做一次补充填充（如果之前没填）。
        bool l1q2Empty = result[1, 2].Type == CellType.Empty;
        bool l0q2Pin = result[0, 2].Type == CellType.Pin;
        bool l1q2Filled = filledQ[1, 2];
        string supplementNote = string.Empty;

        if (l1q2Empty && l0q2Pin && !l1q2Filled)
        {
            result[1, 2] = Crystal();
            filledQ[1, 2] = true;
            count++;

            supplementNote = "q2 L1 补充（q2 填充后）：L1q2 空 ∧ L0q2=P ⇒ 填 1 颗";
            Log(supplementNote);
        }

        // ④ 填充连通性校验：先算 c12/c32/c01/c03，再按三条规则用同一批关系撤销。
        //    q0 本来只填 L1/L2，统一公式里 L3 项自然为 false。
        bool HasFill(int x)
        {
            return filledQ[1, x] || filledQ[2, x] || filledQ[3, x];
        }

        bool Conn(int a, int b)
        {
            if (!HasFill(a) && !HasFill(b))
            {
                return true;
            }

            return (filledQ[3, a] && filledQ[3, b]) ||
                   (filledQ[2, a] && filledQ[2, b]) ||
                   (filledQ[1, a] && filledQ[1, b]);
        }

        bool c12 = Conn(1, 2);
        bool c32 = Conn(3, 2);
        bool c01 = Conn(0, 1);
        bool c03 = Conn(0, 3);

        int connectivityUndone = 0;
        var revoked = new List<string>();

        int Revoke(int column, int highestLayer)
        {
            int removed = 0;

            for (int layer = 1; layer <= highestLayer; layer++)
            {
                if (!filledQ[layer, column])
                {
                    continue;
                }

                result[layer, column] = ShapeCell.Empty();
                filledQ[layer, column] = false;
                count--;
                removed++;
            }

            connectivityUndone += removed;

            if (removed > 0)
            {
                revoked.Add($"q{column}({removed} 格)");
            }

            return removed;
        }

        bool revokeQ0 = false;
        bool revokeQ1 = false;
        bool revokeQ3 = false;

        if (!c12 && !c01)
        {
            revokeQ1 = true;
        }

        if (!c32 && !c03)
        {
            revokeQ3 = true;
        }

        if (!c01 && !c03)
        {
            revokeQ0 = true;
        }

        if (!c01 && !c32)
        {
            revokeQ0 = true;
            revokeQ3 = true;
        }

        if (!c03 && !c12)
        {
            revokeQ0 = true;
            revokeQ1 = true;
        }

        if (revokeQ0)
        {
            Revoke(0, 2);
        }

        if (revokeQ1)
        {
            Revoke(1, 3);
        }

        if (revokeQ3)
        {
            Revoke(3, 3);
        }

        string revokedText = revoked.Count == 0
            ? "无撤销"
            : "撤销 " + string.Join("、", revoked);

        string connectivityNote =
            $"c12={(c12 ? 1 : 0)} c32={(c32 ? 1 : 0)} " +
            $"c01={(c01 ? 1 : 0)} c03={(c03 ? 1 : 0)} ⇒ {revokedText}";

        Log("连通检查：" + connectivityNote);

        // ② 去掉最底层、整体下移一层（5 层不变，新 L4 为空）。
        var shifted = new ShapeDocument(5, 4);

        for (int layer = 0; layer < 4; layer++)
        {
            for (int index = 0; index < 4; index++)
            {
                shifted[layer, index] = result[layer + 1, index].Clone();
            }
        }

        // ③ 新顶层 q2 再补一颗：套 q2 的 L4 规则；不满足就不填（不报失败）。
        bool topFilled = false;

        bool topEmpty = shifted[4, 2].Type == CellType.Empty;
        bool topLeftC = IsCrystal(shifted, 4, 1);
        bool topRightC = IsCrystal(shifted, 4, 3);
        bool topFill = topEmpty && !topLeftC && !topRightC;

        Log(
            $"下移后新 L4q2: empty={topEmpty}, 左/右c={topLeftC}/{topRightC} " +
            $"⇒ {(topFill ? "补 1 颗" : "不补")}");

        if (topFill)
        {
            shifted[4, 2] = Crystal();
            count++;
            topFilled = true;
        }

        return new G5CrystalFillResult(
            true,
            shifted,
            count,
            $"FastFill（4q5l 打表）：共 {count} 格（q0 L1→L2，q1/q3 L1→L3，q2 L4→L1；" +
            $"已去底层下移；新顶层 q2 {(topFilled ? "补 1 颗" : "未补")}" +
            (connectivityUndone > 0 ? $"；连通检查撤销 {connectivityUndone} 格" : string.Empty) +
            "）。",
            string.Empty,
            connectivity: connectivityNote,
            supplement: supplementNote);
    }

    private static bool IsCrystal(ShapeDocument shape, int layer, int part)
    {
        return shape[layer, Wrap(part, shape.PartCount)].Type == CellType.Crystal;
    }

    private static int Wrap(int index, int parts)
    {
        int wrapped = index % parts;

        return wrapped < 0 ? wrapped + parts : wrapped;
    }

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

    /// <summary>
    /// 诊断用：解释 Fill(shape, part) 的列选择 / BFS 可达性 / 每格命中的禁填规则。
    /// 只读，不改变任何 Fill 行为。
    /// </summary>
    public static string ExplainFill(ShapeDocument shape, int part)
    {
        int layers = shape.LayerCount;
        int parts = shape.PartCount;
        int top = layers - 1;

        bool[,] native = NativeCrystals(shape);
        bool[,] fillable = ComputeFillable(shape, native);
        bool[,] reached = new bool[layers, parts];

        var queue = new Queue<(int Layer, int Part)>();

        if (fillable[top, part])
        {
            reached[top, part] = true;
            queue.Enqueue((top, part));
        }

        while (queue.Count > 0)
        {
            (int layer, int currentPart) = queue.Dequeue();

            foreach ((int nextLayer, int nextPart) in Neighbours(layer, currentPart, layers, parts))
            {
                if (nextLayer < 1 || nextLayer >= layers ||
                    reached[nextLayer, nextPart] ||
                    !fillable[nextLayer, nextPart])
                {
                    continue;
                }

                if (nextLayer == layer && shape.IsLayerEmpty(layer))
                {
                    continue;
                }

                reached[nextLayer, nextPart] = true;
                queue.Enqueue((nextLayer, nextPart));
            }
        }

        var builder = new StringBuilder();

        builder.AppendLine(
            $"Fill 选列 q{part}；顶 L{top}；静态可填 {Count(fillable)} 格；BFS 填 {Count(reached)} 格。");

        for (int column = 0; column < parts; column++)
        {
            builder.Append($"q{column}：");

            for (int layer = layers - 1; layer >= 1; layer--)
            {
                CellType type = shape[layer, column].Type;

                if (type != CellType.Empty)
                {
                    builder.Append($" L{layer}={type}");
                    continue;
                }

                if (reached[layer, column])
                {
                    builder.Append($" L{layer}=BFS填");
                    continue;
                }

                if (!fillable[layer, column])
                {
                    builder.Append($" L{layer}=禁填[{BlockingRules(native, shape, layer, column)}]");
                    continue;
                }

                builder.Append($" L{layer}=可填但BFS未达");
            }

            builder.AppendLine("（L0 永不填）");
        }

        return builder.ToString();
    }

    private static string BlockingRules(bool[,] native, ShapeDocument shape, int layer, int part)
    {
        var hits = new List<string>();

        if (shape[layer, part].Type != CellType.Empty)
        {
            hits.Add("①非空");
        }

        foreach ((int otherLayer, int otherPart) in Neighbours(
                     layer, part, shape.LayerCount, shape.PartCount))
        {
            if ((otherLayer >= 0 && otherLayer < shape.LayerCount) &&
                native[otherLayer, otherPart])
            {
                hits.Add("②邻原生晶体");
                break;
            }
        }

        bool belowEmpty = true;

        for (int other = layer - 1; other >= 0; other--)
        {
            if (shape[other, part].Type != CellType.Empty)
            {
                belowEmpty = false;
                break;
            }
        }

        if (belowEmpty)
        {
            hits.Add("③下方全空");
        }

        if (layer + 1 < shape.LayerCount &&
            shape[layer + 1, part].Type == CellType.Pin)
        {
            hits.Add("④上方顶针");
        }

        for (int other = layer - 1; other >= 0; other--)
        {
            CellType type = shape[other, part].Type;

            if (type == CellType.Empty)
            {
                continue;
            }

            if (type == CellType.Pin &&
                other - 1 >= 0 &&
                shape[other - 1, part].Type is CellType.Shape or CellType.Crystal)
            {
                hits.Add("④b顶针传播");
            }

            break;
        }

        if (layer - 2 >= 0 &&
            native[layer - 2, part] &&
            shape[layer - 1, part].Type == CellType.Empty)
        {
            hits.Add("⑤下方隔空晶体");
        }

        if (layer + 2 < shape.LayerCount &&
            native[layer + 2, part] &&
            shape[layer + 1, part].Type == CellType.Empty)
        {
            hits.Add("⑥上方隔空晶体");
        }

        return hits.Count == 0 ? "无" : string.Join("、", hits);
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
