# 两个细节：拆块逆推 & 填充前的抬升

> 2026-11-30。全部来自源码（`%TEMP%\spa4\shapez2_tmam\synthesis`）。
> 文件：`prefix_closure.py`（拆 Stack）、`inverse.py`（拆 Pin）、`supported_column.py`（抬升/填充/恢复）。

---

## 一、拆掉普通形状：`stack_predecessors`

### 1.1 核心思想

**拆多少**不是猜的，由三条约束决定：

```
① 晶体不能由 Stack 生成 ⇒ 下料必须保留到【该列最高晶体层】
② 下料必须稳定且在 K 类
③ 「无锚追加」的块必须预置在下料里
```

### 1.2 算法

```python
def stack_predecessors(rules, target, grounded=False, limits=None):
    columns = 每列的 (z, cell) 序列
    heights = [该列最高晶体层 + 1 (无晶体则 0)]        # ← ① 的体现

    # 对 n=4：从上到下把"缺少下挡的新增块"纳入保晶前缀
    close_stack_prefix(desired, heights, len(target.layers))

    counts_min = [该列在 heights[q] 以下的格子数]
    for counts in product(*[range(counts_min[q], min(len(col), limit[q])+1)]):
        original = 每列取前 counts[q] 个格          # ← 候选下料
        source = fold(original)
        if source and in_support_class(source, grounded) \
           and not unanchored_additions(rules, desired, original):
            yield source                              # ← ② ③
```

**所以"拆掉哪些普通格"= 每列保留多少格**，枚举范围是
`[最低晶体层以下全部, min(列长, limit)]`，靠 ②③ 过滤。

### 1.3 `unanchored_additions` —— 最关键的那条约束

```python
def unanchored_additions(rules, desired, lower):
    """找出没有【直接下挡】的新增块；这些块的每一格都须预置在下料。"""
    delta = desired − lower                       # 目标比下料多出来的格
    # n=4 且纯普通格走快路径：逐行判断"这一块需不需要下挡"
    if n==4 and 全是普通格:
        for 每行 z: forced.update({(z,q) | addition_needs_lower(...)})
        return forced
    # 否则按粘连组分组：整组都没有下挡 ⇒ 整组强制
    for block in groups(delta):
        if not any(z==0 or (z-1,q) in desired for z,q in block):
            forced.update(block)
    return forced
```

**直白说**：

```
新加的格如果下面没东西撑着（悬空），它就会掉下来 —— 除非它在【下料里早就存在】。
所以这类"悬空新增块"必须先在下料里建好，再作为整体被保留。
```

⇒ 逆推时把它们从"要拆的块"里排除掉，这就是"拆块"与"留块"的判据。

### 1.4 对应的物理事实

Stack 是「上料从 z+H+1 掉下来」，所以：
- 掉下来的块**不会自己悬空**（都会落到某个支撑上）；
- 因此目标里那些**看起来悬空、且下料里没有**的格，不可能是 Stack 带来的 ⇒ 必须在更早的阶段（Pin/Cut）就存在。

这条约束把"哪些格可能是上料带下来的"缩得很小。

---

## 二、拆掉顶针：`pin_predecessors`

### 2.1 "拆针"的判据就一行

```python
new_pin = desired.get((0, q)) == PIN
...
if (column[0] != EMPTY) == new_pin:    # ← 唯一的针判定
```

```
目标 z0 是针  ⇒ 前态 z0 必须【非空】（针是补出来的，前态那格是普通格/晶体）
目标 z0 不是针 ⇒ 前态 z0 必须【空】（前态有格就会补针，多出一枚）
```

**这就是"拆掉顶针"的全部判断**——不需要别的启发式。

### 2.2 其它格的"拆"

```python
# 晶体：目标晶体下移一格
forced = {(z-1, q): cell for (z,q),cell in target if cell[0]=='c'}

# 非晶格：为每个保留格选一个【源位置 r】
for sources in combinations(range(H-1) 中不在 forced 的位置, len(retained)):
    if not _sources_fit(sources, retained, forced): continue
```

`_sources_fit`：
```python
z <= r + 1                          # 抬升 1 层后只能往下落，不能往上
and not any(z <= crystal <= r)      # 下行路上不能被同列晶体挡住
```

