using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;

namespace ShapeEditor.Core.Analysis.Production;

/// <summary>
/// 回放校验：不用相信路径的构造过程，直接从叶子往上重算一遍。
///
/// - 交换叶子：重新跑一次交换链；
/// - 顶针节点：对输入的产物执行 <see cref="ShapePhysics.Pin"/>；
/// - 堆叠节点：对输入的产物执行 <see cref="ShapePhysics.Stack"/>。
/// </summary>
public static class Replay
{
    public static bool Verify(
        Recipe recipe,
        ShapeDocument? expected,
        out IReadOnlyList<string> errors)
    {
        var collected = new List<string>();

        VerifyNode(recipe, collected);

        /*
         * 顶层判据：每个节点的 Shape 都是「原坐标系里的产物」，
         * 旋转只存在于 Solver4 交换节点内部的切点框架（见 Recipe.Rotation），
         * 已经在 VerifyNode 里按 Rotation 解释过一次。
         * 所以这里直接逐格比较，不再整体旋转 —— 否则轴 1 的配方会被转错一次。
         */
        if (expected is not null &&
            !ShapeOps.Same(recipe.Shape, expected))
        {
            collected.Add("最终产物与目标不一致。");
        }

        errors = collected;
        return collected.Count == 0;
    }

    private static void VerifyNode(
        Recipe recipe,
        List<string> errors)
    {
        switch (recipe.Kind)
        {
            case RecipeKind.Exchange:
            {
                // n = 2 没有交换切点，按定理 5 单独回放孤立列拼装。
                if (recipe.Shape.PartCount == 2)
                {
                    VerifyTwoQuadrants(recipe.Shape, errors);
                    break;
                }

                if (!ExchangeChain.TryBuild(
                        recipe.Shape,
                        out Recipe? rebuilt) ||
                    !ShapeOps.Same(
                        rebuilt!.Shape,
                        recipe.Shape))
                {
                    errors.Add("交换链回放失败。");
                }

                break;
            }

            case RecipeKind.Pin:
            {
                if (recipe.Inputs.Count != 1)
                {
                    errors.Add("顶针节点输入数量错误。");
                    break;
                }

                VerifyNode(recipe.Inputs[0], errors);

                ShapeDocument? pinned = ShapePhysics
                    .Pin(recipe.Inputs[0].Shape)
                    .Document;

                if (!ShapeOps.Same(pinned, recipe.Shape))
                {
                    errors.Add("顶针回放失败。");
                }

                break;
            }

            case RecipeKind.Stack:
            {
                if (recipe.Inputs.Count != 1 ||
                    recipe.Block is null)
                {
                    errors.Add("堆叠节点输入数量错误。");
                    break;
                }

                VerifyNode(recipe.Inputs[0], errors);

                ShapeDocument? stacked = ShapePhysics
                    .Stack(
                        recipe.Inputs[0].Shape,
                        recipe.Block,
                        recipe.Shape.LayerCount)
                    .Document;

                if (!ShapeOps.Same(stacked, recipe.Shape))
                {
                    errors.Add("堆叠回放失败。");
                }

                break;
            }

            case RecipeKind.HalfAssembly:
            {
                if (recipe.HalfAssembly is null)
                {
                    errors.Add("半边装配节点缺少明细。");
                    break;
                }

                /*
                 * k 列半边装配没有交换链叶子：整条路径由
                 * HalfAssembly.Verify 用真实 Cut / Exchange / Collapse 重算。
                 */
                HalfAssembly.Verify(
                    recipe.HalfAssembly,
                    recipe.Shape,
                    errors);

                break;
            }

            case RecipeKind.Solver4Swap:
            {
                /*
                 * Solver4 交换起点（理论 II §4 _start）：
                 * 先用子节点各自回放两个半形，再用真实 Cut / Exchange 重算这一次交换。
                 *
                 * Rotation 只在这个节点里解释一次：交换输出在切点框架
                 * （= Rotate(目标, −Axis)），顺转 Rotation 个象限才是节点快照。
                 * 上层的 Stack / Pin 拿到的已经是原坐标系里的形状，
                 * 所以逐层回放不需要、也不会再旋转（否则每层都会错位）。
                 */
                if (recipe.Solver4Swap is null)
                {
                    errors.Add("Solver4 交换起点节点缺少明细。");
                    break;
                }

                if (recipe.Rotation != recipe.Solver4Swap.Axis)
                {
                    errors.Add(
                        $"Solver4 交换起点的 Rotation（{recipe.Rotation}）" +
                        $"与切向（{recipe.Solver4Swap.Axis}）不一致。");
                }

                foreach (Recipe input in recipe.Inputs)
                {
                    VerifyNode(input, errors);
                }

                if (recipe.Inputs.Count == 2 &&
                    (!ShapeOps.Same(recipe.Inputs[0].Shape, recipe.Solver4Swap.LeftHalf) ||
                     !ShapeOps.Same(recipe.Inputs[1].Shape, recipe.Solver4Swap.RightHalf)))
                {
                    errors.Add("Solver4 交换起点的两个输入与半形不一致。");
                }

                Solver4Replay.VerifySwap(
                    recipe.Solver4Swap,
                    recipe.Shape,
                    recipe.Rotation,
                    errors,
                    verifyHalves: recipe.Inputs.Count != 2);

                break;
            }

            case RecipeKind.Atom:
            {
                /*
                 * 基础原子（两列半形 / 末端上料）：逐列规则 A + 真实一次下落不动。
                 * 这是 Solver4 唯一的「原子假设」，见 docs/solver4-report.md。
                 */
                Solver4Replay.VerifyAtom(recipe.Shape, errors);
                break;
            }

            case RecipeKind.Cut:
            {
                /*
                 * Q1 子配方（docs §19.4 / §5.1）：紧列起点 → 一刀半破 → 零件。
                 * 不用相信 Steps[1] 的快照，直接从 Steps[0] 用真实 Cut 重算。
                 */
                if (recipe.Steps.Count < 2 ||
                    recipe.Steps[0].Shape is null)
                {
                    errors.Add("半破子配方缺少紧列起点。");
                    break;
                }

                ShapeDocument rotated = ShapeOps.Rotate(
                    recipe.Steps[0].Shape,
                    recipe.CutRotation);

                CutResult cut = ShapePhysics.Cut(rotated);

                if (!cut.Success || cut.West is null)
                {
                    errors.Add("半破子配方的真实 Cut 失败：" +
                               (cut.Error ?? "未知原因"));
                    break;
                }

                ShapeDocument replayed = ShapeOps.Rotate(
                    cut.West,
                    -recipe.CutRotation);

                if (!ShapeOps.Same(replayed, recipe.Shape))
                {
                    errors.Add("半破子配方回放失败：Cut 结果与产物不一致。");
                }

                break;
            }

            default:
                errors.Add("未知的工序类型。");
                break;
        }
    }

