using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;

namespace ShapeEditor.Core.Analysis.Tmam;

/// <summary>
/// Solver4 的两个<b>族级</b>逆像发生器（理论 II §3 / §4 的五层专用快路）。
///
/// <para><b>来源（逐函数原文移植）</b>：参考实现</para>
/// <list type="bullet">
/// <item><c>synthesis/inverse.py::pin_families</c> / <c>PinFamily</c> / <c>pin_column</c>
/// / <c>pin_column_at</c> / <c>_source_patterns</c> / <c>_required_cap_contacts</c>；</item>
/// <item><c>synthesis/pin_patterns.py::SOURCE_PATTERNS</c>；</item>
/// <item><c>synthesis/pin_constraints.py::pin_image_matches</c>；</item>
/// <item><c>synthesis/inverse.py::cut_families</c> / <c>CutFamily</c>。</item>
/// </list>
///
/// <para><b>为什么要有「族」</b>：五层目标的最后一次 Pin 只由两件事决定 ——
/// 前四层的内容（<c>lower</c>）与<b>顶层哪些列放了晶体</b>（<c>top_crystals</c> 掩码）。
/// 顶层放 <c>cr</c> 的列，Pin 会把整条晶体融合组连同顶层一起删掉；顶层放普通块 / 空 / 针
/// 的列，顶层本来就被 Pin 丢弃，标签不影响输出。于是「前四层 + 顶层晶体掩码」相同的一批
/// 前态共享同一个 Pin 输出 —— 这就是 <see cref="PinFamily"/>。
/// 每个族只需要做一次正向 Pin 核对，再对族成员单独求制造配方。</para>
///
/// <para><b>推断标注</b>：本文件全部函数都能在参考实现里找到原文，
/// 没有自创语义；唯一属于「实现层选择」的地方在两处，均已在成员注释里写明：
/// ① 用真实 <see cref="ShapePhysics.Collapse"/> 代替参考实现的 <c>rules.collapse</c>
/// （两者语义相同，取真实物理以避免第二套重力；4q4l 全量已证明等价）；
/// ② 参考实现里以 <c>assert</c> / <c>RuntimeError</c> 收口的内部一致性检查，
/// 这里改成「跳过该候选」并记 note（判定结论不受影响，也不会把内部缺陷谎报成可做）。</para>
/// </summary>
internal static partial class Solver4Inverse
{
    /// <summary>五层规格下「前四层」的层数（参考实现的 <c>rules.height - 1</c>）。</summary>
    private const int FamilyBody = 4;

    /// <summary>族级逆像只覆盖四象限五层（参考实现同样直接抛错）。</summary>
    private const int FamilyParts = 4;

    private const int FamilyHeight = 5;

    #region SOURCE_PATTERNS（pin_patterns.py）

    /// <summary>
    /// <c>pin_patterns.SOURCE_PATTERNS</c> 的一个槽：
    /// <see cref="Keep"/> = 保留 N/P 落在哪几个来源行（四位掩码），
    /// <see cref="Crystals"/> = 额外晶体落在哪几个来源行（四位掩码）。
    /// </summary>
    private readonly record struct SourcePattern(int Keep, int Crystals);

    /// <summary>
    /// <c>SOURCE_PATTERNS[occupied][count]</c>：按「地面是否有来源格」与
    /// 「保留 N/P 数量」分桶的控制字表，桶内顺序与
    /// <c>itertools.product(range(3), repeat=4)</c> 一致（最后一格变化最快）。
    ///
    /// <para>每格编码：0 = 空、1 = 保留 N/P、2 = 晶体。生成方式与参考实现逐字对应：
    /// <c>(word[0] != 0) == occupied</c> 且 <c>word.count(1) == count</c>。</para>
    /// </summary>
    private static readonly SourcePattern[][][] SourcePatternTable = BuildSourcePatternTable();

    private static SourcePattern[][][] BuildSourcePatternTable()
    {
        var table = new SourcePattern[2][][];

        for (int occupied = 0; occupied < 2; occupied++)
        {
            table[occupied] = new SourcePattern[5][];

            for (int count = 0; count < 5; count++)
            {
                var bucket = new List<SourcePattern>();

                // 3^4 = 81 个控制字，按 itertools.product 的顺序（末位最快）。
                for (int code = 0; code < 81; code++)
                {
                    var word = new int[4];
                    int rest = code;

                    for (int row = 3; row >= 0; row--)
                    {
                        word[row] = rest % 3;
                        rest /= 3;
                    }

                    if ((word[0] != 0) != (occupied == 1))
                    {
                        continue;
                    }

                    int ones = 0;

                    for (int row = 0; row < 4; row++)
                    {
                        if (word[row] == 1)
                        {
                            ones++;
                        }
                    }

                    if (ones != count)
                    {
                        continue;
                    }

                    int keep = 0;
                    int crystals = 0;

                    for (int row = 0; row < 4; row++)
                    {
                        if (word[row] == 1)
                        {
                            keep |= 1 << row;
                        }
                        else if (word[row] == 2)
                        {
                            crystals |= 1 << row;
                        }
                    }

                    bucket.Add(new SourcePattern(keep, crystals));
                }

                table[occupied][count] = bucket.ToArray();
            }
        }

        return table;
    }

    /// <summary>
    /// <c>inverse._source_patterns</c>：按「地面新针」与「保留 NPC 数量」选桶；
    /// 保留格超过 4 个时返回空（五格列里最多 4 个来源行）。
    /// </summary>
    private static SourcePattern[] SourcePatternsFor(ShapeCell[] target)
    {
        bool newPin = target[0].Type == CellType.Pin;
        int count = 0;

        for (int z = 0; z < target.Length; z++)
        {
            ShapeCell cell = target[z];

            if (cell.Type is CellType.Empty or CellType.Crystal)
            {
                continue;
            }

            if (z == 0 && newPin)
            {
                continue;
            }

            count++;
        }

        return count <= 4
            ? SourcePatternTable[newPin ? 1 : 0][count]
            : Array.Empty<SourcePattern>();
    }

