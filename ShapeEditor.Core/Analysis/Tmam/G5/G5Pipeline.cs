using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>
/// 预留槽位钩子的一次调用结果（S1 多层条件 / S2 跨层 deny / 咸鱼）。
///
/// <para>现阶段两个槽位都是<b>空实现</b>：能调用、能在日志里留痕（「走了 S2」），
/// 但不会自己 deny 任何块。<see cref="Deny"/> 是给后续实现（和测试）用的 API。</para>
/// </summary>
public sealed class G5SlotOutcome
{
    public G5SlotOutcome(string slot, bool invoked, bool implemented, string note)
    {
        Slot = slot;
        Invoked = invoked;
        Implemented = implemented;
        Note = note;
    }

    /// <summary>槽位名：<c>S1</c> / <c>S2</c>。</summary>
    public string Slot { get; }

    /// <summary>是否真的被调用（槽位配置了内容）。</summary>
    public bool Invoked { get; }

    /// <summary>钩子是否已经实现（现在恒 false）。</summary>
    public bool Implemented { get; }

    /// <summary>说明（写进日志）。</summary>
    public string Note { get; }

    /// <summary>本次 deny 掉（从 hybrid 移出）的块数。</summary>
    public int DeniedCount { get; init; }

    /// <summary>是否改动了 hybrid / 已拆集合。</summary>
    public bool Changed => DeniedCount > 0;
}

/// <summary>
/// deny 的落地对象：把块从 <see cref="G5Hybrid"/> 移出（还回前态），并记录日志。
///
/// <para>S1 / S2 钩子拿到的就是这个上下文；实现钩子时调用
/// <see cref="Deny"/> 即可把多拆的块还回去。</para>
/// </summary>
public sealed class G5SlotContext
{
    public G5SlotContext(G5Hybrid? hybrid, IReadOnlyList<string>? notes)
    {
        Hybrid = hybrid;

        if (notes is List<string> list)
        {
            Notes = list;
        }
    }

    /// <summary>当前 hybrid（= stack）。deny 会直接从里面移出块。</summary>
    public G5Hybrid? Hybrid { get; }

    /// <summary>日志。</summary>
    public List<string> Notes { get; } = new();

    /// <summary>本次真正 deny 掉的块。</summary>
    public List<(int Layer, int Part)> Denied { get; } = new();

    /// <summary>
    /// 把一格从 hybrid 移出（还回前态）。返回是否真的移出。
    /// </summary>
    public bool Deny(int layer, int part, string reason)
    {
        if (Hybrid is null)
        {
            return false;
        }

        if (!Hybrid.Remove(layer, part))
        {
            return false;
        }

        Denied.Add((layer, part));
        Notes.Add($"deny L{layer} q{part}（{reason}）：从 hybrid 移出，回到 swapOnly。");

        return true;
    }
}

/// <summary>
/// S1 / S2 槽位钩子：I2 拆到底仍不可交换时按 <c>S2（跨层 deny / 咸鱼）→ S1（多层条件）</c>
/// 的顺序调用，然后把「stack = hybrid − deny」传给 I3。
///
/// <para>现在只做留痕：钩子不 deny 任何块（<see cref="Apply"/> 里没有 deny 调用），
/// 但 <see cref="G5SlotContext.Deny"/> 这条 API 已就位，后续实现与测试都可以用。
/// 调用顺序固定 S2 → S1。</para>
/// </summary>
public static class G5SlotHooks
{
    /// <summary>
    /// 调用槽位钩子。返回实际被调用的槽位（按 S2 → S1 顺序）；槽位没配置就不调用、也不留痕。
    /// </summary>
    public static IReadOnlyList<G5SlotOutcome> Apply(
        G5SlotPlan? slots,
        G5Hybrid? hybrid,
        IReadOnlyList<string>? notes)
    {
        var outcomes = new List<G5SlotOutcome>();

        if (slots is null)
        {
            return outcomes;
        }

        var context = new G5SlotContext(hybrid, notes);

        ApplyOne("S2", slots.S2, "跨层 deny / 咸鱼", context, outcomes);
        ApplyOne("S1", slots.S1, "多层条件", context, outcomes);

        if (notes is List<string> list)
        {
            list.AddRange(context.Notes);
        }

        return outcomes;
    }

