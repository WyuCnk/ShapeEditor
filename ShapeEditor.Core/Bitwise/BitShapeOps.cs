using ShapeEditor.Core.Config;
using ShapeEditor.Core.Enums;

namespace ShapeEditor.Core.Bitwise;

/// <summary>
/// 最底层的 ulong 位运算工具。
/// 
/// 约定：
/// - 每个格子 2 bit
/// - 第 index 个格子位于 index * 2
/// - index = layer * Part + part
/// 
/// 这个类只做非常基础、通用的 bit 操作，不包含复杂业务规则。
/// </summary>
public static class BitShapeOps
{
    /// <summary>
    /// 将指定 value 按 width bit 宽度重复 count 次。
    /// 
    /// 例：
    /// Repeat(3, 2, 4) => 0b11_11_11_11
    /// 
    /// 这个方法大量用于构造 mask。
    /// </summary>
    public static ulong Repeat(ulong value, int width, int count)
    {
        ulong result = 0;

        for (int i = 0; i < count; i++)
        {
            result <<= width;
            result |= value;
        }

        return result;
    }

    /// <summary>
    /// 找出 value 中所有等于指定 ShapeType 的格子。
    /// 
    /// 返回值中：
    /// - 命中的格子对应 2 bit 全为 1
    /// - 未命中的格子对应 2 bit 全为 0
    /// 
    /// 例如查找 ShapeType.Shape，某格为 Shape，则该格结果为 11。
    /// </summary>
    public static ulong Find(ulong value, ShapeType type, ShapeConfig config, ShapeMasks masks)
    {
        /*
         * 参考值改为读取 ShapeMasks 里的预计算常量。
         * 对 4 种类型结果与原来的 Repeat(type, 2, CellCount) 完全一致；
         * 这里保留 Repeat 分支只为兼容未来新增的枚举值。
         */
        ulong repeated = type switch
        {
            ShapeType.Empty => 0UL,
            ShapeType.Pin => masks.MaskAllPin,
            ShapeType.Shape => masks.MaskAllShape,
            ShapeType.Crystal => masks.MaskAllCrystal,
            _ => Repeat((ulong)type, 2, config.CellCount)
        };

        // 不相等的位置会出现 1。
        ulong inequal = value ^ repeated;

        // 对每个 2 bit 格子，把任意一位不等扩展成整个格子不等。
        ulong inequal0 = inequal & masks.MaskX1;
        ulong inequal1 = inequal & masks.MaskX2;

        inequal |= (inequal0 << 1) | (inequal1 >> 1);

        // 取反后就是相等位置。
        return ~inequal & masks.TotalMask;
    }

    /// <summary>
    /// 快速获取四类类型 mask。
    /// 
    /// 这是旧版 Dictionary&lt;ShapeType, ulong&gt; GetMask 的无分配版本。
    /// 搜索和模拟热路径应优先使用这个方法。
    /// </summary>
    public static ShapeMaskResult GetMaskFast(ulong value, ShapeConfig config, ShapeMasks masks)
    {
        // maskX1 表示每格低位是否为 1，并扩展为整格 11。
        ulong maskX1 = value & masks.MaskX1;
        maskX1 |= maskX1 << 1;

        // mask1X 表示每格高位是否为 1，并扩展为整格 11。
        ulong mask1X = (value >> 1) & masks.MaskX1;
        mask1X |= mask1X << 1;

        // 11：高位低位都为 1
        ulong crystal = mask1X & maskX1;

        // 10：高位为 1，低位为 0
        ulong shape = mask1X & ~maskX1;

        // 01：低位为 1，高位为 0
        ulong pin = maskX1 & ~mask1X;

        // 00：高位低位都为 0
        ulong empty = ~(mask1X | maskX1) & masks.TotalMask;

        return new ShapeMaskResult
        {
            Crystal = crystal,
            Shape = shape,
            Pin = pin,
            Empty = empty
        };
    }

    /// <summary>
    /// 按 part 方向旋转 n 格。
    /// 
    /// 只在每层内部循环移动，不改变层。
    /// n 可以为负数。
    /// </summary>
    public static ulong Rotate(ulong value, int n, ShapeConfig config)
    {
        n %= config.Part;
        if (n < 0) n += config.Part;
        if (n == 0) return value;

        // mask 选出每层前 n 个 part。
        ulong mask = Repeat(Repeat(3, 2, n), config.Part * 2, config.Layer);

        return ((value & mask) << (2 * (config.Part - n)))
             | ((value & ~mask) >> (2 * n));
    }

    /// <summary>
    /// 获取同层左右相邻位置。
    /// 
    /// 等价于：
    /// Rotate(value, 1) | Rotate(value, Part - 1)
    /// </summary>
    public static ulong GetLeftRight(ulong value, ShapeConfig config)
    {
        return Rotate(value, 1, config) | Rotate(value, config.Part - 1, config);
    }

    /// <summary>
    /// 旋转的预计算 mask 版本：语义与 Rotate(value, n, config) 完全一致，
    /// 只是不再每次调用都构造 mask。搜索热路径应优先用这个重载。
    /// </summary>
    public static ulong Rotate(ulong value, int n, ShapeConfig config, ShapeMasks masks)
    {
        n %= config.Part;
        if (n < 0) n += config.Part;
        if (n == 0) return value;

        ulong mask = masks.RotateMask(n);

        return ((value & mask) << (2 * (config.Part - n)))
             | ((value & ~mask) >> (2 * n));
    }

    /// <summary>
    /// GetLeftRight 的预计算 mask 版本。
    /// </summary>
    public static ulong GetLeftRight(ulong value, ShapeConfig config, ShapeMasks masks)
    {
        return Rotate(value, 1, config, masks) | Rotate(value, config.Part - 1, config, masks);
    }
}