    /// <summary>
    /// <c>inverse.pin_column_at</c>：二十槽直接选址。
    /// <c>forced</c> = 目标晶体上移一格后的来源行；控制字必须覆盖全部 forced，
    /// 且额外晶体不能与 forced 纵向相邻（否则会顶破保留晶体）。
    /// </summary>
    private static ShapeCell[]? PinColumnAt(ShapeCell[] target, int slot)
    {
        if (target.Length != 5 || slot < 0 || slot >= 20)
        {
            throw new ArgumentOutOfRangeException(nameof(slot), "顶针单列选址需要五格目标及 0～19 槽号");
        }

        SourcePattern[] patterns = SourcePatternsFor(target);

        if (slot >= patterns.Length)
        {
            return null;
        }

        SourcePattern pattern = patterns[slot];

        int forced = 0;

        for (int z = 1; z < 5; z++)
        {
            if (target[z].Type == CellType.Crystal)
            {
                forced |= 1 << (z - 1);
            }
        }

        if ((forced & ~pattern.Crystals) != 0)
        {
            return null;
        }

        int extra = pattern.Crystals & ~forced;

        if ((extra & ((forced << 1) | (forced >> 1))) != 0)
        {
            return null;
        }

        return PinColumn(target, pattern.Keep, extra);
    }

    /// <summary>
    /// <c>inverse.pin_column</c>：由「保留行掩码 + 额外晶体行掩码」恢复一列前四层。
    /// 只做结构判定，不计算 Pin 物理。返回 null 表示该掩码组合不成立。
    /// </summary>
    private static ShapeCell[]? PinColumn(ShapeCell[] target, int keepMask, int crystalMask)
    {
        if (target.Length != 5 || keepMask is < 0 or > 15 || crystalMask is < 0 or > 15)
        {
            throw new ArgumentOutOfRangeException(
                nameof(keepMask),
                "顶针单列候选需要五格目标和两个 0～15 掩码");
        }

        if (target[0].Type == CellType.Crystal)
        {
            return null;
        }

        bool newPin = target[0].Type == CellType.Pin;

        var retained = new List<(int Layer, ShapeCell Cell)>();

        for (int z = 0; z < 5; z++)
        {
            ShapeCell cell = target[z];

            if (cell.Type is CellType.Empty or CellType.Crystal)
            {
                continue;
            }

            if (z == 0 && newPin)
            {
                continue;
            }

            retained.Add((z, cell));
        }

        var sources = new List<int>();

        for (int row = 0; row < FamilyBody; row++)
        {
            if ((keepMask & (1 << row)) != 0)
            {
                sources.Add(row);
            }
        }

        if (sources.Count != retained.Count)
        {
            return null;
        }

        // forced：目标晶体唯一来自同列上一层的晶体（Pin 让它们整体上移一层）。
        var forced = new Dictionary<int, ShapeCell>();
        int forcedMask = 0;

        for (int z = 0; z < 5; z++)
        {
            if (target[z].Type == CellType.Crystal)
            {
                forced[z - 1] = target[z];
                forcedMask |= 1 << (z - 1);
            }
        }

        if ((keepMask & forcedMask) != 0 ||
            (crystalMask & (keepMask | forcedMask)) != 0)
        {
            return null;
        }

        if (!SourcesFit(sources.ToArray(), retained, forced))
        {
            return null;
        }

        var column = new ShapeCell[FamilyBody];

        for (int row = 0; row < FamilyBody; row++)
        {
            if (forced.TryGetValue(row, out ShapeCell? crystal))
            {
                column[row] = crystal.Clone();
            }
            else
            {
                column[row] = (crystalMask & (1 << row)) != 0
                    ? CrystalCell()
                    : EmptyCell();
            }
        }

        for (int index = 0; index < sources.Count; index++)
        {
            column[sources[index]] = retained[index].Cell.Clone();
        }

        if ((column[0].Type != CellType.Empty) != newPin || !Admissible(column))
        {
            return null;
        }

        return column;
    }

    #endregion

    #region 分组 / 静止集合（rules.groups / rules.stationary）

    /// <summary>
    /// <c>physics.Rules.groups</c>：粘连通组划分。
    /// <paramref name="fused"/> = true 时只有晶体参与（水平与垂直都算融合）；
    /// 否则全部非空格参与（水平粘连 + 晶体竖向融合），针既不自连也不粘连别人。
    /// 组的枚举顺序 = 「按 (z, q) 升序遍历起点」+ 洪泛，与参考实现的
    /// <c>for first in sorted(pending)</c> 一致（只影响顺序，不影响集合）。
    /// </summary>
    private static List<List<(int Layer, int Part)>> Groups(
        Dictionary<(int Layer, int Part), ShapeCell> cells,
        int parts,
        bool fused)
    {
        var pending = new HashSet<(int Layer, int Part)>();

        foreach (((int layer, int part), ShapeCell cell) in cells)
        {
            if (!fused || cell.Type == CellType.Crystal)
            {
                pending.Add((layer, part));
            }
        }

        var groups = new List<List<(int Layer, int Part)>>();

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

                var neighbours = new List<(int Layer, int Part)>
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

            groups.Add(group);
        }

