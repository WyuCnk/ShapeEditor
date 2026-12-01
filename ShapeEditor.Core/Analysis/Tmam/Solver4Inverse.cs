using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;

namespace ShapeEditor.Core.Analysis.Tmam;

/// <summary>
/// Solver4 的两个逆像发生器（理论 II §4）。
///
/// <para><b>来源</b>：参考实现
/// <c>synthesis/inverse.py::pin_predecessors</c> 与
/// <c>synthesis/prefix_closure.py::stack_predecessors</c>，
/// 以及 <c>synthesis/pin_constraints.py</c> / <c>pin_prefix.py</c> 的前缀上界。
/// 逐函数对齐原意；凡是参考实现没有给出定义、必须推断的地方，
/// 都在对应成员的注释里标注「推断」。</para>
///
/// <para><b>形状表示</b>：参考实现的 <c>Shape</c> 会省略顶部连续空层，
/// 而我们的 <see cref="ShapeDocument"/> 是固定层数的文档。本类一律产出
/// <c>LayerCount = height</c> 的文档（顶部空层显式保留），因为
/// <see cref="ShapePhysics.Pin"/> 用文档自身层数决定「被丢弃的顶层」
/// （对应参考实现的 <c>rules.height - 1</c>）。因此两边都必须在同一层数下比较，
/// 逐格比较与参考实现的规范化折叠等价。</para>
/// </summary>
internal static partial class Solver4Inverse
{
    private const char PlainShapeCode = 'C';

    private const char PlainColorCode = 'u';

    /// <summary>四象限的列判定缓存：键 = 五格材料码（空/普通/针/晶体 = 0/1/2/3）。</summary>
    private static readonly bool[] AdmissibleCache = BuildAdmissibleCache();

    #region 共用工具

    /// <summary>参考实现 <c>rules.cells</c>：只取非空格。</summary>
    internal static Dictionary<(int Layer, int Part), ShapeCell> Cells(ShapeDocument shape)
    {
        var cells = new Dictionary<(int Layer, int Part), ShapeCell>();

        for (int layer = 0; layer < shape.LayerCount; layer++)
        {
            for (int part = 0; part < shape.PartCount; part++)
            {
                if (shape[layer, part].Type != CellType.Empty)
                {
                    cells[(layer, part)] = shape[layer, part];
                }
            }
        }

        return cells;
    }

    /// <summary>
    /// 参考实现 <c>rules.fold</c>：丢弃 <c>z ≥ height</c> 的格；
    /// 没有任何格时返回 null。产出固定 <paramref name="height"/> 层的文档。
    /// </summary>
    internal static ShapeDocument? Fold(
        Dictionary<(int Layer, int Part), ShapeCell> cells,
        int height,
        int parts)
    {
        ShapeDocument? result = null;

        foreach (((int layer, int part), ShapeCell cell) in cells)
        {
            if (layer >= height)
            {
                continue;
            }

            result ??= new ShapeDocument(height, parts);

            // 隔离：不让多个文档共享同一个可变的 ShapeCell 实例。
            result[layer, part] = cell.Clone();
        }

        return result;
    }

    /// <summary>参考实现 <c>rules.column_tops</c>：每列最高格，空列 −1。</summary>
    internal static int[] ColumnTops(
        Dictionary<(int Layer, int Part), ShapeCell> cells,
        int parts)
    {
        var tops = new int[parts];
        Array.Fill(tops, -1);

        foreach (((int layer, int part), _) in cells)
        {
            tops[part] = Math.Max(tops[part], layer);
        }

        return tops;
    }

    private static bool SameCell(ShapeCell left, ShapeCell right)
    {
        return left.Type == right.Type &&
               left.ShapeCode == right.ShapeCode &&
               left.ColorCode == right.ColorCode;
    }

    private static int Material(ShapeCell cell)
    {
        return cell.Type switch
        {
            CellType.Empty => 0,
            CellType.Pin => 2,
            CellType.Crystal => 3,
            _ => 1
        };
    }

    private static ShapeCell EmptyCell() => ShapeCell.Empty();

    private static ShapeCell PlainCell() => ShapeCell.Shape(PlainShapeCode, PlainColorCode);

    private static ShapeCell PinCell() => ShapeCell.Pin();

    private static ShapeCell CrystalCell() => ShapeCell.Crystal('r');

    #endregion

    #region 列判定（CornerBuilder.admissible / column_rules.column_admissible）

