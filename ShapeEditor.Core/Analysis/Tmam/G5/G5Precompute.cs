using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>
/// 四类支撑标记（<b>严格按 docs/tmam-g5-experiment-plan.md 附录 D 实现</b>）。
///
/// <para>符号（四象限环 q0–q1–q2–q3–q0）：左 = q−1，右 = q+1，对角 = q+2，下方 = 同象限 z−1。</para>
///
/// <list type="bullet">
/// <item>计算范围：只算 <c>z = 1 .. H−1</c>；<c>z = 0</c> 接地，四个标记全 false。</item>
/// <item>标记 1/2 前提：块 ∈ {晶体, 普通} 且下方为空；
///   标记 1 = 前提 且左邻 ∈ {晶体, 普通} 且左邻下方非空（含顶针），标记 2 对称。</item>
/// <item>标记 3/4 前提：块 = 普通 且下方为空 且对角块 ∈ {晶体, 普通} 且对角块下方非空；
///   标记 3 = 前提 且左邻 = 普通 且左邻下方为空 且标记 1 = false，标记 4 对称。</item>
/// <item>悬挂晶体（附录 D.4）：<c>cell(z,q)=晶 且 cell(z−1,q)=晶 且（z−2 越界或为空）
///   且相邻列 r∈{q−1,q+1} 满足 <c>cell(z,r)=普通 且 cell(z−1,r)=顶针</c></c>；
///   此时上方晶体把下方晶体视为空后重算标记 1/2，下方晶体标记 1/2 一律 false。</item>
/// <item>顶针不参与任何标记。</item>
/// </list>
/// </summary>
public readonly struct G5SupportFlags
{
    public G5SupportFlags(bool left, bool right, bool diagonalLeft, bool diagonalRight)
    {
        Left = left;
        Right = right;
        DiagonalLeft = diagonalLeft;
        DiagonalRight = diagonalRight;
    }

    /// <summary>标记 1：左。</summary>
    public bool Left { get; }

    /// <summary>标记 2：右。</summary>
    public bool Right { get; }

    /// <summary>标记 3：对角左。</summary>
    public bool DiagonalLeft { get; }

    /// <summary>标记 4：对角右。</summary>
    public bool DiagonalRight { get; }

    /// <summary>是否带任意一个支撑标记（局部键里的 <c>supports</c> 位用的就是它）。</summary>
    public bool Any => Left || Right || DiagonalLeft || DiagonalRight;

    /// <summary>「左 / 右 / 对角左 / 对角右」四位的显示串。</summary>
    public string Text =>
        new string(new[]
        {
            Left ? '1' : '0',
            Right ? '1' : '0',
            DiagonalLeft ? '1' : '0',
            DiagonalRight ? '1' : '0'
        });

    /// <summary>按标记序号（0 = 左 … 3 = 对角右）取值。</summary>
    public bool this[int flag]
    {
        get
        {
            return flag switch
            {
                0 => Left,
                1 => Right,
                2 => DiagonalLeft,
                3 => DiagonalRight,
                _ => false
            };
        }
    }

    /// <summary>标记名。</summary>
    public static string FlagName(int flag)
    {
        return flag switch
        {
            0 => "left",
            1 => "right",
            2 => "diagLeft",
            3 => "diagRight",
            _ => "unknown"
        };
    }

    /// <summary>解析标记名（谓词参数 <c>flag</c> 用）。</summary>
    public static bool TryParseFlag(string? text, out int flag)
    {
        flag = -1;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        switch (text.Trim().ToLowerInvariant())
        {
            case "left":
            case "l":
            case "1":
                flag = 0;
                return true;

            case "right":
            case "r":
            case "2":
                flag = 1;
                return true;

            case "diagleft":
            case "diagonalleft":
            case "dl":
            case "3":
                flag = 2;
                return true;

            case "diagright":
            case "diagonalright":
            case "dr":
            case "4":
                flag = 3;
                return true;

            default:
                return false;
        }
    }
}

