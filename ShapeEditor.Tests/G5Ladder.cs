using System.Text;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Analysis.Tmam.G5;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Tests;

/// <summary>
/// 轨迹里「带图形的一步」的渲染：标题一行（说明放进括号），图形用竖式图多行、顶层在前。
///
/// <para>格式：</para>
/// <code>
///   前态
///     ....
///     c...
///     TT.T
///
///   fill（列 q2，共 5 格）
///     ..c.
///     ..c.
/// </code>
/// </summary>
internal static class G5Ladder
{
    /// <summary>追加一步（有图形就多行竖式图，没有就一行）。</summary>
    public static void AppendStep(StringBuilder builder, string indent, G5TraceStep step)
    {
        if (step.Shape is null)
        {
            string detail = step.Detail.Length == 0 ? string.Empty : "  " + step.Detail;

            builder.AppendLine($"{indent}{step.Title}{detail}");
            return;
        }

        string note = step.Detail.Length == 0 ? string.Empty : "（" + step.Detail + "）";

        builder.AppendLine($"{indent}{step.Title}{note}");

        AppendShape(builder, indent + "  ", step.Shape);

        builder.AppendLine();
    }

    /// <summary>竖式图：每层一行，顶层在前，行内不画 <c>|</c>。</summary>
    public static void AppendShape(StringBuilder builder, string indent, ShapeDocument shape)
    {
        for (int layer = shape.LayerCount - 1; layer >= 0; layer--)
        {
            builder.AppendLine(indent + Solver4Text.Layer(shape, layer));
        }
    }
}
