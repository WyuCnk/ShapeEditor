# Solver4 参考实现对齐

> 2026-12-01。Core 智能体整理。**全部为参考实现原文**（shapez2_tmam/synthesis），未改写。

## 0. 参考实现位置

`
C:\Users\yx\AppData\Local\Temp\dsh-He4WIF\spa4\shapez2_tmam\synthesis
`

| 文件 | 行数 |
|---|---|
| __init__.py | 6 |
| __main__.py | 55 |
| append_packet.py | 51 |
| cascade_example.py | 201 |
| column_build.py | 138 |
| column_rules.py | 34 |
| column_scan.py | 238 |
| construct.py | 191 |
| corner_append_input.py | 76 |
| corner_feed.py | 69 |
| corner_inputs.py | 68 |
| corner_jobs.py | 158 |
| corner_release_steps.py | 131 |
| corners.py | 424 |
| crystal_support.py | 144 |
| cut_cursor.py | 59 |
| dense_cursor.py | 37 |
| dense_input.py | 44 |
| dense_packet.py | 93 |
| dense_stream.py | 51 |
| direct_recipe.py | 81 |
| direct_stack.py | 74 |
| examples.py | 486 |
| half5.py | 246 |
| half_catalog.py | 53 |
| half_support.py | 27 |
| inverse.py | 342 |
| layer_methods.py | 29 |
| material_word.py | 63 |
| optional_top.py | 50 |
| order_entry.py | 45 |
| orientation.py | 65 |
| packet_cursor.py | 93 |
| pair_jobs.py | 76 |
| pair_join_packet.py | 68 |
| paired_tail.py | 77 |
| physics.py | 204 |
| pin_cap_column.py | 21 |
| pin_cap_methods.py | 18 |
| pin_constraints.py | 85 |
| pin_labels.py | 70 |
| pin_patterns.py | 16 |
| pin_prefix.py | 26 |
| pin_source_row.py | 21 |
| pin_stationary_rows.py | 77 |
| prefix_closure.py | 159 |
| prefix_route.py | 92 |
| production_bill.py | 65 |
| recipe.py | 394 |
| release_packet.py | 130 |
| root_search.py | 57 |
| row_support.py | 125 |
| shape_methods.py | 360 |
| solver4.py | 142 |
| solver6.py | 109 |
| stack_plan.py | 176 |
| stack_reduction.py | 287 |
| support.py | 88 |
| support_rows.py | 140 |
| support_schedule.py | 37 |
| supported_column.py | 202 |
| tail_frame.py | 90 |
| tail_frames.py | 76 |
| tail_input.py | 27 |
| tail_search.py | 154 |

## 1. 函数对照表

| 我们的 C# | 参考实现 Python | 状态 |
|---|---|---|
| Solver4.TryStart | Solver4._start | 已实现（拆成 Direct / Minimal 两条路径） |
| Solver4.Tail | Solver4._tail | 已实现 |
| Solver4.FinishWithStacks | Solver4._finish + Builder.append_noncrystal | 已按原文重写 |
| Solver4.StackPredecessors | prefix_closure.stack_predecessors | 已实现（简化版：只剥 1–2 层） |
| Solver4.PinPredecessors | inverse.pin_predecessors | 已实现（简化版） |
| — | inverse.pin_families | **未实现** |
| — | inverse.cut_families | **未实现** |
| — | pin_constraints.pin_prefix_limits | **未实现** |
| Solver4MinimalStart.Build | prefix_closure.minimal_start | ✅ 逐格一致 |
| — | corners.CornerBuilder.accepts_half / pair | 半形判据已等价实现 |

## 2. 逐函数原文

### solver4.Solver4._start

`python
    def _start(self, target: Shape) -> Recipe | None:
        if self.rules.height > 5:
            for prefix in self.predecessors(target):
                for start in range(2):
                    found = self.constructor.paired_halves(prefix, start)
                    if found is not None:
                        return self._finish(found, target)
            return None
        for start in range(2):
            source = minimal_start(self.rules, target, start)
            if source is None:
                continue
            found = self.constructor.paired_halves(source, start)
            if found is None:
                raise RuntimeError("强制前缀闭包已证明A起点，但角构造未生成证书")
            return self._finish(found, target)
        return None

`

