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
/// <para><b>没有实现的</b>：4q5l 的四类半形模板里，「底端垫晶接力」与
/// 「外柱脚手架」的独立判据没有逐条落地（脚手架已经体现在交换输入里）；
/// 只用「规则 A + 整半稳定」的半形会记作
/// <see cref="Solver4HalfKind.TheoryDirect"/>，并在严格模式里被拒。
/// 详见 docs/solver4-report.md。</para>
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
    /// <item>种子 = z0 全部非空格 + 全部针；</item>
    /// <item>沿「上格被下格托住 / 同层非针粘连 / 晶体竖向融合」扩展；</item>
    /// <item>能遍历到全部非空格才属于 K。</item>
    /// </list>
    /// </summary>
    public static bool InSupportClass(ShapeDocument shape)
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

                bool seed = layer == 0 || type[layer, part] == CellType.Pin;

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

        return count == total;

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
    /// <c>_tail</c>：先试直接拆两半；失败则沿 Stack / Pin 逆推。
    ///
    /// <list type="number">
    /// <item><b>逐层剥上料</b>（不消耗针预算）：每剥掉顶部 1–2 层就少一层内容，
    /// 因此这一支天然有限；</item>
    /// <item><b>逆解一次 Pin</b>（针预算 −1）：可顺带剥一层上料，
    /// 对应理论 II 的「末端 Stack 与少数几次 Pin 交替」。</item>
    /// </list>
    ///
    /// 两条剪枝：剩余针数 ≤ 0 时不再 Pin；最低晶体在 z0 时不存在 Pin 前驱。
    /// </summary>
    private static Recipe? Tail(
        Context context,
        ShapeDocument target,
        int remainingPins,
        int depth = 0)
    {
        if (TryStart(context, target) is { } direct)
        {
            return direct;
        }

        // 兜底深度：逐层剥离 ≤ H 层，每层最多再套一次 Pin。
        if (depth > (context.Height + 1) * (context.Options.MaxHalfTemplateDepth + remainingPins + 1))
        {
            return null;
        }

        // ① 逐层剥上料：针预算不变。
        foreach ((ShapeDocument baseShape, ShapeDocument? top)
                 in StackPredecessors(context, target))
        {
            if (top is null)
            {
                continue;
            }

            Recipe? inner = Tail(context, baseShape, remainingPins, depth + 1);

            if (inner is null)
            {
                continue;
            }

            return Recipe.Stack(
                inner,
                top,
                target,
                Recipe.CreateAtom(
                    top,
                    new Solver4AtomDetails(
                        "基础上料：末端堆叠可约化为标准单层 / 双层上料（理论 II §1、§3）。")));
        }

        if (remainingPins <= 0)
        {
            return null;
        }

        // 理论剪枝：最低晶体在 z0 ⇒ 不存在 Pin 前驱（Pin 只能把 z0 送到 z1）。
        if (LowestCrystalLayer(target) == 0)
        {
            return null;
        }

        // ② 逆解一次 Pin：针预算 −1。
        foreach ((ShapeDocument baseShape, ShapeDocument? top)
                 in StackPredecessors(context, target))
        {
            foreach (ShapeDocument source in PinPredecessors(context, baseShape))
            {
                Recipe? inner = Tail(context, source, remainingPins - 1, depth + 1);

                if (inner is null)
                {
                    continue;
                }

                Recipe pinned = Recipe.Pin(inner, baseShape);

                if (top is null)
                {
                    return pinned;
                }

                return Recipe.Stack(
                    pinned,
                    top,
                    target,
                    Recipe.CreateAtom(
                        top,
                        new Solver4AtomDetails(
                            "基础上料：末端堆叠可约化为标准单层 / 双层上料（理论 II §1、§3）。")));
            }
        }

        return null;
    }

    /// <summary>
    /// <c>stack_predecessors</c>：把顶部 1–2 层当作「上料」剥掉；
    /// 另外总会先给出「不剥层」这一项（<c>top = null</c>），
    /// 对应理论 II 的「逆解一次 Pin」——这样 Pin 与 Stack 可以任意交替。
    /// </summary>
    private static IEnumerable<(ShapeDocument Base, ShapeDocument? Top)>
        StackPredecessors(Context context, ShapeDocument target)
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
    /// <c>pin_predecessors</c>：逆解一次 <see cref="ShapePhysics.Pin"/>。
    ///
    /// <para>
    /// Pin(Q) 的第 z 层（z ≥ 1）= Q 的第 z−1 层，所以 Q[z] = T[z+1]；
    /// Q 的顶层被整层丢弃，因此那一层的内容可自由选择 ——
    /// 唯一有意义的自由是「往顶层放晶体」，把整条晶体融合组一起删掉。
    /// 每个候选都用真实 <see cref="ShapePhysics.Pin"/> 复核。
    /// </para>
    /// </summary>
    private static IEnumerable<ShapeDocument> PinPredecessors(
        Context context,
        ShapeDocument target)
    {
        int layers = target.LayerCount;
        int parts = target.PartCount;

        if (layers < 2)
        {
            yield break;
        }

        var baseShape = new ShapeDocument(layers, parts);

        for (int layer = 0; layer < layers - 1; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                baseShape[layer, part] = target[layer + 1, part].Clone();
            }
        }

        // 收据行一致性：目标 z0 是针 ⇔ 前驱 z0 非空。
        for (int part = 0; part < parts; part++)
        {
            bool pinAtBottom = target[0, part].Type == CellType.Pin;
            bool content = baseShape[0, part].Type != CellType.Empty;

            if (pinAtBottom != content)
            {
                yield break;
            }
        }

        foreach (ShapeDocument candidate in TopVariants(baseShape))
        {
            if (!ShapeSignature.AllColumnsLegal(candidate, out _) ||
                !ShapeOps.IsStable(candidate))
            {
                continue;
            }

            ShapeDocument? pinned = ShapePhysics.Pin(candidate).Document;

            if (!ShapeOps.Same(pinned, target))
            {
                if (context.Options.DebugNotes)
                {
                    context.Notes.Add(
                        "  顶针前驱候选：" + Solver4Text.Describe(pinned!) + " ≠ 目标。");
                }

                continue;
            }

            context.Notes.Add("顶针前驱：整体下移一层并按底层掩码补针。");

            yield return candidate;
        }
    }

    /// <summary>
    /// Pin 前驱的顶层变体：空顶层；单列加晶体（删掉那一列的整条晶柱）；所有带晶列一起加。
    /// </summary>
    private static IEnumerable<ShapeDocument> TopVariants(ShapeDocument source)
    {
        int layers = source.LayerCount;
        int parts = source.PartCount;
        int top = layers - 1;

        yield return source;

        for (int part = 0; part < parts; part++)
        {
            if (source[top - 1, part].Type != CellType.Crystal)
            {
                continue;
            }

            ShapeDocument variant = source.Clone();

            variant[top, part] = ShapeCell.Crystal('r');

            yield return variant;
        }

        bool anyCrystal = false;

        ShapeDocument all = source.Clone();

        for (int part = 0; part < parts; part++)
        {
            if (source[top - 1, part].Type != CellType.Crystal)
            {
                continue;
            }

            all[top, part] = ShapeCell.Crystal('r');
            anyCrystal = true;
        }

        if (anyCrystal)
        {
            yield return all;
        }
    }

    #endregion

    #region 交换起点（_start）

    /// <summary>
    /// <c>_start</c>：把目标在每个切点拆成两个两列半形，
    /// 两半都「规则 A + 整半稳定 + 可构造」时，用一次真实交换拼回目标。
    /// </summary>
    private static Recipe? TryStart(Context context, ShapeDocument target)
    {
        for (int axis = 0; axis < 2; axis++)
        {
            ShapeDocument operand = ShapeOps.Rotate(target, -axis);

            Solver4HalfPlan? leftPlan = BuildHalf(context, operand, 0, 0);

            if (leftPlan is null)
            {
                continue;
            }

            Solver4HalfPlan? rightPlan = BuildHalf(context, operand, 2, 0);

            if (rightPlan is null)
            {
                continue;
            }

            Recipe? swap = TryBuildSwap(operand, axis, target, leftPlan, rightPlan);

            if (swap is not null)
            {
                context.Notes.Add(
                    $"交换起点：轴 {axis}，左半形 {DescribeHalf(leftPlan)}，右半形 {DescribeHalf(rightPlan)}。");

                return swap;
            }
        }

        context.StartFailures++;

        return null;
    }

    /// <summary>
    /// 两列半形的可构造性（理论 II §2.1 / §3）。
    /// 稳定性一律走真实 <see cref="ShapeOps.IsStable"/>。
    /// </summary>
    private static Solver4HalfPlan? BuildHalf(
        Context context,
        ShapeDocument operand,
        int start,
        int depth)
    {
        ShapeDocument half = ShapeOps.Project(operand, start, 2);

        if (!ColumnsLegal(half))
        {
            return null;
        }

        // stable_half：循环支撑也算直接阻挡 ⇒ IncludeCycles（与 ShapeOps.IsStable 默认一致）。
        if (!ShapeOps.IsStable(half))
        {
            return null;
        }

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
                sub is null
                    ? "两列都在 S：内容列 + 满柱可造（子配方未生成）"
                    : "两列都在 S：真实交换链子配方",
                sub);
        }

        // 证据二：模板四「顶部安全封盖追加」——由更低同形前驱经真实 Pin / Stack 得到。
        // 严格模式或 H ≥ 6（4q4l / 4q5l 之外没有现成充要判据）时启用。
        bool needTemplate =
            context.Options.RequireHalfEvidence || context.Height >= 6;

        if (needTemplate &&
            depth < context.Options.MaxHalfTemplateDepth)
        {
            Solver4HalfPlan? template = BuildHalfByTemplate(context, half, start, depth);

            if (template is not null)
            {
                return template;
            }

            context.MissingHalfNotes.Add(
                $"象限 {start + 1}–{start + 2} 的两列半形：规则 A 与整半稳定都通过，" +
                "但 S 四件套与模板四都构造不出（模板二 / 三未实现）。");

            return null;
        }

        // 证据三：理论断言级 —— 4q4l 由 §2.1 充要判据、4q5l 由 §3「四类模板覆盖全体」。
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
                        "两列半形：规则 A + 真实一次下落不动（理论 II §2.1）。")));
        }

        context.MissingHalfNotes.Add(
            $"象限 {start + 1}–{start + 2} 的两列半形：H = {context.Height} 需要 §3 的模板，未覆盖。");

        return null;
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
                 in StackPredecessors(context, half))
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
    /// </summary>
    private static Recipe? TryBuildSwap(
        ShapeDocument operand,
        int axis,
        ShapeDocument target,
        Solver4HalfPlan leftPlan,
        Solver4HalfPlan rightPlan)
    {
        ShapeDocument leftStart = AppendPillars(leftPlan.Half, 2, 2);
        ShapeDocument rightStart = AppendPillars(rightPlan.Half, 0, 2);

        // 两个交换输入自己必须是能拿在手里的合法图形。
        if (!ShapeSignature.AllColumnsLegal(leftStart, out _) ||
            !ShapeSignature.AllColumnsLegal(rightStart, out _))
        {
            return null;
        }

        if (!ShapeOps.IsStable(leftStart) || !ShapeOps.IsStable(rightStart))
        {
            return null;
        }

        // 真实 Cut：脚手架必须被整块切掉，保留半逐格不变。
        CutResult cutLeft = ShapePhysics.Cut(leftStart);

        if (!cutLeft.Success ||
            !ShapeOps.Same(cutLeft.West, leftPlan.Half))
        {
            return null;
        }

        CutResult cutRight = ShapePhysics.Cut(rightStart);

        if (!cutRight.Success ||
            !ShapeOps.Same(cutRight.East, rightPlan.Half))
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
            details);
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
    }
}