    /// <summary>
    /// <c>CornerBuilder.admissible</c>：列内必要条件的判定。
    /// 长度 ≤ 5 时等价于 <c>column_admissible</c>（空/普通/针/晶体 = 0/1/2/3，
    /// 不足五格用空补齐）；更长时走参考实现的另一条扫描（前缀针、晶体间隙等）。
    /// </summary>
    internal static bool Admissible(IReadOnlyList<ShapeCell> column)
    {
        if (column.Count <= 5)
        {
            int key = 0;

            for (int index = 0; index < 5; index++)
            {
                int material = index < column.Count ? Material(column[index]) : 0;
                key |= material << (2 * index);
            }

            return AdmissibleCache[key];
        }

        // 参考实现 len(cells) > 5 的分支：逐格扫描。
        bool prefix = true;
        bool outsidePin = false;
        ShapeCell? below = null;
        int lower = -1;
        int ordinary = 0;
        bool gap = false;

        for (int z = 0; z < column.Count; z++)
        {
            ShapeCell cell = column[z];

            if (cell.Type == CellType.Pin)
            {
                if (z > 0 && column[z - 1].Type == CellType.Empty)
                {
                    return false;
                }

                outsidePin |= !prefix;
            }
            else
            {
                prefix = false;
            }

            if (cell.Type == CellType.Crystal)
            {
                if (outsidePin)
                {
                    return false;
                }

                if (z > 0 &&
                    column[z - 1].Type == CellType.Empty &&
                    (below is null ||
                     below.Type is CellType.Empty or CellType.Pin or CellType.Crystal))
                {
                    return false;
                }

                if (lower >= 0 && gap && (ordinary < 2 || column[lower + 1].Type == CellType.Empty))
                {
                    return false;
                }

                lower = z;
                ordinary = 0;
                gap = false;
            }
            else if (cell.Type == CellType.Empty)
            {
                gap = true;
            }
            else if (cell.Type != CellType.Pin)
            {
                ordinary++;
            }

            if (cell.Type != CellType.Empty)
            {
                below = cell;
            }
        }

        return true;
    }

    private static bool[] BuildAdmissibleCache()
    {
        var cache = new bool[1 << 10];

        for (int key = 0; key < cache.Length; key++)
        {
            cache[key] = ColumnAdmissible(
                (key >> 0) & 3,
                (key >> 2) & 3,
                (key >> 4) & 3,
                (key >> 6) & 3,
                (key >> 8) & 3);
        }

        return cache;
    }

    /// <summary>
    /// <c>column_rules._check_column_flags</c>：五格材料码的逐项判定。
    /// 与 <see cref="ShapeSignature.IsLegalColumn"/> 同一组条件的位级写法
    /// （两者等价性由单元测试穷举 4^5 个人工确认）。
    /// </summary>
    private static bool ColumnAdmissible(int z0, int z1, int z2, int z3, int z4)
    {
        bool empty0 = z0 == 0;
        bool empty1 = z1 == 0;
        bool empty2 = z2 == 0;
        bool empty3 = z3 == 0;

        bool pin0 = z0 == 2;
        bool pin1 = z1 == 2;
        bool pin2 = z2 == 2;
        bool pin3 = z3 == 2;
        bool pin4 = z4 == 2;

        bool crystal0 = z0 == 3;
        bool crystal1 = z1 == 3;
        bool crystal2 = z2 == 3;
        bool crystal3 = z3 == 3;
        bool crystal4 = z4 == 3;

        bool ordinary0 = z0 == 1;
        bool ordinary1 = z1 == 1;
        bool ordinary2 = z2 == 1;
        bool ordinary3 = z3 == 1;

        bool unsupportedPin =
            (empty0 && pin1) || (empty1 && pin2) || (empty2 && pin3) || (empty3 && pin4);

        bool pinOutsidePrefix =
            (pin1 && !pin0 && (crystal2 || crystal3 || crystal4)) ||
            (pin2 && !(pin0 && pin1) && (crystal3 || crystal4)) ||
            (pin3 && !(pin0 && pin1 && pin2) && crystal4);

        bool nearest1 = ordinary1 || (empty1 && ordinary0);
        bool nearest2 = ordinary2 || (empty2 && nearest1);

        bool unsupportedCrystal =
            (crystal1 && empty0) ||
            (crystal2 && empty1 && !ordinary0) ||
            (crystal3 && empty2 && !nearest1) ||
            (crystal4 && empty3 && !nearest2);

        bool gap =
            (empty1 && crystal0 && (crystal2 || crystal3 || crystal4)) ||
            (empty2 && (crystal0 || crystal1) && (crystal3 || crystal4)) ||
            (empty3 && (crystal0 || crystal1 || crystal2) && crystal4);

        bool supportedGap =
            crystal0 && crystal4 && ordinary1 &&
            ((empty2 && ordinary3) || (ordinary2 && empty3));

        return !(unsupportedPin ||
                 pinOutsidePrefix ||
                 unsupportedCrystal ||
                 (gap && !supportedGap));
    }

