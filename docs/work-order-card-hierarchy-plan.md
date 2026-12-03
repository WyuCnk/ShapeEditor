# 工序卡片层级：实施方案（2026-11-20）

> 对应 `work-order-card-hierarchy-design.md`。
> **总原则：不动求解器，只加一层「卡片聚合」+ 一个朝向归一化。**

---

## 1. 命名先统一（**2026-11-20 更正**）

```
角工序      单列 + 左右支撑柱                ← 一次只做一个角
半半边      【交换得到半边之前的那块图形】     ← 复用现有「交换方向」的定义
            它可以包含 1 个或多个角
半边        两个半半边交换得到，k = n/2 列
交换工序    两个半边 → 目标图形
```

**关键：半半边不是「角」的同义词。**

| n | 半边（k 列） | 半半边的可能切分 |
|---|---|---|
| 4 | 2 列 | 角1 \| 角2（只有一种：1+1） |
| 6 | 3 列 | 角1 \| (角2+角3) 或 (角1+角2) \| 角3 |
| 8 | 4 列 | 1+3、2+2、3+1 |

**来源**：这个切分就是现有**交换方向**（`HalfAssembly` 的方向 A/B / `ExchangeChain` 的左右侧）里
已经用的那个定义，直接复用，不新增概念。

⇒ 半边卡的输入 = **两个半半边**；每个半半边本身可能是一个角，也可能是几个角先拼好的。

---

## 2. 改动范围（三处，都不碰算法）

| 层 | 改动 | 工作量 |
|---|---|---|
| **Core·聚合** | 新增 `WorkOrderCardView`（只读视图，从现有 `Recipe.Steps` 投影） | 小 |
| **Core·归一化** | 角卡输出统一旋到 Q1（一个纯函数） | 小 |
| **UI** | 按卡渲染；卡内不画旋转、不画废料 | 中 |

**不改**：`AngleWorkOrderBuilder`、`HalfWorkOrder`、`ExchangeChain` 的求解逻辑与数据。

---

## 3. 数据契约

```csharp
// Core 侧新增（只读，从现有数据投影，不改 Recipe）
public sealed class WorkOrderCardView
{
    public CardKind Kind;              // Corner / Half / Exchange
    public string Title;               // 「角1」「半边1」「交换」
    public IReadOnlyList<ShapeDocument> Inputs;   // 0..k 张（角卡无输入或为紧列）
    public IReadOnlyList<CardStep> Steps;         // 每步带 OutputShape
    public ShapeDocument Output;
    public string? Note;
}

public sealed class CardStep
{
    public string Operation;    // 碎晶 / 交换 / 顶破 / 堆叠
    public ShapeDocument Output;
    public bool Hidden;         // 旋转、废料 → 不展示
}
```

**聚合方式**：在 `ProductionPathParser` 之上加一个 `CardBuilder`，
按现有步骤的 `Kind`/标题前缀分组：

```
Cut/Exchange/Pin/Stack  → 可见的 CardStep
Rotate/Support/废料      → Hidden = true（数据保留）
```

---

## 4. Q1–Q8 裁定

| # | 结论 |
|---|---|
| **Q1** 角产物固定 Q1 | **Core 负责**：加 `NormalizeToQ1(shape, column)`，把 Target 三列旋到 Q1、左右柱放 Q4/Q2。UI 不再旋转。 |
| **Q2** 半边从两个半半边开始 | **是**。半半边 = 交换得到半边前的那块图形（复用现有交换方向，可能含多个角）。卡片输入 = 两个半半边；`HalfWorkOrder` 若没有这条路径，**不改算法**，卡片用现有候选中间态做输入并在 `Note` 标注切分（如 `角1 | 角2+角3`）。 |
| **Q3** 必须整半边一起做的形态 | 归为半边卡的另一子型：`Half.Mode = { FromCorners, WholeHalf }`；`FromCorners` 时 `Inputs` = 两个角，`WholeHalf` 时 `Inputs` 为空。**不改算法**。 |
| **Q4** 废料 | **数据保留，UI 不画**（`Hidden = true`）。 |
| **Q5** 顶破水晶塔 / 堆叠 hybrid | 作为交换卡的**卡内步骤**暴露（它们本来就有输入/输出形状），不要平铺成节点。 |
| **Q6** 半边卡内的切割 | 用现有实现即可：候选 3 的 `Cut` 与 §15 多刀都可能出现，卡片只显示「碎晶」+ 输出形状。 |
| **Q7** 数据契约 | **新增 `WorkOrderCardView`**（Core 聚合，UI 只渲染）。理由：UI 侧按标题重组会把「卡」的语义散到前端，后续难维护。 |
| **Q8** n≥6 | 同样适用：半边 = 3 列，半半边 = 1 或 2 列（`角1|角2+角3` 或 `角1+角2|角3`）；交换卡 = 两个 3 列半边。`NormalizeToQ1` 对 n=6 同样成立（目标角放 Q1，左右柱放 Q6/Q2）。 |

