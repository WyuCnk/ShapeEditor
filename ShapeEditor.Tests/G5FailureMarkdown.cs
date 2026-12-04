using System.Globalization;
using System.Text;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Analysis.Tmam.G5;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Tests;

/// <summary>失败报告（人读）的一条记录。</summary>
internal sealed class G5FailureMarkdownEntry
{
    public G5FailureMarkdownEntry(
        long index,
        string shortCode,
        ShapeDocument originalShape,
        G5Verdict verdict,
        G5FailurePoint point)
    {
        Index = index;
        ShortCode = shortCode;
        OriginalShape = originalShape;
        Verdict = verdict;
        Point = point;
    }

    /// <summary>记录下标。</summary>
    public long Index { get; }

    /// <summary>短代码（原图方向）。</summary>
    public string ShortCode { get; }

    /// <summary>原图（竖式图按它画，方向和数据集一致）。</summary>
    public ShapeDocument OriginalShape { get; }

    /// <summary>判定结果（含规范化旋转角 / I2 的层轨迹）。</summary>
    public G5Verdict Verdict { get; }

    /// <summary>失败定位。</summary>
    public G5FailurePoint Point { get; }
}

/// <summary>
/// 失败报告 <c>failures.md</c>：给人手写条件用。
///
/// <para>每条失败：竖式图（顶层在前，复用 <see cref="Solver4Text.Layer"/>）+ 局部键表
/// （每层 types / enable / tower / 四个支撑标记，标记按 <c>1:0110</c> 的形式给出 q0..q3）。
/// 支撑标记直接取 <see cref="G5Precompute.Support"/>，不另写一套渲染。</para>
/// </summary>
internal static class G5FailureMarkdown
{
    /// <summary>渲染整份报告。</summary>
    public static string Render(
        string summary,
        IReadOnlyList<G5FailureMarkdownEntry> entries)
    {
        var builder = new StringBuilder();

        builder.AppendLine("# G5 失败报告（人读）");
        builder.AppendLine();
        builder.AppendLine(summary);
        builder.AppendLine();

        if (entries.Count == 0)
        {
            builder.AppendLine("本轮没有失败。");
            return builder.ToString();
        }

        builder.AppendLine(
            "> 竖式图按层从高到低（顶层在前），每层 4 个字符：`T` 图 / `P` 顶 / `c` 晶 / `.` 空。");
        builder.AppendLine(
            "> 局部键是**规范化（canonical）坐标**：`types` 同字符含义，`enable` 是" +
            "「上方已拆」四位（`----` = 该层没被查表），`tower` 两位 = 本层含主水晶塔象限 / 主象限，" +
            "支撑标记 `1:0110` = 标记 1（左）在 q0..q3 的取值，其余同理。");
        builder.AppendLine();

        foreach (G5FailureMarkdownEntry entry in entries)
        {
            AppendEntry(builder, entry);
        }

        return builder.ToString();
    }

    private static void AppendEntry(StringBuilder builder, G5FailureMarkdownEntry entry)
    {
        G5FailurePoint point = entry.Point;
        G5Precompute? pre = entry.Verdict.Pre;

        builder.AppendLine($"## #{entry.Index.ToString(CultureInfo.InvariantCulture)}  {entry.ShortCode}");
        builder.AppendLine();
        builder.AppendLine(
            $"iteration {point.Iteration.Name()} / 阶段 {point.Stage} / 层 {point.LayerKey} / " +
            $"rotation {entry.Verdict.Rotation.ToString(CultureInfo.InvariantCulture)}");
        builder.AppendLine($"predicateBits {point.PredicateBits}");
        builder.AppendLine($"matchedRule {point.MatchedRule}");
        builder.AppendLine($"candidateRules {point.CandidateRules}");
        builder.AppendLine();

        builder.AppendLine("竖式图（顶层在前）：");

        ShapeDocument original = entry.OriginalShape;

        for (int layer = original.LayerCount - 1; layer >= 0; layer--)
        {
            string text = Solver4Text.Layer(original, layer);
            string marker = layer == point.Layer ? "   ← 失败层" : string.Empty;

            builder.AppendLine($"z{layer}  {text}{marker}");
        }

        builder.AppendLine();
        builder.AppendLine("局部键（canonical；只列有内容的层）：");

        if (pre is null)
        {
            builder.AppendLine("（没有预计算，无法给出局部键）");
            builder.AppendLine();
            return;
        }

        builder.AppendLine("层   types  enable  tower  支撑标记(1/2/3/4，每项 4 位，q0..q3)");

        ShapeDocument canonical = pre.Shape;

        for (int layer = canonical.LayerCount - 1; layer >= 0; layer--)
        {
            if (canonical.IsLayerEmpty(layer))
            {
                continue;
            }

            string types = Solver4Text.Layer(canonical, layer);

            G5KeyFacts? facts = FindTrail(entry, layer);

            string enable = facts is null ? "----" : Bits(facts.Enable);

            string tower = facts is null ? Towers(pre, canonical, layer) : Bits(facts.Towers);

            string supports = string.Join(
                " ",
                Enumerable.Range(0, 4).Select(flag =>
                    $"{flag + 1}:{SupportBits(pre, layer, flag)}"));

            string marker = layer == point.Layer ? "   ← 失败层" : string.Empty;

            builder.AppendLine(
                $"L{layer,-2} {types}   {enable}    {tower}     {supports}{marker}");
        }

        builder.AppendLine();
        AppendTrace(builder, entry);
    }