    private static void ApplyOne(
        string slot,
        string? content,
        string description,
        G5SlotContext context,
        List<G5SlotOutcome> outcomes)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        // 钩子目前是空实现：能调用、留痕，但不 deny。
        string note = $"{slot} {description}（\"{content}\"）未实现：已拆集合不变。";

        outcomes.Add(new G5SlotOutcome(
            slot,
            invoked: true,
            implemented: false,
            note)
        {
            DeniedCount = 0
        });

        context.Notes.Add($"走了 {slot}：{description}未实现，已拆集合不变。");
    }
}

/// <summary>I3 / I4 管线的上下文。</summary>
public sealed class G5PipelineContext
{
    public G5PipelineContext(
        G5Iteration iteration,
        ShapeDocument target,
        ShapeDocument current,
        G5Precompute? pre = null,
        G5Hybrid? stack = null,
        G5LiftPlan? liftPlan = null)
    {
        Iteration = iteration;
        Target = target;
        Current = current;
        Pre = pre;
        Stack = stack;
        LiftPlan = liftPlan;
    }

    /// <summary>本管线属于哪个 iteration（I3 / I4）。</summary>
    public G5Iteration Iteration { get; }

    /// <summary>目标图形（原图，canonical 坐标）。</summary>
    public ShapeDocument Target { get; }

    /// <summary>当前图形：I2 传下来的「原图 − 已拆」（没拆过就是原图，canonical 坐标）。</summary>
    public ShapeDocument Current { get; set; }

    /// <summary>预计算（填充晶体要用主水晶塔象限 / 顶层；可为 null）。</summary>
    public G5Precompute? Pre { get; }

    /// <summary>stack = hybrid − deny（要堆回去的块）；可为 null。</summary>
    public G5Hybrid? Stack { get; }

    /// <summary>I4 的抬升表（I3 为 null）。</summary>
    public G5LiftPlan? LiftPlan { get; }

    /// <summary>半边白名单（I3 / I4 的成功判据；null = 没加载）。</summary>
    public HalfWhitelist? Halves { get; init; }

    /// <summary>填充实现（Old = 通用 fill；Fast = 4q5l 打表 FastFill）。</summary>
    public G5FillMode FillMode { get; init; } = G5FillMode.Old;

    /// <summary>是否把每次 FastFill 的逐格诊断写进 trace（单图形 --fill-trace）。</summary>
    public bool FillTrace { get; init; }

    /// <summary>fill 诊断编号起点（I3=0，I4=1，标题显示 #1/#2）。</summary>
    public int FillTraceNumber { get; init; }

    /// <summary>规则级统计（<c>--rules-hit</c> 用；null = 不统计）。</summary>
    public G5RuleStats? RuleStats { get; init; }

    /// <summary>动作观测（<c>--action-digest</c> 用；null = 不记录）。</summary>
    public G5ActionObservation? Actions { get; init; }

    /// <summary>管线轨迹：每一步的图形（给 failures.md / 单图形模式用）。</summary>
    public List<G5TraceStep> Trace { get; } = new();

    /// <summary>顶针次数 rank（管线里由顶针 / 堆叠步骤给出）。</summary>
    public int Rank { get; set; }

    /// <summary>填充晶体填了几格（判定「有没有真的做构造」用）。</summary>
    public int FilledCount { get; set; }

    /// <summary>堆叠了几层（判定「有没有真的做构造」用）。</summary>
    public int StackedLayers { get; set; }

    /// <summary>管线日志（每一步的说明，写进 run.log）。</summary>
    public List<string> Notes { get; } = new();
}

/// <summary>管线某一步的结果。</summary>
public sealed class G5StageResult
{
    private G5StageResult(bool success, bool implemented, string stage, string note, ShapeDocument? shape)
    {
        Success = success;
        Implemented = implemented;
        Stage = stage;
        Note = note;
        Shape = shape;
    }