    #endregion

    #region pin_constraints（四象限五层的顶针前缀上界）

    /// <summary>
    /// <c>pin_prefix_limits</c>：按原层位编码材料（空/普通/针/晶体 = 0/1/2/3），
    /// 求四象限五层目标各列的顶针前缀上界。不足五层的列用空层补齐。
    /// </summary>
    internal static int[] PinPrefixLimits(ShapeDocument target)
    {
        int parts = target.PartCount;
        var limits = new int[parts];
        var column = new int[5];

        for (int part = 0; part < parts; part++)
        {
            for (int layer = 0; layer < 5; layer++)
            {
                column[layer] = layer < target.LayerCount
                    ? Material(target[layer, part])
                    : 0;
            }

            limits[part] = PinPrefixLimit(
                column[0],
                column[1],
                column[2],
                column[3],
                column[4]);
        }

        return limits;
    }

    /// <summary><c>pin_base_possible</c>：所有列都有可行的顶针前缀。</summary>
    internal static bool PinBasePossible(ShapeDocument target)
    {
        return PinPrefixLimits(target).Min() >= 0;
    }

    /// <summary><c>pin_prefix.two_empty</c>：两处「双空列位」之一成立。</summary>
    private static bool TwoEmpty(int a, int b, int c, int d)
    {
        bool ea = a == 0;
        bool eb = b == 0;
        bool ec = c == 0;
        bool ed = d == 0;

        return (ea && eb) || (ec && ed) || ((ea || eb) && (ec || ed));
    }

    /// <summary><c>pin_prefix.pin_prefix_limit</c>：最多保留格数，−1 表示排除。</summary>
    private static int PinPrefixLimit(int ground, int z1, int z2, int z3, int z4)
    {
        return PinPrefixLimitCore(
            ground == 3,
            ground == 2,
            z1 == 3,
            z2 == 3,
            z3 == 3 || z4 == 3,
            z1 == 0,
            TwoEmpty(ground, z1, z2, z3));
    }

    private static int PinPrefixLimitCore(
        bool baseCrystal,
        bool basePin,
        bool crystal1,
        bool crystal2,
        bool highCrystal,
        bool empty1,
        bool room)
    {
        if (baseCrystal || (crystal2 && empty1))
        {
            return -1;
        }

        if (basePin)
        {
            return 5;
        }

        if (crystal1 || crystal2 || (highCrystal && !room))
        {
            return -1;
        }

        return 3;
    }

    #endregion

    #region stack_predecessors（保晶前缀闭包）

