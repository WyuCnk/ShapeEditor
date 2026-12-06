using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>AC 判定的结果（两半白名单 + hybrid 堆回 + 与目标比对）。</summary>
public sealed class G5AcResult
{
    public G5AcResult(
        bool ac,
        bool halfOk,
        string detail,
        ShapeDocument? stacked,
        string diff)
    {
        Ac = ac;
        HalfOk = halfOk;
        Detail = detail;
        Stacked = stacked;
        Diff = diff;
    }

    /// <summary>是否 AC。</summary>
    public bool Ac { get; }

    /// <summary>两半白名单是否通过（通过但堆不回时仍是 true）。</summary>
    public bool HalfOk { get; }

    /// <summary>说明。</summary>
    public string Detail { get; }

    /// <summary>堆回后的图形（失败时 null）。</summary>
    public ShapeDocument? Stacked { get; }

    /// <summary>与目标的差异（空 = 一致）。</summary>
    public string Diff { get; }
}

/// <summary>
/// I2 的 AC 判定（R13 起）：
///
/// <list type="number">
/// <item>剩余 <c>R = 目标 − 当前 hybrid</c>；</item>
/// <item>R 的两半在白名单里（两个方向任一成立）；</item>
/// <item>通过后再用**真实 `ShapePhysics.Stack`** 把 hybrid 按层从低到高堆回 R；</item>
/// <item>与目标逐格一致 ⇒ AC；堆叠失败 / 不一致 ⇒ 这次「可交换」不算。</item>
/// </list>
///
/// <para>没有白名单时退回旧判据（<see cref="G5Judge.IsAc"/>），方便不依赖数据集的单测。</para>
/// </summary>
public static class G5AcCheck
{
    public static G5AcResult Check(
        ShapeDocument target,
        G5Precompute pre,
        HalfWhitelist? halves,
        bool diagnostics = true)
    {
        // 批量性能路径：只判 AC，不生成 Text / Diff / 堆回图形，也不克隆 swapOnly。
        if (!diagnostics)
        {
            return CheckFast(target, pre, halves);
        }

        ShapeDocument remainder = pre.BuildSwapOnly();

        bool halfOk;
        string halfText;

        if (halves is not null)
        {
            G5HalfResult half = G5Halves.Check(remainder, halves);

            halfOk = half.IsAc;
            halfText = half.Text;
        }
        else
        {
            halfOk = G5Judge.IsAc(remainder);
            halfText = halfOk ? "两半可交换（无白名单，用旧判据）" : "两半不可交换";
        }

        if (!halfOk)
        {
            return new G5AcResult(false, false, halfText, null, string.Empty);
        }

        // 没有白名单（单测 / 离线工具）时退回旧判据：不做堆回验证。
        if (halves is null)
        {
            return new G5AcResult(true, true, halfText, null, string.Empty);
        }

        if (!TryStackBack(target, pre.Hybrid, out ShapeDocument? stacked, out string note))
        {
            return new G5AcResult(false, true, halfText + "；" + note, null, string.Empty);
        }

        string diff = G5ShapeDiff.Describe(target, stacked!);

        bool ac = diff.Length == 0;

        return new G5AcResult(
            ac,
            true,
            halfText + "；" + note + (ac ? "；堆回后与目标一致" : "；堆回后不一致"),
            stacked,
            diff);
    }

    private static G5AcResult CheckFast(
        ShapeDocument target,
        G5Precompute pre,
        HalfWhitelist? halves)
    {
        bool fastHalfOk = halves is not null
            ? G5Halves.IsAcValue(pre.SwapOnlyValue(), halves)
            : G5Judge.IsAc(pre.BuildSwapOnly());

        if (!fastHalfOk)
        {
            return new G5AcResult(false, false, string.Empty, null, string.Empty);
        }

        if (halves is null || pre.Hybrid.IsEmpty)
        {
            // 没有 hybrid ⇒ 堆回是恒等操作。
            return new G5AcResult(true, true, string.Empty, null, string.Empty);
        }

        if (!TryStackBack(target, pre.Hybrid, out ShapeDocument? fastStacked, out _))
        {
            return new G5AcResult(false, true, string.Empty, null, string.Empty);
        }

        bool fastAc = G5Judge.SameStructure(target, fastStacked!);

        return new G5AcResult(fastAc, true, string.Empty, null, string.Empty);
    }

    /// <summary>
    /// 用真实 <see cref="ShapePhysics.Stack"/> 把 hybrid 按层从低到高堆回剩余图形。
    /// </summary>
    public static bool TryStackBack(
        ShapeDocument target,
        G5Hybrid hybrid,
        out ShapeDocument? stacked,
        out string note)
    {
        stacked = null;
        note = string.Empty;

        int parts = target.PartCount;
        int heightLimit = target.LayerCount;

        ShapeDocument current = target.Clone();

        // 剩余图形：目标去掉 hybrid 的格子。
        for (int layer = 0; layer < target.LayerCount; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                if (hybrid.Contains(layer, part))
                {
                    current[layer, part] = ShapeCell.Empty();
                }
            }
        }

        int stackedLayers = 0;

        for (int layer = 0; layer < target.LayerCount; layer++)
        {
            var material = new ShapeDocument(1, parts);
            bool hasMaterial = false;

            for (int part = 0; part < parts; part++)
            {
                if (!hybrid.Contains(layer, part))
                {
                    continue;
                }

                material[0, part] = target[layer, part].Clone();
                hasMaterial = true;
            }

            if (!hasMaterial)
            {
                continue;
            }

            int contentHeight = G5Judge.HighestNonEmptyLayer(current) + 1;

            if (contentHeight <= 0)
            {
                contentHeight = 1;
            }

            ShapeDocument baseDocument = current.Resize(contentHeight, parts);

            // Stack 会在上方的料和底料之间留一层空层，最后再截断到 heightLimit；
            // 这里给足一层余量，塌落之后再裁掉顶部的空层。
            PhysicsResult result = ShapePhysics.Stack(baseDocument, material, heightLimit + 1);

            if (!result.Success || result.Document is null)
            {
                note = $"L{layer} 堆叠失败（{result.Error}）";
                return false;
            }

            ShapeDocument next = result.Document;

            // 料必须落在它原本那一层（物理塌落后停在哪就是哪，不做位置对齐）。
            if (!LayerContains(next, layer, material, parts))
            {
                note = $"L{layer} 的料没有停在该层（堆叠后对不上）";
                return false;
            }

            current = next;
            stackedLayers++;
        }

        stacked = current.Resize(target.LayerCount, parts);
        note = $"堆回 hybrid {stackedLayers} 层（真实 Stack）";

        return true;
    }

    /// <summary>去掉顶部连续的空层。</summary>
    private static ShapeDocument TrimEmptyTop(ShapeDocument shape)
    {
        int top = G5Judge.HighestNonEmptyLayer(shape);

        return top < 0 ? shape.Clone() : shape.Resize(top + 1, shape.PartCount);
    }

    /// <summary>料的格子是否都停在指定层。</summary>
    private static bool LayerContains(
        ShapeDocument stacked,
        int layer,
        ShapeDocument material,
        int parts)
    {
        if (layer < 0 || layer >= stacked.LayerCount)
        {
            return false;
        }

        for (int part = 0; part < parts; part++)
        {
            CellType expected = material[0, part].Type;

            if (expected == CellType.Empty)
            {
                continue;
            }

            if (stacked[layer, part].Type != expected)
            {
                return false;
            }
        }

        return true;
    }
}