    /// <summary>该步是否成功完成。</summary>
    public bool Success { get; }

    /// <summary>该步是否已经实现。</summary>
    public bool Implemented { get; }

    /// <summary>阶段名：<c>lift</c> / <c>fill</c> / <c>pin-stack</c> / <c>compare</c>。</summary>
    public string Stage { get; }

    /// <summary>说明。</summary>
    public string Note { get; }

    /// <summary>该步输出的图形（null = 沿用输入）。</summary>
    public ShapeDocument? Shape { get; }

    /// <summary>成功。</summary>
    public static G5StageResult Ok(string stage, string note, ShapeDocument? shape = null)
    {
        return new G5StageResult(true, true, stage, note, shape);
    }

    /// <summary>该步失败（已实现但不成立）。</summary>
    public static G5StageResult Failed(string stage, string note, ShapeDocument? shape = null)
    {
        return new G5StageResult(false, true, stage, note, shape);
    }

    /// <summary>该步还没实现。</summary>
    public static G5StageResult NotImplemented(string stage, string note)
    {
        return new G5StageResult(false, false, stage, note, null);
    }
}

/// <summary>
/// 管线的一步（可插拔）：抬升 / 填充晶体 / 顶针·堆叠 / 与目标比对。
///
/// <para>新增一步只需继承本类并塞进 <see cref="G5Pipeline"/>；
/// 未实现的步骤返回 <see cref="G5StageResult.NotImplemented"/>，管线会停在该阶段并记录阶段名。</para>
/// </summary>
public abstract class G5PipelineStage
{
    /// <summary>阶段名（写进迭代结论 / run.log）。</summary>
    public abstract string Name { get; }

    /// <summary>是否已经实现。</summary>
    public abstract bool IsImplemented { get; }

    /// <summary>阶段说明（日志里用）。</summary>
    public abstract string Describe { get; }

    /// <summary>执行本步。</summary>
    public abstract G5StageResult Execute(G5PipelineContext context);
}

/// <summary>
/// I4 的①抬升：按 <see cref="G5LiftPlan"/> 找第一条条件全成立的规则，
/// 只移动点名的单块（源层 → 目标层）；抬升后照常继续后续步骤（不做稳定性预判）。
///
/// <para>失败阶段：源块不存在 / 越界 ⇒ <c>lift@qN</c>；没有规则命中 ⇒ <c>lift</c>。</para>
/// </summary>
public sealed class G5LiftStage : G5PipelineStage
{
    public override string Name => "lift";

    public override bool IsImplemented => true;

    public override string Describe => "按抬升表把点名的单块上移";

    public override G5StageResult Execute(G5PipelineContext context)
    {
        G5LiftResult result = G5Lifter.Apply(
            context.Current, context.LiftPlan, context.RuleStats);

        // 观测：抬升成功 / 命中但失败都记下来（没命中保持「未执行」）。
        context.Actions?.RecordLift(result);

        if (!result.Matched)
        {
            return G5StageResult.Failed(
                "lift",
                "没有抬升规则命中" +
                (context.LiftPlan is null || context.LiftPlan.IsBlank ? "（I4 没有配规则）" : "。"));
        }

        if (result.Stage.Length > 0)
        {
            return G5StageResult.Failed(result.Stage, result.Note);
        }

        return G5StageResult.Ok(Name, result.Note, result.Shape);
    }
}

/// <summary>
/// I3 的①填充晶体（<b>写死</b>，不配置）：从主水晶塔象限往下逐层填，6 条禁填条件，填完去掉最底层。
/// 规则见 <see cref="G5CrystalFill"/>。
/// </summary>
public sealed class G5FillCrystalsStage : G5PipelineStage
{
    public override string Name => "fill";

    public override bool IsImplemented => true;

    public override string Describe => "填充晶体（6 条禁填条件，写死）";