/// <summary>
/// G5 复用的现有判据（<b>只调用，不改语义</b>）。
///
/// <list type="bullet">
/// <item>可交换：<see cref="Swappable.Test(ShapeDocument)"/>（半边判据 / 算法 8，4q5l 已实测等价）；</item>
/// <item>AC 校验：可交换 + 非空；</item>
/// <item>拆块：把被拆的格子置空（不跑物理，拆块后的结论仍然交给可交换判据）。</item>
/// </list>
/// </summary>
public static class G5Judge
{
    /// <summary>图形是否全空。</summary>
    public static bool IsEmpty(ShapeDocument shape)
    {
        for (int layer = 0; layer < shape.LayerCount; layer++)
        {
            if (!shape.IsLayerEmpty(layer))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>最高非空层（0 起）；全空返回 −1。</summary>
    public static int HighestNonEmptyLayer(ShapeDocument shape)
    {
        for (int layer = shape.LayerCount - 1; layer >= 0; layer--)
        {
            if (!shape.IsLayerEmpty(layer))
            {
                return layer;
            }
        }

        return -1;
    }

    /// <summary>可交换判据：原图两半是否可交换（复用 <see cref="Swappable.Test(ShapeDocument)"/>）。</summary>
    public static bool IsSwappable(ShapeDocument shape)
    {
        if (shape.PartCount % 2 != 0 || shape.PartCount < 2)
        {
            return false;
        }

        return Swappable.Test(shape);
    }

    /// <summary>AC 类判据：非空且两半可交换。</summary>
    public static bool IsAc(ShapeDocument shape)
    {
        return !IsEmpty(shape) && IsSwappable(shape);
    }

    /// <summary>
    /// 结构相等：层数、象限数、每格的<b>类型</b>都相同（不看形状码 / 颜色）。
    /// TMAM 判定只看空 / 针 / 晶 / 普通四种格子。
    /// </summary>
    public static bool SameStructure(ShapeDocument left, ShapeDocument right)
    {
        if (left.LayerCount != right.LayerCount ||
            left.PartCount != right.PartCount)
        {
            return false;
        }

        for (int layer = 0; layer < left.LayerCount; layer++)
        {
            for (int part = 0; part < left.PartCount; part++)
            {
                if (left[layer, part].Type != right[layer, part].Type)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>把 <paramref name="stripped"/> 标为真的格子置空，返回新图（不改入参）。</summary>
    public static ShapeDocument ApplyStrip(ShapeDocument shape, bool[,] stripped)
    {
        ShapeDocument result = shape.Clone();

        int layers = Math.Min(shape.LayerCount, stripped.GetLength(0));
        int parts = Math.Min(shape.PartCount, stripped.GetLength(1));

        for (int layer = 0; layer < layers; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                if (stripped[layer, part])
                {
                    result[layer, part] = ShapeCell.Empty();
                }
            }
        }

        return result;
    }

    /// <summary>清掉第 <paramref name="layer"/> 层，返回新图（不改入参）。</summary>
    public static ShapeDocument ClearLayer(ShapeDocument shape, int layer)
    {
        ShapeDocument result = shape.Clone();

        if (layer < 0 || layer >= shape.LayerCount)
        {
            return result;
        }

        for (int part = 0; part < shape.PartCount; part++)
        {
            result[layer, part] = ShapeCell.Empty();
        }

        return result;
    }
}

/// <summary>
/// 一次求解内的预计算（方案 §1「预计算（一次，不随拆除更新）」）：
/// 层初始化（hybrid / swapOnly）+ 主水晶塔象限 + 支撑标记 + 顶层晶体掩码。
///
/// <para><b>支撑标记在 swapOnly 上算一次</b>（附录 D.5）：hybrid 层在 swapOnly 里已经清空，
/// 所以那些层的四个标记恒为 false —— 这是附录 D 的口径，不是漏算。</para>
///
/// <para><b>swappableLayer 是惰性求值</b>：它要反复跑可交换判据，只有在真的发生拆块
/// 或者失败记录需要这个数时才计算，R1 这种「一条都不拆」的运行完全不付这笔钱。</para>
/// </summary>
public sealed class G5Precompute
{
    private readonly ShapeDocument _shape;
    private readonly bool[] _hybridLayer;
    private readonly G5SupportFlags[,] _supports;
    private readonly ShapeDocument _initialSwapOnly;
    private readonly ulong _targetValue;
    private int? _swappableLayer;

    private G5Precompute(
        ShapeDocument shape,
        int topLayer,
        bool[] hybridLayer,
        int hybridBottom,
        int hybridTop,
        int swapOnlyTop,
        int? topCrystalPart,
        int? mainCrystalTowerPart,
        int? mainPart,
        G5SupportFlags[,] supports,
        G5Hybrid hybrid,
        ShapeDocument initialSwapOnly)
    {
        _shape = shape;
        _hybridLayer = hybridLayer;
        _supports = supports;
        _initialSwapOnly = initialSwapOnly;
        Hybrid = hybrid;
        TopLayer = topLayer;
        HybridBottom = hybridBottom;
        HybridTop = hybridTop;
        SwapOnlyTop = swapOnlyTop;
        TopCrystalPart = topCrystalPart;
        MainCrystalTowerPart = mainCrystalTowerPart;
        MainPart = mainPart;
        TopCrystalMask = BuildTopCrystalMask(shape, topLayer);
        _targetValue = ShapeBridge.ToValue(
            shape,
            new ShapeConfig(shape.LayerCount, shape.PartCount));
    }

    /// <summary>原图（只读使用，求值器不会改它）。</summary>
    public ShapeDocument Shape => _shape;

    /// <summary>原图的 2bit 编码（只需一次编码，供 AC 快速路径扣 hybrid）。</summary>
    public ulong TargetValue => _targetValue;

    /// <summary>
    /// swapOnly 的 2bit 编码：原图扣掉当前 hybrid 的格子。
    /// 供 AC 快速路径使用，不克隆 ShapeDocument。
    /// </summary>
    public ulong SwapOnlyValue()
    {
        ulong value = _targetValue;
        int parts = _shape.PartCount;

        for (int layer = 0; layer < _shape.LayerCount; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                if (!Hybrid.Contains(layer, part))
                {
                    continue;
                }

                value &= ~(3UL << ((layer * parts + part) * 2));
            }
        }

        return value;
    }

    /// <summary>最高非空层（0 起）；全空 −1。</summary>
    public int TopLayer { get; }

    /// <summary>图形是否全空。</summary>
    public bool IsEmpty => TopLayer < 0;

    /// <summary>swapOnly 是否为空（没有可拆的层）。</summary>
    public bool HasSwapOnly => SwapOnlyTop >= 0;

    /// <summary>hybrid 区间下限（0 起）；没有 hybrid 时 −1。</summary>
    public int HybridBottom { get; }

    /// <summary>hybrid 区间上限（0 起）；没有 hybrid 时 −1。</summary>
    public int HybridTop { get; }

    /// <summary>swapOnly（去掉 hybrid）的最高非空层；全空 −1。</summary>
    public int SwapOnlyTop { get; }

    /// <summary>swapOnly 高度（层数，含中间空层，与旧框架口径一致）。</summary>
    public int SwapOnlyHeight => SwapOnlyTop + 1;

    /// <summary>顶晶象限（最高含晶体层里第一个晶体）；没有晶体 null。</summary>
    public int? TopCrystalPart { get; }

    /// <summary>主水晶塔象限 = 顶晶的对角象限；没有晶体 null。</summary>
    public int? MainCrystalTowerPart { get; }

    /// <summary>主象限 = 主水晶塔象限的对角（也就是顶晶象限）；没有晶体 null。</summary>
    public int? MainPart { get; }

    /// <summary>顶层晶体掩码（4 位；只有顶层参与）——局部键的 <c>topCrystal</c> 用。</summary>
    public IReadOnlyList<bool> TopCrystalMask { get; }

    /// <summary>某层是否属于 hybrid。</summary>
    public bool IsHybridLayer(int layer)
    {
        return layer >= 0 && layer < _hybridLayer.Length && _hybridLayer[layer];
    }

    /// <summary>有没有 hybrid（顶部有可拆的无晶体层）。</summary>
    public bool HasHybrid => HybridTop >= 0;

    /// <summary>支撑标记（越界返回空标记）。</summary>
    public G5SupportFlags Support(int layer, int part)
    {
        if (layer < 0 || layer >= _supports.GetLength(0) ||
            part < 0 || part >= _supports.GetLength(1))
        {
            return default;
        }

        return _supports[layer, part];
    }

    /// <summary>
    /// hybrid：<b>会增长的块集合</b>。初始化 = 顶部连续、不含晶体的非空层；
    /// I2 每层 strip 掉的块并入；deny 把多拆的块移出。
    ///
    /// <para><c>stack = hybrid − deny</c>，而 deny 直接从集合里移出，
    /// 所以<b>当前 <see cref="Hybrid"/> 就是 stack</b>；
    /// <c>swapOnly = 目标 − stack</c>。</para>
    /// </summary>
    public G5Hybrid Hybrid { get; }

    /// <summary>stack = hybrid − deny（当前 hybrid 即 stack）。</summary>
    public G5Hybrid Stack => Hybrid;

    /// <summary>swapOnly = 目标图形 − stack（按<b>当前</b> hybrid 实时算）。</summary>
    public ShapeDocument SwapOnlyShape()
    {
        return BuildSwapOnly();
    }

    /// <summary>按当前 hybrid 清空后得到 swapOnly（= 原图 − stack）。</summary>
    public ShapeDocument BuildSwapOnly()
    {
        if (Hybrid.IsEmpty)
        {
            return _shape.Clone();
        }

        ShapeDocument result = _shape.Clone();

        foreach ((int layer, int part) in Hybrid.Cells())
        {
            result[layer, part] = ShapeCell.Empty();
        }

        return result;
    }

    /// <summary>当前 hybrid 的块数（日志用）。</summary>
    public int HybridCellCount => Hybrid.Count;

    /// <summary>初始 swapOnly（层初始化后、未拆之前），swappableLayer 在它上面算。</summary>
    public ShapeDocument InitialSwapOnlyShape()
    {
        return _initialSwapOnly.Clone();
    }

    /// <summary>
    /// swapOnly 的最高「半边稳定层数」：从顶部逐层去掉，直到 swapOnly 变成 AC 类，
    /// 返回此时保留的层数（与旧框架 <c>GetHighestSwappableLayer</c> 同口径）。
    /// </summary>
    public int SwappableLayer => _swappableLayer ??= ComputeSwappableLayer();

    /// <summary>调试文本（run.log / summary.md 用）。</summary>
    public string Describe()
    {
        string hybrid = HasHybrid
            ? $"初值 L{HybridBottom}–L{HybridTop}（{HybridTop - HybridBottom + 1} 层），" +
              $"当前 {Hybrid.Count} 格"
            : $"无（顶层含晶体或全空），当前 {Hybrid.Count} 格";

        string crystal = TopCrystalPart is null
            ? "无晶体"
            : $"顶晶 q{TopCrystalPart}，主水晶塔 q{MainCrystalTowerPart}，主象限 q{MainPart}";

        return $"顶 L{TopLayer}；hybrid {hybrid}；swapOnly 高 {SwapOnlyHeight}；{crystal}";
    }

    /// <summary>一次算完所有预计算。</summary>
    public static G5Precompute Compute(ShapeDocument shape)
    {
        int layers = shape.LayerCount;
        int parts = shape.PartCount;
        int topLayer = G5Judge.HighestNonEmptyLayer(shape);

        var hybrid = new bool[layers];

        int hybridTop = -1;
        int hybridBottom = -1;

        for (int layer = topLayer; layer >= 0; layer--)
        {
            if (shape.IsLayerEmpty(layer))
            {
                break;
            }

            if (LayerHasCrystal(shape, layer))
            {
                break;
            }

            hybrid[layer] = true;

            if (hybridTop < 0)
            {
                hybridTop = layer;
            }

            hybridBottom = layer;
        }

        int swapOnlyTop = -1;

        for (int layer = 0; layer < layers; layer++)
        {
            if (!hybrid[layer] && !shape.IsLayerEmpty(layer))
            {
                swapOnlyTop = layer;
            }
        }

        int? topCrystalPart = FindTopCrystalPart(shape);

        int? mainCrystalTowerPart = topCrystalPart is null
            ? null
            : (topCrystalPart.Value + parts / 2) % parts;

        int? mainPart = topCrystalPart;

        // 支撑标记：在 swapOnly（层初始化之后）上一次算好，拆除过程中不更新（附录 D.5）。
        ShapeDocument swapOnly = ClearHybrid(shape, hybrid, hybridBottom, hybridTop);

        G5SupportFlags[,] supports = ComputeSupports(swapOnly);

        // hybrid：会增长的块集合；初值 = 顶部连续、不含晶体的非空层（整层的块并入）。
        var hybridCells = new G5Hybrid(layers, parts);

        for (int layer = hybridBottom; layer <= hybridTop; layer++)
        {
            if (layer >= 0)
            {
                hybridCells.AddLayer(shape, layer);
            }
        }

        return new G5Precompute(
            shape,
            topLayer,
            hybrid,
            hybridBottom,
            hybridTop,
            swapOnlyTop,
            topCrystalPart,
            mainCrystalTowerPart,
            mainPart,
            supports,
            hybridCells,
            swapOnly);
    }

    /// <summary>某层是否含晶体。</summary>
    public static bool LayerHasCrystal(ShapeDocument shape, int layer)
    {
        for (int part = 0; part < shape.PartCount; part++)
        {
            if (shape[layer, part].Type == CellType.Crystal)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>把 hybrid 层清空，得到 swapOnly。</summary>
    private static ShapeDocument ClearHybrid(
        ShapeDocument shape,
        bool[] hybrid,
        int hybridBottom,
        int hybridTop)
    {
        if (hybridTop < 0)
        {
            return shape;
        }

        ShapeDocument result = shape.Clone();

        for (int layer = hybridBottom; layer <= hybridTop; layer++)
        {
            if (!hybrid[layer])
            {
                continue;
            }

            for (int part = 0; part < result.PartCount; part++)
            {
                result[layer, part] = ShapeCell.Empty();
            }
        }

        return result;
    }

    #region 支撑标记（附录 D）

    /// <summary>
    /// 附录 D：在给定图形上把四个支撑标记一次算完。
    /// </summary>
    private static G5SupportFlags[,] ComputeSupports(ShapeDocument shape)
    {
        int layers = shape.LayerCount;
        int parts = shape.PartCount;

        var supports = new G5SupportFlags[layers, parts];

        // 附录 D.4：先识别悬挂晶体的「上方晶体 / 下方晶体」位置。
        bool[,] hangingUpper = FindHangingCrystals(shape);

        for (int layer = 1; layer < layers; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                CellType type = shape[layer, part].Type;

                // 空与顶针不参与任何标记（附录 D 前提：块 ∈ {晶体, 普通}）。
                if (type is not (CellType.Crystal or CellType.Shape))
                {
                    continue;
                }

                bool belowEmpty = hangingUpper[layer, part] || BelowIsEmpty(shape, layer, part);

                if (!belowEmpty)
                {
                    continue;
                }

                bool leftIsSolid = IsSolid(shape, layer, part - 1);
                bool rightIsSolid = IsSolid(shape, layer, part + 1);

                // 标记 1/2（左 / 右）：邻块 ∈ {晶体, 普通} 且邻块下方非空（含顶针）。
                bool left = leftIsSolid && !BelowIsEmpty(shape, layer, part - 1);

                bool right = rightIsSolid && !BelowIsEmpty(shape, layer, part + 1);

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
                    IsSolid(shape, layer, part + parts / 2) &&
                    !BelowIsEmpty(shape, layer, part + parts / 2))
                {
                    diagonalLeft =
                        shape[layer, Wrap(part - 1, parts)].Type == CellType.Shape &&
                        BelowIsEmpty(shape, layer, part - 1) &&
                        !left;

                    diagonalRight =
                        shape[layer, Wrap(part + 1, parts)].Type == CellType.Shape &&
                        BelowIsEmpty(shape, layer, part + 1) &&
                        !right;
                }

                supports[layer, part] = new G5SupportFlags(
                    left,
                    right,
                    diagonalLeft,
                    diagonalRight);
            }
        }

        return supports;
    }

    /// <summary>
    /// 附录 D.4：识别悬挂晶体结构，返回「上方晶体」的位置矩阵。
    ///
    /// <code>
    /// cell(z,q)=晶体 且 cell(z−1,q)=晶体
    /// 且（z−2 &lt; 0 或 cell(z−2,q) 为空）
    /// 且存在相邻列 r ∈ {q−1, q+1} 满足 cell(z,r)=普通 且 cell(z−1,r)=顶针
    /// </code>
    /// </summary>
    private static bool[,] FindHangingCrystals(ShapeDocument shape)
    {
        int layers = shape.LayerCount;
        int parts = shape.PartCount;

        var hangingUpper = new bool[layers, parts];

        for (int layer = 1; layer < layers; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                if (shape[layer, part].Type != CellType.Crystal)
                {
                    continue;
                }

                if (shape[layer - 1, part].Type != CellType.Crystal)
                {
                    continue;
                }

                if (layer - 2 >= 0 && shape[layer - 2, part].Type != CellType.Empty)
                {
                    continue;
                }

                bool neighbour = false;

                foreach (int offset in new[] { -1, 1 })
                {
                    int column = Wrap(part + offset, parts);

                    if (shape[layer, column].Type == CellType.Shape &&
                        shape[layer - 1, column].Type == CellType.Pin)
                    {
                        neighbour = true;
                    }
                }

                if (neighbour)
                {
                    hangingUpper[layer, part] = true;
                }
            }
        }

        return hangingUpper;
    }

    /// <summary>附录 D.4 ②：该格是否是某个悬挂对的「下方晶体」。</summary>
    private static bool IsHangingLower(ShapeDocument shape, int layer, int part)
    {
        // (layer+1, part) 是上方晶体 ⇒ (layer, part) 是下方晶体。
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

        for (int offset = -1; offset <= 1; offset += 2)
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

    private int ComputeSwappableLayer()
    {
        // swappableLayer 是「一次算好」的指标：用层初始化后的初始 swapOnly，
        // 不受后续拆块 / deny 影响。
        ShapeDocument current = _initialSwapOnly.Clone();

        int high = G5Judge.HighestNonEmptyLayer(current) + 1;

        while (high > 0)
        {
            if (!G5Judge.IsEmpty(current) && G5Judge.IsSwappable(current))
            {
                return high;
            }

            current = G5Judge.ClearLayer(current, high - 1);

            high--;
        }

        return 0;
    }

    private static int? FindTopCrystalPart(ShapeDocument shape)
    {
        for (int layer = shape.LayerCount - 1; layer >= 0; layer--)
        {
            for (int part = 0; part < shape.PartCount; part++)
            {
                if (shape[layer, part].Type == CellType.Crystal)
                {
                    return part;
                }
            }
        }

        return null;
    }

    private static bool[] BuildTopCrystalMask(ShapeDocument shape, int topLayer)
    {
        var mask = new bool[shape.PartCount];

        if (topLayer < 0)
        {
            return mask;
        }

        for (int part = 0; part < shape.PartCount; part++)
        {
            mask[part] = shape[topLayer, part].Type == CellType.Crystal;
        }

        return mask;
    }
}