        return groups;
    }

    /// <summary>
    /// <c>physics.Rules.stationary</c>（<c>grounded = True</c>）：
    /// 反向支撑队列求<b>最大静止格集合</b>。接地种子 = 含 z0 的粘连组；
    /// 支撑计数降到 0 且不接地的组被移除。含针环没有接地也能留下（计数永不为 0），
    /// 这是与 <see cref="PhysicsGrid"/> 的 SCC 版本等价的那条分支。
    /// </summary>
    private static HashSet<(int Layer, int Part)> Stationary(
        Dictionary<(int Layer, int Part), ShapeCell> cells,
        int parts)
    {
        List<List<(int Layer, int Part)>> groups = Groups(cells, parts, fused: false);
        var owner = new Dictionary<(int Layer, int Part), int>();

        for (int index = 0; index < groups.Count; index++)
        {
            foreach ((int layer, int part) in groups[index])
            {
                owner[(layer, part)] = index;
            }
        }

        var ground = new HashSet<int>();

        foreach ((int layer, int part) in cells.Keys)
        {
            if (layer == 0)
            {
                ground.Add(owner[(layer, part)]);
            }
        }

        var supports = new List<HashSet<int>>(groups.Count);
        var dependents = new List<HashSet<int>>(groups.Count);

        for (int index = 0; index < groups.Count; index++)
        {
            supports.Add(new HashSet<int>());
            dependents.Add(new HashSet<int>());
        }

        foreach (((int layer, int part), int index) in owner)
        {
            if (owner.TryGetValue((layer - 1, part), out int below) && below != index)
            {
                supports[index].Add(below);
            }
        }

        for (int index = 0; index < groups.Count; index++)
        {
            foreach (int below in supports[index])
            {
                dependents[below].Add(index);
            }
        }

        var counts = new int[groups.Count];
        var queue = new Queue<int>();

        for (int index = 0; index < groups.Count; index++)
        {
            counts[index] = supports[index].Count;

            if (counts[index] == 0 && !ground.Contains(index))
            {
                queue.Enqueue(index);
            }
        }

        var removed = new HashSet<int>();

        while (queue.Count > 0)
        {
            int index = queue.Dequeue();

            removed.Add(index);

            foreach (int above in dependents[index])
            {
                counts[above]--;

                if (counts[above] == 0 && !ground.Contains(above))
                {
                    queue.Enqueue(above);
                }
            }
        }

        var result = new HashSet<(int Layer, int Part)>();

        foreach (((int layer, int part), int index) in owner)
        {
            if (!removed.Contains(index))
            {
                result.Add((layer, part));
            }
        }

        return result;
    }

    #endregion

    #region _required_cap_contacts

    /// <summary>
    /// <c>inverse._required_cap_contacts</c>：哪些顶盖晶体掩码位是<b>必须</b>真放晶体的。
    ///
    /// <para>做法与原文一致：先假设允许的列都放了 <c>cr</c>，把「含顶层」的晶体融合组
    /// 整组删掉、其余格整体上移一层并补地面针，再求一次静止集合。
    /// 某个被删组的接触列若在静止集合里（或它正上方那格是静止的水平邻居），
    /// 说明这块晶体本来就会自己落下去 —— 于是这一列<b>必须</b>用 <c>cr</c>
    /// 参与融合删除，不能换成普通块。</para>
    /// </summary>
    private static int[] RequiredCapContacts(
        Dictionary<(int Layer, int Part), ShapeCell> fixedCells,
        int allowed,
        int parts,
        int height)
    {
        if (allowed == 0)
        {
            return Array.Empty<int>();
        }

        var deleted = new List<(List<(int Layer, int Part)> Group, int Contacts)>();

        foreach (List<(int Layer, int Part)> group in Groups(fixedCells, parts, fused: true))
        {
            int contacts = 0;

            foreach ((int layer, int part) in group)
            {
                if (layer == height - 2 && (allowed & (1 << part)) != 0)
                {
                    contacts |= 1 << part;
                }
            }

            if (contacts != 0)
            {
                deleted.Add((group, contacts));
            }
        }

        if (deleted.Count == 0)
        {
            return Array.Empty<int>();
        }

        var removed = new HashSet<(int Layer, int Part)>();

        foreach ((List<(int Layer, int Part)> group, _) in deleted)
        {
            removed.UnionWith(group);
        }

        var live = new Dictionary<(int Layer, int Part), ShapeCell>();

        foreach (((int layer, int part), ShapeCell cell) in fixedCells)
        {
            if (!removed.Contains((layer, part)))
            {
                live[(layer + 1, part)] = cell;
            }
        }

        foreach (((int layer, int part), _) in fixedCells)
        {
            if (layer == 0)
            {
                live[(0, part)] = PinCell();
            }
        }

        HashSet<(int Layer, int Part)> stationary = Stationary(live, parts);
        var horizontal = new HashSet<(int Layer, int Part)>();

        foreach ((int layer, int part) in stationary)
        {
            if (live[(layer, part)].Type != CellType.Pin)
            {
                horizontal.Add((layer, part));
            }
        }

        var result = new List<int>();

        foreach ((List<(int Layer, int Part)> group, int contacts) in deleted)
        {
            bool any = false;

            foreach ((int layer, int part) in group)
            {
                if (stationary.Contains((layer, part)) ||
                    horizontal.Contains((layer + 1, (part + parts - 1) % parts)) ||
                    horizontal.Contains((layer + 1, (part + 1) % parts)))
                {
                    any = true;
                    break;
                }
            }

            if (any)
            {
                result.Add(contacts);
            }
        }

        return result.ToArray();
    }

    #endregion

    #region pin_image_matches（pin_constraints.py）

    /// <summary>
    /// <c>pin_constraints.pin_image_matches</c>：用「最大静止集合 + 落点公式」
    /// 精确匹配 Pin 的物理输出，<b>不跑正向 Pin、不跑重力</b>。
    ///
    /// <para>参考实现的用途：<c>pin_families(..., check_output=False)</c>，
    /// 即 <c>Solver4(certificate_first=True)</c> 时省掉每族一次正向 Π。
    /// 调用者仍须为前态取得真实制造证书。</para>
    /// </summary>
    internal static bool PinImageMatches(
        ShapeCell[,] lower,
        int topCrystals,
        ShapeDocument target,
        int parts,
        int height)
    {
        if (parts != 4 || height != 5 ||
            lower.GetLength(0) != FamilyBody || lower.GetLength(1) != FamilyParts)
        {
            throw new InvalidOperationException("顶针像精确判据需要四象限五层配置、前四层来源");
        }

        if (topCrystals is < 0 or > 15)
        {
            throw new ArgumentOutOfRangeException(
                nameof(topCrystals),
                "顶层晶体掩码需要在 0～15 之间");
        }

        Dictionary<(int Layer, int Part), ShapeCell> desired = Cells(target);

        var original = new Dictionary<(int Layer, int Part), ShapeCell>();

        for (int layer = 0; layer < FamilyBody; layer++)
        {
            for (int part = 0; part < FamilyParts; part++)
            {
                if (lower[layer, part].Type != CellType.Empty)
                {
                    original[(layer, part)] = lower[layer, part];
                }
            }
        }

        for (int part = 0; part < FamilyParts; part++)
        {
            if ((topCrystals & (1 << part)) != 0)
            {
                original[(FamilyBody, part)] = CrystalCell();
            }
        }

        foreach (((int layer, int part), ShapeCell cell) in desired)
        {
            if (layer == 0 && cell.Type == CellType.Crystal)
            {
                return false;
            }
        }

        for (int part = 0; part < FamilyParts; part++)
        {
            bool originalHasPin = original.ContainsKey((0, part));
            bool desiredHasPin = desired.TryGetValue((0, part), out ShapeCell? cell) &&
                                 cell.Type == CellType.Pin;

            if (originalHasPin != desiredHasPin)
            {
                return false;
            }
        }

        // 含顶层晶体的融合组整组消失。
        var deleted = new HashSet<(int Layer, int Part)>();

        foreach (List<(int Layer, int Part)> group in Groups(original, parts, fused: true))
        {
            if (group.Any(position => position.Layer == FamilyBody))
            {
                deleted.UnionWith(group);
            }
        }

        foreach (((int layer, int part), ShapeCell cell) in desired)
        {
            if (cell.Type != CellType.Crystal)
            {
                continue;
            }

            if (!original.TryGetValue((layer - 1, part), out ShapeCell? source) ||
                !SameCell(source, cell) ||
                deleted.Contains((layer - 1, part)))
            {
                return false;
            }
        }

        var landings = new Dictionary<(int Layer, int Part), int>();

        for (int part = 0; part < FamilyParts; part++)
        {
            var sources = new List<(int Layer, ShapeCell Cell)>();

            for (int layer = 0; layer < FamilyBody; layer++)
            {
                ShapeCell cell = lower[layer, part];

                if (cell.Type is CellType.Empty or CellType.Crystal)
                {
                    continue;
                }

                sources.Add((layer, cell));
            }

            var retained = new List<(int Layer, ShapeCell Cell)>();

            for (int layer = 0; layer < height; layer++)
            {
                if (!desired.TryGetValue((layer, part), out ShapeCell? cell) ||
                    cell.Type == CellType.Crystal)
                {
                    continue;
                }

                if (layer == 0 && cell.Type == CellType.Pin)
                {
                    continue;
                }

                retained.Add((layer, cell));
            }

            if (sources.Count != retained.Count)
            {
                return false;
            }

            for (int index = 0; index < sources.Count; index++)
            {
                (int sourceLayer, ShapeCell sourceCell) = sources[index];
                (int targetLayer, ShapeCell targetCell) = retained[index];

                if (!SameCell(sourceCell, targetCell) ||
                    targetLayer > sourceLayer + 1)
                {
                    return false;
                }

                // 保留 N/P 不能穿过同列保留晶体（落点在路上被晶体挡住）。
                foreach (((int crystalLayer, int crystalPart), ShapeCell crystal) in desired)
                {
                    if (crystal.Type != CellType.Crystal || crystalPart != part)
                    {
                        continue;
                    }

                    if (targetLayer < crystalLayer && crystalLayer <= sourceLayer + 1)
                    {
                        return false;
                    }
                }

                landings[(sourceLayer + 1, part)] = targetLayer;
            }
        }

        var live = new Dictionary<(int Layer, int Part), ShapeCell>();

        foreach (((int layer, int part), ShapeCell cell) in original)
        {
            if (layer < FamilyBody && !deleted.Contains((layer, part)))
            {
                live[(layer + 1, part)] = cell;
            }
        }

        for (int part = 0; part < FamilyParts; part++)
        {
            if (original.ContainsKey((0, part)))
            {
                live[(0, part)] = PinCell();
            }
        }

        var fixedPositions = new HashSet<(int Layer, int Part)>();

        foreach (((int layer, int part), ShapeCell cell) in live)
        {
            bool stays;

            if (layer == 0)
            {
                stays = true;
            }
            else if (cell.Type == CellType.Crystal)
            {
                stays = desired.TryGetValue((layer, part), out ShapeCell? wanted) &&
                        wanted.Type == CellType.Crystal;
            }
            else
            {
                stays = landings.TryGetValue((layer, part), out int landing) &&
                        landing == layer;
            }

            if (stays)
            {
                fixedPositions.Add((layer, part));
            }
        }

        List<List<(int Layer, int Part)>> groups = Groups(live, parts, fused: false);

        var owner = new Dictionary<(int Layer, int Part), int>();

        for (int index = 0; index < groups.Count; index++)
        {
            foreach ((int layer, int part) in groups[index])
            {
                owner[(layer, part)] = index;
            }
        }

        var ground = new HashSet<int>();

        foreach ((int layer, int part) in live.Keys)
        {
            if (layer == 0)
            {
                ground.Add(owner[(layer, part)]);
            }
        }

        var edges = new List<HashSet<int>>(groups.Count);

        for (int index = 0; index < groups.Count; index++)
        {
            edges.Add(new HashSet<int>());
        }

        foreach (((int layer, int part), int index) in owner)
        {
            if (owner.TryGetValue((layer - 1, part), out int below) && below != index)
            {
                edges[index].Add(below);
            }
        }

        // 列 A 使 Pin 活图的最大静止集合等于地面可达；任意网格仍用一般最大不动点。
        bool admissible = true;

        for (int part = 0; part < FamilyParts; part++)
        {
            var column = new ShapeCell[height];

            for (int layer = 0; layer < height; layer++)
            {
                column[layer] = original.TryGetValue((layer, part), out ShapeCell? cell)
                    ? cell
                    : EmptyCell();
            }

            if (!Admissible(column))
            {
                admissible = false;
                break;
            }
        }

        HashSet<int> stationary;

        if (admissible)
        {
            stationary = new HashSet<int>(ground);
        }
        else
        {
            stationary = new HashSet<int>(Enumerable.Range(0, groups.Count));
        }

        while (true)
        {
            var following = new HashSet<int>();

            for (int index = 0; index < groups.Count; index++)
            {
                if (ground.Contains(index) || edges[index].Overlaps(stationary))
                {
                    following.Add(index);
                }
            }

            if (following.SetEquals(stationary))
            {
                break;
            }

            stationary = following;
        }

        var stationaryPositions = new HashSet<(int Layer, int Part)>();

        foreach (int index in stationary)
        {
            stationaryPositions.UnionWith(groups[index]);
        }

        if (!fixedPositions.SetEquals(stationaryPositions))
        {
            return false;
        }

        var moving = new Dictionary<(int Layer, int Part), ShapeCell>();

        foreach (((int layer, int part), ShapeCell cell) in live)
        {
            if (!fixedPositions.Contains((layer, part)) && cell.Type != CellType.Crystal)
            {
                moving[(layer, part)] = cell;
            }
        }

        foreach (List<(int Layer, int Part)> block in Groups(moving, parts, fused: false))
        {
            var heights = new HashSet<int>();

            foreach ((int layer, int part) in block)
            {
                if (!landings.TryGetValue((layer, part), out int landing))
                {
                    return false;
                }

                heights.Add(landing);
            }

            if (heights.Count != 1)
            {
                return false;
            }

            int height2 = heights.Min();

            if (height2 != 0 &&
                !block.Any(position => desired.ContainsKey((height2 - 1, position.Item2))))
            {
                return false;
            }
        }

        return true;
    }

    #endregion

    #region PinFamily / pin_families

    /// <summary>
    /// <c>inverse.PinFamily</c>：前四层 + 顶层晶体掩码相同的一组顶针前态，
    /// 族内一次顶针的输出相同。
    /// </summary>
    internal sealed class PinFamily
    {
        internal PinFamily(ShapeCell[,] lower, int topCrystals)
        {
            Lower = lower;
            TopCrystals = topCrystals;
        }

        /// <summary>前四层，索引 <c>[z, q]</c>（z ∈ 0..3）。</summary>
        internal ShapeCell[,] Lower { get; }

        /// <summary>顶层放 <c>cr</c> 的列掩码（其余列为空 / 普通块 / 针）。</summary>
        internal int TopCrystals { get; }

        /// <summary>
        /// <c>PinFamily.members</c>：先检查每列固定条件，再恢复顶层空 / N / P；
        /// 可制作性仍须另找真实配方（族成员本身未获制造证明）。
        ///
        /// <para>顶层标签不影响 Pin 输出（Pin 丢弃整个顶层），
        /// 只有「顶层是不是晶体、以及晶体融合组是否触顶」才影响 —— 那已经在
        /// <see cref="TopCrystals"/> 里了。所以这里把顶层自由列枚举成
        /// 空 / 普通块（前四层顶格非空时还可以是针）。</para>
        /// </summary>
        internal IEnumerable<ShapeDocument> Members(int height, int parts)
        {
            if (parts != FamilyParts || height != FamilyHeight)
            {
                throw new InvalidOperationException("顶针逆像族需要四象限五层配置");
            }

            var columns = new List<ShapeCell[]>();

            for (int part = 0; part < FamilyParts; part++)
            {
                var column = new ShapeCell[FamilyBody];

                for (int layer = 0; layer < FamilyBody; layer++)
                {
                    column[layer] = Lower[layer, part];
                }

                columns.Add(column);
            }

            for (int part = 0; part < FamilyParts; part++)
            {
                ShapeCell[] probe = (TopCrystals & (1 << part)) != 0
                    ? Stack(columns[part], CrystalCell())
                    : columns[part];

                if (!Admissible(probe))
                {
                    yield break;
                }
            }

            var free = new List<int>();
            var domains = new List<ShapeCell[]>();

            for (int part = 0; part < FamilyParts; part++)
            {
                if ((TopCrystals & (1 << part)) != 0)
                {
                    continue;
                }

                free.Add(part);
                domains.Add(Lower[FamilyBody - 1, part].Type != CellType.Empty
                    ? new[] { EmptyCell(), PlainCell(), PinCell() }
                    : new[] { EmptyCell(), PlainCell() });
            }

            foreach (ShapeCell[] choices in Product(domains))
            {
                var top = new ShapeCell[FamilyParts];

                for (int part = 0; part < FamilyParts; part++)
                {
                    top[part] = (TopCrystals & (1 << part)) != 0 ? CrystalCell() : EmptyCell();
                }

                for (int index = 0; index < free.Count; index++)
                {
                    top[free[index]] = choices[index];
                }

                var cells = new Dictionary<(int Layer, int Part), ShapeCell>();

                for (int layer = 0; layer < FamilyBody; layer++)
                {
                    for (int part = 0; part < FamilyParts; part++)
                    {
                        if (Lower[layer, part].Type != CellType.Empty)
                        {
                            cells[(layer, part)] = Lower[layer, part];
                        }
                    }
                }

                for (int part = 0; part < FamilyParts; part++)
                {
                    if (top[part].Type != CellType.Empty)
                    {
                        cells[(FamilyBody, part)] = top[part];
                    }
                }

                ShapeDocument? result = Fold(cells, height, parts);

                if (result is not null)
                {
                    yield return result;
                }
            }
        }

        /// <summary>
        /// <c>_family_recipe</c> 里的模板：前四层照抄，顶层按掩码放 <c>cr</c>、
        /// 其余列放普通块（普通块在 Pin 里本来就会被丢弃，只是让模板非空）。
        /// </summary>
        internal ShapeDocument Template(int height, int parts)
        {
            if (parts != FamilyParts || height != FamilyHeight)
            {
                throw new InvalidOperationException("顶针逆像族需要四象限五层配置");
            }

            var cells = new Dictionary<(int Layer, int Part), ShapeCell>();

            for (int layer = 0; layer < FamilyBody; layer++)
            {
                for (int part = 0; part < FamilyParts; part++)
                {
                    if (Lower[layer, part].Type != CellType.Empty)
                    {
                        cells[(layer, part)] = Lower[layer, part];
                    }
                }
            }

            for (int part = 0; part < FamilyParts; part++)
            {
                cells[(FamilyBody, part)] = (TopCrystals & (1 << part)) != 0
                    ? CrystalCell()
                    : PlainCell();
            }

            return Fold(cells, height, parts)!;
        }
    }

    /// <summary>
    /// <c>inverse.pin_families</c>：生成覆盖全部可制作顶针前态结构的候选族。
    ///
    /// <para><b>结构</b>（族由什么决定）：</para>
    /// <list type="number">
    /// <item>四列各自独立枚举「前四层」候选列：由 <c>_source_patterns</c> 选桶 →
    /// <c>pin_column_at</c> 直接用控制字恢复出「保留 N/P 落在哪几行、晶体落在哪几行」；</item>
    /// <item>剔除「晶体落进邻列强制晶体位」与「与邻列强制晶体横向粘连、落点又低于它」的候选；</item>
    /// <item>四列候选做笛卡尔积，得到前四层 <c>lower</c>；顶层每列先假设放 <c>cr</c>
    /// （列里已有 z4 保留晶的列不能放），得到 <c>allowed_mask</c>；</item>
    /// <item>用<b>一次正向 Pin</b>（或 check_output=false 时的
    /// <see cref="PinImageMatches"/>）核对代表性前态的 Pin 输出是否等于目标；</item>
    /// <item>用 <see cref="RequiredCapContacts"/> 求出「必须真放晶体」的掩码约束，
    /// 从 <c>allowed_mask</c> 往下枚举子掩码，产出
    /// <see cref="PinFamily"/>（<c>lower</c> + <c>top_crystals</c>）。</item>
    /// </list>
    ///
    /// <para>「族由什么决定」一句话：<b>前四层逐格内容 + 顶层哪几列被晶体顶破</b>。
    /// 这两样一旦固定，Pin 的输出就固定；族内成员的差别只在顶层那些
    /// 空的 / 普通块的 / 针的标签上，而它们都会被 Pin 丢弃。</para>
    /// </summary>
    internal static IEnumerable<PinFamily> PinFamilies(
        ShapeDocument target,
        int height,
        bool checkOutput = true)
    {
        if (target.PartCount != FamilyParts || height != FamilyHeight)
        {
            throw new InvalidOperationException("此逆像生成器当前限定四象限五层");
        }

        if (!PinBasePossible(target))
        {
            yield break;
        }

        // 每列「目标 z1..z4 的晶体」在来源里的行号掩码（目标晶体在 z 层
        // ⇒ 来源晶体在 z−1 行）。
        var forcedMasks = new int[FamilyParts];

        for (int part = 0; part < FamilyParts; part++)
        {
            for (int row = 0; row < FamilyBody && row + 1 < target.LayerCount; row++)
            {
                if (target[row + 1, part].Type == CellType.Crystal)
                {
                    forcedMasks[part] |= 1 << row;
                }
            }
        }

        var columns = new List<List<ShapeCell[]>>(FamilyParts);

        for (int part = 0; part < FamilyParts; part++)
        {
            // Shape 省略空顶层；选址仍按五个原层位工作。
            var targetColumn = new ShapeCell[FamilyHeight];

            for (int layer = 0; layer < FamilyHeight; layer++)
            {
                targetColumn[layer] = layer < target.LayerCount
                    ? target[layer, part]
                    : EmptyCell();
            }

            // 邻列强制晶体位（减去本列自己的）：这些行既不能放晶体，
            // 也不能让横向粘连的 N 落在它们下方。
            int forbidden = (forcedMasks[(part + FamilyParts - 1) % FamilyParts] |
                             forcedMasks[(part + 1) % FamilyParts]) &
                            ~forcedMasks[part];

            var retained = new List<(int Layer, ShapeCell Cell)>();

            for (int layer = 0; layer < FamilyHeight; layer++)
            {
                ShapeCell cell = targetColumn[layer];

                if (cell.Type is CellType.Empty or CellType.Crystal)
                {
                    continue;
                }

                if (layer == 0 && cell.Type == CellType.Pin)
                {
                    continue;
                }

                retained.Add((layer, cell));
            }

            var candidates = new List<ShapeCell[]>();
            int patterns = SourcePatternsFor(targetColumn).Length;

            for (int slot = 0; slot < patterns; slot++)
            {
                ShapeCell[]? column = PinColumnAt(targetColumn, slot);

                if (column is null)
                {
                    continue;
                }

                bool rejected = false;

                for (int row = 0; row < FamilyBody; row++)
                {
                    if ((forbidden & (1 << row)) != 0 &&
                        column[row].Type == CellType.Crystal)
                    {
                        rejected = true;
                        break;
                    }
                }

                if (rejected)
                {
                    continue;
                }

                var sources = new List<(int Row, ShapeCell Cell)>();

                for (int row = 0; row < FamilyBody; row++)
                {
                    if (column[row].Type is not (CellType.Empty or CellType.Crystal))
                    {
                        sources.Add((row, column[row]));
                    }
                }

                // 邻列强制 C 必静止；与它横向粘连的 N 不能降低目标落点，P 不粘连。
                int pairs = Math.Min(sources.Count, retained.Count);

                for (int index = 0; index < pairs; index++)
                {
                    (int row, ShapeCell cell) = sources[index];

                    if ((forbidden & (1 << row)) != 0 &&
                        cell.Type != CellType.Pin &&
                        retained[index].Layer < row + 1)
                    {
                        rejected = true;
                        break;
                    }
                }

                if (rejected)
                {
                    continue;
                }

                candidates.Add(column);
            }

            if (candidates.Count == 0)
            {
                yield break;
            }

            columns.Add(candidates);
        }

        foreach (ShapeCell[][] selected in ColumnVectors(columns))
        {
            var lower = new ShapeCell[FamilyBody, FamilyParts];

            for (int layer = 0; layer < FamilyBody; layer++)
            {
                for (int part = 0; part < FamilyParts; part++)
                {
                    lower[layer, part] = selected[part][layer];
                }
            }

            var fixedCells = new Dictionary<(int Layer, int Part), ShapeCell>();

            for (int layer = 0; layer < FamilyBody; layer++)
            {
                for (int part = 0; part < FamilyParts; part++)
                {
                    if (lower[layer, part].Type != CellType.Empty)
                    {
                        fixedCells[(layer, part)] = lower[layer, part];
                    }
                }
            }

            int allowedMask = 0;

            for (int part = 0; part < FamilyParts; part++)
            {
                // 该列顶部自己已有保留晶体（z4 晶体 ⇒ 来源行 3）时不能再盖 cr。
                bool capped = (forcedMasks[part] & 8) == 0 &&
                              Admissible(Stack(selected[part], CrystalCell()));

                if (capped)
                {
                    allowedMask |= 1 << part;
                }
            }

            var capCells = new Dictionary<(int Layer, int Part), ShapeCell>(fixedCells);

            for (int part = 0; part < FamilyParts; part++)
            {
                if ((allowedMask & (1 << part)) != 0)
                {
                    capCells[(FamilyBody, part)] = CrystalCell();
                }
            }

            ShapeDocument? representative = Fold(capCells, height, FamilyParts);

            if (representative is null)
            {
                continue;
            }

            bool possible = checkOutput
                ? ShapeOps.Same(ShapePhysics.Pin(representative).Document, target)
                : PinImageMatches(lower, allowedMask, target, FamilyParts, height);

            if (!possible)
            {
                continue;
            }

            int[] required = RequiredCapContacts(fixedCells, allowedMask, FamilyParts, height);

            for (int mask = allowedMask; mask >= 0; mask--)
            {
                if ((mask & ~allowedMask) != 0)
                {
                    continue;
                }

                bool satisfied = true;

                foreach (int contacts in required)
                {
                    if ((mask & contacts) == 0)
                    {
                        satisfied = false;
                        break;
                    }
                }

                if (!satisfied)
                {
                    continue;
                }

                yield return new PinFamily(lower, mask);
            }
        }
    }

    #endregion

    #region CutFamily / cut_families

    /// <summary>
    /// <c>inverse.CutFamily</c>：保留侧固定、晶体融合删除效果固定的一族完整切割输入。
    /// </summary>
    internal sealed class CutFamily
    {
        internal CutFamily(
            ShapeDocument retained,
            IReadOnlyList<HashSet<(int Layer, int Part)>> deleted)
        {
            Retained = retained;
            Deleted = deleted;
        }

        /// <summary>保留侧（索引前半）的整图；另一侧为空。</summary>
        internal ShapeDocument Retained { get; }

        /// <summary>被切掉半面顶破的晶体融合组（每个组一个集合）。</summary>
        internal IReadOnlyList<HashSet<(int Layer, int Part)>> Deleted { get; }

        /// <summary>
        /// <c>CutFamily.members</c>：生成满足各融合组删除 / 保护约束的另一半；
        /// 不替代前态可制作判定。
        ///
        /// <para>被切掉半面只通过<b>晶体跨界融合</b>影响输出，所以另一半的每一格只有
        /// 四种物理效果：空 / 普通块 / 针 / 晶体。约束是：某个保留侧融合组
        /// 被外侧晶体「碰到」当且仅当它在这个族的删除集合里。</para>
        /// </summary>
        internal IEnumerable<ShapeDocument> Members(int height, int parts)
        {
            if (parts != FamilyParts || height != FamilyHeight)
            {
                throw new InvalidOperationException("切割逆像族需要四象限五层配置");
            }

            Dictionary<(int Layer, int Part), ShapeCell> fixedCells = Cells(Retained);
            List<List<(int Layer, int Part)>> groups = Groups(fixedCells, parts, fused: true);

            var dropped = new List<(int Layer, int Part)>();

            for (int layer = 0; layer < height; layer++)
            {
                for (int part = parts / 2; part < parts; part++)
                {
                    dropped.Add((layer, part));
                }
            }

            var domains = new List<ShapeCell[]>();

            for (int index = 0; index < dropped.Count; index++)
            {
                domains.Add(new[] { EmptyCell(), PlainCell(), PinCell(), CrystalCell() });
            }

            foreach (ShapeCell[] values in Product(domains))
            {
                var outside = new Dictionary<(int Layer, int Part), ShapeCell>();

                for (int index = 0; index < dropped.Count; index++)
                {
                    outside[dropped[index]] = values[index];
                }

                bool valid = true;

                foreach (List<(int Layer, int Part)> group in groups)
                {
                    bool touched = false;

                    foreach ((int layer, int part) in group)
                    {
                        for (int direction = -1; direction <= 1; direction += 2)
                        {
                            var neighbour = (layer, (part + direction + parts) % parts);

                            if (outside.TryGetValue(neighbour, out ShapeCell? cell) &&
                                cell.Type == CellType.Crystal)
                            {
                                touched = true;
                            }
                        }
                    }

                    if (touched != ContainsGroup(Deleted, group))
                    {
                        valid = false;
                        break;
                    }
                }

                if (!valid)
                {
                    continue;
                }

                var cells = new Dictionary<(int Layer, int Part), ShapeCell>(fixedCells);

                foreach (((int layer, int part), ShapeCell cell) in outside)
                {
                    if (cell.Type != CellType.Empty)
                    {
                        cells[(layer, part)] = cell;
                    }
                }

                ShapeDocument? result = Fold(cells, height, parts);

                if (result is not null)
                {
                    yield return result;
                }
            }
        }
    }

    /// <summary>
    /// <c>inverse.cut_families</c>：反推标准前半输出，按保留侧融合分量的删除效果
    /// 合并候选输入。
    ///
    /// <para>「保留晶体不移动；N/P 按列保序，原位高度至少等于目标高度；剩余保留侧源格
    /// 为空或消失的晶体。被切掉半面只通过晶体跨界融合影响输出，因此每个可触边晶体
    /// 分量只需枚举删除 / 保留两种物理效果。」</para>
    ///
    /// <para><b>推断标注（实现层选择，不是语义）</b>：参考实现的收口判据是
    /// <c>rules.collapse(live) == target</c>；这里用真实
    /// <see cref="ShapePhysics.Collapse"/>（同一重力语义）代替，避免第二套重力实现。
    /// </para>
    /// </summary>
    internal static IEnumerable<CutFamily> CutFamilies(ShapeDocument target, int height)
    {
        if (target.PartCount != FamilyParts || height != FamilyHeight)
        {
            throw new InvalidOperationException("此逆像生成器当前限定四象限五层");
        }

        const int half = FamilyParts / 2;

        for (int layer = 0; layer < target.LayerCount; layer++)
        {
            for (int part = half; part < FamilyParts; part++)
            {
                if (target[layer, part].Type != CellType.Empty)
                {
                    throw new InvalidOperationException(
                        "切割逆像目标必须只占索引前半；其他方向先旋转到标准方向");
                }
            }
        }

        var columns = new List<List<ShapeCell[]>>(half);

        for (int part = 0; part < half; part++)
        {
            var forced = new Dictionary<int, ShapeCell>();
            var retained = new List<(int Layer, ShapeCell Cell)>();

            for (int layer = 0; layer < target.LayerCount; layer++)
            {
                ShapeCell cell = target[layer, part];

                if (cell.Type == CellType.Crystal)
                {
                    forced[layer] = cell;
                }
                else if (cell.Type != CellType.Empty)
                {
                    retained.Add((layer, cell));
                }
            }

            var rows = new List<int>();

            for (int layer = 0; layer < height; layer++)
            {
                rows.Add(layer);
            }

            var candidates = new List<ShapeCell[]>();

            foreach (int[] sources in Combinations(rows, retained.Count))
            {
                bool rejected = false;

                for (int index = 0; index < sources.Length; index++)
                {
                    if (forced.ContainsKey(sources[index]) ||
                        retained[index].Layer > sources[index])
                    {
                        rejected = true;
                        break;
                    }
                }

                if (rejected)
                {
                    continue;
                }

                var placed = new Dictionary<int, ShapeCell>(forced);

                for (int index = 0; index < sources.Length; index++)
                {
                    placed[sources[index]] = retained[index].Cell;
                }

                var free = new List<int>();

                for (int layer = 0; layer < height; layer++)
                {
                    if (!placed.ContainsKey(layer))
                    {
                        free.Add(layer);
                    }
                }

                var domains = new List<ShapeCell[]>();

                for (int index = 0; index < free.Count; index++)
                {
                    domains.Add(new[] { EmptyCell(), CrystalCell() });
                }

                foreach (ShapeCell[] values in Product(domains))
                {
                    var column = new ShapeCell[height];

                    for (int layer = 0; layer < height; layer++)
                    {
                        column[layer] = placed.TryGetValue(layer, out ShapeCell? cell)
                            ? cell.Clone()
                            : EmptyCell();
                    }

                    for (int index = 0; index < free.Count; index++)
                    {
                        column[free[index]] = values[index];
                    }

                    candidates.Add(column);
                }
            }

            if (candidates.Count == 0)
            {
                yield break;
            }

            columns.Add(candidates);
        }

        Dictionary<(int Layer, int Part), ShapeCell> targetCells = Cells(target);

        foreach (ShapeCell[][] selected in ColumnVectors(columns))
        {
            var cells = new Dictionary<(int Layer, int Part), ShapeCell>();

            for (int layer = 0; layer < height; layer++)
            {
                for (int part = 0; part < half; part++)
                {
                    if (selected[part][layer].Type != CellType.Empty)
                    {
                        cells[(layer, part)] = selected[part][layer];
                    }
                }
            }

            ShapeDocument? source = Fold(cells, height, FamilyParts);

            if (source is null)
            {
                continue;
            }

            List<List<(int Layer, int Part)>> groups = Groups(cells, FamilyParts, fused: true);

            // 含目标晶体的分量不能删除；其余分量均有保留侧外边界可触及。
            var removable = new List<List<(int Layer, int Part)>>();

            foreach (List<(int Layer, int Part)> group in groups)
            {
                bool holdsTargetCrystal = false;

                foreach ((int layer, int part) in group)
                {
                    if (targetCells.TryGetValue((layer, part), out ShapeCell? cell) &&
                        cell.Type == CellType.Crystal)
                    {
                        holdsTargetCrystal = true;
                        break;
                    }
                }

                if (!holdsTargetCrystal)
                {
                    removable.Add(group);
                }
            }

            for (int bits = 0; bits < 1 << removable.Count; bits++)
            {
                var deleted = new List<HashSet<(int Layer, int Part)>>();

                for (int index = 0; index < removable.Count; index++)
                {
                    if ((bits & (1 << index)) != 0)
                    {
                        deleted.Add(new HashSet<(int, int)>(removable[index]));
                    }
                }

                var vanished = new HashSet<(int Layer, int Part)>();

                foreach (HashSet<(int Layer, int Part)> group in deleted)
                {
                    vanished.UnionWith(group);
                }

                var live = new Dictionary<(int Layer, int Part), ShapeCell>();

                foreach (((int layer, int part), ShapeCell cell) in cells)
                {
                    if (!vanished.Contains((layer, part)))
                    {
                        live[(layer, part)] = cell;
                    }
                }

                ShapeDocument? liveShape = Fold(live, height, FamilyParts);

                if (liveShape is null)
                {
                    continue;
                }

                ShapeDocument? collapsed = ShapePhysics.Collapse(liveShape).Document;

                if (collapsed is not null && ShapeOps.Same(collapsed, target))
                {
                    yield return new CutFamily(source, deleted);
                }
            }
        }
    }

    #endregion

    #region 工具

    /// <summary>
    /// 参考实现的 <c>frozenset(group) in self.deleted</c>：按集合相等（不是引用相等）
    /// 判断这个融合组是否在该族的删除集合里。
    /// </summary>
    private static bool ContainsGroup(
        IReadOnlyList<HashSet<(int Layer, int Part)>> deleted,
        List<(int Layer, int Part)> group)
    {
        foreach (HashSet<(int Layer, int Part)> candidate in deleted)
        {
            if (candidate.Count == group.Count &&
                group.All(candidate.Contains))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>把一格追加到列尾（返回新数组，不改入参）。</summary>
    private static ShapeCell[] Stack(ShapeCell[] column, ShapeCell cell)
    {
        var result = new ShapeCell[column.Length + 1];
        Array.Copy(column, result, column.Length);
        result[column.Length] = cell;

        return result;
    }

    /// <summary>逐列候选的笛卡尔积（参考实现 <c>itertools.product(*columns)</c>）。</summary>
    private static IEnumerable<ShapeCell[][]> ColumnVectors(
        List<List<ShapeCell[]>> columns)
    {
        var buffer = new ShapeCell[columns.Count][];

        return Enumerate(0);

        IEnumerable<ShapeCell[][]> Enumerate(int index)
        {
            if (index == columns.Count)
            {
                yield return buffer;
                yield break;
            }

            foreach (ShapeCell[] column in columns[index])
            {
                buffer[index] = column;

                foreach (ShapeCell[][] vector in Enumerate(index + 1))
                {
                    yield return vector;
                }
            }
        }
    }

    #endregion
}