### solver4.Solver4._tail

`python
    def _tail(self, target: Shape, *, skip_start: bool = False, remaining_pins: int = 3) -> Recipe | None:
        """检查剩余深度内的全部尾部，余量为零仍完成尚未排除的A→S。"""
        if not skip_start:
            found = self._start(target)
            if found is not None:
                return found
        if remaining_pins <= 0:
            return None
        lowest = min((z for z, row in enumerate(target.layers) if any(cell[0] == "c" for cell in row)), default=0)
        if lowest == 0:
            return None
        five_layers = self.rules.height == 5
        if five_layers:
            limits = pin_prefix_limits(target)
            if min(limits) < 0 or not in_support_class(self.rules, target, grounded=True):
                return None
            pushed_shapes = stack_predecessors(self.rules, target, grounded=True, limits=limits)
        else:
            pushed_shapes = self.predecessors(target)
        for pushed in pushed_shapes:
            if five_layers:
                families = pin_families(self.rules, pushed, check_output=not self.certificate_first)
                recipes = (self._family_recipe(family, lowest, remaining_pins - 1) for family in families)
            else:
                sources = pin_predecessors(self.rules, pushed)
                recipes = (self._tail(source, remaining_pins=remaining_pins - 1) for source in sources)
            for previous in recipes:
                if previous is None:
                    continue
                result = self.builder.apply("pin", previous)
                if result.result != pushed:
                    raise RuntimeError("顶针前态的制造证书未产生指定中间输出")
                return self._finish(result, target)
        return None

`

### solver4.Solver4._finish

`python
    def _finish(self, source: Recipe, target: Shape) -> Recipe:
        """把已证明可制作的 S 前态按层追加；失配表示内部证明实现不一致。"""
        result = self.builder.append_noncrystal(source, target)
        if result is None:
            raise RuntimeError("已接受 S 判据及可制作前态，但逐层追加未生成目标")
        return result

`

### solver4.Solver4.predecessors

`python
    def predecessors(self, target: Shape, *, grounded: bool = False) -> Iterator[Shape]:
        """按非空格前缀生成K中的S前态，保留原层号与全部晶体。"""
        return stack_predecessors(self.rules, target, grounded=grounded)

`

### inverse.pin_predecessors

`python
def pin_predecessors(rules: Rules, target: Shape) -> Iterator[Shape]:
    """按保留格的列内顺序生成候选，再以精确顶针结算核对结果。"""
    n, height = rules.quadrants, rules.height
    desired = rules.cells(target)
    if any(cell[0] == "c" for cell in target.layers[0]):
        return
    forced = {(z - 1, q): cell for (z, q), cell in desired.items() if cell[0] == "c"}
    forbidden = set(forced)
    for r, q in forced:
        forbidden.update(((r - 1, q), (r + 1, q), (r, (q - 1) % n), (r, (q + 1) % n)))

    candidates = []
    for q in range(n):
        surviving = {r: cell for (r, column), cell in forced.items() if column == q}
        new_pin = desired.get((0, q)) == PIN
        retained = [(z, row[q]) for z, row in enumerate(target.layers)
                    if row[q] != EMPTY and row[q][0] != "c" and not (z == 0 and new_pin)]
        available = [r for r in range(height - 1) if r not in surviving]
        columns = []
        for sources in combinations(available, len(retained)):
            if not _sources_fit(sources, retained, surviving):
                continue
            fixed = {**surviving, **{r: cell for r, (_, cell) in zip(sources, retained)}}
            domains = []
            for r in range(height):
                if r in fixed:
                    domains.append((fixed[r],))
                    continue
                choices = (EMPTY, "Cu", PIN) if r == height - 1 else (EMPTY,)
                domains.append(choices if (r, q) in forbidden else (*choices, "cr"))
            for column in product(*domains):
                if (column[0] != EMPTY) == new_pin and CornerBuilder.admissible(column):
                    columns.append(column)
        if not columns:
            return
        candidates.append(columns)

    if (n, height) == (6, 5):
        yield from _six_pin_predecessors(rules, target, candidates)
        return

    for columns in product(*candidates):
        source = rules.fold({(z, q): cell for q, column in enumerate(columns)
                             for z, cell in enumerate(column) if cell != EMPTY})
        if source is not None and rules.pin(source) == target:
            yield source

`

