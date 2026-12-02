using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Enums;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Engine;

public sealed partial class ShapeEngine
{
    /// <summary>
    /// 返回图形中“被支撑”的所有块掩码。
    /// 
    /// 命中的格子对应 2 bit 全为 1。
    /// 
    /// 支撑传播规则：
    /// - 底层非空格天然支撑
    /// - Pin / Shape / Crystal 可以向上传递支撑
    /// - Shape / Crystal 可以同层左右传递支撑
    /// - Crystal 可以向下传递支撑
    /// 
    /// 这是原 BitSupportSolver.GetSupported 的合并版。
    /// </summary>
    public ulong GetSupported(ulong value)
    {
        var mask = BitShapeOps.GetMaskFast(value, Config, Masks);

        ulong maskC = mask.Crystal;
        ulong maskSC = mask.Shape | maskC;
        ulong maskPSC = maskSC | mask.Pin;

        ulong supported = maskPSC & Masks.BottomLayer;

        while (true)
        {
            ulong last = supported;

            ulong supportedUp = supported << (2 * Config.Part);
            ulong supportedLeftRight = BitShapeOps.GetLeftRight(supported & maskSC, Config, Masks);
            ulong supportedDown = (supported & maskC) >> (2 * Config.Part);

            supported |= (maskPSC & supportedUp)
                      | (maskSC & supportedLeftRight)
                      | (maskC & supportedDown);

            if (supported == last)
                break;
        }

        return supported;
    }

    /// <summary>
    /// 计算当前图形的四类支撑标记。
    /// 
    /// 主要给 TMAM / Hybrid 规则使用。
    /// 这是原 BitSupportSolver.GetSupportResult 的合并版。
    /// </summary>
    public SupportResult GetSupportResult(ulong value)
    {
        var mask = BitShapeOps.GetMaskFast(value, Config, Masks);

        ulong maskS = mask.Shape;
        ulong maskC = mask.Crystal;
        ulong maskSC = maskS | maskC;
        ulong maskEmpty = mask.Empty;

        ulong maskEmptyUnderSC = maskSC & (maskEmpty << (2 * Config.Part));
        ulong maskNotEmptyUnderSC = maskSC & ~(maskEmpty << (2 * Config.Part));

        ulong premise = maskEmptyUnderSC;

        ulong left = premise & BitShapeOps.Rotate(maskNotEmptyUnderSC, Config.Part - 1, Config, Masks);
        ulong right = premise & BitShapeOps.Rotate(maskNotEmptyUnderSC, 1, Config, Masks);

        premise &= maskS & BitShapeOps.Rotate(maskNotEmptyUnderSC, Config.Part / 2, Config, Masks);

        ulong oppositeLeft =
            premise
            & BitShapeOps.Rotate(maskEmptyUnderSC, Config.Part - 1, Config, Masks)
            & ~left;

        ulong oppositeRight =
            premise
            & BitShapeOps.Rotate(maskEmptyUnderSC, 1, Config, Masks)
            & ~right;

        return new SupportResult
        {
            Left = left,
            Right = right,
            OppositeLeft = oppositeLeft,
            OppositeRight = oppositeRight,
        };
    }

    /// <summary>
    /// 判断当前 cut mask 下的西半边是否稳定。
    /// 
    /// value 可以是完整图形，也可以是已旋转后的图形。
    /// 方法内部会取 MaskCut 半边。
    /// </summary>
    public bool IsHalfStable(ulong value)
    {
        ulong half = value & Masks.MaskCut;
        ulong supported = GetSupported(half);
        ulong unsupported = half & ~supported;

        return unsupported == 0;
    }

    /*
     * 迁移说明（P0）：
     * 旧项目这里还有 Shape 对象版 IsHalfStable / IsSwappable。
     * P0 不拷 Shapez2.Core.Models.Shape，对象边界交给 ShapeBridge，
     * 因此删掉仅做 shape.Value 转发的包装方法。
     */

    /// <summary>
    /// 判断图形是否存在某个切分方向，使得两半都稳定。
    /// 
    /// 这是原 BitSupportSolver.IsSwappable 的 value 级版本。
    /// </summary>
    public bool IsSwappable(ulong value)
    {
        for (int i = 0; i < Config.Part / 2; i++)
        {
            ulong half1Rotated = ShapeValueOps.RotateValue(value, i, Config, Masks);
            ulong half2Rotated = ShapeValueOps.RotateValue(value, i + Config.Part / 2, Config, Masks);

            bool half1 = IsHalfStable(half1Rotated);
            bool half2 = IsHalfStable(half2Rotated);

            if (half1 && half2)
                return true;
        }

        return false;
    }

    /// <summary>
    /// 计算图形的最高半边稳定层数。
    /// 
    /// 从最高层开始逐层去掉，直到图形变成可交换。
    /// </summary>
    public int GetHighestSwappableLayer(ulong value)
    {
        int high = ShapeValueOps.LayersOf(value, Config);

        if (high <= 0)
            return 0;

        ulong current = value;
        ulong mask = Masks.BottomLayer << (2 * Config.Part * (high - 1));

        while (current > 0 && !IsSwappable(current))
        {
            high--;
            current &= ~mask;
            mask >>= 2 * Config.Part;
        }

        return high;
    }
}