**所以"拆"= 把保留格放得比目标更高**（`r ≥ z`），让它在 Pin 抬升后掉回来。

### 2.3 顶层补回晶体

```
top 行：可选 EMPTY / 普通格 / PIN（顶层要能补回被打碎的晶体）
其他层：只能 EMPTY 或 'cr'（临时晶体）
```

最后必须 `rules.pin(source) == target` 真实核对。

---

## 三、填充水晶塔前的抬升：`_normalize`

### 3.1 `gaps()` —— 找所有"晶体下洞"

```python
def gaps(column):
    """返回 (晶体层 z, 它下方最近的【材料层】lower)。"""
    result, below = [], -1
    for z, cell in enumerate(column):
        if z and cell[0]=='c' and column[z-1]==EMPTY:
            result.append((z, below))     # below 可能是 N/C/P，不限普通格
        if cell != EMPTY:
            below = z
    return result
```

**注意 `below` 的含义**：是该晶体**下方最近的任何材料**（不一定是普通格），
初始为 `-1`（下方没有材料 ⇒ 落到地面）。

### 3.2 `_normalize()` —— 抬升算法就这四行

```python
@staticmethod
def _normalize(core):
    raised, drops = list(core), []
    for z, lower in gaps(core):
        raised[z-1], raised[lower] = raised[lower], EMPTY   # 把那枚材料抬到晶体正下方
        drops.append(Drop(z-1, lower))                      # 记录它将来要落回 lower
    return raised, drops
```

**逐字解释**：

```
· z-1 = 晶体正下方那一格（原本是空的）
· lower = 该晶体下方最近的材料所在层
· 把那枚材料从 lower 抬到 z-1（交换），lower 变空
· 记一条 Drop：这枚材料以后要从 z-1 落回 lower
```

⇒ 这就是论文算法 1「把下方最近的普通格抬到晶体正下方」的**精确实现**，
而且**一次处理所有 gap**（`for z, lower in gaps(core)`）。

### 3.3 填充：`_regular`

`_normalize` 之后得到的是"晶体都有下邻"的核心列，再交给 `_regular` 用
**构造 A（紧列）** 逐层堆 + 结晶 —— 即"填充水晶塔"。

### 3.4 恢复：`_restore_intervals` —— 分两种

```python
for z, lower in gaps(core):
    # 情况 1：三连晶（core[z:z+3] 全是晶体）⇒ 环下落
    if z+3 <= len(core) and all(core[z:z+3] 都是晶体):
        raised[z-1], raised[lower] = raised[lower], EMPTY
        drops.append(Drop(z-1, lower, z))       # 带 crystal_base
        continue
    # 情况 2：否则【级联】——反复把更下方的材料抬上来
    level = z-1
    while True:
        raised[level], raised[lower] = raised[lower], EMPTY
        drops.append(Drop(level, lower))
        if lower == 0 or raised[lower-1] != EMPTY: break
        level, lower = lower-1, next(更下方的材料层)
```

然后按 `drops` **从高到低**逐个恢复：
`_ring_drop`（环下落，三连晶）或 `_weak_drop`（弱落，普通格）。

### 3.5 两个配套算法

| 函数 | 对应论文 |
|---|---|
| `_clear_bottom(core)` | **算法 6 第一步 底块提升**：`while 最底两层非空` → 找 first/gap/upper → 整块上移 |
| `_batch(source, drops, deleted)` | **构造 H**：bridge 列（removed 层放 `cr`）+ 针槽列（source 层放 `PIN`）+ 纯晶列 → `pin` → `cut` |

---

## 四、小结：三个"怎么判断"

| 问题 | 判据 |
|---|---|
| 拆掉哪些普通形状（Stack 逆推） | 每列保留到**最高晶体层**；**无锚新增块**必须预置在下料里；下料须稳定且在 K 类 |
| 拆掉顶针（Pin 逆推） | `(前态 z0 非空) == (目标 z0 是针)` —— 就这一行 |
| 填充前抬升哪些块 | 每个 `gaps()` 的 `(z, lower)`：把 `lower` 的材料与 `z-1` 交换；三连晶走环下落，否则走级联弱落 |
