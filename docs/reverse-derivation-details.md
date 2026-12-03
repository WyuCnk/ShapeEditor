# 逆推算法细节（读源码后）

> 2026-11-30。仓库已重新拉取到 `%TEMP%\spa4`（sparse checkout `shapez2_tmam/synthesis`）。
> 本文**全部来自源码**，不再是我按物理推的。

---

## 1. 三个逆推算子

| 文件 | 函数 | 作用 |
|---|---|---|
| `inverse.py` | `pin_predecessors(rules, target)` | **Pin 逆像**（通用，任意 (n,H)） |
| `inverse.py` | `pin_families(rules, target)` | Pin 逆像的**族化版**（限 4q5l，性能优化） |
| `inverse.py` | `cut_families(rules, target)` | **Cut 逆像**（限 4q5l） |
| `pin_constraints.py` | `pin_base_possible` / `pin_image_matches` / `pin_prefix_limits` | 预检与剪枝 |

---

## 2. `pin_predecessors`：Pin 逆推的完整步骤

```python
def pin_predecessors(rules, target):
    desired = cells(target)

    # ① 贴地晶体 ⇒ 无前态
    if any(cell[0] == 'c' for cell in target.layers[0]): return

    # ② 目标晶体下移一格 = 前态的强制晶体位置
    forced = {(z-1, q): cell for (z,q), cell in desired.items() if cell[0]=='c'}

    # ③ 禁用区：强制晶体的上下左右不能再放晶体（会融合）
    forbidden = set(forced) ∪ {(r±1,q), (r,q±1)} for (r,q) in forced

    # ④ 每列独立枚举
    for q in range(n):
        surviving = {r: cell for (r,column),cell in forced.items() if column==q}
        new_pin   = desired.get((0,q)) == PIN          # 目标 z0 是针 ⇒ 前态 z0 非空
        retained  = [(z, row[q]) for z,row in enumerate(target.layers)
                     if row[q] != EMPTY and not crystal and not (z==0 and new_pin)]
        available = [r for r in range(height-1) if r not in surviving]

        for sources in combinations(available, len(retained)):     # 保留格落回哪些源位置
            if not _sources_fit(sources, retained, surviving): continue
            fixed = surviving ∪ {sources → retained cells}
            # 其余位置：顶层可选 EMPTY/Cu/PIN（补回被删的触顶晶体）
            #           其他层只能 EMPTY 或 'cr'（临时晶体）
            for column in product(*domains):
                if (column[0] != EMPTY) == new_pin and admissible(column):
                    columns.append(column)
        if not columns: return

    # ⑤ 组合后必须【真实回放】核对
    for columns in product(*candidates):
        source = fold(cells)
        if source is not None and rules.pin(source) == target:
            yield source
```

### 2.1 `_sources_fit` —— 唯一的时间/落点约束

```python
def _sources_fit(sources, retained, forced):
    """抬升后只能向下落，且保留 N/P 不能穿过同列保留晶体。"""
    return all(z <= r + 1 and not any(z <= crystal <= r for crystal in forced)
               for r, (z, _) in zip(sources, retained))
```

含义：保留格在目标里位于第 `z` 层，它的源位置在 `r` 层 ⇒ 抬升后（r+1）只能往下落到 z，
所以必须 `z ≤ r+1`；且下行路上不能被同列的保留晶体挡住。

### 2.2 这就回答了"还原成顶针前的形状"

```
· 目标晶体 → 前态下移一格
· 目标的非晶格 → 前态在某源位置（可高于目标，靠抬升后下落）
· 前态顶层 → 可以补回被打碎的晶体（'cr'），这正是"顶破水晶塔"的前态
· 前态 z0 有无格 → 由目标 z0 是否为针决定
· 最后必须 pin(source) == target（真实物理回放）
```

**注意**：`'cr'` = 红色晶体（标签无所谓，只判结构）。

---

