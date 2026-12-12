# 推理方 TMAM 求解器实测：hybrid 对应物与三个图形的尾部结构

> 2026-12-10。参考实现：`MengLeiFudge/shapezPathAnalyzer` @ **`5678a4a`（2026-12-08，最新）**，
> 拉到 `%TEMP%\spa6`（只读）。**未修改本仓库任何代码。**
> 指南：`docs/推理方最新的TMAM理论/TMAM指南-4q5l从底层机制到游戏落地.pdf`。
>
> **本文所有网格均为竖式图：z4 在最上、z0 在最下；单元格用两位码 `Cu` / `cr` / `P-` / `--`。**

---

## 第一部分：结论

### ① 有没有「拆 hybrid」这一步？

**没有「拆」这个动作，但「新增块集合」这个对应物存在。**

```
他们的分解（指南 §3.2「尾部逆堆叠」）：
   T  =  D  +  【顶部新增块】

   D 是「下半截」：每一列从底到顶的格子恰好是 T 同列的前缀（层号/类型/颜色完全一致）
   新增块 = T 比 D 多出来的部分，只含 N 和 P

判定 D 合法要同时满足三条：
   1. 每列 D 的非空格是 T 同列的前缀，且原层号、类型、颜色一致
   2. D 已【原位包含 T 中的全部晶体】
   3. T−D 的每块在 T 中触地，或至少有一格正下方被更低层非空格挡住
```

**关键差别**：他们的起点 A 与下半截 D **从来不含多余的块**，所以流程里根本不需要"拆"。
我们的 hybrid 是"先造出一个带多余结构的块，再拆掉"，这在他们的框架里被
「**只追加、不回头**」这条约束避免了。

---

## 第二部分：三个图形

### 图形 1：`Cu--P-P-:----P-Cu:--CuCuP-:--P-P---:crCuCuCu`

| 项 | 结果 |
|---|---|
| 判定 | **Solved** |
| 制造树节点 | 101 |
| 操作分布 | base 35 / stack 29 / rotate 17 / cut 9 / swap 5 / **pin 2** / crystal 4 |
| **尾部顶针** | **1 次**（总 pin 2 次：第 12 次在半形准备，第 92 次在尾部） |
| 尾部新增块 | **5 格** |

#### 起点 A（最后一次 swap #86 的结果）

```
      q0  q1  q2  q3
z4    --  cr  --  --
z3    --  cr  --  cr
z2    --  cr  cr  Cu
z1    Cu  Cu  cr  --
z0    --  P-  cr  --
```

#### 顶针前态 D（尾部 pin #92 之前）

```
      q0  q1  q2  q3
z4    --  --  cr  --      ← 辅助晶，顶针时随顶层整组截除
z3    cr  Cu  cr  --
z2    Cu  P-  cr  cr
z1    --  Cu  Cu  cr
z0    --  --  P-  cr
```

#### 顶针输出

```
      q0  q1  q2  q3
z4    cr  Cu  --  --
z3    --  P-  --  --
z2    --  Cu  Cu  --
z1    --  --  P-  --
z0    Cu  --  P-  P-
```

#### 尾部新增块（T − 顶针输出）

```
z1  q3 = Cu
z2  q3 = P-
z3  q2 = P-
z4  q2 = Cu
z4  q3 = Cu
```

#### D 的三项要素

```
· 保留晶体在 D 中的层号：
      q0 → z2（cr）        q1 → z3（cr）
      q2 → z3（cr）、z4（cr，辅助）    q3 → z0（cr）、z1（cr）、z2（cr）
· D 的 z4 放了：q2 一颗辅助晶（cr），顶针后被整组截除
· D 底层有针的列：q2（z0 = P-）
```

---

### 图形 2：`----P-P-:----P---:CuCuCu--:--P-P---:crCuCuCu`

| 项 | 结果 |
|---|---|
| 判定 | **Solved** |
| 节点 | 151 |
| **尾部顶针** | **1 次**（#146；另有 #76、#113 在准备阶段） |
| 尾部新增块 | **2 格** |

#### 起点 A（最后一次 swap #140 的结果）

```
      q0  q1  q2  q3
z4    --  cr  cr  --
z3    --  cr  Cu  cr
z2    --  cr  cr  --
z1    Cu  Cu  cr  Cu
z0    --  P-  cr  --
```

#### 顶针前态 D（尾部 pin #146 之前）

```
      q0  q1  q2  q3
z4    --  --  cr  cr      ← 两颗辅助晶
z3    cr  Cu  cr  Cu
z2    --  P-  cr  cr
z1    Cu  Cu  Cu  cr
z0    --  --  P-  cr
```