    /// <summary>
    /// 管线轨迹：I2 的逐层行 + I3/I4 每一步的图形（竖式图复用 Solver4Text），
    /// 并在最后一步与目标不一致处标出差异位置。
    /// </summary>
    private static void AppendTrace(StringBuilder builder, G5FailureMarkdownEntry entry)
    {
        G5Verdict verdict = entry.Verdict;
        ShapeDocument? target = verdict.Pre?.Shape;

        builder.AppendLine("== 管线轨迹 ==");

        foreach (G5IterationResult iteration in verdict.Iterations)
        {
            if (iteration.Trace.Count == 0)
            {
                continue;
            }

            builder.AppendLine($"{G5Iterations.Name(iteration.Iteration)}：");

            ShapeDocument? lastShape = null;

            foreach (G5TraceStep step in iteration.Trace)
            {
                string shape = step.Shape is null
                    ? string.Empty
                    : "  " + Solver4Text.DescribeTopDown(step.Shape);

                string detail = step.Detail.Length == 0 ? string.Empty : "  " + step.Detail;

                builder.AppendLine($"  {step.Title}{detail}{shape}");

                if (step.Shape is not null)
                {
                    lastShape = step.Shape;
                }
            }

            // 差异只对「与目标逐格比对」的旧阶段有意义；现在 I3/I4 判半边白名单，
            // 构造产物本来就不等于目标，不再打印目标差异。
            bool compareStage = iteration.Trace.Any(step => step.Title == "compare");

            if (compareStage && lastShape is not null && target is not null)
            {
                string diff = G5ShapeDiff.Describe(target, lastShape);

                if (diff.Length > 0)
                {
                    builder.AppendLine($"  差异 {diff}");
                }
            }

            builder.AppendLine();
        }
    }

    private static G5KeyFacts? FindTrail(G5FailureMarkdownEntry entry, int layer)
    {
        foreach (G5IterationResult result in entry.Verdict.Iterations)
        {
            foreach (G5KeyFacts facts in result.LayerTrail)
            {
                if (facts.Layer == layer)
                {
                    return facts;
                }
            }
        }

        return null;
    }

    private static string Bits(IReadOnlyList<bool> values)
    {
        var builder = new StringBuilder(values.Count);

        foreach (bool value in values)
        {
            builder.Append(value ? '1' : '0');
        }

        return builder.ToString();
    }

    /// <summary>本层 tower 两位：是否含主水晶塔象限的块 / 是否含主象限的块。</summary>
    private static string Towers(G5Precompute pre, ShapeDocument canonical, int layer)
    {
        bool mainCrystal = false;
        bool main = false;

        for (int part = 0; part < canonical.PartCount; part++)
        {
            if (canonical[layer, part].Type == CellType.Empty)
            {
                continue;
            }

            if (pre.MainCrystalTowerPart == part)
            {
                mainCrystal = true;
            }

            if (pre.MainPart == part)
            {
                main = true;
            }
        }

        return (mainCrystal ? "1" : "0") + (main ? "1" : "0");
    }

    /// <summary>某一支撑标记（0=左 … 3=对角右）在 q0..q3 的 4 位取值。</summary>
    private static string SupportBits(G5Precompute pre, int layer, int flag)
    {
        var builder = new StringBuilder(4);

        for (int part = 0; part < 4; part++)
        {
            builder.Append(pre.Support(layer, part)[flag] ? '1' : '0');
        }

        return builder.ToString();
    }
}