    public override G5StageResult Execute(G5PipelineContext context)
    {
        int? part = context.Pre?.MainCrystalTowerPart;

        if (part is null)
        {
            return G5StageResult.Ok(Name, "没有晶体 ⇒ 跳过填充晶体。", context.Current);
        }

        if (context.FillMode == G5FillMode.Old && context.Pre is not null)
        {
            context.Trace.Add(new G5TraceStep(
                "fill 诊断",
                $"顶晶 q{context.Pre.TopCrystalPart}；" +
                $"主水晶塔 q{context.Pre.MainCrystalTowerPart}；" +
                $"主象限 q{context.Pre.MainPart}\n" +
                G5CrystalFill.ExplainFill(context.Current, part.Value)));
        }

        G5CrystalFillResult filled = context.FillMode == G5FillMode.Fast
            ? G5CrystalFill.FastFill(context.Current, part.Value)
            : G5CrystalFill.Fill(context.Current, part.Value);

        if (!filled.Success)
        {
            return G5StageResult.Failed("fill", filled.Error);
        }

        if (context.FillTrace && context.FillMode == G5FillMode.Fast)
        {
            context.Trace.Add(new G5TraceStep(
                $"fill #{context.FillTraceNumber + 1}（iteration {context.Iteration.Name()}）",
                G5CrystalFill.FastFillTrace(context.Current, part.Value)));
        }

        if (!string.IsNullOrEmpty(filled.SupplementNote))
        {
            context.Trace.Add(new G5TraceStep("q2 L1 补充", filled.SupplementNote));
        }

        if (!string.IsNullOrEmpty(filled.ConnectivityNote))
        {
            context.Trace.Add(new G5TraceStep("连通检查", filled.ConnectivityNote));
        }

        context.FilledCount += filled.FilledCount;

        return G5StageResult.Ok(
            Name,
            filled.Note,
            filled.Shape);
    }
}

/// <summary>
/// I3 的②顶针 / 堆叠：<b>前态 → 顶针（rank 次）→ 把 stack 按层从低到高堆回去</b>。
///
/// <list type="bullet">
/// <item>顶针用现有 <see cref="ShapePhysics.Pin"/>，rank 从 0 试到 pin_bound；</item>
/// <item>堆叠用现有 <see cref="ShapePhysics.Stack"/>，按层从低到高，把 stack 的块加回去；</item>
/// <item>选第一个「与目标逐格一致」的 rank；都不一致就交还最后一个候选，让 compare 判失败。</item>
/// </list>
///
/// <para>失败阶段名：顶针做不出来 ⇒ <c>pin</c>；堆叠做不出来 ⇒ <c>stack</c>。</para>
/// </summary>
public sealed class G5PinStackStage : G5PipelineStage
{
    public override string Name => "pin-stack";

    public override bool IsImplemented => true;

    public override string Describe => "固定顶针 1 次 + 堆叠 stack + 逐格比对";