#### 顶针输出

```
      q0  q1  q2  q3
z4    cr  Cu  --  Cu
z3    --  P-  --  --
z2    Cu  Cu  Cu  --
z1    --  --  P-  --
z0    --  --  P-  P-
```

#### 尾部新增块

```
z3  q2 = P-
z4  q2 = Cu
```

---

### 图形 3：`--P-P---:--P-P---:--CuCu--:Cucr----:cr----Cu`（指南里的「两次尾针紧确」例）

| 项 | 结果 |
|---|---|
| 判定 | **Solved** |
| 节点 | 105 |
| **尾部顶针** | **2 次**（#103、#104，连续两次） |
| **尾部新增块** | **0 格** |

#### 第一次顶针前态 D₁（= 起点 A 本身）

```
      q0  q1  q2  q3
z4    --  --  cr  Cu
z3    --  --  cr  P-
z2    cr  --  cr  Cu
z1    Cu  cr  --  --
z0    --  Cu  Cu  --
```

#### 第一次顶针输出（= 第二次顶针前态 D₂）

```
      q0  q1  q2  q3
z4    --  --  --  P-
z3    cr  --  --  Cu
z2    Cu  cr  --  --
z1    --  Cu  Cu  --
z0    --  P-  P-  --
```

#### 第二次顶针输出 = 目标 T

```
      q0  q1  q2  q3
z4    cr  --  --  Cu
z3    Cu  cr  --  --
z2    --  Cu  Cu  --
z1    --  P-  P-  --
z0    --  P-  P-  --
```

**尾部新增块：空** —— 两次顶针恰好把 D₁ 抬成 T，**一格都不用堆**。

> 这条对我们价值最大：它是「纯双针、零堆叠」的紧确见证。
> 我们之前 4q5l 抽样里没有任何 rank ≥ 1 的样例，正是因为我们的 Pin 逆推支路不通。

---

## 第三部分：代码层面的三个回答

### 3.1 `_tail()` 里 `stack_predecessors()` 允许剥哪些格？

```python
# prefix_closure.py
def stack_predecessors(rules, target, *, grounded=False, limits=None, ...):
    heights = [max((z+1 for z, cell in column if cell[0]=='c'), default=0) for column in columns]
    close_stack_prefix(desired, heights, len(target.layers))       # 逐层把"无锚追加"纳入
    counts_min = [sum(z < height for z, _ in column) for column, height in zip(columns, heights)]
    for counts in product(*[range(required, min(len(column), limit)+1) ...]):
        original = {(z, q): cell for q, count in enumerate(counts) for z, cell in columns[q][:count]}
        source = rules.fold(original)
        if supported and not unanchored_additions(rules, desired, original):
            yield source
```

**解读**：

```
· 允许剥的格：每列【从底部起的一段前缀】，列与列之间高度可以不同（counts 逐列独立）
· 严格保留晶体：heights[q] 至少 = 最高晶体层 + 1 ⇒ T 的每一颗晶体都在 D 里
· 额外两条过滤：
    a) D 必须稳定且在 K 类
    b) "无锚追加"必须为空 —— T−D 里凡是【没有直接下挡】的块，都必须在 D 里预先存在
· limits 参数（= pin_prefix_limits）给每列一个上界，用来剪枝
```

⇒ **不是固定剥 1–2 层**，而是**逐列枚举前缀高度**，靠三条约束收窄。

### 3.2 `pin_families()` 如何把前态族压成有限候选？

```python
def pin_families(rules, target, check_output=True):
    # 每列：固定"前四层 + 顶层"的组合，只按【顶层晶体掩码】分类
    lower = fold(前四层)
    representative = fold(lower + 顶层全 cr)
    if pin(representative) != target: continue
    required = _required_cap_contacts(...)    # 哪些补晶必须保留
    for mask in allowed_mask .. 0:
        if 满足 required: yield PinFamily(lower, mask)
```

**压缩方式**：族 = `(前四层, 顶层晶体 4 bit 掩码)`，族内成员只差顶层那几个格的取值。

**实测族数量**（`len(list(pin_families(rules, T)))`）：

| 目标 | 族数量 |
|---|---|
| 图形 1 | **1** |
| 图形 2 | **0** |
| 图形 3 | **6** |

⇒ 图形 3 的 6 个族，正是"两次尾针"时每一步要枚举的候选集合——**很小，可以枚举**。

> 注意：图形 2 的族数为 0，但照样 Solved（走的是 Stack 逆推）。
> **族为 0 不等于无解** —— 我们的实现若按"族空即失败"来判，会误杀。