    /// <summary>
    /// <c>prefix_closure.stack_predecessors</c>：列举能在稳定下料上
    /// 逐层追加到目标的保晶前缀。
    ///
    /// <para>
    /// 与旧实现的本质区别：这里不再「剥顶部 1–2 层」，而是
    /// <list type="number">
    /// <item>取每列的<b>非空格前缀</b>（按层号排序，保留晶体与全部层号）；</item>
    /// <item>用 <see cref="CloseStackPrefix"/> 把「每层缺少下挡的新增块」纳入前缀
    /// （n = 4），或用 <see cref="UnanchoredAdditions"/> 求不动点（n ≠ 4）；</item>
    /// <item>对每列前缀长度做笛卡尔积，逐个用 K 类与「无锚追加为空」过滤。</item>
    /// </list>
    /// </para>
    ///
    /// <para>
    /// <paramref name="grounded"/> = true 时 K 类只认地面种子（五层路径用，
    /// 参考实现 <c>_tail</c> 的 <c>in_support_class(..., grounded=True)</c>）。
    /// </para>
    /// </summary>
    internal static IEnumerable<ShapeDocument> StackPredecessors(
        ShapeDocument target,
        int height,
        bool grounded = false,
        int[]? limits = null)
    {
        int parts = target.PartCount;
        Dictionary<(int Layer, int Part), ShapeCell> desired = Cells(target);

        // columns[q] = 该列非空格，按层号升序（参考实现 sorted((z, cell) ...)）。
        var columns = new List<(int Layer, ShapeCell Cell)>[parts];

        for (int q = 0; q < parts; q++)
        {
            columns[q] = new List<(int, ShapeCell)>();
        }

        foreach (((int layer, int part), ShapeCell cell) in desired)
        {
            columns[part].Add((layer, cell));
        }

        for (int q = 0; q < parts; q++)
        {
            columns[q].Sort(static (left, right) => left.Layer.CompareTo(right.Layer));
        }

        // heights[q] = 该列最高晶体层 + 1（没有晶体为 0）。
        var heights = new int[parts];

        for (int q = 0; q < parts; q++)
        {
            foreach ((int layer, ShapeCell cell) in columns[q])
            {
                if (cell.Type == CellType.Crystal)
                {
                    heights[q] = Math.Max(heights[q], layer + 1);
                }
            }
        }

        if (parts == 4)
        {
            // n = 4：从上到下纳入每层缺少下挡的新增块（参考实现 close_stack_prefix）。
            CloseStackPrefix(desired, heights, target.LayerCount);
        }
        else
        {
            // n ≠ 4：反复求「无锚追加」的不动点。
            while (true)
            {
                var minimum = new Dictionary<(int Layer, int Part), ShapeCell>();

                foreach (((int layer, int part), ShapeCell cell) in desired)
                {
                    if (layer < heights[part])
                    {
                        minimum[(layer, part)] = cell;
                    }
                }

                HashSet<(int Layer, int Part)> forced =
                    UnanchoredAdditions(desired, minimum, parts, height);

                if (forced.Count == 0)
                {
                    break;
                }

                foreach ((int layer, int part) in forced)
                {
                    heights[part] = Math.Max(heights[part], layer + 1);
                }
            }
        }

        // counts_min[q] = 该列 z < heights[q] 的非空格数。
        var countsMin = new int[parts];
        var countsMax = new int[parts];

        for (int q = 0; q < parts; q++)
        {
            foreach ((int layer, _) in columns[q])
            {
                if (layer < heights[q])
                {
                    countsMin[q]++;
                }
            }

            int limit = limits is null ? height : Math.Min(height, limits[q]);

            countsMax[q] = Math.Min(columns[q].Count, limit);
        }

        if (Enumerable.Range(0, parts).Any(q => countsMin[q] > countsMax[q]))
        {
            yield break;
        }

        foreach (int[] counts in CountVectors(countsMin, countsMax))
        {
            var original = new Dictionary<(int Layer, int Part), ShapeCell>();

            for (int q = 0; q < parts; q++)
            {
                for (int index = 0; index < counts[q]; index++)
                {
                    (int layer, ShapeCell cell) = columns[q][index];
                    original[(layer, q)] = cell;
                }
            }

            ShapeDocument? source = Fold(original, height, parts);

            if (source is null)
            {
                continue;
            }

            if (!Solver4.InSupportClass(source, grounded))
            {
                continue;
            }

            if (UnanchoredAdditions(desired, original, parts, height).Count != 0)
            {
                continue;
            }

            yield return source;
        }
    }

    /// <summary>
    /// <c>prefix_closure._row_states</c>：把一层的「新增块」编码成
    /// 0（无新增）/1、2（普通格，无/有直接下挡）/3、4（针，无/有直接下挡）。
    /// </summary>
    private static int[] RowStates(
        Dictionary<(int Layer, int Part), ShapeCell> desired,
        int layer,
        Dictionary<int, ShapeCell> added,
        int parts)
    {
        var states = new int[parts];

        foreach ((int part, ShapeCell cell) in added)
        {
            bool supported = layer == 0 || desired.ContainsKey((layer - 1, part));
            states[part] = (cell.Type == CellType.Pin ? 3 : 1) + (supported ? 1 : 0);
        }

        return states;
    }