### inverse.pin_families

`python
def pin_families(rules: Rules, target: Shape, *, check_output: bool = True) -> Iterator[PinFamily]:
    """生成覆盖全部可制作顶针前态结构的候选族，默认每族先检查一次正向 Π。

    目标保留格的标签逐格恢复；最终消失的辅助晶体用红色，顶层删除的
    普通块用 Cu。它们的具体标签不影响可制作性的结构判定。
    返回成员未必可制作；族耗尽只表示不存在可制作的顶针前态。
    族内空/N/P 顶盖不能相互替代来证明可制作性；每个成员须另找配方。
    check_output=False 用静止集合及块支撑精确匹配物理输出；调用者仍须取得前态制造证书。
    不保存整个候选集，不调用全图可制作判定，也不隐式接受递归环。
    """
    if rules.quadrants != 4 or rules.height != 5:
        raise ValueError("此逆像生成器当前限定四象限五层")
    if not pin_base_possible(target):
        return
    height = rules.height - 1
    forced_masks = tuple(sum(1 << r for r, row in enumerate(target.layers[1:]) if row[q][0] == "c")
                         for q in range(4))
    columns: list[list[tuple[str, ...]]] = []
    for q in range(rules.quadrants):
        # Shape省略空顶层；选址仍按五个原层位工作。
        target_column = tuple(target.layers[z][q] if z < len(target.layers) else EMPTY for z in range(5))
        forbidden = (forced_masks[(q - 1) % 4] | forced_masks[(q + 1) % 4]) & ~forced_masks[q]
        retained = [(z, cell) for z, cell in enumerate(target_column)
                    if cell != EMPTY and cell[0] != "c" and not (z == 0 and cell == PIN)]
        candidates = []
        for slot in range(len(_source_patterns(target_column))):
            column = pin_column_at(target_column, slot)
            if column is None or any(forbidden & (1 << r) and cell[0] == "c"
                                     for r, cell in enumerate(column)):
                continue
            sources = [(r, cell) for r, cell in enumerate(column) if cell != EMPTY and cell[0] != "c"]
            # 邻列强制C必静止；与它横向粘连的N不能降低目标落点，P不粘连。
            if any(forbidden & (1 << r) and cell != PIN and z < r + 1
                   for (r, cell), (z, _) in zip(sources, retained)):
                continue
            candidates.append(column)
        if not candidates:
            return
        columns.append(candidates)
    for selected in product(*columns):
        lower = tuple(tuple(selected[q][z] for q in range(rules.quadrants)) for z in range(height))
        fixed = {(z, q): cell for z, row in enumerate(lower) for q, cell in enumerate(row) if cell != EMPTY}
        capped = [not (forced_masks[q] & 8) and CornerBuilder.admissible((*column, "cr"))
                  for q, column in enumerate(selected)]
        allowed_mask = sum(1 << q for q, allowed in enumerate(capped) if allowed)
        cells = dict(fixed)
        cells.update({(height, q): "cr" for q in range(rules.quadrants) if allowed_mask & (1 << q)})
        representative = rules.fold(cells)
        if representative is None:
            continue
        possible = (rules.pin(representative) == target if check_output
                    else pin_image_matches(rules, lower, allowed_mask, target))
        if not possible:
            continue
        required = _required_cap_contacts(rules, fixed, allowed_mask)
        for mask in range(allowed_mask, -1, -1):
            if not mask & ~allowed_mask and all(mask & contacts for contacts in required):
                yield PinFamily(lower, mask)

`

### inverse.cut_families

