using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>
/// G5-S：4,872 个特殊图形（5 层 × 4 象限、最高晶体已旋到 q0）的固定构造。
///
/// <para>这部分图形<b>不走主集 G5 的层初始化 / 条件表</b>：rank、拆 hybrid、
/// 下移、填充、顶针、堆回全部写死在本文件里，没有可调参数。</para>
///
/// <para>构造链（坐标先说清楚：L0 是最底层、L4 是顶层，q0..q3 是四个象限）：</para>
/// <list type="number">
/// <item><b>规范化</b>：<see cref="G5Normalize.ToCanonical"/> 把最高晶体旋到 q0，得到目标 T；</item>
/// <item><b>rank</b>：<c>(L4q1=P 且 L3q1=T) 或 (L4q3=P 且 L3q3=T)</c> ⇒ rank1，否则 rank2；</item>
/// <item><b>拆 hybrid</b>：
///   <list type="bullet">
///   <item>L4q2：顶针 ⇒ 拆 q2；普通形状 ⇒ 按支撑标记 1–5 的信息拆一到三格；
///     空 / 晶体 ⇒ 不拆；</item>
///   <item>L3q2：非空 ⇒ 拆；L2q2：非空且 rank1 ⇒ 拆；拆掉的格子全部记入 hybrid；</item>
///   </list></item>
/// <item><b>下移</b>：rank1 去掉最底层后整体下移 1 层，rank2 去掉最底两层后整体下移 2 层
///   （仍是 5 层，新顶部补空）；</item>
/// <item><b>填充</b>：q2 的 L2/L3/L4 一律填晶体；rank1 按 <c>L3q1=P 且 L2q1=T</c>
///   在 L4q1 填普通形状（q3 对称，并集），rank2 按 <c>L2q1=T</c> 在 L3q1 填顶针、
///   L4q1 填普通形状（q3 对称，并集）；</item>
/// <item><b>校验</b>：rank1 真实 <see cref="ShapePhysics.Pin"/> 1 次、rank2 2 次；
///   再用真实 <see cref="ShapePhysics.Stack"/> 把 hybrid 按层从低到高堆回；
///   与 canonical 目标 T 逐格比对，一致才算可做。</item>
/// </list>
///
/// <para><b>限制</b>：只处理 5 层 × 4 象限；其它尺寸返回
/// <see cref="G5SpecialStage.Unsupported"/>。除了「拆 hybrid」「填充」两处规定的写格，
/// 其余全部调用真实物理原语，不手写格子。</para>
/// </summary>
public static class G5Special
{
    /// <summary>特殊集固定的层数。</summary>
    public const int LayerCount = 5;

    /// <summary>特殊集固定的象限数。</summary>
    public const int PartCount = 4;

    /// <summary>填充普通形状时使用的形状码 / 颜色（只影响短代码，不影响判定）。</summary>
    private const char FillShapeCode = 'C';

    /// <summary>填充普通形状时使用的颜色。</summary>
    private const char FillShapeColor = 'u';

    /// <summary>填充晶体时使用的颜色（判定只看格子类型）。</summary>
    private const char FillCrystalColor = 'r';

    /// <summary>
    /// 求解一条特殊图形。输入可以是任意方向（内部会先规范化）。
    /// </summary>
    public static G5SpecialVerdict Solve(ShapeDocument input)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (input.LayerCount != LayerCount || input.PartCount != PartCount)
        {
            return G5SpecialVerdict.Unsupported(
                input,
                $"G5-S 只处理 {LayerCount} 层 × {PartCount} 象限，" +
                $"当前图 {input.LayerCount} × {input.PartCount}。");
        }

        // 0. 规范化：最高晶体旋到 q0；输出时 rotation 可以让调用方旋回原方向。
        ShapeDocument target = G5Normalize.ToCanonical(input, out int rotation);

        // 1. rank 判定（canonical 原图）。
        int rank = DetermineRank(target);

        // 2. 拆 hybrid（只看 q2）。
        ShapeDocument remainder = target.Clone();

        var hybrid = new List<G5SpecialCell>();

        IReadOnlyList<int> l4q2Parts = DecideL4Q2(target, out int l4q2Hit);