    /// <summary>
    /// <c>prefix_closure.close_stack_prefix</c>：四象限保晶前缀从上至下
    /// 纳入每层「缺少下挡的新增块」。
    /// </summary>
    private static void CloseStackPrefix(
        Dictionary<(int Layer, int Part), ShapeCell> desired,
        int[] heights,
        int layers)
    {
        for (int layer = layers - 1; layer >= 0; layer--)
        {
            var added = new Dictionary<int, ShapeCell>();

            for (int part = 0; part < heights.Length; part++)
            {
                if (layer >= heights[part] &&
                    desired.TryGetValue((layer, part), out ShapeCell? cell))
                {
                    added[part] = cell;
                }
            }

            if (added.Count == 0)
            {
                continue;
            }

            int[] row = RowStates(desired, layer, added, heights.Length);

            foreach (int part in added.Keys)
            {
                heights[part] = AdvanceStackHeight(
                    heights[part],
                    layer + 1,
                    row[part],
                    row[(part + heights.Length - 1) % heights.Length],
                    row[(part + 1) % heights.Length],
                    row[(part + 2) % heights.Length]);
            }
        }
    }

    /// <summary>
    /// <c>prefix_closure.unanchored_additions</c>：找出<b>没有直接下挡</b>的新增块；
    /// 这些块的每一格都必须预置在下料里（否则会掉下来）。
    /// </summary>
    private static HashSet<(int Layer, int Part)> UnanchoredAdditions(
        Dictionary<(int Layer, int Part), ShapeCell> desired,
        Dictionary<(int Layer, int Part), ShapeCell> lower,
        int parts,
        int height,
        bool optionalTop = false)
    {
        var delta = new Dictionary<(int Layer, int Part), ShapeCell>();

        foreach (((int layer, int part), ShapeCell cell) in desired)
        {
            if (lower.ContainsKey((layer, part)))
            {
                continue;
            }

            if (optionalTop && layer == height - 1 && cell.Type != CellType.Crystal)
            {
                continue;
            }

            delta[(layer, part)] = cell;
        }

        if (parts == 4 && delta.Values.All(cell => cell.Type != CellType.Crystal))
        {
            // n = 4：逐层用行状态判定（参考实现的第一条分支）。
            var rows = new Dictionary<int, Dictionary<int, ShapeCell>>();

            foreach (((int layer, int part), ShapeCell cell) in delta)
            {
                if (!rows.TryGetValue(layer, out Dictionary<int, ShapeCell>? row))
                {
                    row = new Dictionary<int, ShapeCell>();
                    rows[layer] = row;
                }

                row[part] = cell;
            }

            var forced = new HashSet<(int Layer, int Part)>();

            foreach ((int layer, Dictionary<int, ShapeCell> added) in rows)
            {
                int[] row = RowStates(desired, layer, added, parts);

                foreach (int part in added.Keys)
                {
                    if (AdditionNeedsLower(
                            row[part],
                            row[(part + parts - 1) % parts],
                            row[(part + 1) % parts],
                            row[(part + 2) % parts]))
                    {
                        forced.Add((layer, part));
                    }
                }
            }

            return forced;
        }

        // n ≠ 4：按粘连块整体判定。
        var result = new HashSet<(int Layer, int Part)>();

        foreach (List<(int Layer, int Part)> block in HorizontalGroups(delta, parts))
        {
            bool supported = block.Any(position =>
                position.Layer == 0 ||
                desired.ContainsKey((position.Layer - 1, position.Part)));

            if (!supported)
            {
                result.UnionWith(block);
            }
        }

        return result;
    }

    /// <summary>
    /// 参考实现 <c>rules.groups</c>（<c>fused = false</c>）：
    /// 同层左右粘连成组，针不参与粘连，晶体额外允许竖向融合。
    /// </summary>
    private static List<List<(int Layer, int Part)>> HorizontalGroups(
        Dictionary<(int Layer, int Part), ShapeCell> cells,
        int parts)
    {
        var pending = new HashSet<(int Layer, int Part)>(cells.Keys);
        var result = new List<List<(int, int)>>();

        foreach ((int Layer, int Part) first in pending
                     .OrderBy(position => position.Layer)
                     .ThenBy(position => position.Part)
                     .ToList())
        {
            if (!pending.Remove(first))
            {
                continue;
            }

            var group = new List<(int, int)> { first };
            var queue = new Queue<(int Layer, int Part)>();
            queue.Enqueue(first);

            while (queue.Count > 0)
            {
                (int layer, int part) = queue.Dequeue();
                ShapeCell cell = cells[(layer, part)];

                if (cell.Type == CellType.Pin)
                {
                    continue;
                }

                var neighbours = new List<(int, int)>
                {
                    (layer, (part + parts - 1) % parts),
                    (layer, (part + 1) % parts)
                };

                if (cell.Type == CellType.Crystal)
                {
                    neighbours.Add((layer - 1, part));
                    neighbours.Add((layer + 1, part));
                }

                foreach ((int neighbourLayer, int neighbourPart) in neighbours)
                {
                    var position = (neighbourLayer, neighbourPart);

                    if (pending.Contains(position) &&
                        cells[position].Type != CellType.Pin)
                    {
                        pending.Remove(position);
                        group.Add(position);
                        queue.Enqueue(position);
                    }
                }
            }

            result.Add(group);
        }

        return result;
    }