    /// <summary>
    /// n = 2 的孤立列拼装回放（定理 5）：
    /// 两列都必须通过定理 4（孤立列判据），
    /// 两个单列半边送入交换后必须恰好得到目标。
    /// </summary>
    private static void VerifyTwoQuadrants(
        ShapeDocument shape,
        List<string> errors)
    {
        if (!IsolatedColumn.IsIsolatedColumn(shape, 0) ||
            !IsolatedColumn.IsIsolatedColumn(shape, 1))
        {
            errors.Add("n=2 有一列不满足定理 4（孤立列判据）。");
            return;
        }

        ShapeDocument leftHalf = ShapeOps.Project(shape, 0, 1);
        ShapeDocument rightHalf = ShapeOps.Project(shape, 1, 1);

        if (!ShapeOps.IsStable(leftHalf) ||
            !ShapeOps.IsStable(rightHalf))
        {
            errors.Add("n=2 的孤立列半边不稳定。");
            return;
        }

        (ShapeDocument? _, ShapeDocument? output, _) =
            ShapeExchange.Exchange(leftHalf, rightHalf);

        if (!ShapeOps.Same(output, shape))
        {
            errors.Add("n=2 交换回放失败。");
        }
    }

    /// <summary>
    /// 把路径摊平成「步骤名 + 图形」的线性列表，供 UI 画节点链。
    /// 与 <see cref="FlattenDetailed"/> 同序同条数，重复引用的子配方只展开一次。
    /// </summary>
    public static IReadOnlyList<RecipeStep> Flatten(
        Recipe recipe)
    {
        IReadOnlyList<RecipeStepInfo> detailed = FlattenDetailed(recipe);

        var steps = new List<RecipeStep>(detailed.Count);

        foreach (RecipeStepInfo step in detailed)
        {
            steps.Add(
                new RecipeStep(
                    step.Title,
                    step.Shape,
                    step.IsWaste));
        }

        return steps;
    }

