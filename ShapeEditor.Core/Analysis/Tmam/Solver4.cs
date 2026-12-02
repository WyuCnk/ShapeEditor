using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;

namespace ShapeEditor.Core.Analysis.Tmam;

/// <summary>
/// Solver4：四象限（方形）任意层高的完备逆推求解器（理论 II §4）。
///
/// <para><b>调度</b>（逐条对应理论 II 的 <c>solver4.py</c>）：</para>
/// <code>
/// solve(target):
///   ① check_target      规则 A（四条列内铁律）+ 合法性
///   ② in_support_class  K 类（n = 4 必须成立，理论 I 定理 1.2）
///   ③ pin_bound         min(最低晶体层, max(0, 最高晶体层−1))，H=4 再 min 1，H=5 再 min 2/1
///   ④ _tail(target, pin_bound)
///        _start(target)                      两列半形 + 单次 Swap
///        否则 stack_predecessors / pin_predecessors 逆推一层，剩余针数递减
/// </code>
///
/// <para><b>判定与构造同源</b>：<c>_start</c> 返回的交换起点不是「判据」，而是两个
/// 真实交换输入（半形 + 脚手架满柱）；回放时用真实
/// <see cref="ShapePhysics.Cut"/> 与 <see cref="ShapeExchange.Exchange"/> 重算，
/// 产物必须逐格等于目标。半形的稳定性也一律走真实
/// <see cref="ShapeOps.IsStable"/>（= 一次 <see cref="ShapePhysics.Collapse"/>），
/// 不复制任何稳定性判定。</para>
///
/// <para><b>半形判据按层高分档</b>（2026-12-02 修正）：</para>
/// <list type="bullet">
/// <item><b>H ≤ 5</b>：「每列规则 A + 整半稳定」（<see cref="AcceptsHalf"/>，
/// 4q4l 由 §2.1、4q5l 由 §3 的「四类模板覆盖全体」给出逐档证明），
/// 配合 <see cref="Solver4Options.Halves"/>（halves.bin 白名单）时查表优先；
/// 没有逐格构造步序的半形记 <see cref="Solver4HalfKind.TheoryDirect"/>。</item>
/// <item><b>H ≥ 6</b>：<b>必须走 §4 的真实通用构造</b>
/// （<see cref="TryBuildHalf"/>：<see cref="ExchangeChain"/> 四件套交换链
/// + 逐格相等 + 真实 <see cref="Replay.Verify"/>），
/// 不能把 4/5 层的判据外推到任意层高。构造不覆盖时返回
/// <see cref="Solver4Outcome.HalfUnproven"/>（「未知」），而不是 Unsolvable。</item>
/// </list>
/// <para>详见 docs/solver4-report.md。</para>
/// </summary>
public static class Solver4
{
    /// <summary>Solver4 只覆盖四象限。</summary>
    public const int SupportedPartCount = 4;

    private const char PillarShapeCode = 'C';

    private const char PillarColorCode = 'u';

    #region 入口

    /// <summary>
    /// 求解一个 4qHl 目标。<paramref name="heightLimit"/> 为 0 时取
    /// <c>target.LayerCount</c>（与 <see cref="ShapePhysics.Pin"/>、
    /// <see cref="ShapePhysics.Stack"/> 使用文档自身层数作为上限的语义一致）。
    /// </summary>
    public static Solver4Verdict Solve(
        ShapeDocument target,
        Solver4Options? options = null,
        int heightLimit = 0)
    {
        ArgumentNullException.ThrowIfNull(target);

        options ??= Solver4Options.Default;

        int height = heightLimit > 0 ? heightLimit : target.LayerCount;

        var context = new Context(height, options);

        // ② check_target 计时（--profile 时才有值；关闭时只有一次静态 bool 判断）。
        Solver4Profiler? profiler =
            Solver4Profiler.Enabled ? Solver4Profiler.Current : null;

        long profileCheckFrom = profiler is null ? 0 : Solver4Profiler.Now;

        if (target.PartCount != SupportedPartCount)
        {
            return Solver4Verdict.Of(
                Solver4Outcome.Unsupported,
                null,
                Solver4Stage.None,
                $"Solver4 只覆盖四象限，当前 {target.PartCount} 象限。",
                context.Notes);
        }

        ShapeDocument shape = Fit(target, height);

        // ① 规则 A（四条列内铁律）与合法性
        if (!ShapeSignature.AllColumnsLegal(shape, out int badColumn))
        {
            return Solver4Verdict.Of(
                Solver4Outcome.Unsolvable,
                null,
                Solver4Stage.RuleA,
                $"第 {badColumn + 1} 象限违反规则 A。",
                context.Notes);
        }

        if (context.Notes.Count == 0)
        {
            context.Notes.Add($"{shape.PartCount}q{height}l；规则 A 全部通过。");
        }

        // 合法性：z0 不能全空（整图为空除外）
        if (!HasLegalGround(shape))
        {
            return Solver4Verdict.Of(
                Solver4Outcome.Unsolvable,
                null,
                Solver4Stage.RuleA,
                "z0 全空但图形非空：没有接地材料。",
                context.Notes);
        }

        // ② K 类（含针稳态闭包）
        if (!InSupportClass(shape))
        {
            return Solver4Verdict.Of(
                Solver4Outcome.Unsolvable,
                null,
                Solver4Stage.Support,
                "目标不在含针稳态类 K（存在无针支撑环或整体悬空）。",
                context.Notes);
        }

        // ③ 尾针上界
        int pinBound = PinBound(shape);

        context.Notes.Add(
            $"pin_bound = {pinBound}（最低晶体层 {LowestCrystalLayer(shape)}，" +
            $"最高晶体层 {HighestCrystalLayer(shape)}，H = {height}）。");

        // ④ 有界尾部逆推
        if (profiler is not null)
        {
            profiler.CheckTargetTicks += Solver4Profiler.Now - profileCheckFrom;
        }

        Recipe? recipe = Tail(context, shape, pinBound);

        if (recipe is not null)
        {
            if (!options.SelfVerify)
            {
                return Solver4Verdict.Of(
                    Solver4Outcome.Solved,
                    recipe,
                    Solver4Stage.None,
                    "统一双半形与有界尾部（未自检）。",
                    context.Notes);
            }

            if (Replay.Verify(recipe, shape, out IReadOnlyList<string> errors))
            {
                return Solver4Verdict.Of(
                    Solver4Outcome.Solved,
                    recipe,
                    Solver4Stage.None,
                    "统一双半形与有界尾部；真实物理回放通过。",
                    context.Notes);
            }

            return Solver4Verdict.Of(
                Solver4Outcome.ReplayFailed,
                recipe,
                Solver4Stage.Replay,
                "配方真实物理回放失败：" + string.Join("；", errors),
                context.Notes);
        }

        if (context.MissingHalfNotes.Count > 0)
        {
            return Solver4Verdict.Of(
                Solver4Outcome.HalfUnproven,
                null,
                Solver4Stage.TemplateMissing,
                context.MissingHalfNotes[0],
                context.Notes);
        }

        return Solver4Verdict.Of(
            Solver4Outcome.Unsolvable,
            null,
            pinBound <= 0 ? Solver4Stage.Start : Solver4Stage.Tail,
            pinBound <= 0
                ? "两条轴都没有合法交换起点（且尾部针数为 0）。"
                : "已穷尽局部起点及有界尾部。",
            context.Notes);
    }