`python
def cut_families(rules: Rules, target: Shape) -> Iterator[CutFamily]:
    """反推标准前半输出，按保留侧融合分量的删除效果合并候选输入。

    保留晶体不移动；N/P 按列保序，原位高度至少等于目标高度；剩余
    保留侧源格为空或消失的晶体。被切掉半面只通过晶体跨界融合影响
    输出，因此每个可触边晶体分量只需枚举删除/保留两种物理效果。
    返回的族覆盖全部真实可制作前态结构，但族成员本身未获制造证明。
    """
    if rules.quadrants != 4 or rules.height != 5:
        raise ValueError("此逆像生成器当前限定四象限五层")
    half = rules.quadrants // 2
    if any(cell != EMPTY for row in target.layers for cell in row[half:]):
        raise ValueError("切割逆像目标必须只占索引前半；其他方向先旋转到标准方向")
    columns: list[list[tuple[str, ...]]] = []
    for q in range(half):
        forced = {z: row[q] for z, row in enumerate(target.layers) if row[q][0] == "c"}
        retained = [(z, row[q]) for z, row in enumerate(target.layers)
                    if row[q] != EMPTY and row[q][0] != "c"]
        candidates = []
        for sources in combinations(range(rules.height), len(retained)):
            if any(r in forced or z > r for r, (z, _) in zip(sources, retained)):
                continue
            cells = dict(forced)
            cells.update({r: cell for r, (_, cell) in zip(sources, retained)})
            free = [r for r in range(rules.height) if r not in cells]
            for values in product((EMPTY, "cr"), repeat=len(free)):
                column = [cells.get(r, EMPTY) for r in range(rules.height)]
                for r, cell in zip(free, values):
                    column[r] = cell
                candidates.append(tuple(column))
        if not candidates:
            return
        columns.append(candidates)
    target_cells = rules.cells(target)
    for selected in product(*columns):
        cells = {(z, q): selected[q][z] for z in range(rules.height) for q in range(half)
                 if selected[q][z] != EMPTY}
        source = rules.fold(cells)
        if source is None:
            continue
        groups = rules.groups(cells, fused=True)
        # 含目标晶体的分量不能删除；其余分量均有保留侧外边界可触及。
        removable = [group for group in groups
                     if not any(target_cells.get(pos, EMPTY)[0] == "c" for pos in group)]
        for flags in product((False, True), repeat=len(removable)):
            deleted = tuple(frozenset(group) for group, remove in zip(removable, flags) if remove)
            vanished = set().union(*deleted)
            live = {pos: cell for pos, cell in cells.items() if pos not in vanished}
            if rules.collapse(live) == target:
                yield CutFamily(source, deleted)

`

### prefix_closure.stack_predecessors

`python
def stack_predecessors(rules: Rules, target: Shape, *, grounded: bool = False,
                       limits: tuple[int, ...] | None = None, allow_needle_free_cycles: bool = False) -> Iterator[Shape]:
    """列举能在稳定下料上逐层追加到目标的保晶前缀。"""
    desired = rules.cells(target)
    n = rules.quadrants
    columns = [sorted((z, cell) for (z, column), cell in desired.items() if column == q) for q in range(n)]
    heights = [max((z + 1 for z, cell in column if cell[0] == "c"), default=0) for column in columns]
    if n == 4:
        close_stack_prefix(desired, heights, len(target.layers))
    else:
        while True:
            minimum = {pos: cell for pos, cell in desired.items() if pos[0] < heights[pos[1]]}
            forced = unanchored_additions(rules, desired, minimum)
            if not forced:
                break
            for z, q in forced:
                heights[q] = max(heights[q], z + 1)
    counts_min = [sum(z < height for z, _ in column) for column, height in zip(columns, heights)]
    if limits is None:
        limits = (rules.height,) * n
    ranges = [range(required, min(len(column), limit) + 1)
              for column, required, limit in zip(columns, counts_min, limits)]
    for counts in product(*ranges):
        original = {(z, q): cell for q, count in enumerate(counts) for z, cell in columns[q][:count]}
        source = rules.fold(original)
        if source is None:
            continue
        supported = in_support_class(rules, source, grounded=grounded) or (
            allow_needle_free_cycles and not grounded and rules.stationary(original) == original.keys()
        )
        if supported and not unanchored_additions(rules, desired, original):
            yield source

`

