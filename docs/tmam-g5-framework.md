# TMAM-G5 实验框架（数据驱动 · 4q5l 特化）

> 2026-12-03。对应方案 `docs/tmam-g5-experiment-plan.md` v2。本文只描述**框架**怎么用，
> 不写死任何拆块条件——条件内容由每一轮的 `conditions.json` 决定。

---

## 1. 定位与硬约束

| | TMAM-S4（严格版） | TMAM-G5（本框架） |
|---|---|---|
| 打表 | 禁止 | **允许**（目的所在） |
| 表示 | ShapeDocument | ShapeDocument（**不 ulong 化**） |
| 条件 | 代码里的构造搜索 | **数据表 + 优先级链**（`conditions.json`） |
| 判定 | Solver4 | 复用 `Swappable.Test`（可交换判据），不改判定语义 |

约束（本轮实测遵守）：

- 不改 `Solver4` / `ShapePhysics`；
- 不做 ulong 化：全程 `ShapeDocument` + 对象模型；
- 条件全部来自 `conditions.json`，求值器里没有写死的拆块条件；
- 支撑标记严格按方案**附录 D**。

**范围与 iteration**：G5 只讨论「**含晶体且含间隙**」的图形。完全不含晶体的图形由 **I0** 直接给结论，
不进 hybrid / 支撑标记、不进 I1–I5：

| I0（无晶体） | 结论 |
|---|---|
| 稳定 | **可做**（可制作的简单图形，`G5Outcome.SimpleSolved`） |
| 不稳定 / 空图 | **不可做**（`G5Outcome.Unsolvable`） |

```text
I0 简单图形（无晶体）       稳定 ⇒ 可做 / 不稳定 ⇒ 不可做（两个结论都直接结束）
I1 初始可交换               原图两半直接可交换 ⇒ 可做
I2 拆 hybrid                层初始化 + 从上到下逐层拆 + 逐层 AC 校验（表驱动）
I3 拆 + 填充晶体            管线 fill → pin-stack → compare（填充/顶针规则 TODO）
I4 拆 + 抬升 + 填充         管线 lift → fill → pin-stack → compare（抬升规则 TODO）
I5 兜底                     4,872 个特殊图形（路由占位）
```

---

## 2. 代码结构

```
ShapeEditor.Core/Analysis/Tmam/G5/
  G5Model.cs       iteration / 动作 / 模式 / 局部键 / 层事实（G5KeyFacts）
  G5Plans.cs       规则 / 层表 / 槽位 / iteration 表
  G5Conditions.cs  谓词定义 + 整个 conditions.json 的解析 / 自检 / 表规模
  G5Precompute.cs  层初始化（hybrid / swapOnly）+ 支撑标记 + 主水晶塔象限 + 判据封装
  G5Predicates.cs  谓词库求值（位置 + 类型断言）+ 上下文
  G5Pipeline.cs    I3 / I4 管线（抬升 → 填充 → 顶针/堆叠 → 比对）+ S1/S2 槽位钩子
  G5CrystalFill.cs 填充晶体（写死：主水晶塔列 + 6 条禁填条件 + 填完去掉最底层）
  G5Normalize.cs   规范化（最高晶体旋到 q0）+ 事实旋回原方向
  G5Evaluator.cs   Solve：规范化 → I0–I5 路由、I2 逐层 AC 校验、失败定位、反事实提示

ShapeEditor.Tests/
  G5Probe.cs       命令行入口 --g5 run ...（产物四件套）
  G5Tests.cs       框架单元测试（23 项，含附录 D 支撑标记、逐层校验、填充/规范化、旋转不变性）
```

---

## 3. 数据模型

```
G5ConditionSet            整个 conditions.json
 ├ Name / BaseVersion
 ├ Predicates            Dictionary<string, G5PredicateDef>   谓词库（编号 P01…）
 └ Iterations            Dictionary<G5Iteration, G5IterationPlan>   I0…I5

G5IterationPlan
 ├ Layers                Dictionary<string, G5LayerPlan>     "L4" … "L0"（只有 I2 用）
 └ Slots                 G5SlotPlan { S1 多层条件槽, S2 跨层 deny 槽 }（可空）

G5LayerPlan
 ├ Rules                 List<G5Rule>        有序 = 优先级
 └ Default               G5Action            默认 keep

G5Rule
 ├ Order / Key / Predicates / Action / Note

G5PredicateDef
 └ Id / Kind / Args / Note
```

> **iteration 分类**：I0 / I1 是**固定判据**（条件表里只有 `note`，写层表会被 `Validate` 警告忽略）；
> I2 是**表驱动**；I3 / I4 是**管线**；I5 是兜底路由。

### 3.1 局部键（`G5LocalKey`）

只描述**本层**的位模式，跨层信息交给谓词，键宽保持在 12–16 位。