    /// <summary>
    /// <c>row_support.addition_needs_lower</c>（与
    /// <c>Solver4MinimalStart</c> 里的同名移植逐行一致）：
    /// 状态 1/2 是普通格、3/4 是针；2 与 4 有直接下挡。
    /// </summary>
    private static bool AdditionNeedsLower(int cell, int left, int right, int opposite)
    {
        return Unsupported(
            cell == 3,
            cell == 1,
            left == 2 || right == 2,
            opposite == 2,
            left == 1 || right == 1);
    }

    /// <summary><c>row_support._unsupported</c>。</summary>
    private static bool Unsupported(
        bool pin,
        bool ordinary,
        bool nearAnchor,
        bool farAnchor,
        bool bridge)
    {
        return pin || (ordinary && !nearAnchor && !(farAnchor && bridge));
    }

    /// <summary><c>row_support.advance_stack_height</c>。</summary>
    private static int AdvanceStackHeight(
        int height,
        int rowHeight,
        int cell,
        int left,
        int right,
        int opposite)
    {
        return AdditionNeedsLower(cell, left, right, opposite) ? rowHeight : height;
    }

    /// <summary>逐列前缀长度的笛卡尔积（参考实现 <c>itertools.product</c>：最后一列变化最快）。</summary>
    private static IEnumerable<int[]> CountVectors(int[] minimum, int[] maximum)
    {
        var current = (int[])minimum.Clone();

        return Enumerate(0);

        IEnumerable<int[]> Enumerate(int index)
        {
            if (index == minimum.Length)
            {
                yield return (int[])current.Clone();
                yield break;
            }

            for (int value = minimum[index]; value <= maximum[index]; value++)
            {
                current[index] = value;

                foreach (int[] vector in Enumerate(index + 1))
                {
                    yield return vector;
                }
            }
        }
    }

    #endregion

    #region pin_predecessors（顶针逆像）

