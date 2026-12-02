using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Enums;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Engine;

public sealed partial class ShapeEngine
{
    /*
     * 迁移说明（P0）：
     * 旧项目这里还有 Shape 对象级包装
     * （Crystallize / QuickStack / Stack / Cut / Pin / BreakCrystals）。
     * P0 按任务书不拷 Shapez2.Core.Models.Shape，
     * 对象显示/编解码统一交给 ShapeBridge + ShapeDocument，
     * 因此删掉仅做 new Shape(...) 的包装方法，逻辑原样保留在 ulong 层。
     */

    // =========================
    // ulong value 级核心实现
    // =========================

    /// <summary>
    /// 将 Empty / Pin 转成 Crystal。
    /// 只处理图形已有层范围内的位置。
    /// </summary>
    public ulong CrystallizeValue(ulong value)
    {
        ulong empty = BitShapeOps.Find(value, ShapeType.Empty, Config, Masks);
        ulong pin = BitShapeOps.Find(value, ShapeType.Pin, Config, Masks);

        ulong mask = empty | pin;

        int layers = ShapeValueOps.LayersOf(value, Config);
        mask &= BitShapeOps.Repeat(3, 2, layers * Config.Part);

        return (mask & Masks.MaskAllCrystal) | (value & ~mask);
    }

    /// <summary>
    /// 快速堆叠。
    /// 会先计算 lower 的 empty mask。
    /// </summary>
    public ulong QuickStackValue(ulong lower, ulong upper)
    {
        ulong empty = BitShapeOps.Find(lower, ShapeType.Empty, Config, Masks);
        return QuickStackWithEmptyValue(lower, upper, empty);
    }

    /// <summary>
    /// 快速堆叠。
    /// 
    /// upper 必须能完全放入 lower 的 emptyMask 中。
    /// 如果不能放入，则返回 lower。
    /// 
    /// 搜索热路径会复用 emptyMask，避免重复 Find。
    /// </summary>
    public ulong QuickStackWithEmptyValue(ulong lower, ulong upper, ulong emptyMask)
    {
        ulong v = upper;

        if (v == 0 || (v & ~emptyMask) > 0)
            return lower;

        while ((v & Masks.BottomLayer) == 0
               && ((v >> (2 * Config.Part)) & ~emptyMask) == 0)
        {
            v >>= 2 * Config.Part;
        }

        return lower | v;
    }

    /// <summary>
    /// 完整 Stack 操作。
    /// 
    /// 先 collapse lower，再将 upper 中可下落组逐组落到 lower 上。
    /// </summary>
    public ulong StackValue(ulong lower, ulong upper)
    {
        ulong ret = CollapseValue(lower);
        ulong up = upper;

        var groups = GroupCanFall(up);
        if (groups.Count == 0)
            return ret;

        ulong empty = BitShapeOps.Find(ret, ShapeType.Empty, Config, Masks);

        // stack 时 upper 中的晶体不作为可落块。
        up &= ~BitShapeOps.Find(up, ShapeType.Crystal, Config, Masks);

        foreach (var maskUp in groups)
        {
            ulong v = up & maskUp;
            if (v == 0)
                continue;

            // 先抬到图形有效范围之外，再往下落。
            while (v <= Masks.TotalMask)
            {
                v <<= 2 * Config.Part;
            }

            while ((v & Masks.BottomLayer) == 0
                   && ((v >> (2 * Config.Part)) & ~empty) == 0)
            {
                v >>= 2 * Config.Part;
            }

            ret |= v;
            empty = BitShapeOps.Find(ret, ShapeType.Empty, Config, Masks);
        }

        return ret;
    }

    /// <summary>
    /// Cut 操作。
    /// 
    /// 切掉东半边，打碎跨切割线相关晶体，再 Collapse。
    /// </summary>
    public ulong CutValue(ulong value)
    {
        ulong broken = BreakCrystalsValue(value, ~Masks.MaskCut);
        broken &= Masks.MaskCut;

        return CollapseValue(broken);
    }

    public ulong PinValue(ulong value)
    {
        return PinValue(value, out _, out _);
    }

    /// <summary>
    /// Pin 操作。
    /// 
    /// 返回值：
    /// - 函数返回：Pin 后 collapse 的结果
    /// - up：未支撑、被抬起部分
    /// - existsBrokenCrystal：最顶层是否存在被打碎晶体
    /// </summary>
    public ulong PinValue(ulong value, out ulong up, out bool existsBrokenCrystal)
    {
        ulong empty = BitShapeOps.Find(value, ShapeType.Empty, Config, Masks);
        ulong pins = ~empty & Masks.MaskPin;

        existsBrokenCrystal =
            BitShapeOps.Find(value & Masks.MaskBottomLayerTop, ShapeType.Crystal, Config, Masks) != 0;

        ulong ret = BreakCrystalsValue(value, Masks.MaskBottomLayerTop);

        ulong supported = GetSupported(ret);
        up = ret & ~supported;

        ulong raised = (ret << (2 * Config.Part)) | pins;

        return CollapseValue(raised);
    }

    /// <summary>
    /// 打碎与 mask 中晶体连通的整片晶体。
    /// 
    /// 连通规则：
    /// - 同层左右
    /// - 上下
    /// </summary>
    public ulong BreakCrystalsValue(ulong value, ulong mask)
    {
        // maskC 命中所有 Crystal 格。
        ulong maskC = value & (value >> 1) & Masks.MaskX1;
        maskC |= maskC << 1;

        ulong connected = mask & maskC;

        while (true)
        {
            ulong last = connected;

            ulong connectedUp = connected << (2 * Config.Part);
            ulong connectedLeftRight = BitShapeOps.GetLeftRight(connected, Config, Masks);
            ulong connectedDown = connected >> (2 * Config.Part);

            connected |= maskC & (connectedUp | connectedDown | connectedLeftRight);

            if (connected == last)
                break;
        }

        return value & ~connected;
    }
}