| 字段 | 宽度 | 含义 |
|---|---|---|
| `types` | 0–8 bit | 4 个象限的类型约束：`T` 普通 / `c` 晶体 / `P` 针 / `.` 空 / `*` 任意（大写其它字母也按普通块） |
| `enable` | 0–4 bit | 4 个「上方已拆」位：`1` / `0` / `*` |
| `supports` | 0–4 bit | 4 个支撑标记的**层内存在性**：左 / 右 / 对角左 / 对角右 |
| `tower` | 0–2 bit | 本层含主水晶塔象限的块 / 本层含主象限的块 |
| `topCrystal` | 0–4 bit | 顶层晶体掩码（**只在顶层**参与比较，缺省 = 不比较） |

缺省字段 = 全任意，所以 `"key": {}` 是「任意本层」。

### 3.2 动作（`G5Action`）

| 写法 | 含义 |
|---|---|
| `keep` | 本层不拆，进入下一层 |
| `strip:0110` | 拆掉掩码里的象限（第一位 = 象限 0；也可写 `strip:0x6` / `strip:6`） |
| `reject` | 本图形在当前条件表下不可做 |

**掩码串与象限的对应（第一位 = q0）**：

```
位串   q0 q1 q2 q3
0100    .  1  .  .    → 只拆 q1（第 2 象限）
0010    .  .  1  .    → 只拆 q2（第 3 象限）
0001    .  .  .  1    → 只拆 q3（第 4 象限）
0111    .  1  1  1    → 拆 q1+q2+q3
```

> 别把"从左往右读"当掩码：`q1` 是 `0100`，不是 `0010`。

`strip` **允许强制连带**：拆掉的块不必自己满足条件。

### 3.2.1 规则的两个可选字段：`group` 与 `continue`

```json
{ "order": 1, "group": "C00", "continue": true,
  "key": { "types": "*.**", "enable": "*1**" }, "action": "strip:0100" }
```

- **`group`（OR 组）**：连续的同名规则算一组，组内**全部求值**，命中动作按位或
  （strip 掩码并集）；组本身算一次命中。
- **`continue`（默认 false）**：命中后是否继续看同层的后续规则。
  `false` = 原来的「第一条生效」；`true` = 继续，最终本层掩码是**所有命中项的并集**。
  组是否继续，看组内命中规则里有没有 `continue`。
- `reject` 仍然立即生效；同组并集与 `continue` 可以叠加（R5 的 C00 就是「组内并集 + 继续」）。

> 本层最终动作 = `strip(所有命中项掩码的并集)`；一条都没命中 ⇒ `default`（keep）。

### 3.3 谓词库（`G5PredicateDef`）

规则只引用编号，谓词库独立维护。`kind` 与参数：

| kind | 参数 | 说明 |
|---|---|---|
| `cellType` | `at`、`value`=empty/pin/crystal/shape、`quant`=any/all | 位置上类型断言；`at` 的象限可写 `*` 配合 `quant` |
| `stripped` | `at`、`value`=true/false | 该位置是否已被拆 |
| `support` | `at`、`flag`=left/right/diagLeft/diagRight、`value` | 支撑标记真假（需要预计算） |
| `tower` | `at`、`value`=mainCrystal/main/none | 主水晶塔象限 / 主象限关系 |
| `swappable` | `value`=ac/swappable | 整图可交换（复用现有判据） |

任意谓词都可以加 `"negate": true` 对结果取反（例：`cellType ... crystal + negate` = 该位置不是晶体）。

位置写法：`L` 本层、`L-1` / `L+1` 相对层、`L3` 绝对层号（0 起）；象限写 `q0`…`q3` 或 `q*`。
例如 `"at": "L-1:q2"`、`"at": "L+1:*"`。越界层一律当「空 / 未拆」，不报错。

一条规则命中 = **键命中 且 全部谓词为真**（AND）；按数组顺序第一条命中的生效，
都不命中走 `default`。**谓词不是键的一部分**，所以谓词写错只会让规则不命中，
不会静默改变别的规则的语义（`Validate` 会把这类错误列进 run.log）。

### 3.4 支撑标记（`G5SupportFlags`）

严格按方案**附录 D**：只算 `z = 1 .. H−1`（z0 接地、四标记全 false）；
标记 1/2 = 左右（邻块 ∈ {晶体, 普通} 且邻块下方非空，含顶针）；
标记 3/4 = 对角（只对普通块，且对角块 ∈ {晶体, 普通}、对角块下方非空）；
悬挂晶体按附录 D.4 处理（上方晶体把下方晶体视为空后重算 1/2，下方晶体 1/2 一律 false）。

**计算时机**：在 `swapOnly`（层初始化之后）上一次算好，拆除过程中不更新。
因此 hybrid 层（在 swapOnly 里已清空）的支撑标记恒为 false —— 这是附录 D 的口径。

---

## 4. 求值流程

