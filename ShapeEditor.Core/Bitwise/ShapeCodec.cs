using ShapeEditor.Core.Config;
using ShapeEditor.Core.Enums;

namespace ShapeEditor.Core.Bitwise;

/// <summary>
/// Shape 文本编解码。
/// 
/// 文本格式：
/// - 层之间用 ':' 分隔
/// - 每个格子两个字符：结构字符 + 颜色字符
/// 
/// 结构字符：
/// - '-' Empty
/// - 'P' Pin
/// - 'C' Shape
/// - 'c' Crystal
/// 
/// 颜色字符：
/// - u/r/g/b/y/c/m/w
/// 
/// 注意：
/// Empty 和 Pin 格式化时颜色固定写 '-'
/// </summary>
public static class ShapeCodec
{
    public static char ShapeToChar(ShapeType type) => type switch
    {
        ShapeType.Empty => '-',
        ShapeType.Pin => 'P',
        ShapeType.Shape => 'C',
        ShapeType.Crystal => 'c',
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    /// <summary>
    /// 这里沿用旧逻辑：
    /// 除 '-'、'P'、'c' 外，其它字符默认视作普通 Shape。
    /// 这样可以兼容一些旧数据。
    /// </summary>
    public static ShapeType ShapeFromChar(char c) => c switch
    {
        '-' => ShapeType.Empty,
        'P' => ShapeType.Pin,
        'c' => ShapeType.Crystal,
        _ => ShapeType.Shape,
    };

    public static char ColorToChar(ColorEnum color) => color switch
    {
        ColorEnum.None => 'u',
        ColorEnum.Red => 'r',
        ColorEnum.Green => 'g',
        ColorEnum.Blue => 'b',
        ColorEnum.Yellow => 'y',
        ColorEnum.Cyan => 'c',
        ColorEnum.Magenta => 'm',
        ColorEnum.White => 'w',
        _ => throw new ArgumentOutOfRangeException(nameof(color), color, null),
    };

    public static ColorEnum ColorFromChar(char c) => c switch
    {
        'r' => ColorEnum.Red,
        'g' => ColorEnum.Green,
        'b' => ColorEnum.Blue,
        'y' => ColorEnum.Yellow,
        'c' => ColorEnum.Cyan,
        'm' => ColorEnum.Magenta,
        'w' => ColorEnum.White,
        _ => ColorEnum.None,
    };

    /// <summary>
    /// 把短代码解析成 ulong 结构值。
    ///
    /// 与旧项目 ShapeCodec.Parse 的差别只有一处：
    /// 旧项目返回 Shape 对象并保留颜色；这里 ulong 不存颜色，
    /// 因此只解析结构字符，颜色字符只做占位跳过。
    /// 层可以短于 Part 个象限（缺少的象限按空处理），与编辑器的短代码解析一致。
    /// </summary>
    public static ulong Parse(string text, ShapeConfig config)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new FormatException("Invalid shape string format.");

        ulong value = 0;
        var split = text.Split(':');

        for (int layer = 0; layer < split.Length && layer < config.Layer; layer++)
        {
            string layerText = split[layer];

            if (layerText.Length % 2 != 0)
                throw new FormatException("Invalid shape string format.");

            int parts = layerText.Length / 2;

            if (parts > config.Part)
                throw new FormatException("Invalid shape string format.");

            for (int part = 0; part < parts; part++)
            {
                int index = layer * config.Part + part;
                value &= ~(3UL << (index * 2));
                value |= (ulong)ShapeFromChar(layerText[part * 2]) << (index * 2);
            }
        }

        return value;
    }

    /// <summary>
    /// 把 ulong 结构值格式化成短代码。
    ///
    /// 与旧项目 ShapeCodec.Format 的差别：
    /// - ulong 不存颜色，普通形状统一写 shapeColor、晶体统一写 crystalColor；
    /// - 省略顶部连续的空层（与编辑器 ShortCodeExporter 的默认行为一致）。
    /// </summary>
    public static string Format(
        ulong value,
        ShapeConfig config,
        char shapeColor = 'u',
        char crystalColor = 'r')
    {
        int highestLayer = config.Layer - 1;

        while (highestLayer > 0 && LayerIsEmpty(value, config, highestLayer))
        {
            highestLayer--;
        }

        var chars = new System.Text.StringBuilder();

        for (int layer = 0; layer <= highestLayer; layer++)
        {
            if (layer > 0)
                chars.Append(':');

            for (int part = 0; part < config.Part; part++)
            {
                int index = layer * config.Part + part;
                var type = (ShapeType)((value >> (index * 2)) & 3UL);

                chars.Append(ShapeToChar(type));

                if (type is ShapeType.Empty or ShapeType.Pin)
                {
                    chars.Append('-');
                }
                else if (type == ShapeType.Crystal)
                {
                    chars.Append(crystalColor);
                }
                else
                {
                    chars.Append(shapeColor);
                }
            }
        }

        return chars.ToString();
    }

    private static bool LayerIsEmpty(ulong value, ShapeConfig config, int layer)
    {
        for (int part = 0; part < config.Part; part++)
        {
            int index = layer * config.Part + part;

            if (((value >> (index * 2)) & 3UL) != 0)
                return false;
        }

        return true;
    }
}