## 3. `pin_families`：4q5l 的族化版本

```python
def pin_families(rules, target, check_output=True):
    if not pin_base_possible(target): return
    for q in range(4):
        target_column = 5 格
        forbidden = 邻列强制晶体掩码（防融合）
        retained  = 目标该列非晶格（去掉 z0 新针）
        candidates = [pin_column_at(target_column, slot) for slot in 0..19]
        ...
    for selected in product(*columns):
        lower = 前四层
        capped = allowed_mask            # 哪些列顶层可以补晶体
        representative = fold(lower + 顶层全 cr)
        if pin(representative) != target: continue
        required = _required_cap_contacts(...)   # 哪些补晶必须保留（否则落点会变）
        for mask in allowed_mask .. 0:
            if 满足 required: yield PinFamily(lower, mask)
```

**`PinFamily` = （前四层, 顶层晶体掩码）**，族内成员共享同一个顶针输出。

### 3.1 `SOURCE_PATTERNS`：唯一的"表"，但是生成的控制字表

```python
SOURCE_PATTERNS = tuple(
    tuple(
        tuple((keep_mask, crystal_mask)
              for word in product(range(3), repeat=4)      # 0=空 1=保留NPC 2=C
              if (word[0] != 0) == occupied and word.count(1) == count)
        for count in range(5))
    for occupied in (False, True))
```

- **不是形状目录**：每桶只有"4 位控制字"（哪层是源、哪层是补晶），桶长 ≤ 20；
- 由 `product` 现场生成，不是预编译常量表；
- 只用于 (4,5) 的快速选址（电路实现共用）。

---

## 4. `cut_families`：Cut 逆推

```
目标只占前半（否则先旋转到标准方向）
每列：
   forced   = 目标该列的晶体（保留晶体不动）
   retained = 目标该列非晶格
   for sources in combinations(range(H), len(retained)):
       要求 sources 不与 forced 冲突、且 z ≤ r（不能抬升）
       空位可填 EMPTY 或 'cr'
组合后：
   groups = 晶体融合组
   removable = 不含目标晶体的分量     ← 这些是可以被切掉的那一半触发的
   for flags in product((False,True), repeat=len(removable)):
       live = 删掉被选中的分量
       若 collapse(live) == target ⇒ yield CutFamily(source, deleted)
```

**这就是"切掉半边靠跨缝融合删晶体"的逆推**：枚举哪些融合分量被删、哪些保留。

---

## 5. rank（尾针）逆推

`solver4.py` 里：

```python
pin_bound = min(clayers[0], max(0, clayers[-1]-1))
if H in (4,5): pin_bound = min(pin_bound, 2 if 4 in clayers else 1)
_tail(T, remaining_pins=pin_bound)
```

`_tail` 每递归一次 `remaining_pins - 1`，且：
- `remaining_pins <= 0` ⇒ 停；
- `lowest == 0` ⇒ 停（贴地晶体，见 §2 ①）。

**多次顶针**：4q5l 的 z4 保留晶需要 2 次，路径是

```
T --pin_predecessors--> T1 --pin_predecessors--> S,  每次都用真实 pin 核对
```

搜索量 = 候选数 × 深度 ≤ `pin_bound`，有界。

---

## 6. 与我们实现的对应

| 理论 | 我们 | 差距 |
|---|---|---|
| `pin_predecessors` | 无（我们的顶针是**正向生成**前态，不是逆推） | 我们缺"逆推"这条路 |
| `pin_families` + `SOURCE_PATTERNS` | 无 | 4q5l 的快速版 |
| `cut_families` | 无 | 我们只在正向构造切法 |
| `pin_bound` / `lowest==0` | 无 | 可立刻接入做剪枝 |

**最重要的认识**：他们**正逆两个方向都有**——
正向构造（corners.py 的 admissible/构造）+ 逆向搜索（inverse.py），
最后都靠 **真实物理回放** 收口。我们只有正向构造。
