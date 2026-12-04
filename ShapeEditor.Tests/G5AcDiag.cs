using System.Text;
using ShapeEditor.Core.Analysis.Tmam.G5;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;

namespace ShapeEditor.Tests;

/// <summary>一次性诊断：AC 的"堆回 hybrid"到底落在哪（不进正式测试列表）。</summary>
internal static class G5AcDiag
{
    public static void Run()
    {
        // 目标（top-first）。
        ShapeDocument target = FromTopDown("....", "TT..", "c...", "PTTT", "P.c.");

        // hybrid：z3 的 q0/q1、z1 的 q1/q2/q3（I2 拆出来的）。
        var hybrid = new G5Hybrid(5, 4);
        hybrid.Add(3, 0);
        hybrid.Add(3, 1);
        hybrid.Add(1, 1);
        hybrid.Add(1, 2);
        hybrid.Add(1, 3);

        // R = 目标 − hybrid（i.e. 目标删除 hybrid 有内容的块）。
        ShapeDocument remainder = target.Clone();

        for (int layer = 0; layer < 5; layer++)
        {
            for (int part = 0; part < 4; part++)
            {
                if (hybrid.Contains(layer, part))
                {
                    remainder[layer, part] = ShapeCell.Empty();
                }
            }
        }

        Console.WriteLine("== 目标 ==");
        Console.WriteLine(Ladder(target));
        Console.WriteLine("== R（删掉 hybrid）==");
        Console.WriteLine(Ladder(remainder));
        Console.WriteLine("== hybrid 块 ==");
        Console.WriteLine(Ladder(ToShape(target, hybrid)));
        Console.WriteLine();

        Console.WriteLine("== 做法 A：逐层 Stack（现在的 TryStackBack 复刻）==");
        LayerByLayer(target, hybrid, remainder);
        Console.WriteLine();

        Console.WriteLine("== 做法 B：整体一次 Stack(R, hybridShape, 层数+余量) ==");
        SingleStack(target, hybrid, remainder);
        Console.WriteLine();

        Console.WriteLine("== 现在的 G5AcCheck.TryStackBack ==");
        bool ok = G5AcCheck.TryStackBack(target, hybrid, out ShapeDocument? stacked, out string note);

        Console.WriteLine($"  -> {ok}；{note}");

        if (stacked is not null)
        {
            Console.WriteLine(Ladder(stacked));
            Console.WriteLine($"  vs 目标：{Diff(target, stacked)}");
        }
    }

    private static void LayerByLayer(ShapeDocument target, G5Hybrid hybrid, ShapeDocument remainder)
    {
        int parts = target.PartCount;
        int heightLimit = target.LayerCount;
        ShapeDocument current = remainder.Clone();

        for (int layer = 0; layer < target.LayerCount; layer++)
        {
            var material = new ShapeDocument(1, parts);
            bool has = false;

            for (int part = 0; part < parts; part++)
            {
                if (!hybrid.Contains(layer, part))
                {
                    continue;
                }

                material[0, part] = target[layer, part].Clone();
                has = true;
            }

            if (!has)
            {
                continue;
            }

            int contentHeight = G5Judge.HighestNonEmptyLayer(current) + 1;

            if (contentHeight <= 0)
            {
                contentHeight = 1;
            }

            ShapeDocument baseDocument = current.Resize(contentHeight, parts);

            PhysicsResult result = ShapePhysics.Stack(baseDocument, material, heightLimit + 1);

            Console.WriteLine(
                $"  L{layer}：base {contentHeight} 层，料 {PartText(material, parts)}，" +
                $"Stack -> {(result.Success ? "ok" : "FAIL " + result.Error)}");

            if (!result.Success || result.Document is null)
            {
                return;
            }

            Console.WriteLine(Ladder(result.Document));

            current = result.Document;
        }

        ShapeDocument final = G5Judge.HighestNonEmptyLayer(current) < 0
            ? current.Clone()
            : current.Resize(G5Judge.HighestNonEmptyLayer(current) + 1, parts);

        Console.WriteLine($"  A 结果 vs 目标：{Diff(target, final)}");
    }

    private static void SingleStack(ShapeDocument target, G5Hybrid hybrid, ShapeDocument remainder)
    {
        ShapeDocument hybridShape = ToShape(target, hybrid);

        foreach (int limit in new[] { target.LayerCount + 1, target.LayerCount + 5 })
        {
            PhysicsResult result = ShapePhysics.Stack(remainder, hybridShape, limit);

            Console.WriteLine(
                $"  heightLimit={limit} -> {(result.Success ? "ok" : "FAIL " + result.Error)}");

            if (!result.Success || result.Document is null)
            {
                continue;
            }

            Console.WriteLine(Ladder(result.Document));
            Console.WriteLine($"  B 结果 vs 目标：{Diff(target, result.Document)}");
        }
    }

    private static ShapeDocument ToShape(ShapeDocument target, G5Hybrid hybrid)
    {
        var shape = new ShapeDocument(target.LayerCount, target.PartCount);

        for (int layer = 0; layer < target.LayerCount; layer++)
        {
            for (int part = 0; part < target.PartCount; part++)
            {
                if (hybrid.Contains(layer, part))
                {
                    shape[layer, part] = target[layer, part].Clone();
                }
            }
        }

        return shape;
    }

    private static string Ladder(ShapeDocument shape)
    {
        var builder = new StringBuilder();

        for (int layer = shape.LayerCount - 1; layer >= 0; layer--)
        {
            builder.Append("  z").Append(layer).Append("  ").Append(Solver4Text.Layer(shape, layer)).AppendLine();
        }

        return builder.ToString();
    }

    private static string PartText(ShapeDocument one, int parts)
    {
        var builder = new StringBuilder();

        for (int part = 0; part < parts; part++)
        {
            builder.Append(G5ShapeDiff.Char(one[0, part].Type));
        }

        return builder.ToString();
    }

    private static string Diff(ShapeDocument expected, ShapeDocument actual)
    {
        string diff = G5ShapeDiff.Describe(expected, actual);

        return diff.Length == 0 ? "一致" : diff;
    }

    private static ShapeDocument FromTopDown(params string[] layers)
    {
        var shape = new ShapeDocument(layers.Length, 4);

        for (int index = 0; index < layers.Length; index++)
        {
            string text = layers[index];
            int layer = layers.Length - 1 - index;

            for (int part = 0; part < 4 && part < text.Length; part++)
            {
                shape[layer, part] = text[part] switch
                {
                    'T' => ShapeCell.Shape('C', 'u'),
                    'P' => ShapeCell.Pin(),
                    'c' => ShapeCell.Crystal('r'),
                    _ => ShapeCell.Empty()
                };
            }
        }

        return shape;
    }
}