    /// <summary>
    /// <c>inverse.pin_predecessors</c>：按保留格的列内顺序生成候选，
    /// 再以精确顶针结算核对结果。
    ///
    /// <para><b>逐条对应参考实现</b>：</para>
    /// <list type="number">
    /// <item>目标 z0 有晶体 ⇒ 直接返回（无解）；</item>
    /// <item>先固定所有保留晶体：<c>forced = {(z−1, q): cell}</c>；</item>
    /// <item><c>forbidden</c> = forced ∪ 每个 forced 的上下左右邻格；</item>
    /// <item>每列枚举「保留 N/P 落在哪几个可占用格」的组合，
    /// 用 <see cref="SourcesFit"/> 检查抬升后只能向下落、不能穿过同列保留晶体；</item>
    /// <item>固定格之外：顶层可为 EMPTY/Cu/PIN，其余层只能 EMPTY；
    /// 禁格不能放 <c>cr</c>；</item>
    /// <item>过滤：<c>(column[0] != EMPTY) == new_pin</c> 且 <see cref="Admissible"/>；</item>
    /// <item>笛卡尔积成 source，用真实 <see cref="ShapePhysics.Pin"/> 核对
    /// <c>pin(source) == target</c> 才 yield。</item>
    /// </list>
    ///
    /// <para><b>推断标注</b>：<see cref="SourcesFit"/> 的语义（「抬升后只能向下落，
    /// 且保留 N/P 不能穿过同列保留晶体」）取自参考实现注释；
    /// 该函数原文为 <c>all(z &lt;= r + 1 and not any(z &lt;= crystal &lt;= r for crystal in forced) ...)</c>，
    /// 我们按字面逐条移植，没有额外解释。</para>
    ///
    /// <para><b>剪枝</b>：组合数按目标列高度/保留格数天然有界（
    /// <c>available</c> 只有 height−1 个位置），另加两条<b>不丢解</b>的提前退出：
    /// 保留格比可用格还多、或某列没有任何合法候选时，整列积必为空。</para>
    /// </summary>
    internal static IEnumerable<ShapeDocument> PinPredecessors(ShapeDocument target, int height)
    {
        int parts = target.PartCount;

        if (parts < 2 || height < 2)
        {
            yield break;
        }

        Dictionary<(int Layer, int Part), ShapeCell> desired = Cells(target);

        // 目标 z0 有晶体 ⇒ 顶针不可能：Pin 只会在 z0 放针。
        for (int part = 0; part < parts; part++)
        {
            if (target[0, part].Type == CellType.Crystal)
            {
                yield break;
            }
        }

        // 保留晶体先固定在被顶上一层（z−1）：Pin 会把它们整体上移一层。
        var forced = new Dictionary<(int Layer, int Part), ShapeCell>();

        foreach (((int layer, int part), ShapeCell cell) in desired)
        {
            if (cell.Type == CellType.Crystal)
            {
                forced[(layer - 1, part)] = cell;
            }
        }

        var forbidden = new HashSet<(int Layer, int Part)>(forced.Keys);

        foreach ((int layer, int part) in forced.Keys)
        {
            forbidden.Add((layer - 1, part));
            forbidden.Add((layer + 1, part));
            forbidden.Add((layer, (part + parts - 1) % parts));
            forbidden.Add((layer, (part + 1) % parts));
        }

        var candidates = new List<List<ShapeCell[]>>(parts);

        for (int part = 0; part < parts; part++)
        {
            // surviving：该列被固定的保留晶体（r → cell）。
            var surviving = new Dictionary<int, ShapeCell>();

            foreach (((int layer, int column), ShapeCell cell) in forced)
            {
                if (column == part)
                {
                    surviving[layer] = cell;
                }
            }

            bool newPin = target[0, part].Type == CellType.Pin;

            // retained：目标里要保留下来的 N/P，按层号升序；
            // z0 的新针是 Pin 的结果、不是要保留的源格，所以排除。
            var retained = new List<(int Layer, ShapeCell Cell)>();

            for (int layer = 0; layer < target.LayerCount; layer++)
            {
                ShapeCell cell = target[layer, part];

                if (cell.Type == CellType.Empty || cell.Type == CellType.Crystal)
                {
                    continue;
                }

                if (layer == 0 && newPin)
                {
                    continue;
                }

                retained.Add((layer, cell));
            }

            // available：0..height−2 里没被 surviving 占用的位置。
            var available = new List<int>();

            for (int layer = 0; layer < height - 1; layer++)
            {
                if (!surviving.ContainsKey(layer))
                {
                    available.Add(layer);
                }
            }

            if (retained.Count > available.Count)
            {
                yield break;
            }

            var columns = new List<ShapeCell[]>();

            foreach (int[] sources in Combinations(available, retained.Count))
            {
                if (!SourcesFit(sources, retained, surviving))
                {
                    continue;
                }

                var fixedCells = new Dictionary<int, ShapeCell>(surviving);

                for (int index = 0; index < sources.Length; index++)
                {
                    fixedCells[sources[index]] = retained[index].Cell;
                }

                // 每个层位的取值域：固定格唯一；顶层可空/Cu/针；其余层只能空；
                // 禁格不能放晶体（cr 是「让整条晶体融合组在顶针后消失」的手段）。
                var domains = new List<ShapeCell[]>(height);

                for (int layer = 0; layer < height; layer++)
                {
                    if (fixedCells.TryGetValue(layer, out ShapeCell? fixedCell))
                    {
                        domains.Add(new[] { fixedCell });
                        continue;
                    }

                    ShapeCell[] choices = layer == height - 1
                        ? new[] { EmptyCell(), PlainCell(), PinCell() }
                        : new[] { EmptyCell() };

                    if (!forbidden.Contains((layer, part)))
                    {
                        var expanded = new ShapeCell[choices.Length + 1];
                        Array.Copy(choices, expanded, choices.Length);
                        expanded[choices.Length] = CrystalCell();
                        choices = expanded;
                    }

                    domains.Add(choices);
                }

                foreach (ShapeCell[] column in Product(domains))
                {
                    if ((column[0].Type != CellType.Empty) == newPin &&
                        Admissible(column))
                    {
                        columns.Add((ShapeCell[])column.Clone());
                    }
                }
            }

            if (columns.Count == 0)
            {
                // 参考实现：某一列没有候选 ⇒ 整个生成器没有结果。
                yield break;
            }

            candidates.Add(columns);
        }

        if (parts == 6 && height == 5)
        {
            // 参考实现的 _six_pin_predecessors 允许「顶盖晶体互不替代」的更快族枚举。
            // 本分支本轮未移植（Solver4 只覆盖四象限）；保守返回空。
            // 推断：调用方要么是四象限，要么会在进入这里之前被上层拒绝。
            yield break;
        }

        foreach (ShapeDocument source in EnumerateSources(candidates, height, parts, target))
        {
            yield return source;
        }
    }