```
Solve(doc, set)                     非 4 象限 ⇒ Unsupported
  I0 简单图形（无晶体，固定判据）：
       稳定   ⇒ SimpleSolved（可做）
       不稳定 ⇒ Unsolvable（不可做；空图同样）
       两者都直接结束，不进层表、不算支撑标记、不进 I1–I5
  I1 初始可交换（固定判据）：原图两半直接可交换 ⇒ AC 类
  I2 拆 hybrid（表驱动）：层初始化 → 预计算 → 从上到下逐层查表 + 逐层 AC 校验
       拆到底仍不可交换 ⇒ 先走 S2 deny / S1 咸鱼，再把已拆集合传给 I3
  I3 拆 + 填充 + 顶针/堆叠：管线 fill → pin-stack → compare（当前停在 fill）
  I4 = I3 + 抬升：管线 lift → fill → pin-stack → compare（当前停在 lift）
  I5 兜底：路由占位（未实现）
  全部未命中 ⇒ Failed（结论里注明「I3–I5 还没做完 ⇒ 不是穷尽否定」）
```

> **I0 依据**（理论卷 V 相变地图）：n ≤ 4 任意 H 时 Swap 失稳不可能（全 K）、Stack 产物恒稳定，
> 所以无晶体 + 不稳定只能靠 Stack/Swap ⇒ 产物必稳定 ⇒ 不可做。
> I0 的两个结论都是确定结论，FailFast 不会停在它们上面。

### I2 的 hybrid 是可增长的块集合

```
hybrid（可变集合）：初始化 = 顶部连续、不含晶体的非空层（整层的块并入）
                   I2 每层 strip 掉的块 → 并入 hybrid
                   deny / S1 / S2 → 把多拆的块从 hybrid 移出（还回前态）
stack    = hybrid − deny      // deny 直接从 hybrid 移出，所以当前 hybrid 就是 stack
swapOnly = 目标图形 − stack   // 实时算
```

- **AC 校验**用「原图 − **当前** hybrid」，每拆一层立刻校验；
- **I3 的前态** = `swapOnly` = 目标 − stack（可能就是原图，也可能已经少了几层）；
- 失败记录里仍会带 `stack` / `swapOnly` 的规模（run.log 的预计算行）。

I2 细节（**层初始化后先校验一次：拆 0 层也算一次拆**）：

```
进入某层前的前置剪枝：
  if ((enable & 0b1110) == 0)     // q1/q2/q3 上方【全部未被拆】
      停止拆层（阶段 enable-zero），走 S1/S2（如有）→ 进 I3
```

```
① 层初始化：hybrid = 顶部连续、不含晶体的非空层
② 立刻校验 Swappable(原图 − 初始 hybrid)
     成立 ⇒ I2 成功（拆 0 层就 AC，不需要任何打表条件），HitLayer 记 −1
③ 否则进入逐层循环：每层 strip 后再校验
```

```
hybrid   = 顶部连续的、不含晶体的非空层
swapOnly = 原图去掉 hybrid
enable   = {1,1,1,1}（累积：上层可拆是下层可拆的前提）
for L = 最高非空层 … L1:            # 底层 L0 留给 S1 槽
    facts = { 本层四象限类型, enable, 支撑标记存在性, 主水晶塔位, 顶层晶体掩码 }
    动作  = Table_L(facts, 谓词)
    reject ⇒ 本图形不可做
    strip  ⇒ 把掩码里的象限置空（允许强制连带）
             立刻做一次 AC 校验：原图 − 已拆的块 可交换 ⇒ AC 类，立即停止
    enable &= 本层拆掉的掩码
// 拆到底仍不可交换：
S2 deny / 咸鱼（跨层 deny）→ S1 多层条件（钩子，目前空实现、只留痕）
⇒ 把「原图 − 已拆」传给 I3
```

I3 / I4 管线（`G5Pipeline`，每一步可插拔）：

```
I3:  fill（填充晶体，已实现）→ pin-stack（顶针/堆叠，TODO）→ compare（逐格比对，已实现）
I4:  lift（抬升，TODO）→ fill → pin-stack → compare
```

- 任一「未实现 / 失败」的步骤会停在该阶段并记录阶段名：`I3 停在 pin`、
  `I3 堆叠失败@z3`（`stack@z3`）、`I3 比对失败`（`compare`）、`I4 停在 lift`；
- 管线跑完且与目标逐格一致 ⇒ `BcHit`（BC 类），同时带回 **rank**（顶针次数）；
- **恒等构造不算 BC**：填充 0 格、堆叠 0 层、rank 0（前态本来就是目标）⇒ 不给结论，
  那是 I2 该给的 AC 结论；
- 顶针 / 堆叠都必须调用现有物理原语：`ShapePhysics.Pin` 与 `ShapePhysics.Stack`
  （**不允许**直接把 stack 的格子摆到图上）；每层 Stack 后检查
  「成功 + 层数真的增加 + 料留在顶层」，任一不满足就记 `stack@z<层>` 失败；
- 新增一步只要继承 `G5PipelineStage` 并塞进管线，其它逻辑不用动。