### prefix_closure.minimal_start

`python
def minimal_start(rules: Rules, target: Shape, start: int, *, optional_top: bool = False) -> Shape | None:
    """在五层以内求最小A→S前态，顶层普通格可作为只在A中保留的助手。"""
    if rules.quadrants != 4 or rules.height > 5 or start not in (0, 1):
        raise ValueError("前缀强制闭包需要四象限、五层以内及切向0或1")
    desired = rules.cells(target)
    columns = tuple(tuple(row[q] for row in target.layers) for q in range(4))
    if any(not CornerBuilder.admissible(column) for column in columns):
        return None
    heights = [max((z + 1 for z, cell in enumerate(column) if cell[0] == "c"), default=0)
               for column in columns]
    if not any(heights):
        if not in_support_class(rules, target):
            return None
        return rules.fold({pos: cell for pos, cell in desired.items() if pos[0] == 0})
    pairs = tuple(((start + side) % 4, (start + side + 1) % 4) for side in (0, 2))
    for q, r in pairs:
        for witness_q, witness_r in _crystal_witnesses(columns[q], columns[r]):
            if heights[q] >= witness_q or heights[r] >= witness_r:
                continue
            if witness_q == witness_r == 6:
                return None
            if witness_q <= 5:
                heights[q] = max(heights[q], witness_q)
            if witness_r <= 5:
                heights[r] = max(heights[r], witness_r)

    for z in range(len(target.layers) - 1, -1, -1):
        added = {q: column[z] for q, column in enumerate(columns) if column[z] != EMPTY and column[z][0] != "c"}
        row = _row_states(desired, z, added)
        plain_pairs = [(q, r) for q, r in pairs if columns[q][z][0] != "c" and columns[r][z][0] != "c"]
        for q, r in plain_pairs:
            for own, neighbor in ((q, r), (r, q)):
                heights[own] = plain_anchor_height(heights[own], heights[neighbor], z + 1, row[own], row[neighbor])
        if not (optional_top and z == rules.height - 1):
            delta = tuple(state if heights[q] <= z else 0 for q, state in enumerate(row))
            heights = [advance_stack_height(heights[q], z + 1, delta[q], delta[q - 1],
                                            delta[(q + 1) % 4], delta[(q + 2) % 4]) for q in range(4)]
        for q, r in plain_pairs:
            if (plain_support_missing(heights[q], z + 1, row[q], row[r])
                    or plain_support_missing(heights[r], z + 1, row[r], row[q])):
                return None
    return rules.fold({pos: cell for pos, cell in desired.items() if pos[0] < heights[pos[1]]})

`

### pin_constraints.pin_prefix_limits

`python
def pin_prefix_limits(target: Shape) -> tuple[int, ...]:
    """按原层位编码材料，求四象限五层目标的各列顶针前缀上界。"""
    layers = target.layers + ((EMPTY,) * 4,) * (5 - len(target.layers))
    return tuple(pin_prefix_limit(*(0 if cell == EMPTY else 2 if cell == PIN else 3 if cell[0] == "c" else 1
                                    for cell in column)) for column in zip(*layers))

`

### pin_constraints.pin_base_possible

`python
def pin_base_possible(target: Shape) -> bool:
    """所有列均有通过最低晶体支撑与来源容量检查的可能。"""
    return min(pin_prefix_limits(target)) >= 0

`

### recipe.Builder.append_noncrystal

