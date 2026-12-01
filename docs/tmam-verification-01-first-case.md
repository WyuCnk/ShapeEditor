# TMAM 验证：第一例失败图形已定论（结论 B）

> 2026-12-01。用**推理方的 Python 参考实现**（`shapez2_tmam/synthesis/solver4.py`）实测。
> 结论：**图形可制作**，我们的移植缺 `minimal_start`。

---

## 1. 决定性实验

```
目标（4q4l）：Cu--crCu:CuCu--Cu:crCuCu--:P-------
      逐列(底→顶)：q0=TTcP  q1=.TT.  q2=c.T.  q3=TT..
      晶体层：只有 z2（q0）
```

用推理方的参考实现跑：

```python
from shapez2_tmam.synthesis.physics import Rules
from shapez2_tmam.synthesis.solver4 import Solver4

rules = Rules(4, 4)
t = rules.parse('Cu--crCu:CuCu--Cu:crCuCu--:P-------')
r = Solver4(rules).solve(t)
# → status = solved
#   reason = 统一双半形起点及有界顶针/逐层追加循环
#   45 步完整配方，最终 result 逐格等于目标
```

**⇒ 结论 B 成立**：数据集里这条是**可制作**的，我们判 `Unsolvable` 是实现缺口，不是数据集口径问题。

---

## 2. 参考配方（45 步）的结构

整条链分三段：

```
① 造左半（步骤 0–11）   两层 base → 结晶 → 旋 → 切 → 拼 → 旋
② 造右半（步骤 12–19）  逐层堆普通格 → 旋
③ 交换 + 尾部（20–44）   swap → 再 swap → 【4 次单层 Stack 追加】
```

### 关键在尾部（步骤 36–44）

```
36 swap    → Cu--cr--:CuCu----:cr------            （交换起点，3 层）
37 base    → ------Cu
38 stack   → Cu--crCu:CuCu----:cr------            ← 追加 1 层
39 base    → ------Cu
40 stack   → Cu--crCu:CuCu--Cu:cr------            ← 再追加 1 层
41 base    → --CuCu--
42 stack   → Cu--crCu:CuCu--Cu:crCuCu--            ← 再追加 1 层（两块）
43 base    → P-------                              ← 【含针的单层块】
44 stack   → Cu--crCu:CuCu--Cu:crCuCu--:P-------   ← 追加含针层
```

**两个重要事实**：

```
① 最后一步不是 Pin，而是【Stack 一个含针的单层块】P-------
   （针不粘连，可以整块堆上去）
② 尾部一共 4 次单层追加 —— 这正是 predecessors / stack_predecessors 的产物
```

---

## 3. 诊断：我们缺什么

对照源码里 `_start` 的分支：

```python
def _start(self, target):
    tall = self.rules.height > 5
    for prefix in (self.predecessors(target) if tall else (target,)):
        for start in range(2):
            src = prefix if tall else minimal_start(self.rules, target, start)
            if src is not None:
                found = self.constructor.paired_halves(src, start)
```

- `H = 4 ≤ 5` ⇒ **不走 predecessors**，直接 `minimal_start(target, start)`；
- `minimal_start` 负责**把目标削到"两半各自都能稳定"的最小起点**。

我们的实现：

```
stage=start 失败占 59.6%，即 _start 里 paired_halves 一直失败
```

⇒ **`minimal_start` 是我们移植里最可能没做对的那个函数。**

它内部做的事（源码已读）：

```
1) 每列取 heights[q] = 最高晶体层 + 1
2) 对每一对相邻列（两种切向各两对）：
     用 _crystal_witnesses 找含晶区间的最低支撑见证，
     若某列高度 ≥ 见证 ⇒ 这个切向不可用
     否则把 heights 抬到见证高度
3) 从上到下逐层：
     plain_anchor_height(...)     普通格作为锚点抬高 heights
     advance_stack_height(...)    按行状态推进
     plain_support_missing(...)   一旦缺支撑 ⇒ 该切向失败
4) 返回 fold(heights 以下的格)
```

**核心直觉**：把"顶层没事干、还妨碍两半稳定"的格削掉，让交换起点变得更矮、更容易拆两半。

---