### 4.1 填充晶体（写死，不配置；用户确认版）

在【主水晶塔象限】（canonical 下恒为 q2）这一列上：

```
① 静态标记：在输入图形上对每个空位用 6 条禁填规则判一次，得到 fillable[L,q]；
   四邻统一 = 上下同象限 + 左右两个环邻接（q±1）；native 只取输入图形自身的晶体
② BFS 填充：从文档最顶层 q2 出发（起点必须 fillable），只沿 4 邻接扩展；
   目标必须 fillable 且尚未填过；横向只在「输入图形原本非空」的层上发生
   （顶层空层只落起始一颗）；只填到 L1，L0 永不填
③ 无条件去掉最底层、整体下移一层；对下移后的图形**重新做一遍静态标记**，
   在新顶层 q2 检查 fillable，可填就填一颗，否则失败
```

> fillable 只在填充前、下移后各算一次；填充过程中不再重算，BFS 只走标记好的格子。

禁填（「可填」= 6 条都不命中）：

1. 不为空的位置不能填；
2. 上下左右有相邻**原生**晶体的位置不能填（原生 = 原图里的晶体，不含本次填的）；
   四邻统一：上下同象限 + 左右两个环邻接（q±1），不再分横向 / 竖直两套口径；
3. 下方全为空的位置不能填（不能凭空造悬空晶体）；
4. 若「非顶针非空的块」上方相邻为顶针，则该顶针**上方**均不能填；
5. 若原生晶体上方相邻为空，则该空**上方**均不能填；
6. 若原生晶体下方相邻为空，则该空**下方**均不能填。

#### 4.1.1 打表版 FastFill（4q5l 特化）

`G5CrystalFill.FastFill(shape, part = 2)`：按表用绝对层号填完后，和旧 `Fill` 一样
去底层 + 整体下移 + 新顶层 q2 补一颗；只支持 5 层 × 4 象限，`part` 固定 q2。
`G5Probe` 用 `--fill old|fast` 选择，默认仍是 `old`（旧 `Fill` 一行未改，保留作对照）。

`filledQ` = 本次 FastFill 填进去的晶体，和原生晶体区分。所有 `≠ c` 读**输入图形的
原生晶体**（与旧 fill 的静态标记一致）；本次填充只通过 `filledQ` 进入支撑条件。
> 不能用「当前图形（含已填）」读 `≠c`：#7327 上 q3 L1 先填后会把 q2 L1 的右邻
> 当成晶体，q2 L1 被误判为不填，底行就少了 q2 那颗；反过来先填 q2 也会挡住 q3。

q0 只走 L1 → L2；q1/q3 走 L1 → L2 → L3；q2 从 L4 → L1。

q0（只处理 L1 → L2；q0 没有 L3 规则）：

```
L1q0 填： L1q0 = 空 ∧ L1q1 ≠ c ∧ L1q3 ≠ c ∧ L0q0 = P
          ∧ (L2q0 = T ∨ L3q0 = T)

L2q0 填： L2q0 = 空 ∧ L2q1 ≠ c ∧ L2q3 ≠ c
          ∧ ( L1q0 ∈ filledQ
              ∨ (L1q0 = T ∧ L0q0 = P)
              ∨ (L0q0 = P ∧ L1q0 = P)
              ∨ (L0q0 = 空 ∧ L1q0 = T) )
          ∧ L3q0 = T
```

q1 / q3（保持原表；邻居取模 q±1；遍历 L1 → L2 → L3，L0 永不填）：

```
L1qx 填： L1qx = 空 ∧ L1q(x+1) ≠ c ∧ L1q(x−1) ≠ c ∧ L0qx = P

L2qx 填： L2qx = 空 ∧ L2q(x+1) ≠ c ∧ L2q(x−1) ≠ c ∧
          ( L1qx ∈ filledQ
            ∨ (L1qx = T ∧ L0qx = P)
            ∨ (L0qx = P ∧ L1qx = P)
            ∨ (L0qx = 空 ∧ L1qx = T) )

L3qx 填： L3qx = 空 ∧ L3q(x+1) ≠ c ∧ L3q(x−1) ≠ c ∧
          ( L2qx ∈ filledQ
            ∨ (L2qx = T ∧ L1qx = T ∧ L0qx = P)
            ∨ (L2qx = T ∧ L1qx = P ∧ L0qx = P)
            ∨ (L0qx = P ∧ L1qx = P ∧ L2qx = P)
            ∨ (L0qx = 空 ∧ L1qx = T ∧ L2qx = T)
            ∨ (L0qx = 空 ∧ L1qx = 空 ∧ L2qx = T)
            ∨ (L0qx = P ∧ L1qx = c ∧ L2qx = T) )
          ∧ L2q(x+1) ≠ c ∧ L2q(x−1) ≠ c
```

q2（从上往下：L4 → L3 → L2 → L1）：