### 3.3 目标里的晶体有没有可能被"拆掉/搬走"？

**没有。** 三条证据：

```
· stack_predecessors：heights[q] ≥ 最高晶体层+1，且「无锚追加」里不许出现晶体
  ⇒ T 的晶体必须在 D 里
· append_noncrystal（_finish）："新增格不能含晶体"
· pin_predecessors：晶体只是【下移一格】，不是删除
```

唯一"消失"的晶体是 **D 里多出来的辅助晶**（放在 z4，顶针时随顶层整组截除）——
那是 D 自己的，不属于 T。所以：

> **T 的晶体在尾部阶段一粒都不会被拆走；被拆的永远是 D 里为顶针准备的辅助晶。**

---

## 第四部分：JSON

`artifacts/solver4/shape1-steps40.json` —— 图形 1 的前 40 步（id / op / param / inputs / result）。
全量 101 步可按同样方式导出。

操作分布（图形 1，101 步）：`base 35 / stack 29 / rotate 17 / cut 9 / swap 5 / pin 2 / crystal 4`。
`recipe.step_count = 101`；六槽指令条数需要走 `--instructions` 的电路编译路径，本轮未跑。

---

## 附：和我们实现的对照

| 项 | 他们 | 我们 |
|---|---|---|
| 尾部逆堆叠 | 逐列前缀枚举 + 无锚追加闭包 | 只剥 1–2 层 |
| 顶针逆推 | `pin_families`（4 bit 掩码分类，族数 0/1/6） | 简化版，支路基本失效 |
| T 的晶体 | 永不拆走 | 我们曾在 Stack 拆块时误删（已修） |
| 两次尾针 | 图形 3 实证（0 新增块） | 4q5l 未复现 |

---

## 第五部分：尾部新增块到底怎么算出来的

### 5.1 一句话

**新增块不是"算"出来的，是"减"出来的**：
先由 `stack_predecessors` 枚举出一个**每列都是目标前缀**的下半截 D，
新增块 = `T − Pin(D)`；再由 `append_noncrystal` 把这些格**按层**打包成上料块，从低到高堆。

### 5.2 三个步骤

**步骤 1：枚举下半截 D（`stack_predecessors`）**

```python
heights[q] = 该列最高晶体层 + 1          # 晶体必须全部留下
close_stack_prefix(desired, heights, H)  # 把"无锚追加"的层也抬进 heights
counts_min[q] = 该列在 heights[q] 以下的格数
for counts in product(*[range(counts_min[q], min(len, limit[q])+1)]):
    original = 每列取前 counts[q] 个格
    if in_support_class(source) and not unanchored_additions(desired, original):
        yield source
```

三条硬约束决定"哪些格必须留在 D 里"：

```
① 每列是【从底往上的前缀】（不能跳格）
② 晶体全保留：heights[q] ≥ 最高晶体层 + 1
③ 无锚追加为空：T 里凡是【正下方没有格】的块，必须在 D 里预先存在
   （否则它没法通过堆叠产生 —— 堆上去会掉）
④ 另外 D 自己必须稳定且在 K 类
```

**步骤 2：用顶针把 D 抬到"接近 T"**

`Pin(D)`：整列上移 1 层、z0 按删前掩码补针、删掉触顶的晶体融合组。
这一步顺带把 D 里为顶针准备的**辅助晶**（放在 z4）整组删掉。

**步骤 3：算差额并按层打包（`append_noncrystal`）**

```python
delta = T − Pin(D)
if delta 里含晶体: return None          # 新增块只能是 N / P
if 存在 (z,q) ∈ delta 且 z ≤ tops[q]: return None   # 必须在各列当前顶之上
for z in 0..H-1:                         # 从低到高
    row = delta 在第 z 层的格
    if row 全空: continue
    source = stack(source, base(row))    # 该层所有 delta 格打成【一块】上料
    if source.result != fold(expected): return None   # 真实回放核对
```

⇒ **打包单位是"层"**：同一层上所有新增格构成一块上料；
顺序固定为**自低向高**；每一步都用真实 `Stack` 复核。

### 5.3 图形 1 的完整走查

**Pin(D) 之后的下半截**（这是 T 的前缀）：

```
      q0  q1  q2  q3
z4    cr  Cu  --  --
z3    --  P-  --  --
z2    --  Cu  Cu  --
z1    --  --  P-  --
z0    Cu  --  P-  P-
```

**目标 T**：

```
      q0  q1  q2  q3
z4    cr  Cu  Cu  Cu
z3    --  P-  P-  --
z2    --  Cu  Cu  P-
z1    --  --  P-  Cu
z0    Cu  --  P-  P-
```