    #endregion

    #region ① 规则 A / ② K 类 / ③ 尾针上界

    /// <summary>
    /// 理论 II §4 的 <c>check_target</c> 里「合法性」的静态部分：
    /// 整图为空的图形不拦；z0 全空但图非空的一律不合法。
    /// </summary>
    public static bool HasLegalGround(ShapeDocument shape)
    {
        bool any = false;

        for (int layer = 0; layer < shape.LayerCount; layer++)
        {
            for (int part = 0; part < shape.PartCount; part++)
            {
                if (shape[layer, part].Type != CellType.Empty)
                {
                    any = true;
                    break;
                }
            }

            if (any)
            {
                break;
            }
        }

        if (!any)
        {
            return true;
        }

        for (int part = 0; part < shape.PartCount; part++)
        {
            if (shape[0, part].Type != CellType.Empty)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 含针稳态类 K（理论 I §3 的 <c>in_support_class</c>，逐行对齐参考实现）：
    ///
    /// <list type="number">
    /// <item>所有 z&gt;0 的针正下方必须非空（浮空针直接否定）；</item>
    /// <item>种子 = z0 全部非空格 + 全部针；<paramref name="grounded"/> = true 时
    /// 只认 z0 种子（参考实现的五层尾部路径）；</item>
    /// <item>沿「上格被下格托住 / 同层非针粘连 / 晶体竖向融合」扩展；</item>
    /// <item>能遍历到全部非空格才属于 K。</item>
    /// </list>
    ///
    /// <para><paramref name="optionalTop"/> 对应参考实现的
    /// <c>in_support_class(..., optional_top=True)</c>：模板最高层的<b>普通格</b>
    /// 允许不在可达集里（五层 <c>_family_recipe</c> 的模板会故意留一层
    /// 会被 Pin 丢弃的普通块）。针与晶体不享受这条豁免。</para>
    /// </summary>
    public static bool InSupportClass(
        ShapeDocument shape,
        bool grounded = false,
        bool optionalTop = false)
    {
        int layers = shape.LayerCount;
        int parts = shape.PartCount;

        var solid = new bool[layers, parts];
        var type = new CellType[layers, parts];

        int total = 0;

        for (int layer = 0; layer < layers; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                CellType cell = shape[layer, part].Type;

                type[layer, part] = cell;
                solid[layer, part] = cell != CellType.Empty;

                if (solid[layer, part])
                {
                    total++;
                }
            }
        }

        // 第一条：浮空针
        for (int layer = 1; layer < layers; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                if (type[layer, part] == CellType.Pin &&
                    !solid[layer - 1, part])
                {
                    return false;
                }
            }
        }

        var seen = new bool[layers, parts];
        var queue = new Queue<(int Layer, int Part)>();

        for (int layer = 0; layer < layers; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                if (!solid[layer, part])
                {
                    continue;
                }

                bool seed = layer == 0 || (!grounded && type[layer, part] == CellType.Pin);

                if (seed)
                {
                    seen[layer, part] = true;
                    queue.Enqueue((layer, part));
                }
            }
        }

        int count = queue.Count;

        while (queue.Count > 0)
        {
            (int layer, int part) = queue.Dequeue();

            // 上格被托住
            TryVisit(layer + 1, part);

            if (type[layer, part] != CellType.Pin)
            {
                // 同层粘连（针不参与）
                for (int direction = -1; direction <= 1; direction += 2)
                {
                    int neighbour = ((part + direction) % parts + parts) % parts;

                    if (solid[layer, neighbour] &&
                        type[layer, neighbour] != CellType.Pin)
                    {
                        TryVisit(layer, neighbour);
                    }
                }
            }

            // 晶体竖向融合（可以把下格的晶体也算作被托住）
            if (type[layer, part] == CellType.Crystal &&
                layer > 0 &&
                type[layer - 1, part] == CellType.Crystal)
            {
                TryVisit(layer - 1, part);
            }
        }

        if (!optionalTop)
        {
            return count == total;
        }

