using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Enums;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Engine;

public sealed partial class ShapeEngine
{
    /// <summary>
    /// 根据当前 CollapseMode 执行坍塌。
    /// </summary>
    public CollapseResult CollapseDetailed(ulong value)
    {
        return CollapseMode switch
        {
            CollapseMode.Grouped => CollapseGrouped(value),
            CollapseMode.Simplified => CollapseSimplified(value),
            _ => throw new InvalidOperationException($"Unknown collapse mode: {CollapseMode}")
        };
    }

    /// <summary>
    /// 只返回坍塌后的 value。
    /// 搜索热路径主要用这个方法。
    /// </summary>
    public ulong CollapseValue(ulong value)
    {
        return CollapseDetailed(value).Value;
    }

    /*
     * 迁移说明（P0）：
     * 旧项目这里还有 Shape 对象包装（Collapse(Shape)）。
     * P0 按任务书不拷 Shapez2.Core.Models.Shape，
     * 对象显示/编解码统一交给 ShapeBridge + ShapeDocument，
     * 因此删掉仅做 new Shape(...) 的包装方法，逻辑原样保留在 ulong 层。
     */

    /// <summary>
    /// 简化“整体同时下落”策略。
    /// 
    /// 这是原 SimplifiedCollapseStrategy.CollapseValue 的合并版。
    /// </summary>
    private CollapseResult CollapseSimplified(ulong value)
    {
        ulong maskX1 = value & Masks.MaskX1;
        maskX1 |= maskX1 << 1;

        ulong mask1X = (value >> 1) & Masks.MaskX1;
        mask1X |= mask1X << 1;

        ulong maskC = mask1X & maskX1;
        ulong maskS = mask1X & ~maskX1;
        ulong maskSC = mask1X;
        ulong maskPSC = mask1X | maskX1;

        ulong supported = maskPSC & Masks.BottomLayer;

        while (true)
        {
            ulong last = supported;

            ulong supportedUp = supported << (2 * Config.Part);
            ulong supportedLeftRight = BitShapeOps.GetLeftRight(supported & maskSC, Config);
            ulong supportedDown = (supported & maskC) >> (2 * Config.Part);

            supported |= (maskPSC & supportedUp)
                      | (maskSC & supportedLeftRight)
                      | (maskC & supportedDown);

            if (supported == last)
                break;
        }

        ulong ret = value & supported;
        ulong falling = value & ~supported;

        // 未支撑部分中的晶体直接消失。
        falling &= ~BitShapeOps.Find(falling, ShapeType.Crystal, Config, Masks);

        // 重新堆叠掉落部分。
        for (int layer = 0; layer < Config.Layer; layer++)
        {
            for (int part = 0; part < Config.Part; part++)
            {
                int index = layer * Config.Part + part;
                ShapeType current = (ShapeType)((falling >> (index * 2)) & 3UL);

                if (current == ShapeType.Pin)
                {
                    ulong connected = 3UL << (index * 2);
                    ulong t = falling & connected;

                    falling &= ~connected;
                    ret = QuickStackValue(ret, t);
                }
                else if (current == ShapeType.Shape)
                {
                    ulong connected = 3UL << (index * 2);

                    while (true)
                    {
                        ulong last = connected;
                        ulong connectedLeftRight = BitShapeOps.GetLeftRight(connected, Config);

                        connected |= maskS & connectedLeftRight;

                        if (connected == last)
                            break;
                    }

                    ulong t = falling & connected;

                    falling &= ~connected;
                    ret = QuickStackValue(ret, t);
                }
            }
        }

        bool existsFall = ret != value;

        return new CollapseResult(ret, existsFall);
    }

    /// <summary>
    /// 原版“分组依次下落”策略。
    /// 
    /// 这是原 GroupedCollapseStrategy.CollapseValue 的合并版。
    /// </summary>
    private CollapseResult CollapseGrouped(ulong value)
    {
        bool existsFall = false;

        ulong supported = GetSupported(value);

        // 已支撑部分。
        ulong ret = value & supported;

        // 未支撑、可能下落部分。
        ulong fallingArea = value & ~supported;

        Queue<ulong> queue = GroupCanFall(fallingArea);

        while (queue.Count > 0)
        {
            ulong group = queue.Dequeue();

            // 当前组下移一层后的掩码。
            ulong groupFall = group >> (2 * Config.Part);

            ulong fall = fallingArea & group;
            fallingArea &= ~group;

            if ((group & Masks.BottomLayer) == 0
                && (supported & groupFall) == 0
                && (fallingArea & groupFall) == 0)
            {
                existsFall = true;

                // 下落中的晶体消失。
                fall &= ~BitShapeOps.Find(fall, ShapeType.Crystal, Config, Masks);

                // 下落一层。
                fall >>= 2 * Config.Part;

                fallingArea |= fall;

                // 下落后重新分组。
                var newGroups = GroupBy(fall);
                foreach (var item in newGroups)
                {
                    queue.Enqueue(item);
                }
            }
            else
            {
                fallingArea |= fall;
            }
        }

        return new CollapseResult((ret | fallingArea) & Masks.TotalMask, existsFall);
    }
}