`python
    def append_noncrystal(self, lower: Recipe, target: Shape) -> Recipe | None:
        """保留下料，按目标层添加 N/P；失败只表示本次逐层追加不成立。"""
        original = self.rules.cells(lower.result)
        desired = self.rules.cells(target)
        if any(desired.get(pos) != cell for pos, cell in original.items()):
            return None
        delta = {pos: cell for pos, cell in desired.items() if pos not in original}
        if any(cell[0] == "c" for cell in delta.values()):
            return None
        tops = self.rules.column_tops(original)
        if any(z <= tops[q] for z, q in delta):
            return None
        source = lower
        expected = dict(original)
        for z in range(len(target.layers)):
            row = tuple(delta.get((z, q), EMPTY) for q in range(self.rules.quadrants))
            if all(cell == EMPTY for cell in row):
                continue
            source = self.apply("stack", source, self.base(row))
            expected.update({(z, q): cell for q, cell in enumerate(row) if cell != EMPTY})
            if source.result != self.rules.fold(expected):
                return None
        return source if source.result == target else None

`

### corners.CornerBuilder.accepts_half

`python
    def accepts_half(self, target: Shape) -> bool:
        """检查q0/q1两列的A条件与稳定性；循环支撑也算直接阻挡。"""
        if any(cell != EMPTY for row in target.layers for cell in row[2:]):
            raise ValueError("两列判据只接受q0/q1；其他方向先旋转")
        if any(not self.admissible(tuple(row[q] for row in target.layers)) for q in (0, 1)):
            return False
        return self.stable_half(tuple(row[:2] for row in target.layers))

`

### corners.CornerBuilder.pair

`python
    def pair(self, target: Shape) -> Recipe | None:
        """制造只占q0/q1的稳定目标，允许目标助手含C及含针支撑环。"""
        if not self.accepts_half(target) or any(cell == "cu" for row in target.layers for cell in row):
            return None
        preimage = target
        if self.rules.quadrants == 4 and self.rules.height > 5:
            preimage = self._pair_preimage(target)
            if preimage is None:
                return None
        prepared = []
        for q in (0, 1):
            column = tuple(row[q] for row in preimage.layers)
            if all(cell == EMPTY for cell in column):
                continue
            recipe = self.build(column, q, -1 if q == 0 else 1)
            if recipe is None:
                raise RuntimeError("两列目标满足判据，但未生成角制造证书")
            prepared.append(recipe)
        half = self.rules.quadrants // 2
        source = prepared[0] if len(prepared) == 1 else self.builder.join(prepared[0], prepared[1], 1 - half)
        result = self.builder.window(source, 0)
        if half > 2:
            result = self.builder.window(result, 2 - half)
        if result.result != target:
            raise RuntimeError("两列角制造证书与通过判据的目标不一致")
        return result

`

### corners.CornerBuilder._pair_preimage

`python
    def _pair_preimage(self, target: Shape) -> Shape | None:
        """带柱列失败时，只试较低最高晶体组下方的双格逆提升。"""
        columns = tuple(zip(*(row[:2] for row in target.layers)))
        if all(supported_column(column) for column in columns):
            return target
        heights = [max((z for z, cell in enumerate(column) if cell[0] == "c"), default=-1)
                   for column in columns]
        if min(heights) < 0 or heights[0] == heights[1]:
            return None
        q = heights.index(min(heights))
        cells = self.rules.cells(target)
        group = next(group for group in self.rules.groups(cells) if (heights[q], q) in group)
        base = min(z for z, _ in group)
        old = max((z for z, _ in cells if z < base), default=-1)
        if old < 0 or old + 1 >= base or any(cell in (EMPTY, PIN) or cell[0] == "c" for cell in target.layers[old][:2]):
            return None
        for q in (0, 1):
            cells[base - 1, q] = cells.pop((old, q))
        source = self.rules.fold(cells)
        assert source is not None
        for column in zip(*(row[:2] for row in source.layers)):
            if not self.admissible(column) or not supported_column(column):
                return None
        return source if self.rules.collapse(cells) == target else None

`

## 3. 具体图形判定（任务 3）

**目标**：`P-P-P-P-:----P-Cu:CuCu--Cu:crP-----`（4q4l）

### 结论：**Solved**（48 步，rank = 1）

参考实现原文输出（`Solver4(rules).solve(...)`）：

```
status = solved
reason = 统一双半形起点及有界顶针/逐层追加循环
steps  = 48
```

### 尾部操作序列（步骤 38–47）