```
L4q2 填： L4q2 = 空 ∧ L4q1 ≠ c ∧ L4q3 ≠ c
L3q2 填： L3q2 = 空 ∧ L3q1 ≠ c ∧ L3q3 ≠ c ∧ L4q2 ∈ filledQ
L2q2 填： L2q2 = 空 ∧ L2q1 ≠ c ∧ L2q3 ≠ c ∧ L3q2 ∈ filledQ
L1q2 填： L1q2 = 空 ∧ L1q1 ≠ c ∧ L1q3 ≠ c ∧ L2q2 ∈ filledQ
```

填完后与旧 fill 一致，继续：

```
② 去掉最底层、整体下移一层（5 层不变，新 L4 为空）
③ 在新顶层 q2 再补一颗：套 q2 的 L4 规则
   （L4q2 = 空 ∧ L4q1 ≠ c ∧ L4q3 ≠ c ⇒ 填 L4q2）
   不满足就不填，不报失败
```

FastFill 不做顶针传播、不做「下移前后处理」；这些是旧 fill 的补丁，新表按上表
自然涵盖。尺寸不是 5×4 或 `part != 2` 时返回失败并说明原因。

### 4.2 规范化（最高晶体旋到 q0）

分析前先把「最高晶体所在象限」旋到 q0：

```
rotation  = (PartCount − 最高晶体象限) mod PartCount
canonical = Rotate(原图, rotation)
```

- 分析全程在 canonical 上做（局部键 / 谓词位置 / 支撑标记 / 主水晶塔象限都是 canonical 坐标）；
- 日志里的 hex / shortCode 仍是**原图**；需要展示的图形用 `G5Verdict.ToOriginalOrientation`
  或 `G5Normalize.FromCanonical` 旋回去；
- 这样同一图形旋转 0/90/180/270 会得到**同一张条件表**（有单元测试保证判定与 rank 一致）。

### 4.3 deny：把多拆的块还回去

**语义**：`stack = hybrid − deny`。I2 的 strip 把块并入 hybrid；deny 把块从 hybrid 移出，
还回前态（`swapOnly = 目标 − stack`）。

**执行时机**：I2 的 strip 循环（L4→L0）全部结束后，再按层跑该层的 `denyRules`。

**规则格式**：

```json
{ "order": 1, "group": "D1",
  "conditions": [
    { "at": "L3:q2", "value": "stripped" },
    { "any": [
        { "at": "L3:q1", "value": "crystal" },
        { "at": "L3:q3", "value": "crystal" } ] } ],
  "action": "deny:0010",
  "note": "L3q2 是被拆的顶针、且左右有晶体 ⇒ 还回去" }
```

- 按层内顺序判定，**第一条命中即执行并停**；
- `stripped` 条件 = 该格当前在 hybrid 里（即已被拆）；支持 `negate`；
- `action` 必须是 `deny:mask`，mask 位与 strip 相同（bit q = 象限 q）。

**级联返还（有意行为）**：deny 命中 `L3q2` 时，会把**同象限向下、由该格级联拆出的块**
一并还回（`L3q2 → L2q2 → L1q2`）。理由：strip 的 enable 是逐层向下传的，下层同 q 的
拆块以链头为前提；只还链头会留下孤儿拆块，`stack` 里仍有依赖已撤销 strip 的块。
轨迹会写明级联数量：

```text
L3 表命中 D1 deny:0010 → hybrid 3 → 0 格（含下层同 q 依赖 2 格）
```

**与 strip 前提的对比**：给 strip 规则加前提是「一开始就不拆」，会挡住整类形态；
deny 是「拆了再还」，只在真的多拆时生效，更精确。R61 的 L3q5 前提被 R63 的
deny D1 取代，就是按这个思路。

### 4.4 rank

`rank` = 顶针次数（I3 / I4 里由顶针 / 堆叠步骤累加；现在顶针还没接，恒 0）。
`G5Verdict.Rank` / `G5IterationResult.Rank` / `G5PipelineContext.Rank` 用同一个字段名与定义。

失败阶段（写进 failures.csv 的 `layer` / matchedRule / candidateRules）：

| 阶段 | 含义 | 定位 |
|---|---|---|
| `no-strip` | 整轮一条都没拆（R1 的空表） | **第一个**查表的层（该加第一条 strip 规则的那层） |
| `ac-miss` | 拆过，但逐层 AC 校验从未通过 | 最后一次拆块的层 |
| `reject` | 命中 reject 规则 | 命中层 |
| `i1-not-swappable` | I1 未命中（正常，这批数据本来就是不可交换集合） | 整图 |
| `i0-unsolvable` | I0 判无晶体 + 不稳定 | 整图 |

AC 判据 = `Swappable.Test`（现有半边判据）+ 非空；**不构造完整配方**，也不跑物理回放。

---

## 5. 怎么加条件 / 怎么加谓词

### 5.1 加一条层规则（改 `conditions.json` 即可，不用改代码）

