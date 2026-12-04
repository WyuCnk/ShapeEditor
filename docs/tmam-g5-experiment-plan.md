# TMAM-G5 实验方案（执行版）

> 只写要做什么。背景与理论见 `docs/TMAM逻辑.pdf`、`docs/tmam-g5-framework.md`。

---

## 0. 目标

把 4q5l 的严格版 TMAM（Solver4）改写成**可在游戏电路里打表实现**的版本。

```
允许：打表
禁止：ulong 化、改 Solver4 / ShapePhysics
目标：4q5l 全绿，且尝试次数/表条目尽量小
```

---

## 1. 迭代流程（I0–I5）

按顺序尝试，命中即结束。

### 1.0 hybrid 与 stack（动态集合）

```
hybrid（可变集合）
  初始化：顶部连续、不含晶体的非空层，整层并入
  拆除：I2 每层 strip 掉的块 → 并入 hybrid
  deny / S1 / S2：把多拆的块从 hybrid 移出

stack    = hybrid − deny
swapOnly = 目标图形 − stack
```


| iteration | 做什么 | 判定 |
|---|---|---|
| **I0** | 无晶体的图形 | 稳定 ⇒ 可做；不稳定 ⇒ 不可做 |
| **I1** | 不拆，直接判原图两半能否交换 | 可交换 ⇒ 可做 |
| **I2** | 从上到下拆 hybrid，**每拆一层校验一次** | 可交换 ⇒ 可做（AC） |
| **I3** | `stack = hybrid − deny` + **填充晶体** + 顶针/堆叠 | 与目标一致 ⇒ 可做（BC） |
| **I4** | I3 + **抬升** | 与目标一致 ⇒ 可做 |
| **I5** | 4,872 个特殊图形的空间结构表 | 查表判 |

### I2 细节

```
① 层初始化（hybrid = 顶部无晶体非空层）
② 先校验一次：Swappable(原图 − 初始 hybrid)？
     成立 ⇒ I2 成功（拆 0 层就 AC），直接返回
③ 否则进入逐层循环：

enable = 1111
for L = 顶层 downto 1:
    currentEnable = Table_L(本层键)
    strip(currentEnable)
    if Swappable(原图 − 当前 hybrid) ⇒ 成功，立即停止
拆到底（enable 全 0 或到 L=1）仍不可交换：
    → 走 S1（多层条件）/ S2（跨层 deny）
    → 再进 I3
```

### I3 细节

```
输入：stack = hybrid − deny（可能为空）
① 前态 = 目标 − stack
② 填充晶体（固定 6 条规则，写死）
③ 顶针 rank 次（必须真实调用 ShapeOps.Pin）
④ 按层从低到高，真实调用 Stack 堆叠 stack
   每次检查返回值；失败 ⇒ 记阶段（如 I3 堆叠失败@z3），不继续
⑤ 与目标逐格比对
一致 ⇒ 返回（前态, rank, stack）
```

**硬约束**：顶针与堆叠必须真实调用 `ShapeOps.Pin` / `ShapeOps.Stack`，
**禁止**把 stack/hybrid 的格子直接赋到图上的对应位置。

---

## 2. 条件表（每轮要改的东西）

### 2.1 每层一张有序表

```
表_L = [
  {order: 1, key: {...}, predicates: ["P01"], action: "strip:0110", note: "..."},
  {order: 2, key: {...}, predicates: [], action: "keep", note: "..."}
]
default: keep
```

- **数组顺序 = 优先级，第一条命中生效**；
- `action`：`strip:4bit` / `keep` / `reject`。

### 2.2 局部键（只看本层）

```
types        本层四象限类型（2 bit × 4，支持 * 通配）
enable       上方已被拆（4 bit）
supports     支撑标记 1–4（4 bit）
tower        主水晶塔相关位（2 bit）
topCrystal   顶层晶体掩码（4 bit，仅顶层用）
```

### 2.3 谓词库（跨层断言）

```
P01, P02 ... 每条 = 位置 + 类型断言
位置写法：L / L±n / L3，q0..q3 / q*
规则用编号引用，多个谓词 AND
```