    /// <summary>
    /// 与 <see cref="Flatten"/> 顺序一致，但带上前态、工序类型与去重信息。
    ///
    /// <para><b>去重口径</b>：按配方节点实例（引用相等）去重。同一个子配方节点
    /// 只展开一次，再次引用时只产出一条「见第 n 步」的引用步骤，
    /// 不重复展开它的整棵子树，也不重复画预览。</para>
    ///
    /// <para><b>前态</b>：交换链 / 半破 / 半边装配的步骤是顺序发生的，
    /// 每一步的前态就是同节点内上一步的产物；顶针 / 堆叠的前态是它唯一输入的产物。
    /// 拿不到前态（例如交换起点的第一步）时为 null。</para>
    /// </summary>
    public static IReadOnlyList<RecipeStepInfo> FlattenDetailed(
        Recipe recipe)
    {
        var steps = new List<RecipeStepInfo>();

        var seen = new Dictionary<Recipe, int>(ReferenceEqualityComparer.Instance);

        FlattenInto(recipe, steps, seen, null);

        return steps;
    }

    private static void FlattenInto(
        Recipe recipe,
        List<RecipeStepInfo> steps,
        Dictionary<Recipe, int> seen,
        string? block)
    {
        /*
         * 节点实例去重：子树已经展开过就只留一条引用，指向第一次出现的位置。
         * 步骤号从 1 开始，与 UI 的「第 n 步」一致。
         */
        if (seen.TryGetValue(recipe, out int firstStep))
        {
            steps.Add(
                new RecipeStepInfo(
                    $"见第 {firstStep} 步",
                    null,
                    recipe.Shape,
                    KindOf(recipe),
                    false,
                    firstStep,
                    block));

            return;
        }

        // 先登记子树起点，再展开输入与自身。
        seen[recipe] = steps.Count + 1;

        /*
         * Solver4 交换起点有两个输入（左右半边），给它们各加一个块标签，
         * 避免两段 8 步工序在界面上看起来像「连续重复块」。
         */
        for (int index = 0; index < recipe.Inputs.Count; index++)
        {
            string? inputBlock = block;

            if (recipe.Kind == RecipeKind.Solver4Swap &&
                recipe.Inputs.Count == 2)
            {
                inputBlock = index == 0 ? "左半边" : "右半边";
            }

            FlattenInto(recipe.Inputs[index], steps, seen, inputBlock);
        }

        switch (recipe.Kind)
        {
            case RecipeKind.Exchange:
                AddSequence(recipe.Steps, RecipeStepKind.Exchange, steps, block);
                break;

            case RecipeKind.Pin:
                steps.Add(
                    new RecipeStepInfo(
                        "顶针",
                        recipe.Inputs.Count > 0 ? recipe.Inputs[0].Shape : null,
                        recipe.Shape,
                        RecipeStepKind.Pin,
                        false,
                        null,
                        block));
                break;

            case RecipeKind.Stack:
                steps.Add(
                    new RecipeStepInfo(
                        "堆叠",
                        recipe.Inputs.Count > 0 ? recipe.Inputs[0].Shape : null,
                        recipe.Shape,
                        RecipeStepKind.Stack,
                        false,
                        null,
                        block));
                break;

            case RecipeKind.HalfAssembly:
                AddSequence(recipe.Steps, RecipeStepKind.HalfAssembly, steps, block);
                break;

            case RecipeKind.Cut:
                AddSequence(recipe.Steps, RecipeStepKind.Cut, steps, block);
                break;

            case RecipeKind.Solver4Swap:
                steps.Add(
                    new RecipeStepInfo(
                        "交换起点（两列半形 + 单次交换）",
                        null,
                        recipe.Shape,
                        RecipeStepKind.Swap,
                        false,
                        null,
                        block));
                break;

            case RecipeKind.Atom:
                steps.Add(
                    new RecipeStepInfo(
                        recipe.Atom?.Note ?? "基础原子",
                        null,
                        recipe.Shape,
                        RecipeStepKind.Atom,
                        false,
                        null,
                        block));
                break;
        }
    }

