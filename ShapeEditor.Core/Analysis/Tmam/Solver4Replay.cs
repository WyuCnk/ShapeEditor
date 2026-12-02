using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;

namespace ShapeEditor.Core.Analysis.Tmam;

/// <summary>
/// Solver4 节点的真实物理回放。
///
/// <para>
/// 「判定与构造同源」的唯一落地方式：<b>不相信配方自己记下来的中间产物</b>，
/// 而是从两个交换输入重新跑一遍 <see cref="ShapePhysics.Cut"/> 与
/// <see cref="ShapeExchange.Exchange"/>，逐格比对。
/// 半形原子则用真实 <see cref="ShapePhysics.Collapse"/> 复核稳定性，
/// 用 <see cref="ShapeSignature"/> 的规则 A 复核合法性。
/// </para>
/// </summary>
public static class Solver4Replay
{
    /// <summary>回放一个 <see cref="RecipeKind.Solver4Swap"/> 节点。</summary>
    public static void VerifySwap(
        Solver4SwapDetails details,
        ShapeDocument expected,
        List<string> errors)
    {
        VerifySwap(details, expected, details.Axis, errors);
    }

    /// <summary>
    /// 回放一个 <see cref="RecipeKind.Solver4Swap"/> 节点。
    ///
    /// <para>
    /// <paramref name="rotation"/> 是节点记录的 <see cref="Recipe.Rotation"/>：
    /// 真实交换输出在切点框架里，顺转这么多才等于节点快照
    /// <paramref name="expected"/>（原坐标系）。只有这一个节点需要按 Rotation
    /// 解释产物；它的上层 Stack / Pin 节点面对的已经是原坐标系里的形状。
    /// </para>
    /// </summary>
    public static void VerifySwap(
        Solver4SwapDetails details,
        ShapeDocument expected,
        int rotation,
        List<string> errors)
    {
        VerifySwap(details, expected, rotation, errors, verifyHalves: true);
    }

    /// <summary>
    /// 回放一个交换节点。<paramref name="verifyHalves"/> = false 时跳过两个半形本身的
    /// 原子校验 —— 调用方（<see cref="Replay.VerifyNode"/>）已经把这两个半形当作子节点
    /// 用真实的规则 A + 下落验过，并且比较过它们与 <c>details</c> 里的半形逐格相同。
    /// 只省掉重复工作，不改变任何判据。
    /// </summary>
    public static void VerifySwap(
        Solver4SwapDetails details,
        ShapeDocument expected,
        int rotation,
        List<string> errors,
        bool verifyHalves)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(errors);

        int start = errors.Count;

        // 1. 两个半形本身：规则 A + 真实一次下落不动。
        if (verifyHalves)
        {
            VerifyAtom(details.LeftHalf, "左半形", errors);
            VerifyAtom(details.RightHalf, "右半形", errors);
        }

        // 2. 脚手架输入：必须合法、稳定，且切一刀之后保留半逐格不变。
        VerifyAtom(details.LeftStart, "左交换输入", errors);
        VerifyAtom(details.RightStart, "右交换输入", errors);

        CutResult cutLeft = ShapePhysics.Cut(details.LeftStart);

        if (!cutLeft.Success || cutLeft.West is null)
        {
            errors.Add("左交换输入的真实 Cut 失败：" + (cutLeft.Error ?? "未知原因"));
        }
        else if (!ShapeOps.Same(cutLeft.West, details.LeftHalf))
        {
            errors.Add("左交换输入 Cut 之后与左半形不一致（脚手架没有完全切掉）。");
        }

        CutResult cutRight = ShapePhysics.Cut(details.RightStart);

        if (!cutRight.Success || cutRight.East is null)
        {
            errors.Add("右交换输入的真实 Cut 失败：" + (cutRight.Error ?? "未知原因"));
        }
        else if (!ShapeOps.Same(cutRight.East, details.RightHalf))
        {
            errors.Add("右交换输入 Cut 之后与右半形不一致（脚手架没有完全切掉）。");
        }

        /*
         * 3. 一次真实交换：所需输出必须逐格等于切点框架下的目标。
         *
         * ShapeExchange.Exchange 的定义就是「两个输入各 Cut 一次，再交叉 Merge」：
         *   waste   = Merge(Cut(first).East, Cut(second).West)
         *   product = Merge(Cut(first).West, Cut(second).East)
         * 上面已经拿到了两次 Cut 的结果，这里直接做同样的两次 Merge，
         * 与调用 Exchange 逐格等价（省掉 Exchange 内部重复的两次 Cut）。
         * 只有「层数不一致」时 Exchange 会先补层，那条分支退回原调用。
         */
        ShapeDocument? waste;
        ShapeDocument? product;

        if (cutLeft.Success && cutRight.Success &&
            cutLeft.West is not null && cutLeft.East is not null &&
            cutRight.West is not null && cutRight.East is not null &&
            details.LeftStart.LayerCount == details.RightStart.LayerCount)
        {
            waste = ShapeExchange.Merge(cutLeft.East, cutRight.West);
            product = ShapeExchange.Merge(cutLeft.West, cutRight.East);

            if (waste is null || product is null)
            {
                errors.Add("交换拼接失败。");
                return;
            }
        }
        else
        {
            (ShapeDocument? exchangedWaste, ShapeDocument? exchangedProduct, string? error) =
                ShapeExchange.Exchange(details.LeftStart, details.RightStart);

            waste = exchangedWaste;
            product = exchangedProduct;

            if (product is null)
            {
                errors.Add("交换失败：" + (error ?? "未知原因"));
                return;
            }
        }

        if (!ShapeOps.Same(product, details.Operand))
        {
            errors.Add("交换输出与切点框架下的目标不一致。");
        }

        if (details.Product is not null &&
            !ShapeOps.Same(product, details.Product))
        {
            errors.Add("交换输出与配方记录的产物不一致。");
        }

        // 4. 只在交换节点这里按 Rotation 解释产物：
        //    切点框架的交换输出顺转 rotation 个象限，必须逐格等于节点快照。
        if (!ShapeOps.Same(ShapeOps.Rotate(product, rotation), expected))
        {
            errors.Add(
                $"交换输出顺转 {rotation} 个象限后与节点产物不一致" +
                "（切点框架没有正确转回原坐标系）。");
        }

        if (!ShapeOps.Same(waste, details.Waste))
        {
            errors.Add("交换废料与配方记录的不一致。");
        }

        if (errors.Count != start)
        {
            errors.Add($"交换起点回放失败（轴 {details.Axis}，旋转 {rotation}）。");
        }
    }

    /// <summary>
    /// 回放一个 <see cref="RecipeKind.Atom"/> 节点：
    /// 逐列规则 A + 真实一次下落不动。不复制任何稳定性判定。
    /// </summary>
    public static void VerifyAtom(
        ShapeDocument shape,
        List<string> errors)
    {
        VerifyAtom(shape, "原子", errors);
    }

    /// <summary>带标签的原子回放。</summary>
    public static void VerifyAtom(
        ShapeDocument shape,
        string label,
        List<string> errors)
    {
        ArgumentNullException.ThrowIfNull(shape);

        if (!ShapeSignature.AllColumnsLegal(shape, out int badColumn))
        {
            errors.Add($"{label}：第 {badColumn + 1} 象限违反规则 A。");
        }

        ShapeDocument? collapsed = ShapePhysics.Collapse(shape).Document;

        if (!ShapeOps.Same(shape, collapsed))
        {
            errors.Add($"{label}：真实一次下落之后形状改变（不稳定）。");
        }
    }
}