1. 看上一轮 `failures.csv` 的 `localKey` / `predicateBits` / `candidateRules`：
   `localKey` 是失败层的位事实，`candidateRules` 里的 `Pxx翻转→Rk` 就是「换个谓词取值就能命中第 k 条」。
2. 在对应 `iteration → layers → "L<层号>" → rules` 里加一条（**数组顺序即优先级**）。
   现在只有 I2 是表驱动的（I0/I1 是固定判据，写层表会被忽略并警告）：

```json
{ "order": 1, "key": { "types": "TT..", "enable": "1111" },
  "predicates": ["P01"], "action": "strip:1111", "note": "先按顶层空位拆" }
```

3. 键里不确定的位写 `*`；上层的 `enable` 通常是 `1111`，下层需要上层拆过才有 `enable`。
4. 重跑下一轮（产物目录换 `R<n+1>`），看 `summary.md` 的「与上轮差异」。

### 5.2 加一条谓词

在 `conditions.json` 的 `predicates` 里加一条，然后让规则 `predicates` 引用编号：

```json
"P05": { "kind": "cellType",
         "args": { "at": "L-1:q2", "value": "shape" },
         "note": "下面一层的 q2 是普通块" }
```

谓词是 AND 守卫，不会改变键的匹配宽度；`predicateBits` 会按编号顺序多出一位，
旧轮次的 failures.csv 仍然可读（位序在每轮 run.log 的「谓词表」里）。

### 5.3 删条件 / 做消融

删掉规则或把 `default` 改成 `keep`，重跑 FailFast 对比首例失败——
这正是方案 §5.2 说的「消融作为最终验证」。

---

## 6. 运行入口

```powershell
# 只需要 dotnet run 一次（WPF 测试项目，编译一次后直接跑 exe 更快）
dotnet build ShapeEditor.Tests/ShapeEditor.Tests.csproj -c Release

# R1 基线：4q5l FailFast（跑到首个失败即停）
ShapeEditor.Tests.exe --g5 run `
  --file "E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l5\grouped\unswappable-shapes.bin" `
  --mode failfast --out artifacts/g5/R1

# 下一轮：改完 artifacts/g5/R1/conditions.json 后另存到 R2，再跑
ShapeEditor.Tests.exe --g5 run --file <bin> --conditions artifacts/g5/R2/conditions.json `
  --mode failfast --out artifacts/g5/R2

# 全量（失败少的时候才跑）
ShapeEditor.Tests.exe --g5 run --file <bin> --mode full --threads 8 --max-failures 100000 `
  --out artifacts/g5/R9
```

参数：

| 参数 | 默认 | 说明 |
|---|---|---|
| `--file` | 必填 | ShapeSet bin（只读，支持 E 盘） |
| `--conditions` | `<out>/conditions.json` | 条件表；缺省且文件不存在时写出内置 R1 基线 |
| `--mode` | `failfast` | `failfast` 串行、命中即停；`full` 批内可并行 |
| `--limit` | 不限 | 最多处理多少条记录 |
| `--threads` | 1 | 只影响 `full`（failfast 强制串行保证「首例」确定） |
| `--max-failures` | 100000 | failures.csv 行数上限 |
| `--out` | `artifacts/g5/R1` | 产物目录（相对仓库根） |

> 本机注意：并行 MSBuild 在这个环境会失败，构建请加 `-m:1 -nr:false`。

---

## 7. 每轮产物

`artifacts/g5/R<n>/`：

| 文件 | 内容 |
|---|---|
| `conditions.json` | 本轮条件表（从 `--conditions` 复制；缺失时写内置 R1 基线） |
| `run.log` | 表规模、谓词表（predicateBits 位序）、自检、判定分布、iteration 命中分布、失败阶段、尝试次数、命中位置分布、失败层分布、首例失败、机器可读指标；末尾指向 `failures.md` |
| `failures.csv` | 机器读：`index,hex,shortCode,iteration,layer,localKey,predicateBits,matchedRule,candidateRules`（FailFast 1 行；Full 全部） |
| `failures.md` | **人读**：顶部汇总 + 每条失败的竖式图（顶层在前、标出失败层）+ 每层局部键表（`types` / `enable` / `tower` / 四个支撑标记 `1:0110` 形式）+ **管线轨迹**（I2 逐层行、I3/I4 每一步的图形、第一处差异） |
| `single.md` | 单图形模式的输出（结论 + 同上格式的管线轨迹） |
| `summary.md` | 判定分布、表规模、失败阶段、首例失败、**与上轮差异**、下一步建议 |

`candidateRules` 是反事实提示：

- `P03翻转(1→0)→R2`：某个谓词取反后会命中第 2 条规则；
- `R4键差1位`：第 4 条规则只差 1 个键位就能命中。

---

## 8. R1 基线结果（4q5l FailFast）

