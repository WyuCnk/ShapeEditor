# TMAM 算法 ulong 化 · 设计方案（讨论稿，未改代码）

> 2026-12-02。参考实现：`E:\Shapez2.Next\Shapez2.Core\Tmam\`（旧项目的 ulong 原生 TMAM）。
> 目的：讨论「把 TMAM 算法 ulong 化」的架构，以及**如何保证与对象版（ShapeDocument）一致**；
> 并回答「以后要测多个 TMAM 算法，是否需要给每个算法配一套转换器」。

---

## 1. 旧项目的做法（已读源码）

```
ITmamSolver.Solve(ulong value, bool output) → TmamResult
ITmamAnalyzer.Analyze(ulong value, int iteration) → HybridResult
HybridTrace 里全是 ulong 快照（OriginalValue / CanonicalValue / MaskSC / ...）
```

要点：

1. **算法接口直接吃 `ulong`**，不经过对象模型；
2. 原语来自 `ShapeEngine`（`CollapseValue` / `CutValue` / `PinValue` / `QuickStackWithEmptyValue` / `DetermineEnterable` / `Groups` / `Stationary` / `Masks`）；
3. 需要解释时用 **Trace 对象装 ulong 快照**，最后由报告层（Excel / 显示）转成图形；
4. 方向约定写死在 Trace 注释里（原方向 vs 规范方向），这是最容易出错的地方。

⇒ 他们的"转换器"只有两处：**输入解析**（文本/bin → ulong）与**输出渲染**（ulong → 图形/报表）。
算法本身不接触对象模型。

---

## 2. 我们要解决的两个问题

### 问题 A：ulong 版与对象版出现差异时，如何定位与保证一致？

### 问题 B：以后要测多个 TMAM 算法，是否每个都要一套转换器？

---

## 3. 问题 A：一致性保障（分四层）

### 第 1 层：原语层——单一实现 + 差分校验

```
ShapeEngine（ulong，快）  ⇄  ShapePhysics（对象，基准）
```

- **只允许一套生产实现**（ulong 版），对象版只作为**测试用的裁判**；
- 差分测试已经是现成的：P0 做过 **3,016 万次比对、差异 0**（Collapse/Cut/Pin/Stack + 分组 + 支撑）；
- 每次改 ulong 原语，必须重跑差分 + 指纹对比。

> 原则：**不要在算法层重新实现物理**。所有算法只调 `TmamOps`（见 §4），物理正确性由第 1 层保证。

### 第 2 层：编码层——往返与等变性（property-based）

| 性质 | 测试 |
|---|---|
| 往返 | `ToValue(ToDocument(v)) == v`（随机 1000 例） |
| 短代码往返 | `FromShortCode(ToShortCode(v)) == v` |
| 旋转等变 | `ToValue(Rotate(doc)) == RotateValue(ToValue(doc))` |
| 归一化一致 | `EquivalentShapeValue(v)` 与对象版归一化结果相同 |
| 颜色忽略 | 只改颜色不改 ulong |

这层能抓 90% 的"看起来对但位序错了"的问题（历史上踩过：象限顺序、层方向、颜色位）。

### 第 3 层：算法层——对象版做裁判，只在测试里存在

迁移期间：

```
ulong 版 Solver4（生产）  vs  对象版 Solver4（测试裁判）
```

- 语料：
  - 4q1l/4q2l 全枚举（与暴力 BFS 对齐，最强证据）；
  - 4q4l 全量 2,002,457（判定指纹 + 内容指纹）；
  - 120 条已知误判；
  - 4q5l 100 万抽样（指纹）。
- 判定一致 + **内容指纹**一致（不只比较计数）；
- 收敛后，对象版**退役到测试工程**（不进生产程序集），只保留在回归里。

### 第 4 层：证书层——所有 "可做" 必须能被真实回放（永远保留）

这一层是**跨实现的最终保险**，也是最该保留的：

```
无论哪个 ulong 算法给出 Solved，
它的配方都必须能被【对象版 ShapePhysics】逐步回放并得到目标。
```

- 优点：即使 ulong 实现有隐蔽 bug，只要它给出配方，回放能抓住；
- 代价：每条 Solved 一次对象回放——批量校验时可抽样（例如 1%）或只对"失败/可疑"样本全量回放。

> 现有 `Replay.Verify` 就是这层，**ulong 化后不要删**。

### 第 5 层（可选）：影子执行

关键算法（例如 Solver4）可在调试模式下**同时跑两版**，逐记录比较：

```
if (ulongVerdict != objectVerdict) → 记入 divergences.csv（hex + 两版 stage/reason）
```

只在 `--shadow` 开关下启用，生产批量校验不开（慢一倍）。

---

## 4. 问题 B：多算法的共享基础设施

### 结论：**不需要每个算法一套转换器**。共享三层，算法只写搜索逻辑。

```
┌──────────────────────────────────────────────┐
│ 入口层                                        │
│  短代码 / bin / ShapeSet  →  ulong（ShapeBridge）│
│  ulong → 图形 / CSV / Excel（ShapeBridge + Tools）│
└───────────────┬──────────────────────────────┘
                │ 只有这里出现 ShapeDocument
