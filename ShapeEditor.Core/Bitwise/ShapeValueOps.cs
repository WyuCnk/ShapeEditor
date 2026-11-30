using ShapeEditor.Core.Config;

namespace ShapeEditor.Core.Bitwise;

/// <summary>
/// 纯 ulong 图形值运算。
/// 
/// 这个类主要负责：
/// - 层数计算
/// - 旋转
/// - 翻转
/// - 等价归一化
/// - 等价类计数
/// 
/// 搜索热路径优先用这些静态方法，避免创建 Shape 对象。
/// </summary>
public static class ShapeValueOps
{
    /// <summary>
    /// 计算图形实际占用层数。
    /// </summary>
    public static int LayersOf(ulong value, ShapeConfig config)
    {
        int l = 0;

        for (ulong v = value; l < config.Layer && v > 0; l++)
        {
            v >>= 2 * config.Part;
        }

        return l;
    }

    public static ulong RotateValue(ulong value, int n, ShapeConfig config)
    {
        return BitShapeOps.Rotate(value, n, config);
    }

    /// <summary>
    /// 水平翻转。
    /// 
    /// Part == 4 时走快速 mask；
    /// 其它偶数 Part 走通用循环。
    /// </summary>
    public static ulong FlipValue(ulong value, ShapeConfig config, ShapeMasks masks)
    {
        ulong v = 0;

        if (config.Part == 4)
        {
            v = ((value & masks.MaskFlip4A) << 2)
              | ((value & masks.MaskFlip4B) >> 2);
        }
        else
        {
            for (int pa = 0; pa < config.Part / 2; pa++)
            {
                int pb = config.Part - 1 - pa;

                ulong ma = masks.MaskCorner << (pa * 2);
                ulong mb = masks.MaskCorner << (pb * 2);

                int shift = (pb - pa) * 2;

                v |= (value & ma) << shift;
                v |= (value & mb) >> shift;
            }
        }

        return v;
    }

    /// <summary>
    /// 半边归一化。
    /// 半边只比较原值和翻转值，取较小者。
    /// </summary>
    public static ulong EquivalentHalveValue(ulong value, ShapeConfig config, ShapeMasks masks)
    {
        ulong flipped = FlipValue(value, config, masks);
        return flipped < value ? flipped : value;
    }

    /// <summary>
    /// 完整图形归一化。
    /// 在所有旋转 + 翻转变体中取数值最小者。
    /// </summary>
    public static ulong EquivalentShapeValue(ulong value, ShapeConfig config, ShapeMasks masks)
    {
        ulong ret = value;

        for (int angle = 0; angle < config.Part; angle++)
        {
            ulong rotated = RotateValue(value, angle, config);
            if (rotated < ret)
                ret = rotated;

            ulong flipped = FlipValue(rotated, config, masks);
            if (flipped < ret)
                ret = flipped;
        }

        return ret;
    }

    /// <summary>
    /// 统计完整图形有多少个唯一等价变体。
    /// 
    /// 用栈上 Span 做小集合去重，避免 HashSet 分配。
    /// </summary>
    public static int CountEquivalentShapes(ulong value, ShapeConfig config, ShapeMasks masks)
    {
        Span<ulong> values = stackalloc ulong[64];
        int count = 0;

        for (int angle = 0; angle < config.Part; angle++)
        {
            ulong rotated = RotateValue(value, angle, config);
            AddUnique(rotated, values, ref count);

            ulong flipped = FlipValue(rotated, config, masks);
            AddUnique(flipped, values, ref count);
        }

        return count;
    }

    /// <summary>
    /// half 主循环所需的变体。
    /// 
    /// 等价于旧逻辑：
    /// half.EquivalentHalves().Select(s => s.Rotate(part / 2))
    /// 
    /// 返回写入 buffer 的有效数量，最大为 2。
    /// </summary>
    public static int GetEquivalentHalfVariantsRotated(
        ulong halfValue,
        ShapeConfig config,
        ShapeMasks masks,
        Span<ulong> buffer)
    {
        ulong flipped = FlipValue(halfValue, config, masks);

        buffer[0] = RotateValue(halfValue, config.Part / 2, config);

        if (flipped == halfValue)
            return 1;

        buffer[1] = RotateValue(flipped, config.Part / 2, config);

        if (buffer[1] == buffer[0])
            return 1;

        return 2;
    }

    /// <summary>
    /// 获取完整图形的所有唯一等价变体。
    /// </summary>
    public static int GetEquivalentShapeVariants(
        ulong value,
        ShapeConfig config,
        ShapeMasks masks,
        Span<ulong> buffer)
    {
        int count = 0;

        for (int angle = 0; angle < config.Part; angle++)
        {
            ulong rotated = RotateValue(value, angle, config);
            AddUnique(rotated, buffer, ref count);

            ulong flipped = FlipValue(rotated, config, masks);
            AddUnique(flipped, buffer, ref count);
        }

        return count;
    }

    private static void AddUnique(ulong value, Span<ulong> values, ref int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (values[i] == value)
                return;
        }

        values[count++] = value;
    }
}