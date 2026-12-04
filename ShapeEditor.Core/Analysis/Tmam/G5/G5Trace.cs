using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>管线轨迹的一步：标题 + 说明 + （可选）这一步的图形。</summary>
public sealed class G5TraceStep
{
    public G5TraceStep(string title, string detail, ShapeDocument? shape = null)
    {
        Title = title;
        Detail = detail;
        Shape = shape;
    }

    /// <summary>这一步叫什么（<c>前态</c> / <c>填充后</c> / <c>L2 表命中 C00</c>）。</summary>
    public string Title { get; }

    /// <summary>这一步的说明（动作、rank、AC 与否……）。</summary>
    public string Detail { get; }

    /// <summary>这一步的图形（I2 的逐层行没有图形）。</summary>
    public ShapeDocument? Shape { get; }
}

/// <summary>两个图形的差异定位（第一次不一致的层/象限 + 期望与实际）。</summary>
public static class G5ShapeDiff
{
    /// <summary>
    /// 找到第一处不一致：先比层数，再按「层从低到高、象限 q0..q3」逐格比。
    /// 返回 <c>L2 q1：期望 T，实际 .</c>；完全一致返回空串。
    /// </summary>
    public static string Describe(ShapeDocument expected, ShapeDocument actual)
    {
        if (expected.LayerCount != actual.LayerCount)
        {
            return $"层数：期望 {expected.LayerCount} 层，实际 {actual.LayerCount} 层";
        }

        int parts = Math.Min(expected.PartCount, actual.PartCount);

        for (int layer = 0; layer < expected.LayerCount; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                CellType want = expected[layer, part].Type;
                CellType got = actual[layer, part].Type;

                if (want != got)
                {
                    return $"L{layer} q{part}：期望 {Char(want)}，实际 {Char(got)}";
                }
            }
        }

        return string.Empty;
    }

    /// <summary>第一次不一致处的层号（没有差异返回 −1）。</summary>
    public static int FirstLayer(ShapeDocument expected, ShapeDocument actual)
    {
        if (expected.LayerCount != actual.LayerCount)
        {
            return Math.Min(expected.LayerCount, actual.LayerCount);
        }

        int parts = Math.Min(expected.PartCount, actual.PartCount);

        for (int layer = 0; layer < expected.LayerCount; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                if (expected[layer, part].Type != actual[layer, part].Type)
                {
                    return layer;
                }
            }
        }

        return -1;
    }

    /// <summary>格子类型的单字符（与竖式图一致）。</summary>
    public static char Char(CellType type)
    {
        return type switch
        {
            CellType.Shape => 'T',
            CellType.Pin => 'P',
            CellType.Crystal => 'c',
            _ => '.'
        };
    }
}