## 4. 下一步（我建议的验证策略）

### 4.1 先做「参考实现 ↔ 我们」的差分

```
· 语料：4q4l 的 unswappable-shapes.bin（2,002,457 条）
· 方法：抽样 2 万条，两边各跑一次
· 只比对三件事：status（solved/unsolvable）、rank、第一条失败
· 目标：把 288,315 个失败按"缺哪个函数"聚类，而不是逐个人肉看
```

Python 侧跑 2 万条大约几分钟（纯 Python，单线程）。可行。

### 4.2 然后补 `minimal_start`

补完后重跑：

```
ShapeEditor.Tests.exe --solver4 bin --file ...p4_l4... --expect-producible --mode failfast --threads 8
```

看首个失败是否后移。

### 4.3 验收口径（保持不变）

```
· 4q4l 全量 0 失败
· 与暴力 BFS 在 4q1l / 4q2l 上逐条相等（已达成）
· 每条 solved 的配方能被 ShapePhysics 真实回放
```

---

## 5. 本条图形的价值

```
· 它是 4q4l 与 4q5l 全量【同一 index 24,576】命中的同一个失败点
  ⇒ 修好它，很可能同时推进两个规格
· 它的配方只用到了「两层 base + 结晶 + 切 + 交换 + 单层堆叠」，
  没有用到 Pin —— 说明我们的缺口不在顶针，而在起点削减与单层追加
```

建议把它固化成回归用例：

```
Case: 4q4l/index-24576
  target = Cu--crCu:CuCu--Cu:crCuCu--:P-------
  expect = solved
  replay = 45 步（配方见 docs/solver4-report.md 附录）
```

---

## 6. 差分验证结果（1328 例，100% 误判）

用推理方参考实现对**我们判失败的图形**抽样重跑：

| 样本 | 来源 | 参考实现判可做 | 我们判不可做 |
|---|---|---|---|
| 300（前 300 条） | `4q4l-expect-200k-failures.csv` | **300** | 300 |
| 1028（等距抽样） | 同上（共 25,697 条失败） | **1028** | 1028 |

```
合计 1328 / 1328 —— 我们的 Unsolvable 【全部是误判】
```

**推论**：

```
· 数据集口径问题（A）排除：不是"数据集含不可制作图形"
· 失败全部来自实现缺口（B）
· 且不是个别边缘情况，而是系统性缺口 —— 抽样里没有一条是我们判对了的
```

---

## 7. `minimal_start` 的实现规格（从源码反推）

```python
def minimal_start(rules, target, start):
    if any(not admissible(column) for column in target 的四列): return None
    heights[q] = 该列最高晶体层 + 1（无晶体则 0）
    if 全部为 0:                      # 无晶体
        return fold({格子 | z == 0})  # 只要地面一层
    pairs = ((start, start+1), (start+2, start+3))   # 两条切线对应的两对列

    # ① 用"含晶区间的最低支撑见证"抬高 heights
    for (q, r) in pairs:
        for (wq, wr) in _crystal_witnesses(columns[q], columns[r]):
            if heights[q] >= wq or heights[r] >= wr: continue
            if wq == wr == 6: return None        # 两侧都没有见证 ⇒ 该切向不可用
            if wq <= 5: heights[q] = max(heights[q], wq)
            if wr <= 5: heights[r] = max(heights[r], wr)

    # ② 从上到下逐层推进 heights
    for z in range(H-1, -1, -1):
        row = _row_states(desired, z, added)     # 每列的 0/1/2/3/4 状态
        for (q, r) in pairs 中两列都不是晶体的:
            for (own, neighbor) in ((q,r),(r,q)):
                heights[own] = plain_anchor_height(heights[own], heights[neighbor], z+1, row[own], row[neighbor])
        delta = tuple(state if heights[q] <= z else 0 ...)
        heights = [advance_stack_height(...) for q in range(4)]
        for (q, r) in pairs:
            if plain_support_missing(heights[q], z+1, row[q], row[r]) or 对称: return None

    return fold({格子 | z < heights[q]})
```

### 依赖的五个小函数（都在 `row_support.py`）

