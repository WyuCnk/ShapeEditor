using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Enums;

namespace ShapeEditor.Core.Engine;

public sealed partial class ShapeEngine
{
    /// <summary>
    /// 确定最高层晶体所在象限。
    /// 
    /// 返回 0-based part index。
    /// 
    /// 如果 value 中没有晶体，默认返回 0。
    /// 这样 DetermineEnterable 会返回 Part/2，保持旧逻辑兼容。
    /// </summary>
    public int DetermineHighestCrystalPart(ulong value)
    {
        ulong maskC = BitShapeOps.Find(value, ShapeType.Crystal, Config, Masks);

        if (maskC == 0)
            return 0;

        // 移到最高含晶体层。
        while ((maskC >> (2 * Config.Part)) > 0)
        {
            maskC >>= 2 * Config.Part;
        }

        int part = 0;

        while ((maskC & 3UL) == 0 && part < Config.Part)
        {
            part++;
            maskC >>= 2;
        }

        return part % Config.Part;
    }

    /// <summary>
    /// 根据最高层晶体位置确定入口象限。
    /// 
    /// 旧逻辑中入口象限是最高晶体的对侧：
    /// enter = highestCrystalPart + Part / 2
    /// </summary>
    public int DetermineEnterable(ulong value)
    {
        int highestCrystalPart = DetermineHighestCrystalPart(value);
        return (highestCrystalPart + Config.Part / 2) % Config.Part;
    }


    /// <summary>
    /// 获取层初始化阶段可直接移除的 mask。
    /// 
    /// 旧 Hybrid 逻辑含义：
    /// - 找到所有晶体位置
    /// - 将晶体所在象限旋转扩展到所有方向
    /// - 再向下延伸
    /// - 最后取反，得到可初始化移除区域
    /// 
    /// 注意：
    /// 返回的是 mask，不一定已经与 value 相交。
    /// 调用方通常会使用：
    /// GetLayerInitializeMask(value) &amp; value
    /// </summary>
    public ulong GetLayerInitializeMask(ulong value)
    {
        ulong crystalMask = BitShapeOps.Find(value, ShapeType.Crystal, Config, Masks);

        // 必须基于原始 crystalMask 旋转，而不是基于累计后的 mask 继续旋转。
        // 这样才能对齐旧项目中：
        // Shape c = new(_config, maskC);
        // for (...) maskC |= c.Rotate(i).Value;
        ulong expanded = crystalMask;

        for (int i = 0; i < Config.Part; i++)
        {
            expanded |= BitShapeOps.Rotate(crystalMask, i, Config);
        }

        for (int i = 0; i < Config.Layer - 1; i++)
        {
            expanded |= expanded >> (2 * Config.Part);
        }

        return ~expanded;
    }

    /// <summary>
    /// 规范方向中的入口列 mask。
    /// 
    /// partIndex 是入口象限编号。
    /// </summary>
    public ulong CreatePartMask(int partIndex)
    {
        partIndex %= Config.Part;
        if (partIndex < 0)
            partIndex += Config.Part;

        return BitShapeOps.Repeat(3UL << (2 * partIndex), 2 * Config.Part, Config.Layer);
    }
}