        for (int index = 0; index < l4q2Parts.Count; index++)
        {
            int quadrant = l4q2Parts[index];

            if (remainder[4, quadrant].Type == CellType.Empty)
            {
                continue;
            }

            hybrid.Add(new G5SpecialCell(4, quadrant));
            remainder[4, quadrant] = ShapeCell.Empty();
        }

        // L3q2：非空就拆。
        if (remainder[3, 2].Type != CellType.Empty)
        {
            hybrid.Add(new G5SpecialCell(3, 2));
            remainder[3, 2] = ShapeCell.Empty();
        }

        // L2q2：非空且 rank1 才拆。
        if (rank == 1 && remainder[2, 2].Type != CellType.Empty)
        {
            hybrid.Add(new G5SpecialCell(2, 2));
            remainder[2, 2] = ShapeCell.Empty();
        }

        // 3. 下移：去掉最底层 rank 层，内容整体下移 rank 层。
        var shifted = new ShapeDocument(LayerCount, PartCount);

        for (int layer = 0; layer < LayerCount - rank; layer++)
        {
            for (int quadrant = 0; quadrant < PartCount; quadrant++)
            {
                shifted[layer, quadrant] = remainder[layer + rank, quadrant].Clone();
            }
        }

        // 4. 填充（写死）：q2 的 L2/L3/L4 一律填晶体。
        for (int layer = 2; layer <= 4; layer++)
        {
            shifted[layer, 2] = ShapeCell.Crystal(FillCrystalColor);
        }

        if (rank == 1)
        {
            // rank1：L3q?=P 且 L2q?=T ⇒ L4q? 填普通形状（两个 if 是并集）。
            if (shifted[3, 1].Type == CellType.Pin &&
                shifted[2, 1].Type == CellType.Shape)
            {
                shifted[4, 1] = ShapeCell.Shape(FillShapeCode, FillShapeColor);
            }

            if (shifted[3, 3].Type == CellType.Pin &&
                shifted[2, 3].Type == CellType.Shape)
            {
                shifted[4, 3] = ShapeCell.Shape(FillShapeCode, FillShapeColor);
            }
        }
        else
        {
            // rank2：L2q?=T ⇒ L3q? 填顶针、L4q? 填普通形状（两个 if 是并集）。
            if (shifted[2, 1].Type == CellType.Shape)
            {
                shifted[3, 1] = ShapeCell.Pin();
                shifted[4, 1] = ShapeCell.Shape(FillShapeCode, FillShapeColor);
            }

            if (shifted[2, 3].Type == CellType.Shape)
            {
                shifted[3, 3] = ShapeCell.Pin();
                shifted[4, 3] = ShapeCell.Shape(FillShapeCode, FillShapeColor);
            }
        }

        ShapeDocument filled = shifted.Clone();

        // 5. 校验：真实顶针（rank1 一次 / rank2 两次）。
        ShapeDocument current = filled;

        for (int pin = 0; pin < rank; pin++)
        {
            PhysicsResult result = ShapePhysics.Pin(current);

            if (!result.Success || result.Document is null)
            {
                return new G5SpecialVerdict(
                    true,
                    rank,
                    rotation,
                    l4q2Hit,
                    l4q2Parts,
                    G5SpecialStage.Pin,
                    $"第 {pin + 1} 次真实 Pin 失败：{result.Error}",
                    string.Empty,
                    target,
                    remainder,
                    shifted,
                    filled,
                    pinned: null,
                    stacked: null,
                    hybrid);
            }

            current = result.Document;
        }

        ShapeDocument pinned = current.Clone();

        // 5.1 真实 Stack 把 hybrid 按层从低到高堆回去（与 G5AcCheck 同一套做法）。
        string stackNote = string.Empty;