**逐列比对，找出多出来的格**：

| 列 | 前缀到哪 | T 多出来的格 |
|---|---|---|
| q0 | z4（cr 在顶） | 无 |
| q1 | z4（Cu 在顶） | 无 |
| q2 | z1（P-） | z2 = Cu、z3 = P-、z4 = Cu |
| q3 | z0（P-） | z1 = Cu、z2 = P-、z4 = Cu |

**按层打包（自低向高，实测结果）**：

```
第 z1 层：q3 = Cu                   → 一块（1 格）
第 z2 层：q3 = P-                   → 一块（1 格）
第 z3 层：q2 = P-                   → 一块（1 格）
第 z4 层：q2 = Cu, q3 = Cu          → 一块（2 格）
```

**共 4 块、5 格** —— 与实测 `added` 完全一致：
`z1 q3 = Cu`、`z2 q3 = P-`、`z3 q2 = P-`、`z4 q2 = Cu`、`z4 q3 = Cu`。

> 对照检查：`z2 q2 = Cu` 在 Pin 输出里**已经存在**（`--CuCu--` 的 q2 就是 Cu），所以不进新增块。
> 这正是"前缀"的含义 —— D 已有的格永远不会被重复追加。

### 5.4 为什么这套办法不需要"拆块"

```
· D 是 T 的【前缀】⇒ D 里不可能有"T 不需要的结构"，所以没有东西要拆
· 唯一被删的东西是 D 自己在 z4 放的辅助晶 —— 它属于 D，不属于 T
· 新增块只往各列顶端追加，不回头改任何已有格
```

这和我们 hybrid 的区别就在这：我们是"先造多余结构再拆"，他们是"从不造多余结构"。

---

## 第六部分：枚举到底有多贵（实测计数）

### 6.1 三个图形的实测尝试次数

办法：给 `Solver4` 打桩，统计 `_start` / `_tail` 调用次数与 `stack_predecessors` 产出的候选数。

| 图形 | 判定 | `_tail` 调用 | **Stack 候选** | 耗时 |
|---|---|---:|---:|---:|
| 1 | solved | 1 | **4** | **43.5 ms** |
| 2 | solved | 91 | **111** | **336 ms** |
| 3（两次尾针） | solved | 136 | **306** | **880 ms** |

⇒ **是枚举，但量级是"几百次"，不是"几百万次"**；单例亚秒级。

### 6.2 每个候选 D 要做四件事

```
① fold(original)                    把"每列取前 counts[q] 个格"折成一个 Shape     O(格数)≈20
② in_support_class(source)          建粘连组 + 支撑图，判断是否在 K 类              O(格数)
③ unanchored_additions(desired, D)  求差集、分组，找出"没有直接下挡"的块            O(格数)
④ _start(D)                         两个切向：minimal_start → 两半判据 → 交换
     └ 若成功：_finish 逐层 Stack      每层一次真实坍落（这是真正的开销）
```

**前 ③ 步都很便宜**（纯位/组运算）；**贵的是第 ④ 步里的真实 `Stack` 回放**——
每追加一层就跑一次完整坍落。图形 3 的 880 ms 基本都花在这里，而不是枚举。

### 6.3 为什么不会爆炸

```
① counts 的区间本来就窄
     heights[q] 由"最高晶体层+1"和"无锚追加闭包"抬高 ⇒ counts_min 通常贴着上界
     实测：三个目标的候选只有 4 / 111 / 306

② 三道过滤器每一道都能砍掉大部分
     D 必须稳定 → 在 K 类 → 无锚追加为空

③ 递归深度有硬上界
     p_min(T) ≤ b(T) ≤ H − 2（指南 §3）
     4q5l ⇒ 最多 3 层

④ 顶针逆像用族压缩
     pin_families 把候选压成 (前四层, 顶层晶体 4 bit 掩码)
     实测族数：0 / 1 / 6
```

### 6.4 但最坏情况仍不可忽视

指南自己写明了：

> $b(T)$ 是**搜索深度界，不是运行时间界**。同一父目标的物理逆像族可达 $2^{24}$ 量级，
> 族的实际成员数还要乘上顶盖掩码的选择，**候选数量仍可能很大**。

⇒ 结论：**典型目标几百次、亚秒级；最坏情况仍可能很大**。
这也正是 R3 要用 229 行 ROM 表把候选在生成阶段就砍掉的原因。

---

## 第七部分：229 行 ROM 表 ≈ 我们的「条件表」吗？

### 7.1 相同的地方