---

## 5. 实施步骤

### P0（1 天内可完成，纯 Core）

```
1) 加 NormalizeToQ1(shape, column) + 单测（n=4 / n=6 各 2 例）
2) 加 WorkOrderCardView / CardStep / CardKind / Half.Mode 结构
3) 加 CardBuilder：把 Recipe.Steps 按规则分组投影成 List<WorkOrderCardView>
4) 单测：三层结构对 4 个已知角 + 2 个半边 + 1 个整图 的节点数/输入数
```

### P1（UI）

```
5) 按卡渲染（卡内只画 CardStep，Hidden 的跳过）
6) 角卡固定 Q1 显示
7) 交换卡不画废料
```

### P2（可选）

```
8) 半边卡标注 Mode（FromCorners / WholeHalf）
9) 卡内省略纯旋转/纯支撑交接（合并到相邻步骤）
```

---

## 6. 验收

```
1) 求解与数据不变：3–9 层 + n=6/8 全量失败数不变（当前为 0）
2) 卡片层级正确：
     角卡 ×4（n=4）/ ×6（n=6）
     半边卡 ×2
     交换卡 ×1
3) 角卡输出固定 Q1（左右柱分别在 Q4、Q2）
4) 废料仍在数据里、但不在可见 CardStep 里
5) 半边卡 Mode 正确：能从两个角拼的标 FromCorners，否则 WholeHalf
6) 旧接口零破坏：现有 `Recipe` / `ProductionGraph` 结构不动
```

---

## 7. 一句话

> **只加「卡片投影」这一层 + 一个 `NormalizeToQ1`；
> 求解器一行不改，所有差异都收敛在展示层。**

---

## 3.5 前态与「输入 = 上一层输出」的严格链（2026-11-20 补充）

```
角工序的输出  ──→  半半边（不显示）  ──→  半边工序的输入
半边工序的输出 ──→  交换工序的输入
交换工序的输出 ──→  目标图形
```

**必须满足的三条**：

| # | 规则 | 含义 |
|---|---|---|
| **R1** | 每张卡的 `Inputs` = **上一层卡片的 `Output`** | 不是「上一层的前态」，是产物 |
| **R2** | 每张卡的 `前态`（PreState）是**卡内私有**的，不当作下一层的输入 | 前态只在卡内出现，跨卡传递的永远是输出 |
| **R3** | **半半边工序不显示** | 它只贡献一个「装配结果」：角1+角2（+角3…）交换后得到的图形 |

**推论（对 `CardBuilder` 的要求）**：

```
· 角卡 Output  = 归一化到 Q1 的「目标角 + 左右柱」        ← 已是产物
· 半半边      = 把该侧所有角卡 Output 交换到一起的结果     ← 只算形状，不建卡
· 半边卡 Inputs = [半半边A, 半半边B]
· 半边卡 Output = 目标半边（k 列 + 左右柱）
· 交换卡 Inputs = [半边1 Output, 半边2 Output]
```

**容易搞错的点**：半边卡与交换卡内部都有「前态」——
例如交换卡会先把两个半边摆到前态再做 `Exchange`。
**这些前态属于卡内，不向上层暴露**，否则卡片之间就会出现「前态 → 前态」的错误衔接。