        for (int layer = 0; layer < LayerCount; layer++)
        {
            var material = new ShapeDocument(1, PartCount);
            bool hasMaterial = false;

            foreach (G5SpecialCell cell in hybrid)
            {
                if (cell.Layer != layer)
                {
                    continue;
                }

                ShapeCell source = target[layer, cell.Part];

                if (source.Type == CellType.Empty)
                {
                    continue;
                }

                material[0, cell.Part] = source.Clone();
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

            ShapeDocument baseDocument = current.Resize(contentHeight, PartCount);

            // 与 G5AcCheck.TryStackBack 完全一致：多留一层余量，堆完再截断。
            PhysicsResult stacked = ShapePhysics.Stack(
                baseDocument,
                material,
                LayerCount + 1);

            if (!stacked.Success || stacked.Document is null)
            {
                return new G5SpecialVerdict(
                    true,
                    rank,
                    rotation,
                    l4q2Hit,
                    l4q2Parts,
                    G5SpecialStage.Stack,
                    $"L{layer} 真实 Stack 失败：{stacked.Error}",
                    string.Empty,
                    target,
                    remainder,
                    shifted,
                    filled,
                    pinned,
                    current.Resize(LayerCount, PartCount),
                    hybrid);
            }

            ShapeDocument next = stacked.Document;

            // 料必须落在它原本那一层（物理塌落后停在哪就是哪，不做位置对齐）。
            if (!LayerContains(next, layer, material))
            {
                stackNote = $"L{layer} 的 hybrid 料没有停在该层（堆叠后对不上）";

                return new G5SpecialVerdict(
                    true,
                    rank,
                    rotation,
                    l4q2Hit,
                    l4q2Parts,
                    G5SpecialStage.Stack,
                    stackNote,
                    string.Empty,
                    target,
                    remainder,
                    shifted,
                    filled,
                    pinned,
                    next.Resize(LayerCount, PartCount),
                    hybrid);
            }

            current = next;
        }

        ShapeDocument final = current.Resize(LayerCount, PartCount);

        // 5.2 与 canonical 目标 T 逐格比对（只看格子类型）。
        string diff = G5ShapeDiff.Describe(target, final);

        if (diff.Length > 0)
        {
            return new G5SpecialVerdict(
                true,
                rank,
                rotation,
                l4q2Hit,
                l4q2Parts,
                G5SpecialStage.Compare,
                "堆回后与 canonical 目标不一致",
                diff,
                target,
                remainder,
                shifted,
                filled,
                pinned,
                final,
                hybrid);
        }

        return new G5SpecialVerdict(
            true,
            rank,
            rotation,
            l4q2Hit,
            l4q2Parts,
            G5SpecialStage.Ok,
            "拆 / 下移 / 填充 / 顶针 / 堆回后与 canonical 目标逐格一致",
            string.Empty,
            target,
            remainder,
            shifted,
            filled,
            pinned,
            final,
            hybrid);
    }

    /// <summary>
    /// rank：<c>(L4q1=P 且 L3q1=T) 或 (L4q3=P 且 L3q3=T)</c> ⇒ 1，否则 2。
    /// </summary>
    public static int DetermineRank(ShapeDocument target)
    {
        bool left = target[4, 1].Type == CellType.Pin &&
                    target[3, 1].Type == CellType.Shape;

        bool right = target[4, 3].Type == CellType.Pin &&
                     target[3, 3].Type == CellType.Shape;

        return left || right ? 1 : 2;
    }