┌───────────────▼──────────────────────────────┐
│ 公共原语层 TmamOps（ulong）                     │
│  Collapse / Cut / Pin / Stack / Crystal       │
│  Rotate / Flip / Normalize / Masks            │
│  Groups / Support / ColumnText / RuleA        │
└───────────────┬──────────────────────────────┘
                │ 算法只依赖这一层
┌───────────────▼──────────────────────────────┐
│ 算法层（每个 TMAM 算法一个类）                  │
│  ITmamSolver.Solve(ulong, TmamOptions)        │
│  可选：TmamTrace（ulong 快照 + 操作标签）        │
└───────────────┬──────────────────────────────┘
                │ 统一由框架驱动
┌───────────────▼──────────────────────────────┐
│ 验证框架（与算法无关）                          │
│  corpus 读取（流式 + skip/stride）             │
│  FailFast / Full、并行、指纹                   │
│  证书回放（对象物理，抽样/全量）                 │
│  失败报表（CSV/xlsx）                          │
└──────────────────────────────────────────────┘
```

### 每个新算法只需要提供

```csharp
public interface ITmamSolver
{
    string Name { get; }
    TmamVerdict Solve(ulong value, TmamOptions options);
}

public sealed record TmamVerdict(
    TmamOutcome Outcome,      // Solved / Unsolvable / Unsupported / HalfUnproven
    ulong[]? Trace,           // 可选：关键步骤的 ulong 快照
    string? Reason);
```

- 转换、并行、指纹、报表、Excel 全部由框架提供；
- 算法内部只用 `TmamOps`，不碰 `ShapeDocument`、不碰文件、不碰线程。

### 为什么不做"泛型双后端"（`IShapeOps<T>` + ulong/document 两实现）

| 方案 | 一致性 | 性能 | 复杂度 |
|---|---|---|---|
| 泛型双后端 | 构造上一致 | **差**（虚调用/装箱，热循环 10^8 次） | 高 |
| 两份实现 + 差分 | 靠测试保证 | 好 | 中（每个算法写两遍） |
| **ulong 单实现 + 对象裁判** | 靠 4 层校验 | **最好** | **最低** |

推荐第三种：生产只有一份，对象版只在测试里。

---

## 5. 一致性失败时的分类与处理

出现分歧时，按这个顺序判定（避免"改来改去"）：

```
1. 编码层不一致？   → 往返/等变性测试先挂；修转换，不动算法
2. 原语不一致？     → 差分测试挂；修 TmamOps，不动算法
3. 算法逻辑不一致？ → 判定不同但证书都能回放 ⇒ 两个算法等价，记为"多解"
                     判定不同且一方证书回放失败 ⇒ 那一方有 bug
4. 理论分歧？       → 参考实现/论文核对，记为"未定"，不改代码
```

关键：**先证明"是不是编码/原语问题"，再怀疑算法**。历史经验：多数"算法不对"其实是位序或归一化。

---

## 6. 分阶段实施建议

### 阶段 1：公共原语层 `TmamOps`

- 包一层 `ShapeEngine`（已有），补 `RuleA`/`ColumnText`/`Groups`/`Support` 的 ulong 版；
- 差分测试：对 3,016 万语料重跑（P0 已有工具）；
- 验收：差异 0 + 指纹不变。

### 阶段 2：Solver4 ulong 化（第一个算法）

- `Solver4Bits : ITmamSolver`，逻辑逐段对照对象版；
- 迁移期用对象版做影子（`--shadow`）；
- 验收：4q1l/4q2l 全枚举、4q4l 全量、120 条、4q5l 1M 的判定 + 内容指纹一致；
- 证书：全量回放（对象物理）。

### 阶段 3：框架化

- 把探针里的 corpus/并行/指纹/报表抽成 `TmamHarness`；
- 新算法只实现 `Solve(ulong)`；
- 增加 `--solver <name>` 参数，多算法共用同一套校验。

### 阶段 4（可选）：更宽规格

- `ulong` 上限 32 格；若要做 10q6l（60 格）/18q17l（306 格）：
  - `UInt128` 覆盖 ≤64 格（10q6l、12q5l）；
  - 更宽用 `ulong[]` 位集；
- **只改编码层**（`ShapeCodec`/`Masks`），算法层通过 `TmamOps` 不变；
- 这一步先不做，等 4q 系列全部收敛。

---

## 7. 一句话结论

> **转换器只需要一套**（`ShapeBridge` + `TmamOps`），算法只写 `Solve(ulong)`；
> 一致性靠四层：原语差分 → 编码往返/等变 → 算法与对象版指纹对比 → 配方真实回放。
> 不推荐泛型双后端（性能与复杂度都不划算）。

---

## 8. 待确认的问题

1. 对象版 Solver4 在 ulong 化之后是**退役到测试**，还是保留在生产做兜底？
2. 4q5l 全量校验的证书回放要不要全量（每条 Solved 都回放），还是抽样 1%？
   - 全量：慢约 1.5–2×，但最强；
   - 抽样：快，但可能漏掉"ulong 版配方不合法"的个案。
3. 多算法是否需要一个统一 registry（`--solver solver4-bits|solver4-obj|solver6-...`）？