    public override G5StageResult Execute(G5PipelineContext context)
    {
        int parts = context.Current.PartCount;
        int layers = context.Target.LayerCount;

        context.Rank = 1;

        PhysicsResult pin = ShapePhysics.Pin(context.Current);

        if (!pin.Success || pin.Document is null)
        {
            context.Trace.Add(new G5TraceStep(
                "顶一次后",
                "顶针失败：" + (!string.IsNullOrEmpty(pin.Error) ? pin.Error : "未知原因")));

            return G5StageResult.Failed(
                "pin",
                "固定 rank 1 顶针失败" +
                (string.IsNullOrEmpty(pin.Error) ? "。" : "：" + pin.Error));
        }

        ShapeDocument pinned = pin.Document!;

        context.Trace.Add(new G5TraceStep("顶一次后", "顶针 1 次", pinned));

        ShapeDocument stacked = pinned;
        int stackedLayers = 0;

        for (int layer = 0; layer < layers; layer++)
        {
            if (context.Stack is null || !LayerHasMaterial(context.Stack, layer, parts))
            {
                continue;
            }

            var material = new ShapeDocument(1, parts);

            for (int part = 0; part < parts; part++)
            {
                if (context.Stack.Contains(layer, part))
                {
                    material[0, part] = context.Target[layer, part].Clone();
                }
            }

            int contentHeight = G5Judge.HighestNonEmptyLayer(stacked) + 1;

            if (contentHeight <= 0)
            {
                contentHeight = 1;
            }

            ShapeDocument baseDocument = stacked.Resize(contentHeight, parts);

            PhysicsResult stack = ShapePhysics.Stack(baseDocument, material, layers);

            if (!stack.Success || stack.Document is null)
            {
                context.Trace.Add(new G5TraceStep(
                    "堆叠 hybrid 后",
                    $"L{layer} 堆叠失败（{stack.Error}）",
                    stacked));

                return G5StageResult.Failed(
                    "stack",
                    $"L{layer} 堆叠失败（{stack.Error}）。");
            }

            ShapeDocument next = stack.Document;

            // 层数是否增加、料是否在顶层都只是启发式；合法「填空型堆叠」不会增加高度。
            // 这里只认 Stack 的物理成功，最终由 Target 逐格比对裁决。
            stacked = next;
            stackedLayers++;
        }

        ShapeDocument compared = stacked.Resize(layers, parts);

        context.Trace.Add(new G5TraceStep(
            "堆叠 hybrid 后",
            $"堆叠 {stackedLayers} 层（真实 Stack）",
            compared));

        context.StackedLayers = stackedLayers;

        string diff = G5ShapeDiff.Describe(context.Target, compared);

        if (diff.Length > 0)
        {
            context.Trace.Add(new G5TraceStep("compare 差异", diff, compared));

            return G5StageResult.Failed(
                "compare",
                $"顶针 1 次 + 堆叠 {stackedLayers} 层后与目标不一致：{diff}。",
                compared);
        }

        return G5StageResult.Ok(
            Name,
            $"顶针 1 次 + 堆叠 {stackedLayers} 层（真实 Stack）：与目标逐格一致。",
            compared);
    }

    /// <summary>该层的 stack 里是否有块。</summary>
    private static bool LayerHasMaterial(G5Hybrid stack, int layer, int parts)
    {
        for (int part = 0; part < parts; part++)
        {
            if (stack.Contains(layer, part))
            {
                return true;
            }
        }

        return false;
    }
}

public static class G5PinBound
{
    public static int Compute(ShapeDocument target)
    {
        int lowest = -1;
        int highest = -1;

        for (int layer = 0; layer < target.LayerCount; layer++)
        {
            for (int part = 0; part < target.PartCount; part++)
            {
                if (target[layer, part].Type != CellType.Crystal)
                {
                    continue;
                }

                if (lowest < 0)
                {
                    lowest = layer;
                }

                highest = layer;
            }
        }

        if (lowest < 0)
        {
            return 0;
        }

        int bound = Math.Min(lowest, Math.Max(0, highest - 1));

        if (target.LayerCount == 5)
        {
            bound = Math.Min(bound, highest == 4 ? 2 : 1);
        }

        return Math.Max(0, bound);
    }
}

/// <summary>
/// I3 的③半边白名单判定：两方向（q0q1|q2q3、q1q2|q3q0）任一成立 ⇒ 可交换 ⇒ 成功（AC 类）。
///
/// <para>复用 <see cref="HalfWhitelist"/>（halves.bin）与 <see cref="G5Halves"/> 的拆分，
/// 不再与目标图形逐格比对。</para>
/// </summary>
public sealed class G5HalvesStage : G5PipelineStage
{
    public override string Name => "halves";

    public override bool IsImplemented => true;

    public override string Describe => "两方向半边白名单判定";

    public override G5StageResult Execute(G5PipelineContext context)
    {
        if (context.Halves is null)
        {
            return G5StageResult.Failed(
                "halves",
                "没有加载半边白名单（halves.bin），无法判定。");
        }

        G5HalfResult result = G5Halves.Check(context.Current, context.Halves);

        if (result.IsAc)
        {
            return G5StageResult.Ok(
                Name,
                result.Text + " ⇒ 成功（AC 类）。",
                context.Current);
        }

        return G5StageResult.Failed(Name, result.Text, context.Current);
    }
}

