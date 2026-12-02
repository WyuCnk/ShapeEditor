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
    /// 旋转的预计算 mask 版本（搜索热路径使用）。
    /// </summary>
    public static ulong RotateValue(ulong value, int n, ShapeConfig config, ShapeMasks masks)
    {
        return BitShapeOps.Rotate(value, n, config, masks);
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
            ulong rotated = RotateValue(value, angle, config, masks);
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
            ulong rotated = RotateValue(value, angle, config, masks);
            AddUnique(rotated, values, ref count);

            ulong flipped = FlipValue(rotated, config, masks);
            AddUnique(flipped, values, ref count);
        }

        return count;
    }

    /// <summary>
    /// 统计等价变体数量，但复用已经算好的旋转结果。
    ///
    /// 数学依据：
    /// - 旋转构成 Part 阶循环群；value 的旋转轨道大小 k 是使 rot^k(value) == value 的最小正整数；
    /// - 翻转把旋转轨道映射到同样大小 k 的另一条轨道；
    /// - 两条轨道要么重合（k 个变体），要么不相交（2k 个变体）。
    ///
    /// 因此结果与 <see cref="CountEquivalentShapes"/> 完全一致，
    /// 但只需要 k 次旋转（已由调用方算好）和最多 k 次比较。
    /// </summary>
    public static int CountEquivalentShapesFromRotations(
        ReadOnlySpan<ulong> rotations,
        ulong value,
        ShapeConfig config,
        ShapeMasks masks)
    {
        int part = config.Part;
        int orbitSize = 1;

        // rotations[0] == value，所以从下标 1 开始找最小周期。
        while (orbitSize < part && rotations[orbitSize] != value)
            orbitSize++;

        ulong flipped = FlipValue(value, config, masks);

        for (int i = 0; i < orbitSize; i++)
        {
            if (rotations[i] == flipped)
                return orbitSize;
        }

        return orbitSize * 2;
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

        buffer[0] = RotateValue(halfValue, config.Part / 2, config, masks);

        if (flipped == halfValue)
            return 1;

        buffer[1] = RotateValue(flipped, config.Part / 2, config, masks);

        if (buffer[1] == buffer[0])
            return 1;

        return 2;
    }

    /// <summary>
    /// 统计完整图形的唯一等价变体数量（内部自行生成旋转）。
    ///
    /// 与 <see cref="CountEquivalentShapes"/> 完全等价，但用「旋转轨道 + 翻转」判定，
    /// 少算一半的旋转/翻转量。
    /// </summary>
    public static int CountEquivalentShapesFast(ulong value, ShapeConfig config, ShapeMasks masks)
    {
        Span<ulong> rotations = stackalloc ulong[config.Part];

        rotations[0] = value;

        for (int angle = 1; angle < config.Part; angle++)
        {
            rotations[angle] = RotateValue(value, angle, config, masks);
        }

        return CountEquivalentShapesFromRotations(rotations, value, config, masks);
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
            ulong rotated = RotateValue(value, angle, config, masks);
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