```
· 都是有限的局部查表：输入一个局部特征向量，输出一个结论
· 都是把"无穷多种图形"压成常数规模的条目
· 都能在生成阶段就砍掉候选，而不是靠搜索
```

### 7.2 关键差别：**完备 vs 经验**

| | 他们的 229 行表 | 我们的条件表（如 StructuredHybrid 的 rule） |
|---|---|---|
| 键 | **单列列词**（5 格：`--`/`Cu`/`P-`/`cr`） | 若干特征（层、象限、是否有晶…） |
| 值 | **来源见证**（顶针逆推时该目标列对应的前态列） | 一个构造动作 / 一个判定 |
| 覆盖 | **完备**：475 种合规单列全覆盖 | 不完备：命中即返回，漏了就 `unknown` |
| 冲突 | 无（一个键一个值） | 有（规则有优先级、会互相覆盖） |
| 来源 | **枚举 + 规则 A 过滤系统性生成** | 人工总结 + 案例驱动 |

### 7.3 我实测验证了「475」这个基数

```
枚举 5 层列词（4 符号）并用 CornerBuilder.admissible 过滤：
    476 种（含全空）
去掉全空 ⇒ 475 种  = 无晶 143 + 含晶 332
```

**与指南完全一致**（§4.1：「475 种合规非空单列，其中无晶列 143 种、含晶列 332 种」）。

⇒ 说明这张表是**由枚举系统生成**的，不是手写的经验规则。

### 7.4 229 这个数字我对不上

我按「目标列 → 该列在顶针逆推中的所有来源列」去重，得到 **190**，不是 229：

```
targets 475 / predecessors 1520 / distinct source columns 190
```

差 39，说明 ROM 的键**不止"列词"一个维度**（可能含相邻列信息、按桶拆分，或把
"无来源"也算一行）。要精确对上需要看生成脚本（在 `circuits/`，本轮 sparse checkout 未取）。

### 7.5 结论

```
· 形似：都是"局部特征 → 结论"的有限表
· 神不同：他们的是【完备枚举表】，我们的是【带优先级的经验规则表】
· 借鉴价值：把我们的"规则集"升级成"按列词键的完备表" —— 这正是 pin_families 该有的形态
```

---

## 第八部分：找到 229 行表的生成脚本了

文件：`shapez2_tmam/circuits/pin_source_table.py`（4.5 KB，本轮已取到 `artifacts/pin_source_table.py`）

### 8.1 它的键与值

```
输入（地址）：
   ground = 目标底格是否为针（1/0）
   count  = 去掉底部新增针后，保留的普通格与针的总数（0..4）
   slot   = 桶内槽位（0..19）

输出（数据）：
   pattern = q0..q3 四格控制字，每格三态：
              Cu = 空
              Ru = 保留的普通格或针
              Su = 晶体
```

**所以这张表存的是「四位控制字」，不是「列词」。**

### 8.2 分桶方式（`SOURCE_PATTERNS`）

```python
SOURCE_PATTERNS = tuple(tuple(tuple(
    (keep_mask, crystal_mask)
    for word in product(range(3), repeat=4)      # 0=空 1=保留 2=晶体
    if (word[0] != 0) == occupied and word.count(1) == count
) for count in range(5)) for occupied in (False, True))
```

实测量：

```
occupied=0  桶长 [8, 12, 6, 1, 0]     → 8 页
occupied=1  桶长 [8, 20, 18, 7, 1]    → 13 页
合计 81 个控制字 → 21 页（每页 5 个控制字，存成一个五层常量图形）
```

⇒ **控制字空间是 3⁴ = 81，被完整枚举**（这正是"完备"的含义）。

### 8.3 为什么我之前算出 190 而不是 229

```
我按「目标列词 → 来源列词」去重  ⇒ 190
表实际按「(ground, count, slot) → 四位控制字」 ⇒ 81 个控制字 / 21 页
```

**两者不是一个量纲**：229（或 58）是整块 ROM 的**行数口径**（含地址页、桶外槽、以及
精确版额外存的"保留格掩码"），不是"控制字个数"。

### 8.4 结论：它确实就是"条件表"，但属于**完备枚举型**

```
· 形：一张 (地址) → (四位控制字) 的常量表 —— 和"条件表"完全同构
· 神：它枚举完了整个 3⁴ 控制字空间，没有遗漏、没有优先级、没有"未覆盖"
· 我们的条件表：枚举的是"人观察到的形态"，会漏
```

⇒ 正确的借鉴不是"把规则写成表"，而是：
**先把状态空间压到可枚举的规模（这里是每列 4 格三态 = 81），再全量枚举成表。**