/// <summary>一次管线执行的结果。</summary>
public sealed class G5PipelineResult
{
    public G5PipelineResult(
        bool success,
        bool completed,
        string stage,
        string note,
        ShapeDocument? shape,
        int rank = 0)
    {
        Success = success;
        Completed = completed;
        Stage = stage;
        Note = note;
        Shape = shape;
        Rank = rank;
    }

    /// <summary>管线是否成功（跑完且与目标一致）。</summary>
    public bool Success { get; }

    /// <summary>管线是否跑完了所有步骤。</summary>
    public bool Completed { get; }

    /// <summary>停在哪一步（成功时 = 最后一步）。</summary>
    public string Stage { get; }

    /// <summary>说明。</summary>
    public string Note { get; }

    /// <summary>管线输出图形。</summary>
    public ShapeDocument? Shape { get; }

    /// <summary>顶针次数 rank（现在恒 0：顶针 / 堆叠还没接）。</summary>
    public int Rank { get; }
}

/// <summary>
/// I3 / I4 的收尾：把 hybrid（context.Stack）按层从低到高用真实
/// <see cref="ShapePhysics.Stack"/> 堆到当前 fill 结果上，再与目标逐格比对。
/// 不做顶针（顶针留给 I5）。
/// </summary>
public sealed class G5StackCompareStage : G5PipelineStage
{
    public override string Name => "stack-compare";

    public override bool IsImplemented => true;

    public override string Describe => "堆回 hybrid 并与目标逐格比对";

    public override G5StageResult Execute(G5PipelineContext context)
    {
        int parts = context.Current.PartCount;
        int layers = context.Target.LayerCount;

        ShapeDocument stacked = context.Current;
        int stackedLayers = 0;

        for (int layer = 0; layer < layers; layer++)
        {
            if (context.Stack is null || !LayerHasMaterial(context.Stack, layer, parts))
            {
                continue;
            }

            var material = new ShapeDocument(1, parts);

            for (int part = 0; part < parts; part++)
            {
                if (context.Stack.Contains(layer, part))
                {
                    material[0, part] = context.Target[layer, part].Clone();
                }
            }

            int contentHeight = G5Judge.HighestNonEmptyLayer(stacked) + 1;

            if (contentHeight <= 0)
            {
                contentHeight = 1;
            }

            ShapeDocument baseDocument = stacked.Resize(contentHeight, parts);

            PhysicsResult stack = ShapePhysics.Stack(baseDocument, material, layers);

            if (!stack.Success || stack.Document is null)
            {
                return G5StageResult.Failed(
                    "stack",
                    $"L{layer} 堆叠失败（{stack.Error}）。");
            }

            ShapeDocument next = stack.Document;

            if (next.LayerCount <= contentHeight)
            {
                return G5StageResult.Failed(
                    "stack",
                    $"L{layer} 放不住（堆叠后层数没有增加）。");
            }

            if (!TopLayerContains(next, material, parts))
            {
                return G5StageResult.Failed(
                    "stack",
                    $"L{layer} 堆叠后内容不符（料没有留在顶层）。");
            }

            stacked = next;
            stackedLayers++;
        }

        ShapeDocument compared = stacked.Resize(layers, parts);

        string diff = G5ShapeDiff.Describe(context.Target, compared);

        if (diff.Length > 0)
        {
            return G5StageResult.Failed(
                "compare",
                $"堆回 {stackedLayers} 层后与目标不一致：{diff}。");
        }

        context.StackedLayers = stackedLayers;

        return G5StageResult.Ok(
            Name,
            $"堆回 {stackedLayers} 层（真实 Stack）：与目标逐格一致。",
            compared);
    }