### 2.4 槽位（先留空）

| 槽位 | 用途 | 现在 |
|---|---|---|
| S1 | 多层条件（咸鱼类） | 空，可被调用 |
| S2 | 跨层 deny | 空，可被调用 |

---

## 3. 固定实现（不配置、不可调）

### 3.1 规范化旋转

```
进入解析前：把最高晶体旋到 q0
分析全程在 canonical 上做
输出（已拆掩码 / 前态 / hybrid / 步骤）旋回原方向
日志里 shortCode/hex 保持原图
测试：同图旋转 0/90/180/270，判定与 rank 必须一致
```

### 3.2 支撑标记（在 swapOnly 上一次算好，拆除中不更新）

```
只算 z = 1..H−1；z=0 接地层全 false；顶针不参与

标记1/2 前提：块 ∈ {晶体,普通} 且 下方为空
  标记1 = 前提 且 左邻 ∈ {晶体,普通} 且 左邻下方非空（含顶针）
  标记2 = 对称

标记3/4 前提：块 = 普通 且 下方为空 且 对角块(q+2) ∈ {晶体,普通} 且 对角块下方非空
  标记3 = 前提 且 左邻 = 普通 且 左邻下方为空 且 标记1 = false
  标记4 = 对称

悬挂晶体：
  cell(z,q)=晶 且 cell(z−1,q)=晶 且（z−2<0 或 cell(z−2,q) 为空）
  且相邻列 r 满足 cell(z,r)=普通 且 cell(z−1,r)=顶针
  ⇒ 上方晶体把下方晶体视为空，重算 1/2
  ⇒ 下方晶体 1/2 置 false
```

### 3.3 填充晶体（写死）

```
起点：主水晶塔象限（顶晶的对角象限）
方向：从上往下逐层
6 条禁填条件（任一命中即不填）：
  1. 不为空的位置不能填
  2. 上下左右有相邻原生晶体的位置不能填
  3. 下方全为空的位置不能填
  4. 非顶针非空形状上方相邻为顶针 ⇒ 该顶针上方均不能填
  5. 原生晶体上方相邻为空 ⇒ 该空上方均不能填
  6. 原生晶体下方相邻为空 ⇒ 该空下方均不能填
填完去掉最底层
```

### 3.4 术语

```
rank     = 顶针次数
hybrid   = 初始为顶部连续无晶体层，随拆除增长、随 deny 收缩（最终需要堆叠的块）
stack    = hybrid − deny
swapOnly = 目标图形 − stack
```

---

## 4. 每轮怎么做

```
① 用户给条件修改（新增 / 修改 / 删除某条规则或谓词）
② 改 conditions.json
③ 跑 4q5l：
     前期失败多 → failfast（命中即停，出首例）
     后期失败少 → full（跑完，出全部失败）
④ 产物写 artifacts/g5/R<n>/
⑤ 用户看日志 → 下一轮
```

### 4.1 每轮产物

```
conditions.json   本轮条件表
run.log           判定分布 / iteration 分布 / 失败阶段 / 命中位置分布
failures.csv      失败图形（含 localKey / predicateBits / matchedRule / candidateRules）
summary.md        与上轮差异、表规模、下一步建议
```

### 4.2 失败图形要记的字段

```
index, hex, shortCode
iteration
layer
localKey
predicateBits
matchedRule
candidateRules    （反事实：某个谓词翻转会命中哪条规则）
```

---

## 5. 验收

| 项 | 标准 |
|---|---|
| 4q5l 覆盖 | 全部 251,177,410 判定为可做 |
| 不可做 | 0（数据集内都是可做的） |
| 回放 | 0 失败（可做结论必须能真实回放） |
| 表规模 | 每层条目数、总条目数记录在 summary |
| 尝试次数 | attempts_total / attempts_width |
| 测试 | 全绿，只增不减 |

---

## 6. 当前进度

```
框架：已建成（I0–I5 路由、谓词库、条件级日志）
R1：已跑（首例失败待更新为含晶体图形）
下一步：I2 逐层校验 + 规范化 + 填充 + I3 管线
```