```
_unsupported(pin, ordinary, near_anchor, far_anchor, bridge)
    = pin | (ordinary & !near_anchor & !(far_anchor & bridge))

addition_needs_lower(cell, left, right, opposite)   状态：0无/1普通无档/2普通有档/3针无档/4针有档
    = _unsupported(cell==3, cell==1, left==2 or right==2, opposite==2, left==1 or right==1)

advance_stack_height(height, row_height, ...)  若需要下挡 ⇒ 返回 row_height，否则不变

plain_anchor_height(height, partner_height, row_height, cell, partner)
    若 height 在 row_height 之下、cell 是"普通"、partner 是"有档普通"、且 partner_height ≥ row_height
    ⇒ 把 height 抬到 row_height

plain_support_missing(height, row_height, cell, partner)
    = height >= row_height & cell == 普通无档 & partner 既不是有档普通也不是针
```

### 语义（一句话）

> **把"顶层还挡着两半各自稳定"的普通格削掉，把"需要锚点"的列抬高，
> 直到每个切向下的两半都能独立稳定；削不到的列就报该切向不可用。**

这正好解释第一例：目标有 4 层，但交换起点只需 3 层，顶层那枚针的层是**最后用 Stack 追加**的。

---

## 8. 我建议的验证节奏

```
第 1 步（主智能体）：实现 minimal_start + 五个小函数
第 2 步（我）：用 1328 条已知误判做回归 —— 必须全部转成 solved
第 3 步（我）：4q4l 全量重跑，看 288,315 降到多少
第 4 步（我）：对剩余失败再做差分抽样，确认是否还有第二类缺口
第 5 步：4q4l 收敛到 0 后，才碰 4q5l
```

---

## 9. 我做的代码改动（2026-12-01）

### 9.1 已实现

```
新增 ShapeEditor.Core/Analysis/Tmam/Solver4MinimalStart.cs
   · Build(target, start) —— 完整移植参考实现的 minimal_start
   · 五个小函数：Unsupported / AdditionNeedsLower / AdvanceStackHeight
                 / PlainAnchorHeight / PlainSupportMissing / CrystalWitnesses

改造 Solver4.TryStart
   · 拆成两条路径：
       路径一 TryStartDirect  —— 原有的「按目标拆两半」
       路径二 TryStartMinimal —— minimal_start + 逐层堆叠追加
   · 路径一先跑，保证不回归
```

### 9.2 验证结果

```
· 无回归：CuCuCuCu:CuCuCuCu:CuCuCuCu:-------- 仍 Solved（rank 0）
· minimal_start 输出与参考实现【完全一致】：
    target = Cu--crCu:CuCu--Cu:crCuCu--:P-------
    参考 s0 = Cu--cr-- / CuCu---- / cr------      （3 层）
    我们输出 T.c.|TT..|c...|....                  （同一形状）
· 但第一例仍判 Unsolvable：
    轴 0：minimal_start 成功、两半交换成功、【逐层堆叠追加回目标失败】
    轴 1：minimal_start 判定该切向不可用（与参考实现一致，参考 s1 也是 null ✔）
```

### 9.3 剩余缺口：`_finish` 的堆叠模型

参考实现的 `_finish` 用 `pack_stack_row(rows[z], rows[z-1], z==0)` 打包「上料块」，
**允许块里出现"下方无支撑的格"**（它们靠同块内的相邻格托住，或落在目标已有格上）。

我当前的实现是「每列各取下一格拼成 1 层块」，遇到**列内有空洞**就失败：

```
target 的 q2 = c . T .   （z0=晶体、z1 空、z2 普通格）
起点  的 q2 = c . . .   （高度 1）
⇒ 下一格在 z2，但 z1 是空的，堆叠放不上去
```

**这正是参考实现里 `pack_stack_row` 要处理的情形**：把 z2 那格与相邻列同层的格
打包成一个"块"，靠横向粘连一起落位。

### 9.4 下一步（明确）

```
1) 读 shape_methods.pack_stack_row / original_rows，把「块打包」规则移植过来
2) 替换 FinishWithStacks 里的「每列取一格」，改成「按行打包」
3) 用 1,328 条已知误判做回归（JSON 已在 artifacts/solver4/minimal-start-expected.json）
```

### 9.5 环境限制（如实记录）