    private static bool LayerHasMaterial(G5Hybrid stack, int layer, int parts)
    {
        for (int part = 0; part < parts; part++)
        {
            if (stack.Contains(layer, part))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TopLayerContains(ShapeDocument stacked, ShapeDocument material, int parts)
    {
        int top = stacked.LayerCount - 1;

        for (int part = 0; part < parts; part++)
        {
            CellType expected = material[0, part].Type;

            if (expected == CellType.Empty)
            {
                continue;
            }

            if (stacked[top, part].Type != expected)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// I3 / I4 的管线：<b>（抬升 →）填充 → 半边白名单判定 → 顶针 + 堆回比对</b>。
///
/// <list type="bullet">
/// <item><b>I3</b>：填充 → 半边白名单 → pin-stack（<see cref="I3"/>）；</item>
/// <item><b>I4</b>：抬升 → 填充 → 半边白名单 → pin-stack（<see cref="I4"/>）。</item>
/// </list>
/// </summary>
public sealed class G5Pipeline
{
    private readonly G5PipelineStage[] _stages;

    public G5Pipeline(params G5PipelineStage[] stages)
    {
        _stages = stages ?? Array.Empty<G5PipelineStage>();
    }

    /// <summary>I3 管线：填充 → 半边白名单 → 固定顶针 1 次 + 堆回比对。</summary>
    public static G5Pipeline I3 { get; } = new(
        new G5FillCrystalsStage(),
        new G5HalvesStage(),
        new G5PinStackStage());

    /// <summary>I4 管线：抬升 → 填充 → 半边白名单 → 固定顶针 1 次 + 堆回比对。</summary>
    public static G5Pipeline I4 { get; } = new(
        new G5LiftStage(),
        new G5FillCrystalsStage(),
        new G5HalvesStage(),
        new G5PinStackStage());

    /// <summary>各阶段名（日志里打印管线结构）。</summary>
    public IReadOnlyList<string> StageNames
    {
        get
        {
            var names = new string[_stages.Length];

            for (int index = 0; index < _stages.Length; index++)
            {
                names[index] = _stages[index].Name;
            }

            return names;
        }
    }

    /// <summary>按顺序跑管线：遇到未实现 / 失败的步骤就停，返回停在哪一步。</summary>
    public G5PipelineResult Run(G5PipelineContext context)
    {
        if (context.Trace.Count == 0)
        {
            context.Trace.Add(new G5TraceStep("前态", "进入管线时的图形", context.Current.Clone()));
        }

        if (_stages.Length == 0)
        {
            return new G5PipelineResult(false, true, "-", "空管线。", context.Current);
        }

        for (int index = 0; index < _stages.Length; index++)
        {
            G5PipelineStage stage = _stages[index];

            if (!stage.IsImplemented)
            {
                string note =
                    $"{context.Iteration.Name()} 管线停在 {stage.Name}（未实现）：{stage.Describe}。" +
                    $"管线结构 {string.Join(" → ", StageNames)}。";

                context.Notes.Add(note);

                return new G5PipelineResult(
                    false,
                    false,
                    stage.Name,
                    note,
                    context.Current,
                    context.Rank);
            }

            G5StageResult step = stage.Execute(context);

            context.Notes.Add($"{context.Iteration.Name()} {stage.Name}：{step.Note}");

            if (step.Shape is not null)
            {
                string traceTitle = stage.Name == "pin-stack"
                    ? $"pin-stack（rank {context.Rank}）"
                    : stage.Name;

                context.Trace.Add(new G5TraceStep(
                    traceTitle,
                    step.Note,
                    step.Shape.Clone()));
            }

            if (step.Shape is not null)
            {
                context.Current = step.Shape;
            }

            if (!step.Success)
            {
                context.Trace.Add(new G5TraceStep(step.Stage, step.Note, step.Shape));

                return new G5PipelineResult(
                    false,
                    false,
                    step.Stage,
                    step.Note,
                    step.Shape ?? context.Current,
                    context.Rank);
            }
        }

        return new G5PipelineResult(
            true,
            true,
            _stages[^1].Name,
            "管线全部通过。",
            context.Current,
            context.Rank);
    }
}
