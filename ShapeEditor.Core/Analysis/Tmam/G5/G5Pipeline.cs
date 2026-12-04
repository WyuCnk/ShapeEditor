using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>
/// 预留槽位钩子的一次调用结果（S1 多层条件 / S2 跨层 deny / 咸鱼）。
///
/// <para>现阶段两个槽位都是<b>空实现</b>：能调用、能在日志里留痕（「走了 S2」），
/// 但不会调整已拆集合。<see cref="Changed"/> 恒为 false，留给后续实现。</para>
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

    /// <summary>是否改动了已拆集合（现在恒 false）。</summary>
    public bool Changed { get; init; }
}

/// <summary>
/// S1 / S2 槽位钩子：I2 拆到底仍不可交换时按 <c>S2（跨层 deny / 咸鱼）→ S1（多层条件）</c>
/// 的顺序调用，然后把「已拆集合」传给 I3。
///
/// <para>现在只做留痕：不改已拆集合、不改变结论。调用顺序固定 S2 → S1。</para>
/// </summary>
public static class G5SlotHooks
{
    /// <summary>
    /// 调用槽位钩子。返回实际被调用的槽位（按 S2 → S1 顺序）；槽位没配置就不调用、也不留痕。
    /// </summary>
    public static IReadOnlyList<G5SlotOutcome> Apply(
        G5SlotPlan? slots,
        IReadOnlyList<string>? notes)
    {
        var outcomes = new List<G5SlotOutcome>();

        if (slots is null)
        {
            return outcomes;
        }

        ApplyOne("S2", slots.S2, "跨层 deny / 咸鱼", outcomes, notes);
        ApplyOne("S1", slots.S1, "多层条件", outcomes, notes);

        return outcomes;
    }

    private static void ApplyOne(
        string slot,
        string? content,
        string description,
        List<G5SlotOutcome> outcomes,
        IReadOnlyList<string>? notes)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        string note = $"{slot} {description}（\"{content}\"）未实现：已拆集合不变。";

        outcomes.Add(new G5SlotOutcome(slot, invoked: true, implemented: false, note));

        if (notes is List<string> list)
        {
            list.Add($"走了 {slot}：{description}未实现，已拆集合不变。");
        }
    }
}

/// <summary>I3 / I4 管线的上下文。</summary>
public sealed class G5PipelineContext
{
    public G5PipelineContext(
        G5Iteration iteration,
        ShapeDocument target,
        ShapeDocument current,
        G5Precompute? pre = null)
    {
        Iteration = iteration;
        Target = target;
        Current = current;
        Pre = pre;
    }

    /// <summary>本管线属于哪个 iteration（I3 / I4）。</summary>
    public G5Iteration Iteration { get; }

    /// <summary>目标图形（原图，canonical 坐标）。</summary>
    public ShapeDocument Target { get; }

    /// <summary>当前图形：I2 传下来的「原图 − 已拆」（没拆过就是原图，canonical 坐标）。</summary>
    public ShapeDocument Current { get; set; }

    /// <summary>预计算（填充晶体要用主水晶塔象限 / 顶层；可为 null）。</summary>
    public G5Precompute? Pre { get; }

    /// <summary>顶针次数 rank（管线里由顶针 / 堆叠步骤累加；现在恒 0）。</summary>
    public int Rank { get; set; }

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
/// I4 的①抬升（TODO：抬升逻辑用户正在重新设计）。
/// </summary>
public sealed class G5LiftStage : G5PipelineStage
{
    public override string Name => "lift";

    public override bool IsImplemented => false;

    public override string Describe => "抬升（规则待用户重新设计）";

    public override G5StageResult Execute(G5PipelineContext context)
    {
        return G5StageResult.NotImplemented(Name, "抬升规则待用户给出；当前阶段留空。");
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

        G5CrystalFillResult filled = G5CrystalFill.Fill(
            context.Current,
            part.Value,
            context.Pre!.TopLayer);

        return G5StageResult.Ok(
            Name,
            string.Join("；", filled.Notes),
            filled.Shape);
    }
}

/// <summary>
/// I3 的②顶针 / 堆叠（TODO）。
/// </summary>
public sealed class G5PinStackStage : G5PipelineStage
{
    public override string Name => "pin-stack";

    public override bool IsImplemented => false;

    public override string Describe => "顶针 / 堆叠";

    public override G5StageResult Execute(G5PipelineContext context)
    {
        return G5StageResult.NotImplemented(Name, "顶针 / 堆叠规则待接入；当前阶段留空。");
    }
}

/// <summary>
/// I3 的③与目标图形逐格比对：一致 ⇒ 成功（BC 类）。
///
/// <para>按<b>格子类型</b>逐格比较（层数 / 象限数 / 空·针·晶·普通），
/// 形状码与颜色不参与判定（与 TMAM 的口径一致）。</para>
/// </summary>
public sealed class G5CompareStage : G5PipelineStage
{
    public override string Name => "compare";

    public override bool IsImplemented => true;

    public override string Describe => "与目标图形逐格比对";

    public override G5StageResult Execute(G5PipelineContext context)
    {
        if (G5Judge.SameStructure(context.Current, context.Target))
        {
            return G5StageResult.Ok(Name, "与目标逐格一致 ⇒ 成功（BC 类）。", context.Current);
        }

        return G5StageResult.Failed(Name, "与目标不一致（管线产物 ≠ 目标）。", context.Current);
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
/// I3 / I4 的管线：<b>抬升 → 填充 → 顶针/堆叠 → 比对</b>，每一步可插拔。
///
/// <list type="bullet">
/// <item><b>I3</b>：填充 → 顶针/堆叠 → 比对（<see cref="I3"/>）；</item>
/// <item><b>I4</b>：抬升 → 填充 → 顶针/堆叠 → 比对（<see cref="I4"/>）。</item>
/// </list>
///
/// <para>现在填充 / 顶针 / 抬升三步都返回「未实现」，管线停在对应阶段并记录阶段名；
/// 只有比对那一步是真实现。</para>
/// </summary>
public sealed class G5Pipeline
{
    private readonly G5PipelineStage[] _stages;

    public G5Pipeline(params G5PipelineStage[] stages)
    {
        _stages = stages ?? Array.Empty<G5PipelineStage>();
    }

    /// <summary>I3 管线：填充 → 顶针/堆叠 → 比对。</summary>
    public static G5Pipeline I3 { get; } = new(
        new G5FillCrystalsStage(),
        new G5PinStackStage(),
        new G5CompareStage());

    /// <summary>I4 管线：抬升 → 填充 → 顶针/堆叠 → 比对。</summary>
    public static G5Pipeline I4 { get; } = new(
        new G5LiftStage(),
        new G5FillCrystalsStage(),
        new G5PinStackStage(),
        new G5CompareStage());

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
                context.Current = step.Shape;
            }

            if (!step.Success)
            {
                return new G5PipelineResult(
                    false,
                    false,
                    step.Stage,
                    step.Note,
                    context.Current,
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