```
38 swap   → crcrcr--:Cu--cr--:cr--cr--:----cr--
39 base   → ------Cu
40 stack  → crcrcrCu:Cu--cr--:cr--cr--:----cr--
41 base   → --Cu--Cu
42 stack  → crcrcrCu:CuCucrCu:cr--cr--:----cr--
43 pin    → P-P-P-P-:------Cu:CuCu--Cu:cr------      ← 【一次 Pin，z0 全部变针】
44 base   → ----P---
45 stack  → P-P-P-P-:----P-Cu:CuCu--Cu:cr------
46 base   → --P-----                                  ← 【含针的单层上料】
47 stack  → P-P-P-P-:----P-Cu:CuCu--Cu:crP-----        ← 目标
```

**三个关键点**：

```
① 尾部有【一次真实 Pin】：它把 z0 整层变成针（P-P-P-P-）
② Pin 之后还要【两次堆叠含针的单层块】（----P--- / --P-----）
③ 也就是说：这条图需要「Pin + 含针上料堆叠」的组合，不是单一操作
```

### 对照我们的实现

我们在这条上判 `Unsolvable`（stage = tail）。参考实现的尾部包含**含针上料**的 Stack，
而我们的 `StackPredecessors` 只剥 1–2 层并要求上料合法 + 稳定 —— 单针块本身合法且稳定，
所以缺口更可能在：
`仅当上料整块合法才接受` 这一条之外的**Pin 之后仍能继续堆叠**的链式组合（`_tail` 递归里
`Stack` 与 `Pin` 交替的分支）。

---

## 4. 三个已知偏差的确认

### 4.1 4q4l「恰 1 次尾针紧确」

**成立。** 本图形就是 1 针见证（步骤 43）。

我们「2,002,457 条里 rank ≥ 1 = 0」的原因不是论文错，而是**我们的尾部只走 Stack**：
Pin 那一支在 `_tail` 里没有形成有效候选，于是把所有本该 1 针的图都当成 0 针（或判死）。

### 4.2 4q5l z4 保留晶双针见证

需要单独跑参考实现的 4q5l 见证才能确认。**本轮未做**（4q5l 数据 2.5 亿条，只做单例）。

### 4.3 「底部针」模板

**存在，但形态是「Pin 把 z0 变成针」，不是「z0 内容消失换针」。**
步骤 43 的 Pin 就产生 `P-P-P-P-`，随后在其上继续堆叠含针块。

⇒ 我们那 6,981 条的特征「z0 有针且正上方同列为空」正是这条链的产物形态。

---

## 5. 数据集口径（任务 5）

```
p4_l4/grouped/unswappable-shapes.bin      2,002,457
p4_l4/simplified/unswappable-shapes.bin   2,002,457
两者交集 1,858,615

p4_l5/grouped/unswappable-shapes.bin      251,177,410
```

**语义**：`grouped` / `simplified` 是**两种坍落（collapse）模式**下的搜索结果，
两份都以「不能由两个已知 half 交换得到」为筛选条件，因此**都应视为可制作**。

**验证口径**：应当用**同一坍落模式**的求解器分别验证两份；混用会把模式差异误判成失败。

**注意**：两份各 2,002,457 但交集只有 1,858,615 —— 说明有 14 万条只在其中一份里出现，
这是坍落模式导致的**集合差异**，不是重复数据。

---

## 6. 与我们实现的差距清单（按影响排序）

| # | 缺口 | 影响 |
|---|---|---|
| 1 | `inverse.pin_predecessors` 只做了简化版（没枚举源位置组合） | 尾部 Pin 支路几乎全失效 |
| 2 | `inverse.pin_families` 未实现（4q5l 专用快速族） | 4q5l 双针见证做不出 |
| 3 | `prefix_closure.stack_predecessors` 只剥 1–2 层，没做「无锚追加」闭包 | 深层尾部漏判 |
| 4 | `pin_constraints.pin_prefix_limits` 未实现 | 4q5l 搜索量大 |
| 5 | `inverse.cut_families` 未实现 | Cut 逆推不可用 |