```
处理 310 条；I2 命中（AC）159；simple 可做 150；simple 不可做 0；失败 1
首例失败：index 309，hex 000000000003A905，shortCode P-P-----:P-CuCuCu:cr------
竖式图（顶层在前）....|....|c...|PTTT|PP..
I2 / enable-zero；层 L2（进入 L1 前被剪枝）
localKey       types=c...;enable=1111;supports=0000;tower=01;topCrystal=1000
predicateBits  [1100]
matchedRule    default
candidateRules 层表为空（default keep）：本层需要新增 strip 规则
```

- index 0/1 这类**不含晶体**的图形由 I0 判可做，不写失败清单；
- 158 条**含晶体**的图形在「层初始化后（拆 0 层）」就已可交换，I2 进入循环前的那次校验
  直接判 AC（例如原来的 index 2 = `cr------:CuCuCu--`），所以首例后移到 309；
- 首例 309 是 I2 五层表全空、一条都不拆 ⇒ `no-strip`，定位在第一个查表的层 L2，
  正是「该填第一条拆块条件」的位置。
- run.log 的「首例失败的 iteration 轨迹」还会列出 I3 停在 `compare`（或 `stack@zN` / `pin`）、I4 停在 lift、I5 未实现。

## 9. 演示：加一条 strip 规则，首例失败图形变化

在 R1 的 `conditions.json` 上只加一条 L1 的无条件 strip 规则（其余不动），
并给 I2 配上 S1/S2（只为演示钩子会被调用），得到 `artifacts/g5/R2/`：

| | R1 | R2 |
|---|---|---|
| 规则条数 | 0 | 1 |
| 处理条数（FailFast 到首例失败） | 310 | 310 |
| I2 命中（AC，含晶体） | 159 | 159 |
| simple 可做（无晶体） | 150 | 150 |
| 失败阶段 | `enable-zero` | `enable-zero` |
| 首例失败 index | 309 | 309 |
| 首例失败层 | L2 | L2 |
| 首例失败 hex | `000000000003A905` | `000000000003A905` |

即：这条规则把首例的失败阶段从「L2 no-strip」推进到「L1 ac-miss」（层往下走了一层），
日志里同时记下「先走 S2、S1（未实现，已拆集合不变），再把已拆集合传给 I3」。
首例 index 不变，是因为前 308 条已经被 I0 / 层初始化 AC 拿走，309 这条的 L1 拆完仍不可交换。

---

## 9.1 R5（OR 组 + 否定谓词，4q5l FailFast）

条件表 `artifacts/g5/R5/conditions.json`（L1–L4 同表，L0 空）：

- **谓词**：P01 支撑标记4@q1、P02 标记3@q3、P03 标记2@q1、P04 标记1@q3、
  P05/P06/P07 否定断言（同层 q1/q3、下一层 q2 不是晶体）；
- **C00（6 条，`group` + `continue`）**：q1/q2/q3 空位或顶针 + 上方已拆 ⇒ 标记传递，
  六条全部 `"continue": true`（命中后继续看 C01a/C01b/C02，最终掩码并集）；
- **C01a / C01b / C02**：`*TTT` + `*111`，分别用 P01 / P02 / P03+P04 守门，动作 `strip:0111`（命中即停）。

结果（FailFast）：

```
处理 310 条；I2 命中（AC）159；simple 可做 150；失败 1
首例失败：index 309，hex 000000000003A905，shortCode P-P-----:P-CuCuCu:cr------
竖式图（顶层在前）....|....|c...|PTTT|PP..
I2 / ac-miss；层 L2
localKey       types=c...;enable=1111;supports=0000;tower=01;topCrystal=1000
predicateBits  [0000111]（P01..P07）
matchedRule    C00
candidateRules R2键差0位; R3键差0位; R4键差1位; R5键差1位; R6键差1位
```

即：C00 在 L2 命中了（并集后仍然拆不到可交换），L1 的 enable 变成 `1100`，
再往下的规则没有被触发 ⇒ 停在 `ac-miss`。`failures.md` 里有完整竖式图 + 支撑标记表。
## 9.2 R7（I4 抬升表，4q5l FailFast）

I4 的抬升表在 `conditions.json` 的 `I4.rules` 里（独立于 I2 的层表），每条：

```json
{ "order": 1,
  "conditions": [ { "at": "L1:q0", "value": "shape" }, { "at": "L3:q0", "value": "empty", "negate": true } ],
  "action": { "lift": { "q0": "1to2", "q3": "1to2" } } }
```

- 条件只看**绝对层结构**（`L<层>q<象限>` + `cellType`，可 `negate`，AND），不用支撑标记；
- `lift` 的值是 源层→目标层（`0to2 / 0to3 / 1to2 / 1to3 / 2to3`；`01to23` 这类按成对层解释）；
- **只移动点名的单块**；不做额外的目标空检查（条件本身就是判定）；
- 抬升后照常继续 fill → pin-stack → compare（不因可能不稳定提前判失败，让真实物理步骤暴露）；
- 失败阶段：源块缺失 / 越界 ⇒ `lift@qN`；没有规则命中 ⇒ `lift`。