    /// <summary>
    /// L4q2 的拆法（第一条命中即停）：
    /// <list type="number">
    /// <item>L4q2 = 顶针 ⇒ 拆 q2（<paramref name="hit"/> = 0）；</item>
    /// <item>L4q2 = 普通 且 L4q1 的标记2 = 真 ⇒ 拆 q1、q2（1）；</item>
    /// <item>L4q2 = 普通 且 L4q3 的标记1 = 真 ⇒ 拆 q2、q3（2）；</item>
    /// <item>L4q2 = 普通 且 标记4=真 ⇒ 拆 q0、q2、q3（3）；</item>
    /// <item>L4q2 = 普通 且 标记3=真 ⇒ 拆 q0、q1、q2（4）；</item>
    /// <item>L4q2 = 普通 且 标记1=假、标记2=假 ⇒ 拆 q2（5）；</item>
    /// <item>L4q2 = 普通 且 标记2=真 ⇒ 拆 q2、q3（6）；</item>
    /// <item>L4q2 = 普通 且 标记1=真 ⇒ 拆 q1、q2（7）；</item>
    /// <item>空 / 晶体 ⇒ 不拆（<paramref name="hit"/> = −1）。</item>
    /// </list>
    ///
    /// <para>支撑标记在<b>拆之前</b>的 canonical 目标上算（不做任何删除），
    /// 口径与 <c>G5Precompute</c> 附录 D 一致。条件 1/2 看的是相邻格
    /// <b>自己的</b>支撑标记（L4q1 的标记2 / L4q3 的标记1）。</para>
    /// </summary>
    public static IReadOnlyList<int> DecideL4Q2(ShapeDocument target, out int hit)
    {
        hit = -1;

        CellType type = target[4, 2].Type;

        if (type == CellType.Pin)
        {
            hit = 0;

            return new[] { 2 };
        }

        if (type != CellType.Shape)
        {
            return Array.Empty<int>();
        }

        G5SupportFlags center = ComputeSupportFlags(target, 4, 2);

        // 条件 1：L4q1 自己的标记 2（右）为真 ⇒ 连带拆 q1。
        G5SupportFlags leftNeighbour = ComputeSupportFlags(target, 4, 1);

        if (leftNeighbour.Right)
        {
            hit = 1;

            return new[] { 1, 2 };
        }

        // 条件 2：L4q3 自己的标记 1（左）为真 ⇒ 连带拆 q3。
        G5SupportFlags rightNeighbour = ComputeSupportFlags(target, 4, 3);

        if (rightNeighbour.Left)
        {
            hit = 2;

            return new[] { 2, 3 };
        }

        // 规则 3：中心标记 4（对角右）为真 ⇒ 拆 q0、q2、q3。
        if (center.DiagonalRight)
        {
            hit = 3;

            return new[] { 0, 2, 3 };
        }

        // 规则 4：中心标记 3（对角左）为真 ⇒ 拆 q0、q1、q2。
        if (center.DiagonalLeft)
        {
            hit = 4;

            return new[] { 0, 1, 2 };
        }

        if (!center.Left && !center.Right)
        {
            hit = 5;

            return new[] { 2 };
        }

        if (center.Right)
        {
            hit = 6;

            return new[] { 2, 3 };
        }

        if (center.Left)
        {
            hit = 7;

            return new[] { 1, 2 };
        }

        return Array.Empty<int>();
    }