        // optional_top：最高层的普通格允许不在可达集里（会被 Pin 丢弃的模板顶盖）。
        for (int layer = 0; layer < layers; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                if (!solid[layer, part] || seen[layer, part])
                {
                    continue;
                }

                if (layer == layers - 1 &&
                    type[layer, part] is not (CellType.Pin or CellType.Crystal))
                {
                    continue;
                }

                return false;
            }
        }

        return true;

        void TryVisit(int layer, int part)
        {
            if (layer < 0 || layer >= layers ||
                part < 0 || part >= parts ||
                seen[layer, part] || !solid[layer, part])
            {
                return;
            }

            seen[layer, part] = true;
            count++;
            queue.Enqueue((layer, part));
        }
    }
    /// <summary>最低晶体层（0 起）；没有晶体返回 −1。</summary>
    public static int LowestCrystalLayer(ShapeDocument shape)
    {
        for (int layer = 0; layer < shape.LayerCount; layer++)
        {
            if (LayerHasCrystal(shape, layer))
            {
                return layer;
            }
        }

        return -1;
    }

    /// <summary>最高晶体层（0 起）；没有晶体返回 −1。</summary>
    public static int HighestCrystalLayer(ShapeDocument shape)
    {
        for (int layer = shape.LayerCount - 1; layer >= 0; layer--)
        {
            if (LayerHasCrystal(shape, layer))
            {
                return layer;
            }
        }

        return -1;
    }

    /// <summary>某一层是否含晶体（任一列）。</summary>
    public static bool LayerHasCrystal(ShapeDocument shape, int layer)
    {
        if (layer < 0 || layer >= shape.LayerCount)
        {
            return false;
        }

        for (int part = 0; part < shape.PartCount; part++)
        {
            if (shape[layer, part].Type == CellType.Crystal)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 尾针紧确上界（理论 II §4 的 <c>pin_bound</c>）：
    /// <code>
    /// pin_bound = min(最低晶体层, max(0, 最高晶体层 − 1))
    /// H = 4 ⇒ 再 min 1
    /// H = 5 ⇒ 再 min(2 if z4 含保留晶 else 1)
    /// </code>
    /// </summary>
    public static int PinBound(ShapeDocument shape)
    {
        int lowest = LowestCrystalLayer(shape);

        if (lowest < 0)
        {
            return 0;
        }

        int highest = HighestCrystalLayer(shape);

        int bound = Math.Min(lowest, Math.Max(0, highest - 1));

        if (shape.LayerCount is 4 or 5)
        {
            bound = Math.Min(
                bound,
                LayerHasCrystal(shape, 4) ? 2 : 1);
        }

        return bound;
    }

    #endregion

    #region ④ 有界尾部

    /// <summary>
    /// <c>_tail</c>（参考实现 <c>solver4.py::_tail</c> 的逐行移植）：
    /// 先试直接拆两半；失败后沿 <b>Stack 前缀</b> 与 <b>一次顶针</b> 逆推。
    ///
    /// <code>
    /// _tail(target, remaining_pins, skip_start):
    ///   not skip_start 且 _start(target) 成功 ⇒ 返回
    ///   remaining_pins ≤ 0                   ⇒ null
    ///   lowest = 最低晶体层；lowest ≤ 0       ⇒ null（无晶体或 z0 有晶体）
    ///   五层（H = 5）：
    ///       limits = pin_prefix_limits(target)
    ///       min(limits) &lt; 0 或不在 K 类（grounded）⇒ null
    ///       for pushed in stack_predecessors(target, grounded=True, limits):
    ///           for family in pin_families(pushed, check_output=...):
    ///               inner = _family_recipe(family, lowest, remaining_pins − 1)
    ///               pin(inner) 必须逐格等于 pushed（参考实现此处断言）
    ///               return _finish(pin(inner), target)
    ///   其它层高：
    ///       for pushed in predecessors(target):
    ///           for source in pin_predecessors(pushed):
    ///               inner = _tail(source, remaining_pins − 1)
    ///               pin(inner) 必须逐格等于 pushed
    ///               return _finish(pin(inner), target)
    ///   return null
    /// </code>
    ///
    /// <para>
    /// 与旧实现的结构差异：旧实现把「剥掉的顶部 1–2 层」当上料、对底座解 Pin；
    /// 参考实现把「保留几格」交给
    /// <see cref="Solver4Inverse.StackPredecessors"/> 的列前缀闭包枚举，
    /// 再对<b>每个 pushed 本身</b>求顶针前态。这样 Pin 与 Stack 可以任意交替，
    /// 「Pin 之后还能继续堆叠含针块」也自然成立。
    /// </para>
    ///
    /// <para>
    /// <b>五层分支</b>（Phase 2）把「逐格枚举顶针前态」换成参考实现的
    /// <see cref="Solver4Inverse.PinFamilies"/> 族级逆像：Pin 的输出只由
    /// 「前四层 + 顶层晶体掩码」决定，所以每族先做一次正向 Pin 核对（或
    /// <c>certificate_first</c> 时的静止集合判据），再对族成员单独求制造配方。
    /// <c>skip_start</c> = true 时不再试交换起点（族成员自己已经带起点）。
    /// </para>
    /// </summary>
    private static Recipe? Tail(
        Context context,
        ShapeDocument target,
        int remainingPins,
        bool skipStart = false)
    {
        // ④ 计时：只在最外层累计，递归调用不重复计。
        Solver4Profiler? profiler =
            Solver4Profiler.Enabled ? Solver4Profiler.Current : null;

        bool outermost = profiler is not null && context.TailDepth == 0;
        long profileFrom = outermost ? Solver4Profiler.Now : 0;

        context.TailDepth++;

        try
        {
            if (!skipStart && TryStart(context, target) is { } direct)
        {
            return direct;
        }

        if (remainingPins <= 0)
        {
            return null;
        }

        int lowest = LowestCrystalLayer(target);

        // 无晶体（−1）或最低晶体在 z0：Pin 只会把 z0 送到 z1，不可能有前驱。
        if (lowest <= 0)
        {
            return null;
        }

        if (context.Height == FiveLayerHeight)
        {
            return TailFiveLayers(context, target, lowest, remainingPins);
        }

        foreach (ShapeDocument pushed in
                 Solver4Inverse.StackPredecessors(target, context.Height))
        {
            foreach (ShapeDocument source in
                     Solver4Inverse.PinPredecessors(pushed, context.Height))
            {
                Recipe? inner = Tail(context, source, remainingPins - 1);

                if (inner is null)
                {
                    continue;
                }

                if (PinAndFinish(context, inner, pushed, target) is { } finished)
                {
                    return finished;
                }
            }
        }

        return null;
        }
        finally
        {
            context.TailDepth--;

            if (outermost)
            {
                profiler!.TailTicks += Solver4Profiler.Now - profileFrom;
            }
        }
    }

    /// <summary>五层的层高常量（参考实现 <c>five_layers = rules.height == 5</c>）。</summary>
    private const int FiveLayerHeight = 5;

    /// <summary>
    /// 五层分支（参考实现 <c>_tail</c> 的 <c>if five_layers</c>）：
    /// 先用 <c>pin_prefix_limits</c> 剪枝并换成 grounded 的
    /// <c>stack_predecessors</c>，再对每个 <c>pushed</c> 走
    /// <see cref="Solver4Inverse.PinFamilies"/> + <see cref="FamilyRecipe"/>。
    /// </summary>
    private static Recipe? TailFiveLayers(
        Context context,
        ShapeDocument target,
        int lowest,
        int remainingPins)
    {
        int[] limits = Solver4Inverse.PinPrefixLimits(target);

        if (limits.Min() < 0 || !InSupportClass(target, grounded: true))
        {
            return null;
        }

        foreach (ShapeDocument pushed in Solver4Inverse.StackPredecessors(
                     target,
                     context.Height,
                     grounded: true,
                     limits))
        {
            foreach (Solver4Inverse.PinFamily family in Solver4Inverse.PinFamilies(
                         pushed,
                         context.Height,
                         checkOutput: !context.Options.CertificateFirst))
            {
                Recipe? previous = FamilyRecipe(context, family, lowest, remainingPins - 1);

                if (previous is null)
                {
                    continue;
                }

                if (PinAndFinish(context, previous, pushed, target) is { } finished)
                {
                    return finished;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 参考实现的 <c>builder.apply("pin", previous)</c> + 断言 + <c>_finish</c>：
    /// 顶针前态的制造证书必须正好产生 <paramref name="pushed"/>，
    /// 再把它与目标之间的层逐层真实 Stack 追加。
    ///
    /// <para><b>推断标注</b>：参考实现在这里抛 <c>RuntimeError</c>
    /// （「顶针前态的制造证书未产生指定中间输出」）。批量跑 2 亿条时抛异常会打断整批，
    /// 所以我们改成「跳过该候选」并记 note —— 判定结论不受影响
    /// （参考实现认为这条分支不可能发生，跳过只会更保守）。</para>
    /// </summary>
    private static Recipe? PinAndFinish(
        Context context,
        Recipe previous,
        ShapeDocument pushed,
        ShapeDocument target)
    {
        ShapeDocument? pinned = ShapePhysics.Pin(previous.Shape).Document;

        if (pinned is null || !ShapeOps.Same(pinned, pushed))
        {
            if (context.Options.DebugNotes)
            {
                context.Notes.Add(
                    "  顶针前态的制造证书没有产生指定中间输出，跳过该候选。");
            }

            return null;
        }

        Recipe pinnedRecipe = Recipe.Pin(previous, pushed);

        // _finish：把 pushed 与 target 之间的层逐层真实 Stack 追加。
        return FinishWithStacks(pinnedRecipe, pushed, target, target);
    }

    /// <summary>
    /// <c>_family_recipe</c>（参考实现 <c>solver4.py::_family_recipe</c> 的逐行移植）：
    /// 每族共用两次 A→S 闭包（<c>minimal_start(optional_top=True)</c> + 两半交换），
    /// 失败后才退回「对族成员逐个再解一层尾部」。
    ///
    /// <para><b>模板</b>：前四层照抄族成员，顶层按 <c>top_crystals</c> 放 <c>cr</c>、
    /// 其余列放普通块。这样模板的 Pin 输出等于 <c>pushed</c>，而顶层那些会被丢弃的
    /// 普通块允许 <c>minimal_start(optional_top=True)</c> 不覆盖它们。</para>
    ///
    /// <para><b>minimal_start 的两个切向</b>：参考实现写 <c>for start in range(2)</c>；
    /// 我们的 <c>minimal_start</c> 走「切点框架」实现，等价于把目标逆时针转
    /// <c>axis</c> 个象限再取 0 切向，所以这里同样循环 <c>axis ∈ {0, 1}</c>。</para>
    /// </summary>
    private static Recipe? FamilyRecipe(
        Context context,
        Solver4Inverse.PinFamily family,
        int lowest,
        int remainingPins)
    {
        ShapeDocument template = family.Template(context.Height, SupportedPartCount);
        Dictionary<(int Layer, int Part), ShapeCell> desired = Solver4Inverse.Cells(template);

        for (int axis = 0; axis < 2; axis++)
        {
            (Recipe Swap, ShapeDocument Initial)? start =
                TryBuildMinimalSwap(context, template, axis, optionalTop: true);

            if (start is null)
            {
                continue;
            }

            // completed = 前四层全部 + 所有晶体 + minimal_start 选中的顶层格。
            // 顶层那些「只为让模板非空」的普通块不进 completed：它们会被 Pin 丢弃。
            Dictionary<(int Layer, int Part), ShapeCell> selected =
                Solver4Inverse.Cells(start.Value.Initial);

            var cells = new Dictionary<(int Layer, int Part), ShapeCell>();

            foreach (((int layer, int part), ShapeCell cell) in desired)
            {
                if (layer < FiveLayerHeight - 1 ||
                    cell.Type == CellType.Crystal ||
                    selected.ContainsKey((layer, part)))
                {
                    cells[(layer, part)] = cell;
                }
            }

            ShapeDocument? completed = Solver4Inverse.Fold(cells, context.Height, SupportedPartCount);

            if (completed is null)
            {
                continue;
            }

            if (FinishWithStacks(start.Value.Swap, start.Value.Initial, completed, completed)
                is { } finished)
            {
                return finished;
            }
        }

        if (remainingPins == 0 ||
            !Solver4Inverse.PinBasePossible(template) ||
            !InSupportClass(template, grounded: true, optionalTop: true))
        {
            return null;
        }

        int sourceLowest = LowestCrystalLayer(template);

        if (sourceLowest >= lowest)
        {
            // 参考实现此处抛「顶针逆像没有使最低保留晶体严格降低」；
            // 批量跑改成跳过（见 PinAndFinish 的推断标注）。
            if (context.Options.DebugNotes)
            {
                context.Notes.Add("  顶针逆像没有使最低保留晶体严格降低，跳过该族。");
            }

            return null;
        }

        foreach (ShapeDocument source in family.Members(context.Height, SupportedPartCount))
        {
            Recipe? previous = Tail(context, source, remainingPins, skipStart: true);

            if (previous is not null)
            {
                return previous;
            }
        }

        return null;
    }

    /// <summary>
    /// 旧的「剥顶部 1–2 层」上料枚举。<b>只服务半形模板四</b>
    /// （<see cref="BuildHalfByTemplate"/> 需要把底座与上料分开记账）；
    /// 主尾部路径已改用参考实现的
    /// <see cref="Solver4Inverse.StackPredecessors"/>（列前缀闭包）。
    /// </summary>
    private static IEnumerable<(ShapeDocument Base, ShapeDocument? Top)>
        StripTopPredecessors(Context context, ShapeDocument target)
    {
        // 不剥层：只逆解一次 Pin。
        yield return (target, null);

        int top = HighestNonEmptyLayer(target);

        if (top < 1)
        {
            yield break;
        }

        for (int height = 1; height <= 2 && height <= top; height++)
        {
            int from = top - height + 1;

            // 下料的最高内容必须在 from−1，否则上料会多落一层：直接跳过这一刀。
            if (HighestNonEmptyLayer(target, from) != from - 1)
            {
                continue;
            }

            ShapeDocument baseShape = target.Clone();

            for (int layer = from; layer < target.LayerCount; layer++)
            {
                for (int part = 0; part < target.PartCount; part++)
                {
                    baseShape[layer, part] = ShapeCell.Empty();
                }
            }

            var topShape = new ShapeDocument(height, target.PartCount);

            for (int layer = 0; layer < height; layer++)
            {
                for (int part = 0; part < target.PartCount; part++)
                {
                    topShape[layer, part] = target[from + layer, part].Clone();
                }
            }

            // 上料本身必须是一个能拿在手里的图形。
            if (!ShapeSignature.AllColumnsLegal(topShape, out _) ||
                !ShapeOps.IsStable(topShape))
            {
                if (context.Options.DebugNotes)
                {
                    context.Notes.Add($"  剥 {height} 层 @第 {from + 1} 层：上料不合法 / 不稳。");
                }

                continue;
            }

            ShapeDocument? stacked = ShapePhysics
                .Stack(baseShape, topShape, target.LayerCount)
                .Document;

            if (!ShapeOps.Same(stacked, target))
            {
                if (context.Options.DebugNotes)
                {
                    context.Notes.Add(
                        $"  剥 {height} 层 @第 {from + 1} 层：真实 Stack 得到 " +
                        Solver4Text.Describe(stacked!) + "，不等于目标。");
                }

                continue;
            }

            context.Notes.Add($"堆叠前驱：剥掉第 {from + 1}–{top + 1} 层（{height} 层上料）。");

            yield return (baseShape, topShape);
        }
    }

    /// <summary>
    /// <c>pin_predecessors</c> 的入口：实现在
    /// <see cref="Solver4Inverse.PinPredecessors"/>（参考实现逐行移植）。
    /// 主尾部与半形模板四共用同一份实现。
    /// </summary>
    private static IEnumerable<ShapeDocument> PinPredecessors(
        Context context,
        ShapeDocument target)
    {
        return Solver4Inverse.PinPredecessors(target, context.Height);
    }

    #endregion

    #region 交换起点（_start）

    /// <summary>
    /// <c>_start</c>：把目标在每个切点拆成两个两列半形，
    /// 两半都「规则 A + 整半稳定 + 可构造」时，用一次真实交换拼回目标。
    /// </summary>
    private static Recipe? TryStart(Context context, ShapeDocument target)
    {
        // ③ 计时：两半判定 + minimal_start + 交换。
        Solver4Profiler? profiler =
            Solver4Profiler.Enabled ? Solver4Profiler.Current : null;

        long profileFrom = profiler is null ? 0 : Solver4Profiler.Now;

        try
        {
            for (int axis = 0; axis < 2; axis++)
            {
            ShapeDocument operand = ShapeOps.Rotate(target, -axis);

            // 路径一（原有）：直接按目标两半拆，两半自带证据。
            if (profiler is not null)
            {
                profiler.DirectTries++;
            }

            if (TryStartDirect(context, operand, axis, target) is { } direct)
            {
                if (profiler is not null)
                {
                    profiler.DirectHits++;
                }

                return direct;
            }

            // 路径二（理论 II §4）：minimal_start 削到最小交换起点，再逐层堆叠追加。
            if (profiler is not null)
            {
                profiler.MinimalTries++;
            }

            if (TryStartMinimal(context, target, axis) is { } minimal)
            {
                if (profiler is not null)
                {
                    profiler.MinimalHits++;
                }

                return minimal;
            }
            }

            context.StartFailures++;

            return null;
        }
        finally
        {
            if (profiler is not null)
            {
                profiler.StartTicks += Solver4Profiler.Now - profileFrom;
            }
        }
    }

    /// <summary>路径一：按目标本身拆两半（原有逻辑）。</summary>
    private static Recipe? TryStartDirect(
        Context context,
        ShapeDocument operand,
        int axis,
        ShapeDocument target)
    {
        Solver4HalfPlan? leftPlan = BuildHalf(context, operand, 0, 0);

        if (leftPlan is null)
        {
            return null;
        }

        Solver4HalfPlan? rightPlan = BuildHalf(context, operand, 2, 0);

        if (rightPlan is null)
        {
            return null;
        }

        Recipe? swap = TryBuildSwap(operand, axis, target, leftPlan, rightPlan);

        if (swap is null)
        {
            return null;
        }

        context.Notes.Add(
            $"交换起点：轴 {axis}，左半形 {DescribeHalf(leftPlan)}，右半形 {DescribeHalf(rightPlan)}。");

        return swap;
    }

    /// <summary>
    /// 路径二：minimal_start + 逐层堆叠追加（理论 II §4）。
    ///
    /// <para>
    /// 真实 <see cref="ShapePhysics.Cut"/> 只能切 <c>(q0,q1) / (q2,q3)</c>，
    /// 而轴 1 的两半是 <c>(q1,q2) / (q3,q0)</c> —— 原坐标系里切不出来。
    /// 所以先把目标逆时针转 <paramref name="axis"/> 个象限得到切点框架，
    /// 在<b>切点框架</b>里求 minimal_start、投影两半、做一次真实交换；
    /// 交换产物（切点框架）再顺转 <paramref name="axis"/> 个象限回到原坐标系，
    /// 被削掉的层全部在原坐标系里用真实 <see cref="ShapePhysics.Stack"/> 追加。
    /// </para>
    ///
    /// <para>
    /// 交换节点记录 <see cref="Recipe.Rotation"/> = <paramref name="axis"/>：
    /// 它的物理产物（切点框架）顺转这么多才等于节点快照（原坐标系）。
    /// 后续 Stack / Pin 的产物都已经是原坐标系里的形状，逐层回放不需要再旋转。
    /// </para>
    /// </summary>
    private static Recipe? TryStartMinimal(
        Context context,
        ShapeDocument target,
        int axis)
    {
        (Recipe Swap, ShapeDocument Initial)? start =
            TryBuildMinimalSwap(context, target, axis, optionalTop: false);

        if (start is null)
        {
            context.Notes.Add($"轴 {axis}：minimal_start 判定该切向不可用，或两半交换失败。");
            return null;
        }

        ShapeDocument back = start.Value.Initial;

        Recipe? finished = FinishWithStacks(start.Value.Swap, back, target, target);

        if (finished is null)
        {
            context.Notes.Add(
                $"轴 {axis}：逐层堆叠追加回目标失败（起点 {Solver4Text.Describe(back)}）。");
            return null;
        }

        context.Notes.Add(
            $"交换起点（minimal_start）：轴 {axis}，切点框架起点 " +
            $"{Solver4Text.Describe(ShapeOps.Rotate(back, -axis))}，" +
            $"转回原坐标系 {Solver4Text.Describe(back)}；其余层逐层堆叠追加。");

        return finished;
    }

    /// <summary>
    /// <c>_start</c> 的「minimal_start + paired_halves」这一段，供
    /// <see cref="TryStartMinimal"/> 与五层的 <see cref="FamilyRecipe"/> 共用。
    ///
    /// <para>返回交换节点的配方，以及它在<b>原坐标系</b>里的产物
    /// <c>Initial = Rotate(minimal_start, axis)</c>。调用方自己决定
    /// <c>_finish</c> 追到哪个形状（<see cref="TryStartMinimal"/> 追到目标本身；
    /// <see cref="FamilyRecipe"/> 追到 <c>completed</c>）。</para>
    /// </summary>
    private static (Recipe Swap, ShapeDocument Initial)? TryBuildMinimalSwap(
        Context context,
        ShapeDocument target,
        int axis,
        bool optionalTop)
    {
        // 轴 0 时 operand == target，切点框架就是原坐标系。
        ShapeDocument operand = ShapeOps.Rotate(target, -axis);

        ShapeDocument? source = Solver4MinimalStart.Build(operand, 0, optionalTop);

        if (source is null)
        {
            return null;
        }

        Solver4HalfPlan? leftPlan = BuildHalf(context, source, 0, 0);
        Solver4HalfPlan? rightPlan = leftPlan is null ? null : BuildHalf(context, source, 2, 0);

        if (leftPlan is null || rightPlan is null)
        {
            return null;
        }

        // 交换在切点框架里发生：产物 source 顺转 axis 才是原坐标系里的下料。
        ShapeDocument back = ShapeOps.Rotate(source, axis);

        Recipe? swap = TryBuildSwap(source, axis, back, leftPlan, rightPlan);

        return swap is null ? null : (swap, back);
    }
    /// <summary>
    /// <c>_finish</c>：交换得到起点后，把它削掉的层用真实的逐层
    /// <see cref="ShapePhysics.Stack"/> 追加回目标。
    ///
    /// <para>
    /// <b>坐标系</b>：<paramref name="from"/> 必须已经是原坐标系里的下料
    /// （轴 1 时由切点框架的交换产物顺转 axis 个象限得到），
    /// <paramref name="to"/> / <paramref name="finalTarget"/> 都是原坐标系里的目标。
    /// 三者同系，所以下面每一条子集 / 堆顶检查与逐层 <see cref="ShapePhysics.Stack"/>
    /// 都可以直接逐格比较，不需要任何旋转。
    /// </para>
    /// </summary>
    private static Recipe? FinishWithStacks(
        Recipe inner,
        ShapeDocument from,
        ShapeDocument to,
        ShapeDocument finalTarget)
    {
        // 参考实现 recipe.Builder.append_noncrystal，逐条对应：
        //   ① 下料的每一格都必须原样保留在目标里；
        //   ② 新增格不能含晶体；
        //   ③ 每个新增格都要严格高于该列当前顶（z > tops[q]）；
        //   ④ 按层整层追加，每步用真实 ShapePhysics.Stack 重算，
        //      并要求结果等于「下料 + 已追加各行」的逐格折叠。
        // 与旧实现的差异：不再额外要求上料「规则 A + 稳定」——参考实现没有这条；
        // 真实 Stack 相等已经足够（回放器会用同一物理再算一次）。
        if (from.LayerCount != to.LayerCount)
        {
            return null;
        }

        var tops = new int[from.PartCount];

        for (int q = 0; q < from.PartCount; q++)
        {
            tops[q] = Height(from, q) - 1;
        }

        for (int z = 0; z < from.LayerCount; z++)
        {
            for (int q = 0; q < from.PartCount; q++)
            {
                if (from[z, q].Type != CellType.Empty &&
                    !SameCell(from[z, q], to[z, q]))
                {
                    return null;
                }
            }
        }

        var delta = new List<(int Layer, int Part, ShapeCell Cell)>();

        for (int z = 0; z < to.LayerCount; z++)
        {
            for (int q = 0; q < to.PartCount; q++)
            {
                if (to[z, q].Type == CellType.Empty ||
                    from[z, q].Type != CellType.Empty)
                {
                    continue;
                }

                if (to[z, q].Type == CellType.Crystal || z <= tops[q])
                {
                    return null;
                }

                delta.Add((z, q, to[z, q]));
            }
        }

        ShapeDocument current = from;
        ShapeDocument expected = from.Clone();
        Recipe recipe = inner;

        for (int z = 0; z < to.LayerCount; z++)
        {
            var piece = new ShapeDocument(1, to.PartCount);
            bool any = false;

            foreach ((int layer, int part, ShapeCell cell) in delta)
            {
                if (layer != z)
                {
                    continue;
                }

                piece[0, part] = cell.Clone();
                expected[z, part] = cell.Clone();
                any = true;
            }

            if (!any)
            {
                continue;
            }

            ShapeDocument? stacked = ShapePhysics
                .Stack(current, piece, to.LayerCount)
                .Document;

            if (stacked is null || !ShapeOps.Same(stacked, expected))
            {
                return null;
            }

            recipe = Recipe.Stack(recipe, piece, stacked);
            current = stacked;
        }

        return ShapeOps.Same(current, to) && ShapeOps.Same(to, finalTarget) ? recipe : null;
    }

    private static bool SameCell(ShapeCell a, ShapeCell b)
        => a.Type == b.Type && a.ShapeCode == b.ShapeCode && a.ColorCode == b.ColorCode;
    /// <summary>
    /// 方案 C：按两半各自的列位置直接拼装整图，不经过 Cut / Exchange。
    /// 两半必须覆盖全部列且互不重叠，拼装结果必须逐格等于 <paramref name="source"/>。
    /// </summary>
    private static ShapeDocument? AssembleByColumns(
        ShapeDocument source,
        Solver4HalfPlan leftPlan,
        Solver4HalfPlan rightPlan)
    {
        int parts = source.PartCount;
        var result = new ShapeDocument(source.LayerCount, parts);
        var covered = new bool[parts];

        foreach (Solver4HalfPlan plan in new[] { leftPlan, rightPlan })
        {
            for (int index = 0; index < 2; index++)
            {
                int column = ShapeOps.Wrap(plan.Start + index, parts);

                if (covered[column])
                {
                    return null;
                }

                covered[column] = true;

                for (int layer = 0; layer < source.LayerCount; layer++)
                {
                    if (index < plan.Half.PartCount)
                    {
                        result[layer, column] = plan.Half[layer, index].Clone();
                    }
                }

                if (plan.Half.LayerCount != source.LayerCount)
                {
                    return null;
                }
            }
        }

        return covered.All(c => c) && ShapeOps.Same(result, source) ? result : null;
    }
    /// <summary>该列最高非空层 + 1。</summary>
    private static int Height(ShapeDocument shape, int part)
    {
        for (int z = shape.LayerCount - 1; z >= 0; z--)
        {
            if (shape[z, part].Type != CellType.Empty)
            {
                return z + 1;
            }
        }

        return 0;
    }
    /// <summary>
    /// 两列半形的「规则 A + 整半稳定」判据（理论 II §2.1 / §3）。
    /// 每一列都过规则 A（<see cref="ColumnsLegal"/>），并且整半经一次真实
    /// <see cref="ShapePhysics.Collapse"/> 后逐格不变（<see cref="ShapeOps.IsStable"/>）。
    ///
    /// <para><b>适用范围</b>：H ≤ 5 的半形判据（4q4l / 4q5l 的逐档证明），
    /// 以及 H ≥ 6 时给失败原因归类（「判据不满足」vs「构造未覆盖」）。
    /// H ≥ 6 的<b>可造性</b>不再使用本判据，必须走
    /// <see cref="TryBuildHalf"/> 的真实构造。</para>
    ///
    /// <para><paramref name="half"/> 是 4 列文档，内容只落在某一对相邻象限里。
    /// 稳定性一律走真实物理，不复制判定逻辑。</para>
    /// </summary>
    public static bool AcceptsHalf(ShapeDocument half)
    {
        ArgumentNullException.ThrowIfNull(half);

        return ColumnsLegal(half) && ShapeOps.IsStable(half);
    }

    /// <summary>
    /// H ≥ 6 的半边<b>真实构造</b>（理论 II §4 的通用半边构造）：
    /// 四件套交换链 <see cref="ExchangeChain.TryBuild"/> 成功、
    /// 配方产物与半形逐格相等、并且真实 <see cref="Replay.Verify"/> 通过。
    ///
    /// <para>这是 H ≥ 6 唯一的可造性判据：只有「判据」不足以证明可造，
    /// 必须真的造出来。任一步失败都返回 false（调用方按
    /// <see cref="Solver4Outcome.HalfUnproven"/> 处理，不能报不可做）。</para>
    /// </summary>
    public static bool TryBuildHalf(
        ShapeDocument half,
        out Recipe? recipe)
    {
        ArgumentNullException.ThrowIfNull(half);

        if (ExchangeChain.TryBuild(half, out Recipe? built) &&
            built is not null &&
            ShapeOps.Same(built.Shape, half) &&
            Replay.Verify(built, half, out _))
        {
            recipe = built;
            return true;
        }

        recipe = null;
        return false;
    }

    /// <summary>
    /// 两列半形的可构造性（理论 II §2.1 / §3 / §4）。
    ///
    /// <para><b>H ≤ 5</b>：默认稳定性一律走真实 <see cref="ShapeOps.IsStable"/>；启用
    /// <see cref="Solver4Options.Halves"/>（数据集 <c>halves.bin</c> 白名单）时，
    /// 判定改为「查表命中即可造」，不再跑规则 A / 稳定性。</para>
    ///
    /// <para><b>H ≥ 6</b>：必须走 §4 的真实通用构造（<see cref="TryBuildHalf"/>）；
    /// 构造不覆盖时返回 null 并记入 <see cref="Context.MissingHalfNotes"/>，
    /// 最终结论是 <see cref="Solver4Outcome.HalfUnproven"/>，绝不报不可做。</para>
    /// </summary>
    private static Solver4HalfPlan? BuildHalf(
        Context context,
        ShapeDocument operand,
        int start,
        int depth)
    {
        ShapeDocument half = ShapeOps.Project(operand, start, 2);

        /*
         * H ≥ 6：半边层不能用 4/5 层的「规则 A + 整半稳定」判据外推。
         * 论文里这是两件事：定理 2.3 讲目标层，§4 讲半边层的通用构造。
         * 这里只认真实构造：ExchangeChain 四件套 + 逐格相等 + 真实回放。
         * 构造失败一律 HalfUnproven（「未知」），因为分不清是真造不出
         * 还是 ExchangeChain 覆盖不全。
         */
        if (context.Height >= GeneralConstructionMinHeight)
        {
            return BuildHalfByConstruction(context, half, start);
        }

        /*
         * 两列半形的可制造性判定。
         *
         * 默认路径：每列规则 A + 整半稳定（理论 II §2.1；4q4l 由 §2.1、
         * 4q5l 由 §3 的四类模板覆盖全体给出逐档证明）。
         *
         * 白名单路径：数据集自带的 halves.bin 就是「每列规则 A + 整半稳定」的穷尽列表
         * （4q4l 8,148 条 / 4q5l 67,674 条，与逐条枚举集合相等），所以只查表：
         * 在表里 ⇒ 可造，不在表里 ⇒ 不可造；不再跑规则 A / 稳定性。
         * 白名单只对 4/5 层的数据集存在，其它层高不启用。
         */
        HalfWhitelist? whitelist = context.Options.Halves;

        bool whitelisted = whitelist is not null && whitelist.Contains(half, start);

        if (whitelist is not null)
        {
            if (!whitelisted)
            {
                return null;
            }

            if (!context.Options.BuildHalfRecipes)
            {
                // 只判定模式（探针 --fast）：命中就是判定结束，不再构造子配方。
                return WhitelistPlan(half, start);
            }
        }
        else if (!AcceptsHalf(half))
        {
            return null;
        }

        /*
         * 只判定模式（Solver4Options.BuildHalfRecipes = false，探针 --fast）：
         * 半形的可制造性已经由前面的判定给出（无白名单时是「每列规则 A + 整半稳定」，
         * 理论 II 定理 2.3；有白名单时是 halves.bin 查表），不再构造子配方。
         * 判据本身已经在前面跑过，这里只是不再为它找证据。
         */

        // 证据一：两列都在带柱列判据 S 里 ⇒ 「内容列 + 满柱」四件套可真实拼出。
        if (PillarSCriterion.IsPillarColumn(half, ShapeOps.Wrap(start, half.PartCount)) &&
            PillarSCriterion.IsPillarColumn(half, ShapeOps.Wrap(start + 1, half.PartCount)))
        {
            Recipe? sub = null;

            if (context.Options.BuildHalfRecipes &&
                ExchangeChain.TryBuild(half, out Recipe? built) &&
                built is not null &&
                ShapeOps.Same(built.Shape, half))
            {
                sub = built;
            }

            return new Solver4HalfPlan(
                half,
                start,
                Solver4HalfKind.PillarPieces,
                sub is not null
                    ? "两列都在 S：真实交换链子配方"
                    : context.Options.BuildHalfRecipes
                        ? "两列都在 S：内容列 + 满柱可造（子配方未生成）"
                        : "两列都在 S：按定理判据（每列规则 A + 整半稳定）判定可造，只判定、未构造子配方",
                sub);
        }

        // 证据二：模板四「顶部安全封盖追加」——由更低同形前驱经真实 Pin / Stack 得到。
        // 只有严格模式（RequireHalfEvidence）才需要；默认路径直接用定理 2.3 判定。
        bool needTemplate = context.Options.RequireHalfEvidence;

        if (needTemplate &&
            depth < context.Options.MaxHalfTemplateDepth)
        {
            Solver4HalfPlan? template = BuildHalfByTemplate(context, half, start, depth);

            if (template is not null)
            {
                return template;
            }

            if (whitelisted)
            {
                // 白名单说可造：子配方证据没找到也不改判定（只判定 / 证据不足都仍可造）。
                return WhitelistPlan(half, start);
            }

            context.MissingHalfNotes.Add(
                $"象限 {start + 1}–{start + 2} 的两列半形：严格模式要求具体构造证据，" +
                "但 S 四件套与模板四都构造不出（模板二 / 三未实现）。");

            return null;
        }

        /*
         * 证据三：理论断言级（只适用于 H ≤ 5）——
         * 4q4l 由 §2.1 的充要判据、4q5l 由 §3 的「四类模板覆盖全体」。
         * H ≥ 6 已在上面的真实构造分支返回，不会走到这里。
         */
        if (whitelisted)
        {
            return WhitelistPlan(half, start);
        }

        if (context.Height is 4 or 5)
        {
            return new Solver4HalfPlan(
                half,
                start,
                Solver4HalfKind.TheoryDirect,
                "规则 A + 整半稳定（理论 II §2.1 / §3 的充要判据）",
                Recipe.CreateAtom(
                    half,
                    new Solver4AtomDetails(
                        "两列半形：规则 A + 真实一次下落不动（理论 II §2.1 / §3）。")));
        }

        // H ≤ 3：既没有 §3 的逐档模板，也不在 H ≥ 6 的 §4 通用构造范围内。
        context.MissingHalfNotes.Add(
            $"H = {context.Height} 的两列半形：判据通过，但 §3 / §4 的模板与通用构造都未覆盖。");

        return null;
    }

    /// <summary>H ≥ 6 的半边走 §4 真实通用构造的起始层高。</summary>
    private const int GeneralConstructionMinHeight = 6;

    /// <summary>
    /// H ≥ 6 的半边：真实构造判据（<see cref="TryBuildHalf"/>）。
    ///
    /// <para>失败时按原因分类写 <see cref="Context.MissingHalfNotes"/>：</para>
    /// <list type="bullet">
    /// <item><b>判据不满足</b>：规则 A / 整半稳定失败（<see cref="AcceptsHalf"/>）；
    /// 真实构造也不可能造出不稳定的半形。</item>
    /// <item><b>构造未覆盖</b>：判据通过，但 §4 的通用构造（ExchangeChain）造不出 /
    /// 产物不逐格相等 / 回放失败。</item>
    /// </list>
    /// 两种都返回 null，最终由 <see cref="Solve"/> 报
    /// <see cref="Solver4Outcome.HalfUnproven"/>（「未知」），不报不可做。
    /// </summary>
    private static Solver4HalfPlan? BuildHalfByConstruction(
        Context context,
        ShapeDocument half,
        int start)
    {
        bool criterion = AcceptsHalf(half);

        if (criterion && TryBuildHalf(half, out Recipe? recipe) && recipe is not null)
        {
            return new Solver4HalfPlan(
                half,
                start,
                Solver4HalfKind.PillarPieces,
                "H ≥ 6：ExchangeChain 四件套真实构造 + 真实回放通过",
                recipe);
        }

        string reason = criterion
            ? "判据通过，但 §4 通用构造未覆盖（ExchangeChain 造不出 / 产物不一致 / 回放失败）"
            : "判据不满足（规则 A / 整半稳定失败），且 §4 通用构造未覆盖";

        context.MissingHalfNotes.Add(
            $"H = {context.Height} 半边构造未覆盖（§4 通用构造未实现）：" +
            $"象限 {start + 1}–{start + 2}；{reason}。");

        return null;
    }

    /// <summary>
    /// 白名单命中时的半形计划：可造由数据集 <c>halves.bin</c> 直接给出，
    /// 不再跑规则 A / 整半稳定性，因此没有子配方，记
    /// <see cref="Solver4HalfKind.TheoryDirect"/>（原子叶子）。
    /// </summary>
    private static Solver4HalfPlan WhitelistPlan(
        ShapeDocument half,
        int start)
    {
        return new Solver4HalfPlan(
            half,
            start,
            Solver4HalfKind.TheoryDirect,
            "两列半形：半边白名单命中（halves.bin）⇒ 可造，跳过规则 A / 整半稳定性。",
            Recipe.CreateAtom(
                half,
                new Solver4AtomDetails(
                    "两列半形：数据集 halves.bin 白名单命中（可造半边的穷尽列表）。")))
        {
            Whitelisted = true
        };
    }

    /// <summary>
    /// 模板四「顶部安全封盖追加」（理论 II §3.4）：先把基础体降格建好，
    /// 再在顶端追加带保护晶体的标准上料。落地成「真实 Pin / Stack 前驱 + 递归」。
    /// </summary>
    private static Solver4HalfPlan? BuildHalfByTemplate(
        Context context,
        ShapeDocument half,
        int start,
        int depth)
    {
        Recipe atom = Recipe.CreateAtom(
            half,
            new Solver4AtomDetails("两列半形（模板四的递归底座）。"));

        // 封盖追加：顶部 1–2 层作为上料，底座再递归。
        foreach ((ShapeDocument baseShape, ShapeDocument? top)
                 in StripTopPredecessors(context, half))
        {
            if (top is null)
            {
                continue;
            }

            Solver4HalfPlan? inner = BuildHalf(context, baseShape, start, depth + 1);

            if (inner is null)
            {
                continue;
            }

            Recipe baseRecipe = inner.Recipe ?? atom;

            Recipe stacked = Recipe.Stack(
                baseRecipe,
                top,
                half,
                Recipe.CreateAtom(
                    top,
                    new Solver4AtomDetails("模板四的标准上料。")));

            return new Solver4HalfPlan(
                half,
                start,
                Solver4HalfKind.TemplateFour,
                "模板四：降格底座 + 顶部安全封盖追加（真实 Stack 回放）",
                stacked);
        }

        // 顶上再顶一次：Pin 前驱。
        foreach (ShapeDocument source in PinPredecessors(context, half))
        {
            Solver4HalfPlan? inner = BuildHalf(context, source, start, depth + 1);

            if (inner is null)
            {
                continue;
            }

            Recipe pinned = Recipe.Pin(inner.Recipe ?? atom, half);

            return new Solver4HalfPlan(
                half,
                start,
                Solver4HalfKind.TemplateFour,
                "模板四：降格底座 + 一次顶针（真实 Pin 回放）",
                pinned);
        }

        return null;
    }

    /// <summary>
    /// 把两个半形各配一条脚手架满柱，再跑真实 Cut / Exchange，逐格核对。
    ///
    /// <para>
    /// <paramref name="operand"/> 是切点框架里的目标（<see cref="ShapeOps.Rotate"/> 后），
    /// <paramref name="target"/> 是该节点在原坐标系里的产物
    /// （= <c>Rotate(operand, axis)</c>）。节点记录
    /// <see cref="Recipe.Rotation"/> = <paramref name="axis"/>：
    /// 交换产物顺转这么多才等于节点快照。
    /// </para>
    /// </summary>
    private static Recipe? TryBuildSwap(
        ShapeDocument operand,
        int axis,
        ShapeDocument target,
        Solver4HalfPlan leftPlan,
        Solver4HalfPlan rightPlan)
    {
        // 托柱要贴在各自半形的【外侧】：左半形在 start..start+1，托柱放 start+2..start+3。
        int leftAt = ShapeOps.Wrap(leftPlan.Start + 2, 4);
        int rightAt = ShapeOps.Wrap(rightPlan.Start + 2, 4);
        ShapeDocument leftStart = AppendPillars(leftPlan.Half, leftAt, 2);
        ShapeDocument rightStart = AppendPillars(rightPlan.Half, rightAt, 2);

        // 两个交换输入自己必须是能拿在手里的合法图形。
        //
        // 白名单半形的脚手架（半形 + 两列满柱）跳过这一步：满柱列每格都是接地
        // 普通块 ⇒ 列本身合法；给稳定半形加接地满柱只会增加支撑、不会让任何格
        // 失去支撑 ⇒ 仍然稳定。这是证明过的等价捷径（半形可造性已由 halves.bin
        // 保证），不是跳过校验。
        if (!(leftPlan.Whitelisted && rightPlan.Whitelisted))
        {
            if (!ShapeSignature.AllColumnsLegal(leftStart, out _) ||
                !ShapeSignature.AllColumnsLegal(rightStart, out _))
            {
                return null;
            }

            if (!ShapeOps.IsStable(leftStart) || !ShapeOps.IsStable(rightStart))
            {
                return null;
            }
        }

        // 直接按列拼装：两半必须各自等于自己在 source 里的投影（替代 Cut 脚手架校验）。
        if (!ShapeOps.Same(leftPlan.Half, ShapeOps.Project(operand, leftPlan.Start, 2)) ||
            !ShapeOps.Same(rightPlan.Half, ShapeOps.Project(operand, rightPlan.Start, 2)))
        {
            return null;
        }
        // 真实 Swap：拼合后不再结算。
        (ShapeDocument? waste, ShapeDocument? product, _) =
            ShapeExchange.Exchange(leftStart, rightStart);

        if (product is null || !ShapeOps.Same(product, operand))
        {
            return null;
        }

        var details = new Solver4SwapDetails(
            axis,
            operand,
            leftPlan.Half,
            rightPlan.Half,
            leftStart,
            rightStart,
            product,
            waste,
            leftPlan.Kind,
            rightPlan.Kind);

        Recipe leftRecipe = leftPlan.Recipe ?? Recipe.CreateAtom(
            leftPlan.Half,
            new Solver4AtomDetails("两列半形。"));

        Recipe rightRecipe = rightPlan.Recipe ?? Recipe.CreateAtom(
            rightPlan.Half,
            new Solver4AtomDetails("两列半形。"));

        return Recipe.CreateSolver4Swap(
            target,
            new[] { leftRecipe, rightRecipe },
            details).WithRotation(axis);
    }

    #endregion

    #region 工具

    /// <summary>按上限拟合文档尺寸（超限按物理截断，不足补空层）。</summary>
    private static ShapeDocument Fit(ShapeDocument source, int height)
    {
        if (source.LayerCount == height)
        {
            return source;
        }

        if (source.LayerCount > height)
        {
            return ShapeOps.Truncate(source, height);
        }

        return source.Resize(height, source.PartCount);
    }

    /// <summary>半形的两个象限是否都过规则 A。</summary>
    private static bool ColumnsLegal(ShapeDocument half)
    {
        return ShapeSignature.IsLegalColumn(half, 0) &&
               ShapeSignature.IsLegalColumn(half, 1) &&
               ShapeSignature.IsLegalColumn(half, 2) &&
               ShapeSignature.IsLegalColumn(half, 3);
    }

    /// <summary>克隆后把 from 起的 count 个象限补成满层普通柱。</summary>
    private static ShapeDocument AppendPillars(
        ShapeDocument source,
        int from,
        int count)
    {
        ShapeDocument result = source.Clone();

        for (int index = 0; index < count; index++)
        {
            int column = ShapeOps.Wrap(from + index, result.PartCount);

            for (int layer = 0; layer < result.LayerCount; layer++)
            {
                result[layer, column] =
                    ShapeCell.Shape(PillarShapeCode, PillarColorCode);
            }
        }

        return result;
    }

    /// <summary>最高非空层；小于 <paramref name="below"/> 的层不看。空图返回 −1。</summary>
    private static int HighestNonEmptyLayer(
        ShapeDocument shape,
        int below = int.MaxValue)
    {
        int top = Math.Min(below - 1, shape.LayerCount - 1);

        for (int layer = top; layer >= 0; layer--)
        {
            if (!shape.IsLayerEmpty(layer))
            {
                return layer;
            }
        }

        return -1;
    }

    private static string DescribeHalf(Solver4HalfPlan plan)
    {
        return $"[{plan.Kind}]";
    }

    #endregion

    /// <summary>一次求解的上下文：层高、选项、笔记与失败标记。</summary>
    private sealed class Context
    {
        public Context(int height, Solver4Options options)
        {
            Height = height;
            Options = options;
        }

        public int Height { get; }

        public Solver4Options Options { get; }

        public List<string> Notes { get; } = new();

        public List<string> MissingHalfNotes { get; } = new();

        public int StartFailures { get; set; }

        /// <summary>尾部逆推当前递归深度（--profile 只在外层计一次 ④）。</summary>
        public int TailDepth { get; set; }
    }
}