    /// <summary>
    /// 参考实现的 <c>for columns in product(*candidates)</c>：
    /// 逐个组合整图，再以真实 Pin 结算核对。
    /// </summary>
    private static IEnumerable<ShapeDocument> EnumerateSources(
        List<List<ShapeCell[]>> candidates,
        int height,
        int parts,
        ShapeDocument target)
    {
        var chosen = new ShapeCell[parts][];

        return Enumerate(0);

        IEnumerable<ShapeDocument> Enumerate(int part)
        {
            if (part == parts)
            {
                var cells = new Dictionary<(int Layer, int Part), ShapeCell>();

                for (int q = 0; q < parts; q++)
                {
                    for (int layer = 0; layer < height; layer++)
                    {
                        if (chosen[q][layer].Type != CellType.Empty)
                        {
                            cells[(layer, q)] = chosen[q][layer];
                        }
                    }
                }

                ShapeDocument? source = Fold(cells, height, parts);

                if (source is null)
                {
                    yield break;
                }

                ShapeDocument? pinned = ShapePhysics.Pin(source).Document;

                if (pinned is not null && ShapeOps.Same(pinned, target))
                {
                    yield return source;
                }

                yield break;
            }

            foreach (ShapeCell[] column in candidates[part])
            {
                chosen[part] = column;

                foreach (ShapeDocument source in Enumerate(part + 1))
                {
                    yield return source;
                }
            }
        }
    }

    /// <summary>
    /// <c>inverse._sources_fit</c>：抬升后只能向下落，且保留 N/P 不能穿过
    /// 同列保留晶体。
    ///
    /// <para><b>推断标注</b>：参考实现原文为
    /// <c>all(z &lt;= r + 1 and not any(z &lt;= crystal &lt;= r for crystal in forced) ...)</c>；
    /// 这里按字面逐条移植。</para>
    /// </summary>
    private static bool SourcesFit(
        int[] sources,
        List<(int Layer, ShapeCell Cell)> retained,
        Dictionary<int, ShapeCell> surviving)
    {
        for (int index = 0; index < sources.Length; index++)
        {
            int layer = retained[index].Layer;
            int source = sources[index];

            if (layer > source + 1)
            {
                return false;
            }

            foreach (int crystal in surviving.Keys)
            {
                if (layer <= crystal && crystal <= source)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary><c>itertools.combinations</c>：按升序给出所有 <paramref name="count"/> 元子集。</summary>
    private static IEnumerable<int[]> Combinations(List<int> values, int count)
    {
        var result = new int[count];

        return Enumerate(0, 0);

        IEnumerable<int[]> Enumerate(int start, int depth)
        {
            if (depth == count)
            {
                yield return result;
                yield break;
            }

            int remaining = count - depth;

            for (int index = start; index <= values.Count - remaining; index++)
            {
                result[depth] = values[index];

                foreach (int[] combination in Enumerate(index + 1, depth + 1))
                {
                    yield return combination;
                }
            }
        }
    }

    /// <summary>取值域的笛卡尔积（<c>itertools.product</c>）。</summary>
    private static IEnumerable<ShapeCell[]> Product(List<ShapeCell[]> domains)
    {
        var buffer = new ShapeCell[domains.Count];

        return Enumerate(0);

        IEnumerable<ShapeCell[]> Enumerate(int index)
        {
            if (index == domains.Count)
            {
                yield return buffer;
                yield break;
            }

            foreach (ShapeCell cell in domains[index])
            {
                buffer[index] = cell;

                foreach (ShapeCell[] column in Enumerate(index + 1))
                {
                    yield return column;
                }
            }
        }
    }

    #endregion
}
