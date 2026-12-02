using ShapeEditor.Core.Config;
using ShapeEditor.Core.Enums;

namespace ShapeEditor.Core.Bitwise;

/// <summary>
/// 与 ShapeConfig 绑定的一组预计算 mask。
/// 
/// 以前很多类都会自己 new ShapeMasks。
/// 新架构中，ShapeEngine 会持有一份 Masks，供核心算法复用。
/// 
/// 但 Shape/ShapeValue 等边界对象也可以独立创建 ShapeMasks。
/// </summary>
public sealed class ShapeMasks
{
    public ShapeConfig Config { get; }

    /// <summary>
    /// 所有有效格子均为 11。
    /// </summary>
    public ulong TotalMask { get; }

    /// <summary>
    /// 底层所有格子均为 11。
    /// </summary>
    public ulong BottomLayer { get; }

    /// <summary>
    /// 所有格子的低 bit 为 1。
    /// 形如 01_01_01...
    /// </summary>
    public ulong MaskX1 { get; }

    /// <summary>
    /// 所有格子的高 bit 为 1。
    /// 形如 10_10_10...
    /// </summary>
    public ulong MaskX2 { get; }

    /// <summary>
    /// 所有格子都是 Crystal 的值。
    /// </summary>
    public ulong MaskAllCrystal { get; }

    /// <summary>
    /// 所有格子都是普通 Shape 的值。
    /// 预计算后，BitShapeOps.Find 不再每次构造 Repeat。
    /// </summary>
    public ulong MaskAllShape { get; }

    /// <summary>
    /// 所有格子都是 Pin 的值。
    /// </summary>
    public ulong MaskAllPin { get; }

    /// <summary>
    /// 半边切割 mask。
    /// 默认表示每层前 Part/2 个 part。
    /// </summary>
    public ulong MaskCut { get; }

    /// <summary>
    /// 底层全部 Pin 的值。
    /// </summary>
    public ulong MaskPin { get; }

    /// <summary>
    /// 最顶层 mask。
    /// </summary>
    public ulong MaskBottomLayerTop { get; }

    /// <summary>
    /// corner mask。
    /// 每层只取第 0 个 part。
    /// </summary>
    public ulong MaskCorner { get; }

    /// <summary>
    /// Part == 4 时用于快速 Flip。
    /// </summary>
    public ulong MaskFlip4A { get; }

    /// <summary>
    /// Part == 4 时用于快速 Flip。
    /// </summary>
    public ulong MaskFlip4B { get; }

    /// <summary>
    /// 按 part 方向旋转 n 格时使用的 mask（下标 n = 1..Part-1）。
    ///
    /// 预计算后，热路径的 Rotate 不再每次调用 Repeat 构造 mask。
    /// </summary>
    private readonly ulong[] _rotateMasks;

    /// <summary>
    /// 取旋转 mask；n 必须已归一化到 1..Part-1。
    /// </summary>
    public ulong RotateMask(int n) => _rotateMasks[n];

    public ShapeMasks(ShapeConfig config)
    {
        Config = config;

        TotalMask = BitShapeOps.Repeat(3, 2, config.CellCount);
        BottomLayer = BitShapeOps.Repeat(3, 2, config.Part);
        MaskX1 = BitShapeOps.Repeat(1, 2, config.CellCount);
        MaskX2 = BitShapeOps.Repeat(2, 2, config.CellCount);
        MaskAllCrystal = BitShapeOps.Repeat((ulong)ShapeType.Crystal, 2, config.CellCount);
        MaskAllShape = BitShapeOps.Repeat((ulong)ShapeType.Shape, 2, config.CellCount);
        MaskAllPin = BitShapeOps.Repeat((ulong)ShapeType.Pin, 2, config.CellCount);

        MaskCut = BitShapeOps.Repeat(
            BitShapeOps.Repeat(3, 2, config.Part / 2),
            2 * config.Part,
            config.Layer);

        MaskPin = BitShapeOps.Repeat((ulong)ShapeType.Pin, 2, config.Part);

        MaskBottomLayerTop = BottomLayer << (2 * config.Part * (config.Layer - 1));

        // 每层只留下第 0 个 part。
        MaskCorner = BitShapeOps.Repeat(3, 2 * config.Part, config.Layer);

        if (config.Part == 4)
        {
            MaskFlip4A = BitShapeOps.Repeat(3, config.Part, 2 * config.Layer);
            MaskFlip4B = BitShapeOps.Repeat(
                3UL << ((config.Part / 2 - 1) * 2),
                config.Part,
                2 * config.Layer);
        }
        else
        {
            MaskFlip4A = 0;
            MaskFlip4B = 0;
        }

        /*
         * 旋转 mask：n = 1..Part-1。
         * 与 BitShapeOps.Rotate 原来的构造完全一致：
         * 每层前 n 个 part 的 2n 个 bit 置 1，再按 2*Part bit 的层宽重复 Layer 次。
         */
        _rotateMasks = new ulong[config.Part];

        for (int n = 1; n < config.Part; n++)
        {
            _rotateMasks[n] = BitShapeOps.Repeat(
                BitShapeOps.Repeat(3, 2, n),
                config.Part * 2,
                config.Layer);
        }
    }
}