    /// <summary>
    /// 顺序步骤：前态取同节点内上一步的产物（第一步没有前态）。
    /// 废料步骤单独标成 <see cref="RecipeStepKind.Waste"/>。
    /// </summary>
    private static void AddSequence(
        IReadOnlyList<RecipeStep> source,
        RecipeStepKind kind,
        List<RecipeStepInfo> steps,
        string? block)
    {
        int start = steps.Count;

        for (int index = 0; index < source.Count; index++)
        {
            RecipeStep step = source[index];

            ShapeDocument? input = null;

            int absolute = start + index;

            if (index > 0 &&
                absolute > 0 &&
                !steps[absolute - 1].IsWaste)
            {
                input = steps[absolute - 1].Shape;
            }

            steps.Add(
                new RecipeStepInfo(
                    step.Title,
                    input,
                    step.Shape,
                    step.IsWaste ? RecipeStepKind.Waste : kind,
                    step.IsWaste,
                    null,
                    block));
        }
    }

    private static RecipeStepKind KindOf(
        Recipe recipe) =>
        recipe.Kind switch
        {
            RecipeKind.Exchange => RecipeStepKind.Exchange,
            RecipeKind.Pin => RecipeStepKind.Pin,
            RecipeKind.Stack => RecipeStepKind.Stack,
            RecipeKind.HalfAssembly => RecipeStepKind.HalfAssembly,
            RecipeKind.Cut => RecipeStepKind.Cut,
            RecipeKind.Solver4Swap => RecipeStepKind.Swap,
            _ => RecipeStepKind.Atom
        };
}

/// <summary>
/// 回放步骤的工序类型（用于界面着色）。
/// </summary>
public enum RecipeStepKind
{
    /// <summary>交换链里的交换 / 组装步骤（蓝）。</summary>
    Exchange,

    /// <summary>顶针（橙）。</summary>
    Pin,

    /// <summary>堆叠（绿）。</summary>
    Stack,

    /// <summary>基础原子（灰）。</summary>
    Atom,

    /// <summary>半破（灰）。</summary>
    Cut,

    /// <summary>k 列半边装配（灰）。</summary>
    HalfAssembly,

    /// <summary>交换起点汇总步骤（蓝）。</summary>
    Swap,

    /// <summary>废料（灰虚线）。</summary>
    Waste
}

/// <summary>
/// 回放摊平后的一步：标题、前态、产物、工序类型与去重引用。
///
/// <para>
/// <see cref="Input"/> 只在拿得到前态时非空；<see cref="SeeStep"/>
/// 非空表示这一步是重复引用的占位（「见第 n 步」），不重复展开子树。
/// <see cref="Block"/> 是子配方块标签（例如左右半边），用于界面分组。
/// </para>
/// </summary>
public sealed record RecipeStepInfo(
    string Title,
    ShapeDocument? Input,
    ShapeDocument Shape,
    RecipeStepKind Kind,
    bool IsWaste = false,
    int? SeeStep = null,
    string? Block = null);


