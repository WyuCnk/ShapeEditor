using ShapeEditor.Core.Config;
using ShapeEditor.Core.Enums;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Bitwise;

/// <summary>
/// 两套表示之间的桥：
///
/// - ulong 位编码（Bitwise / Engine / Storage 使用，搜索与 bin 兼容的基础）
/// - ShapeDocument 对象模型（编辑器 / 物理基准 ShapePhysics 使用）
///
/// 位编码约定与旧项目 Shapez2.Core 完全一致：
/// - 每个格子 2 bit
/// - index = layer * Part + part
/// - 00 Empty / 01 Pin / 10 普通形状 / 11 晶体
///
/// 注意：ulong 只描述结构，不描述颜色。转到 ShapeDocument 时普通形状用
/// 'C' + 默认未着色、晶体用 'c' + 默认红色；转回 ulong 时颜色被忽略。
/// </summary>
public static class ShapeBridge
{
    /// <summary>
    /// ulong 不存颜色，普通形状转换时使用的默认颜色（未着色）。
    /// </summary>
    public const char DefaultShapeColor = 'u';

    /// <summary>
    /// ulong 不存颜色，晶体转换时使用的默认颜色（红色）。
    /// </summary>
    public const char DefaultCrystalColor = 'r';

    /// <summary>
    /// ShapeDocument → ulong。
    ///
    /// 只读取 config 覆盖的层与象限；颜色被忽略。
    /// 文档尺寸超过 config 时抛异常，避免静默丢数据。
    /// </summary>
    public static ulong ToValue(ShapeDocument shape, ShapeConfig config)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(config);

        if (shape.LayerCount > config.Layer || shape.PartCount > config.Part)
        {
            throw new InvalidOperationException(
                $"文档尺寸 {shape.LayerCount}x{shape.PartCount} " +
                $"超出配置 {config.Layer}x{config.Part}。");
        }

        ulong value = 0;

        for (int layer = 0; layer < shape.LayerCount; layer++)
        {
            for (int part = 0; part < shape.PartCount; part++)
            {
                int index = layer * config.Part + part;

                value |= (ulong)ToShapeType(shape[layer, part].Type) << (index * 2);
            }
        }

        return value;
    }

    /// <summary>
    /// ulong → ShapeDocument，尺寸等于 config。
    /// </summary>
    public static ShapeDocument ToDocument(ulong value, ShapeConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return ToDocument(value, config, config.Layer);
    }

    /// <summary>
    /// ulong → ShapeDocument，可指定层数。
    ///
    /// 层数小于 config.Layer 时，多出来的高层不生成；
    /// 这样可以把「图形自身的层数」交给 ShapePhysics（例如结晶只处理图形已有层）。
    /// </summary>
    public static ShapeDocument ToDocument(ulong value, ShapeConfig config, int layerCount)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (layerCount < 1 || layerCount > config.Layer)
        {
            throw new ArgumentOutOfRangeException(
                nameof(layerCount),
                $"层数必须在 1–{config.Layer} 之间。");
        }

        var document = new ShapeDocument(layerCount, config.Part);

        for (int layer = 0; layer < layerCount; layer++)
        {
            for (int part = 0; part < config.Part; part++)
            {
                int index = layer * config.Part + part;
                var type = (ShapeType)((value >> (index * 2)) & 3UL);

                document[layer, part] = ToCell(type);
            }
        }

        return document;
    }

    /// <summary>
    /// ulong → 短代码（旧项目格式：每格 结构字符 + 颜色字符，层用 ':' 分隔）。
    ///
    /// 省略顶部连续空层，与编辑器 ShortCodeExporter 的默认行为一致。
    /// </summary>
    public static string ToShortCode(ulong value, ShapeConfig config)
    {
        return ShapeCodec.Format(
            value,
            config,
            DefaultShapeColor,
            DefaultCrystalColor);
    }

    /// <summary>
    /// 短代码 → ulong。颜色字符被忽略。
    /// </summary>
    public static ulong FromShortCode(string code, ShapeConfig config)
    {
        return ShapeCodec.Parse(code, config);
    }

    private static ShapeType ToShapeType(CellType type) => type switch
    {
        CellType.Empty => ShapeType.Empty,
        CellType.Pin => ShapeType.Pin,
        CellType.Shape => ShapeType.Shape,
        CellType.Crystal => ShapeType.Crystal,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    private static ShapeCell ToCell(ShapeType type) => type switch
    {
        ShapeType.Empty => ShapeCell.Empty(),
        ShapeType.Pin => ShapeCell.Pin(),
        ShapeType.Shape => ShapeCell.Shape('C', DefaultShapeColor),
        ShapeType.Crystal => ShapeCell.Crystal(DefaultCrystalColor),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };
}