```
· ShapeEditor.Tests 本地【无法重建】：dotnet build 的 Restore 目标直接失败（0 error 却 exit 1），
  疑似 MSB4276。所以 --solver4 入口用的是旧 exe，测不到新代码。
· 我的验证改用 %TEMP%\shapezprobe（ProjectReference 指向 Core，可即时编译运行）。
```

---

## 10. 进展（2026-12-01 续）

### 10.1 已修复

```
· minimal_start 移植完成，输出与参考实现一致（差一个旋转，见 10.3）
· _finish 按参考实现的 recipe.append_noncrystal 重写：
    ① 下料格必须是目标的子集
    ② 新增格不能是晶体
    ③ 每个新增格必须在【本列当前顶】之上
    ④ 按层整层堆叠，每步用真实 Stack 核对
```

**第一例已解决**：

```
Cu--crCu:CuCu--Cu:crCuCu--:P-------  →  Solved（rank 0）
  交换起点（minimal_start）：轴 0，起点 T.c.|TT..|c...|....
  其余层逐层堆叠追加
```

### 10.2 回归（120 条已知误判）

```
修复前  0 / 120
修复后 77 / 120  Solved      ↓ 剩余 43 条仍 Unsolvable
```

### 10.3 剩余 43 条的失败点

全部是 `_finish` 的 ① 子集检查失败：

```
例：P---crP-:--CuCuP-:CuCucr--:P-------
  参考 s1 = z0 (-- -- cr --) / z1 (-- Cu Cu --) / z2 (-- -- cr --)
  我们 s1 = z0 (.  c  .  .) / z1 (T  T  .  .) / z2 (.  c  .  .)
  ⇒ 同一形状，但【相差一个旋转】：我们的 q1 对应参考的 q2
```

**判断**：`TryStartMinimal` 里 `Build(operand, 0)` 用的是旋转后的 `operand`，
而参考实现是对**未旋转**的 `target` 用 `start = axis`。
两者在轴 0 等价，轴 1 差一个象限 —— 导致 `source` 与 `operand` 不在同一坐标系，
`_finish` 的子集检查自然失败。

### 10.4 下一步（一条改动即可验证）

```
把 TryStartMinimal 改成：直接对【未旋转的 target】调用 Build(target, axis)，
两半投影也用未旋转的 target（start = axis），不再整体旋转。
```

若成立，43 条应全部转 Solved。

---

## 11. 轴 1 的结论（10.4 的推测已证伪）

### 11.1 实测

```
· 把 minimal_start 改成对【未旋转的 target】用 start = axis
  ⇒ start 输出与参考实现【完全一致】（..c.|.TT.|..c.|....）
  ⇒ 但轴 1 仍然「两半交换失败」，回归仍是 77 / 120
```

### 11.2 根因（确定的）

```
ShapePhysics.Cut 只能把图形切成 West=(q0,q1) / East=(q2,q3)。
轴 1 的两半是 (q1,q2) 与 (q3,q0) —— 【切不出来】。
```

所以 `TryBuildSwap` 必须先旋转，让半形落到 q0q1 / q2q3；
而 `_finish` 又必须在同一坐标系里比对。
**两者目前无法同时满足**（交换产物是未旋转的原图，削减起点却在旋转坐标系里）。

### 11.3 需要的一个设计决定

三条路，任选其一：

```
A. 旋转后交换 → 把产物【旋转回原坐标系】再进入 _finish
   （需要一个"旋转形状"的重载，且要证明与 Cut/Exchange 的交互等价）

B. 在旋转坐标系里做 _finish，最后把整条配方标记为"已按轴 axis 旋转"，
   由回放器在开局统一旋转 —— 改动最小

C. 把 AppendPillars + Cut 换成"按半形所在列直接拼装"，
   不依赖 Cut 的固定切缝
```

**我倾向 B**：不引入新的物理假设，只增加一个"配方朝向"元数据。

### 11.4 当前状态

```
· 第一例（index 24576）已 Solved ✔
· 120 条已知误判：77 Solved / 43 Unsolvable（全部是轴 1 的 Cut 限制）
· Core 可编译、无回归（CuCuCuCu 三层等既有样例仍 Solved）
```