    /// <summary>料的格子是否都停在指定层（与 <c>G5AcCheck.TryStackBack</c> 同口径）。</summary>
    private static bool LayerContains(
        ShapeDocument stacked,
        int layer,
        ShapeDocument material)
    {
        if (layer < 0 || layer >= stacked.LayerCount)
        {
            return false;
        }

        for (int part = 0; part < PartCount; part++)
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

    #region 支撑标记（只算 L4q2 用得到的那一格）

    /// <summary>
    /// 单格支撑标记，严格按 <c>G5Precompute</c> 附录 D 的口径在<b>给定图形</b>上算。
    ///
    /// <para>与 <c>G5Precompute.Compute</c> 的差别：这里直接在 canonical 目标上算，
    /// 不先做层初始化（不把顶部无晶体层清空）——G5-S 的要求是「拆之前」的图形。</para>
    /// </summary>
    private static G5SupportFlags ComputeSupportFlags(
        ShapeDocument shape,
        int layer,
        int part)
    {
        if (layer <= 0 || layer >= shape.LayerCount)
        {
            return default;
        }

        CellType type = shape[layer, part].Type;

        // 空与顶针不参与任何标记（附录 D 前提：块 ∈ {晶体, 普通}）。
        if (type is not (CellType.Crystal or CellType.Shape))
        {
            return default;
        }

        bool belowEmpty = IsHangingUpper(shape, layer, part) ||
                          BelowIsEmpty(shape, layer, part);

        if (!belowEmpty)
        {
            return default;
        }

        bool left = IsSolid(shape, layer, part - 1) &&
                    !BelowIsEmpty(shape, layer, part - 1);

        bool right = IsSolid(shape, layer, part + 1) &&
                     !BelowIsEmpty(shape, layer, part + 1);

        // 附录 D.4 ②：悬挂对的下方晶体，标记 1/2 一律 false。
        if (IsHangingLower(shape, layer, part))
        {
            left = false;
            right = false;
        }

        bool diagonalLeft = false;
        bool diagonalRight = false;

        // 标记 3/4 前提：块 = 普通，对角块 ∈ {晶体, 普通} 且对角块下方非空。
        if (type == CellType.Shape &&
            IsSolid(shape, layer, part + shape.PartCount / 2) &&
            !BelowIsEmpty(shape, layer, part + shape.PartCount / 2))
        {
            diagonalLeft =
                shape[layer, Wrap(part - 1, shape.PartCount)].Type == CellType.Shape &&
                BelowIsEmpty(shape, layer, part - 1) &&
                !left;

            diagonalRight =
                shape[layer, Wrap(part + 1, shape.PartCount)].Type == CellType.Shape &&
                BelowIsEmpty(shape, layer, part + 1) &&
                !right;
        }

        return new G5SupportFlags(left, right, diagonalLeft, diagonalRight);
    }

    /// <summary>附录 D.4：该格是否是「悬挂对」的上方晶体。</summary>
    private static bool IsHangingUpper(ShapeDocument shape, int layer, int part)
    {
        if (layer < 1)
        {
            return false;
        }

        if (shape[layer, part].Type != CellType.Crystal)
        {
            return false;
        }

        if (shape[layer - 1, part].Type != CellType.Crystal)
        {
            return false;
        }

        if (layer - 2 >= 0 && shape[layer - 2, part].Type != CellType.Empty)
        {
            return false;
        }

        foreach (int offset in new[] { -1, 1 })
        {
            int column = Wrap(part + offset, shape.PartCount);

            if (shape[layer, column].Type == CellType.Shape &&
                shape[layer - 1, column].Type == CellType.Pin)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>附录 D.4 ②：该格是否是某个悬挂对的「下方晶体」。</summary>
    private static bool IsHangingLower(ShapeDocument shape, int layer, int part)
    {
        int upper = layer + 1;

        if (upper >= shape.LayerCount)
        {
            return false;
        }

        if (shape[upper, part].Type != CellType.Crystal ||
            shape[layer, part].Type != CellType.Crystal)
        {
            return false;
        }

        if (upper - 2 >= 0 && shape[upper - 2, part].Type != CellType.Empty)
        {
            return false;
        }

        foreach (int offset in new[] { -1, 1 })
        {
            int column = Wrap(part + offset, shape.PartCount);

            if (shape[upper, column].Type == CellType.Shape &&
                shape[upper - 1, column].Type == CellType.Pin)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>邻块是否是「实体」（晶体或普通）。</summary>
    private static bool IsSolid(ShapeDocument shape, int layer, int part)
    {
        int column = Wrap(part, shape.PartCount);

        return shape[layer, column].Type is CellType.Crystal or CellType.Shape;
    }

    /// <summary>同象限下方是否为空（接地层下方视为「非空」，所以底层不会带标记）。</summary>
    private static bool BelowIsEmpty(ShapeDocument shape, int layer, int part)
    {
        if (layer <= 0)
        {
            return false;
        }

        return shape[layer - 1, Wrap(part, shape.PartCount)].Type == CellType.Empty;
    }

    private static int Wrap(int index, int parts)
    {
        int wrapped = index % parts;

        return wrapped < 0 ? wrapped + parts : wrapped;
    }

    #endregion
}

/// <summary>G5-S 的失败 / 成功阶段。</summary>
public enum G5SpecialStage
{
    /// <summary>拆 / 下移 / 填充 / 顶针 / 堆回全部走通，且与目标逐格一致。</summary>
    Ok,

    /// <summary>真实 <see cref="ShapePhysics.Pin"/> 失败。</summary>
    Pin,

    /// <summary>真实 <see cref="ShapePhysics.Stack"/> 失败，或 hybrid 料没有停回原层。</summary>
    Stack,

    /// <summary>堆回后与 canonical 目标逐格不一致。</summary>
    Compare,

    /// <summary>尺寸不是 5 层 × 4 象限。</summary>
    Unsupported
}

/// <summary>hybrid 里的一格（层, 象限）。</summary>
public readonly record struct G5SpecialCell(int Layer, int Part);

/// <summary>G5-S 的单条求解结果（含各阶段图形，失败报告用）。</summary>
public sealed class G5SpecialVerdict
{
    internal G5SpecialVerdict(
        bool supported,
        int rank,
        int rotation,
        int l4q2Hit,
        IReadOnlyList<int> l4q2Parts,
        G5SpecialStage stage,
        string note,
        string diff,
        ShapeDocument target,
        ShapeDocument remainder,
        ShapeDocument shifted,
        ShapeDocument filled,
        ShapeDocument? pinned,
        ShapeDocument? stacked,
        IReadOnlyList<G5SpecialCell> hybrid)
    {
        Supported = supported;
        Rank = rank;
        Rotation = rotation;
        L4Q2Hit = l4q2Hit;
        L4Q2Parts = l4q2Parts;
        Stage = stage;
        Note = note;
        Diff = diff;
        Target = target;
        Remainder = remainder;
        Shifted = shifted;
        Filled = filled;
        Pinned = pinned;
        Stacked = stacked;
        Hybrid = hybrid;
    }

    /// <summary>是否在 G5-S 的覆盖范围内（5 × 4）。</summary>
    public bool Supported { get; }

    /// <summary>rank（1 或 2）；不支持时 0。</summary>
    public int Rank { get; }

    /// <summary>输入 → canonical 的旋转量（0–3）。</summary>
    public int Rotation { get; }

    /// <summary>L4q2 命中第几条：−1 未命中，0 顶针，1–5 普通形状的五条。</summary>
    public int L4Q2Hit { get; }

    /// <summary>L4q2 规则要拆的象限（含 L4q2 自己）。</summary>
    public IReadOnlyList<int> L4Q2Parts { get; }

    /// <summary>阶段。</summary>
    public G5SpecialStage Stage { get; }

    /// <summary>阶段说明。</summary>
    public string Note { get; }

    /// <summary>与目标的差异（一致时为空串）。</summary>
    public string Diff { get; }

    /// <summary>canonical 目标 T。</summary>
    public ShapeDocument Target { get; }

    /// <summary>拆 hybrid 后（还没下移）。</summary>
    public ShapeDocument Remainder { get; }

    /// <summary>下移后（还没填充）。</summary>
    public ShapeDocument Shifted { get; }

    /// <summary>填充后（还没顶针）。</summary>
    public ShapeDocument Filled { get; }

    /// <summary>顶针后；顶针失败时为 null。</summary>
    public ShapeDocument? Pinned { get; }

    /// <summary>堆回后；顶针失败时为 null。</summary>
    public ShapeDocument? Stacked { get; }

    /// <summary>hybrid 的块（拆下来的格子）。</summary>
    public IReadOnlyList<G5SpecialCell> Hybrid { get; }

    /// <summary>是否可做（阶段 Ok）。</summary>
    public bool Solvable => Supported && Stage == G5SpecialStage.Ok;

    /// <summary>阶段的机器可读文本：<c>ok</c> / <c>pin</c> / <c>stack</c> / <c>compare</c> / <c>unsupported</c>。</summary>
    public string StageKey => Stage switch
    {
        G5SpecialStage.Ok => "ok",
        G5SpecialStage.Pin => "pin",
        G5SpecialStage.Stack => "stack",
        G5SpecialStage.Compare => "compare",
        _ => "unsupported"
    };

    /// <summary>不支持时的结果（尺寸不对）。</summary>
    internal static G5SpecialVerdict Unsupported(ShapeDocument input, string note)
    {
        ShapeDocument clone = input.Clone();

        return new G5SpecialVerdict(
            false,
            0,
            0,
            -1,
            Array.Empty<int>(),
            G5SpecialStage.Unsupported,
            note,
            string.Empty,
            clone,
            clone.Clone(),
            clone.Clone(),
            clone.Clone(),
            pinned: null,
            stacked: null,
            Array.Empty<G5SpecialCell>());
    }
}