R7 结果（`artifacts/g5/R7/`，它是全量跑完才出现失败）：

```
处理 336,381 条；I2 命中（AC）295,934；simple 可做 40,446；失败 1
首例失败：index 336,380，hex 000000000B048654，shortCode --P-P-P-:CuP---Cu:--P-----:crCu----
竖式图（顶层在前）....|cT..|.P..|TP.T|.PPP
I2 / ac-miss；层 L1
localKey       types=TP.T;enable=0011;supports=1000;tower=01
predicateBits  [0000111111110]（P01..P13）
matchedRule    C00
candidateRules R1键差2位; R3键差1位; R4键差1位; R5键差1位; R6键差1位; R10键差2位
```

轨迹：I0 不适用 → I1 i1-not-swappable → I2 ac-miss → I3 停在 compare → **I4 停在 compare**（抬升已执行，管线继续）→ I5 未实现。
## 9.5 I3 / I4 的成功判据：半边白名单（R7 起）

```
填充后：
  方向1：两半 = (q0,q1) | (q2,q3)
  方向2：两半 = (q1,q2) | (q3,q0)
  任一方向上两半都 ∈ halves.bin（HalfWhitelist）⇒ 可交换 ⇒ 成功
  两方向都不满足 ⇒ 该 iteration 失败
```

- 复用 `HalfWhitelist.Contains(half, start)`（内部按 start 旋回 q0q1 再归一化），没有另写编码；
- 半边拆分与文本由 `G5Halves` 负责（`Extract(shape, start)` / `Describe`）；
- **不再**「与目标逐格比对」，也**不再**跑顶针 / 堆叠（那是构造配方的活）；
- 轨迹里记录：填充结果、两个方向各自的两半、命中情况（`failures.md` / `single.md` 都有）。
## 9.3 单图形模式（新的默认实验方式）

```
--g5 run --shape "<shortCode>" [--conditions <json>] [--out artifacts/g5/R<n>]
```

- 自动按 `:` 分组数判断层数（象限固定 4），解析用现有 `ShortCodeParser`；
- 只跑这一个图形（规范化 → I0..I5），打印结论 + 完整管线轨迹；
- 退出码：可做（AC / BC / simple）⇒ 0，不可做或失败 ⇒ 1；
- 给了 `--out` 就同时写 `<out>/single.md`，否则只打印。

推荐流程：

```
① 用户给新条件 → ② 改 conditions.json
③ 先单图形跑当前失败图形（--shape），看轨迹
④ 通过 ⇒ 再跑 2.5 亿 failfast；不通过 ⇒ 看轨迹继续改
```

## 9.4 管线轨迹格式

`failures.md` 和 `single.md` 里都有：

```
== 管线轨迹 ==
I2：
  L3 表命中 C00  C00: R2 ⇒ strip:0010；合计 strip:0011 → hybrid 0 格 → AC 否
I3：
  前态  进入管线时的图形  ....|cT..|.P..|TP.T|.PPP
  fill  填充晶体：列 q2，填 3 格  ....|cTc.|.Pc.|TPcT|.PPP
  pin-stack  顶针 0 次 + 堆叠完成  ....|cTc.|.Pc.|TPcT|.PPP
  compare  与目标不一致  ....|cTc.|.Pc.|TPcT|.PPP
  差异 L1 q2：期望 .，实际 c
```

- 每一步的图形用**多行竖式图**（每层一行、顶层在前、行内不画 `|`，复用 `Solver4Text.Layer`），
  标题一行、说明放进括号；I2 的逐层记录仍是一条一行；
- 差异用 `G5ShapeDiff` 定位到「层 + 象限 + 期望与实际」；
- I2 的逐层行还带组并集说明（`C00: R2 ⇒ strip:0010；…；合计 strip:0011`）。
## 10. 已知边界（本轮不做的）

- **范围**：G5 只讨论「含晶体且含间隙」的图形；不含晶体的图形由 I0 给结论
  （稳定 ⇒ 可做 / 不稳定 ⇒ 不可做），不进 hybrid、不算支撑标记、不走 I1–I5；
- **I3 的填充晶体已按「写死 + 6 条禁填条件」实现**，`compare`（逐格比对）也已实现；
  **顶针·堆叠**与 **I4 的抬升**仍是 TODO（管线停在那一步并记录阶段名，`rank` 因此恒 0）；
- **I5 兜底**只是路由占位；
- **S1 / S2 槽位**能被调用、能留痕（日志写「走了 S2/S1」），但钩子本身是空实现，
  不会调整已拆集合；
- 强制连带的「兜底闭包」（归还后其下方仍被拆的块一起归还）未实现：
  目前 strip 只按掩码置空，连带语义留给后续轮次；
- AC 判据只用 `Swappable.Test`，不做交换回放/配方构造；
- FailFast 是**串行**的（保证「首例」确定）；Full 才并行。
