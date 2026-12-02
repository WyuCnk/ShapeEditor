# TMAM 算法验证 · 进展与待办（交接给 Core 智能体）

> 2026-12-01（方案 B 之后更新）。整理当前状态：已完成什么、验证到哪一步、卡在哪、需要什么才能继续。
> 相关文档：`docs/solver4-report.md`、`docs/tmam-verification-01-first-case.md`、
> `docs/prompt-for-main-agent-rotation-b.md`、`docs/migration-p0..2-report.md`、`docs/migration-tools-report.md`。

---

## 1. 目标

把推理方的 TMAM 算法（论文 I–VII）移植进 `ShapeEditor.Core`，并在**真实数据集**上验证：

1. **判定正确**：算法说"可做/不可做"与真实可制作性一致；
2. **构造正确**：说"可做"时给出的配方，必须能被真实 `ShapePhysics` 逐步回放并得到目标；
3. 验证通过的算法将来并入三端（Web/WPF/MAUI）的分析路径——UI 不用改，只换 Core 内部求解器。

---

## 2. 已完成的基础设施

| 项目 | 内容 | 状态 |
|---|---|---|
| **P0 迁移** | 位运算引擎、`ShapeBridge`、`ShapeSetStore` | ✅ 与旧项目逐字节一致 |
| **P1 服务层** | `ShapeSet`（流式）、搜索服务、`MergeJoin`、`VerifyService` | ✅ 4q4l 集合逐项相等 |
| **P2 CLI** | `search/sort/compare/verify/export` | ✅ 6 个 bin SHA256 与旧项目相同 |
| **Tools** | EPPlus xlsx（失败清单 + 竖式图） | ✅ openpyxl 校验通过 |

### 关键路径

```
数据集（只读，不要拷）：
  E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l4\grouped\unswappable-shapes.bin    2,002,457 条
  E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l5\grouped\unswappable-shapes.bin  251,177,410 条

算法：ShapeEditor.Core/Analysis/Tmam/Solver4.cs + Solver4MinimalStart.cs
回放：ShapeEditor.Core/Analysis/Tmam/Solver4Replay.cs + Production/Replay.cs
入口：ShapeEditor.Tests --solver4 bin|sample|enumerate|single|witnesses|compare|codes|find
回归：artifacts/solver4/codes-120.txt
```

### 常用命令

```powershell
# 4q4l 全量（FailFast；判不可做 = 失败）
ShapeEditor.Tests.exe --solver4 bin `
  --file E:\...\p4_l4\grouped\unswappable-shapes.bin `
  --threads 8 --mode failfast --expect-producible

# 120 条已知误判回归
ShapeEditor.Tests.exe --solver4 codes --file artifacts\solver4\codes-120.txt

# 4q2l 枚举 × 暴力 BFS
ShapeEditor.Tests.exe --solver4 enumerate --layers 2 --bfs
```

并行按**连续分块**（`chunk = ceil(total/threads)`），每线程独立统计；
FailFast 抢首个失败后取消全部；Full 汇总后输出。默认 FailFast。

---

## 3. 验证结果（截至本轮）

### 3.1 与暴力 BFS 逐条一致（强证据）

| 规格 | 条数 | 结果 |
|---|---|---|
| 4q1l | 256 | 逐条相等，分歧 0 |
| 4q2l | 65,536 | **逐条相等**（可做 35,281 / 不可做 30,255；两个方向的分歧都是 0） |
| 4q3l | 202,136 抽样 | 可做 46,481 / 不可做 155,655 / 回放失败 0（68.8 s，2,936 条/秒） |

> 4q3l 未全枚举；按实测吞吐全量 16.7M 约 1.5 小时，随时可补。

### 3.2 4q4l 全量（2,002,457 条）

| | 方案 B 之前 | 方案 B 之后 | **Phase 1 之后** |
|---|---:|---:|---:|
| 可制作 | 1,714,142 | 1,995,476 | **2,002,457** |
| 不可制作 | 288,315 | 6,981 | **0** |
| 可制作但回放失败 | 0 | 0 | **0** |

- Phase 1 全量耗时 1,149 s（8 线程，1,743 条/秒）；rank 0 = 1,995,476、**rank 1 = 6,981**（原「底部针」那批）、rank ≥2 = 0；
- 4q4l 前 20 万条：不可做 674 → **0**。

### 3.3 120 条已知误判回归

| | 方案 B 之前 | 方案 B 之后 | **Phase 1 之后** |
|---|---:|---:|---:|
| Solved（回放通过） | 77 | 119 | **120 / 120** |

Phase 1 补齐 `pin_predecessors` / `stack_predecessors` 后，最后那条
`P-P-P-P-:----P-Cu:CuCu--Cu:crP-----` 已可解（rank 1）：
尾部 = **一次真实 Pin（z0 全变针）+ 两次含针上料 Stack**，与参考实现第 43–47 步完全一致。

### 3.4 4q5l（**全量完成**）

**251,177,410 条全部可做，判不可做 0，回放失败 0。**

分段执行（每段 2000 万，`--skip` 续跑，4 线程，`--fast --halves`）：

| 段 | 范围 | 可做 | 不可做 | 回放失败 |
|---|---|---:|---:|---:|
| A | 0 – 1200万 | 12,000,000 | 0 | 0 |
| （早先） | 1200万 – 3200万 | 20,000,000 | 0 | 0 |
| 1–10 | 3200万 – 23200万 | 200,000,000 | 0 | 0 |
| 11 | 23200万 – 25117万 | 19,177,410 | 0 | 0 |
| **合计** | | **251,177,410** | **0** | **0** |

### 3.5 任意高度（H≥6）的判据

按定理 2.3 放开高度限制后，**H≥6 的半边不能用「规则 A + 稳定」判**：

```
H ∈ {4,5}：规则 A + 稳定（已穷举验证等价）
H ≥ 6    ：必须真实构造（ExchangeChain + 回放）
           构造失败 ⇒ HalfUnproven（未知），不是 Unsolvable
```

实测 6 层「规则 A + 稳定」的半边中，**约 0.05% 构造不出**（10,000 条抽样中 5 条）。

4q6l 冒烟：rank 0 / rank 1 / 不可做 / 200 随机半边 全部通过；
单条耗时：rank 0 约 1–2 ms、rank 1 约 175 ms。

## 4. 方案 B（轴 1 解锁）做了什么

### 根因

```
ShapePhysics.Cut 只能切 West=(q0,q1) / East=(q2,q3)
轴 1 的两半是 (q1,q2) / (q3,q0) —— 切不出来
⇒ 必须先旋转，让半形落到 q0q1 / q2q3
⇒ 但 _finish 在旋转坐标系追加，产物是旋转过的 operand，不是 target
```

### 修法（与任务书的一处偏离，已确认自洽）

- `Recipe` 新增 `Rotation`（产物顺转多少才等于 `Shape`）；
- `TryStartMinimal` 在**切点框架**工作：`operand = Rotate(target, -axis)`，
  `source = Solver4MinimalStart.Build(operand, 0)`，两半取 0/2，交换后转回原坐标系再 `FinishWithStacks`；
- **`Rotation` 记在交换起点节点**，不是配方根节点：每个节点的 `Shape` 仍是原坐标系产物，
  逐层回放不需要旋转，也不需要把旋转标记传播进 Tail；
- 回放器只在交换节点按 `Rotation` 解释产物：`Rotate(product, Rotation) == 节点快照`。

> 1,995,476 条配方逐层回放 0 失败，未发现「内部节点也需要旋转」的反例。

### 顺带修掉的探针 bug

`Solver4Probe.ProcessShapes` 把 `RunCore(0, 0, ...)` 的 total 传成 0（sample/enumerate 恒跑 0 条），
且判定字节数组从未落盘（`--bfs` 对照必崩）。已修复；4q2l 枚举现在可复跑并通过。

---

## 5. Phase 1：尾部前驱改为参考实现完整版（已解决）

### 做了什么

`docs/solver4-reference-alignment.md` 给出参考实现原文后，按原文移植：

| 函数 | 位置 | 说明 |
|---|---|---|
| `pin_predecessors` | `Solver4Inverse.cs` | 完整版：forced / forbidden / available 组合 / `_sources_fit` / 逐格枚举 / 真实 `ShapePhysics.Pin` 复核 |
| `stack_predecessors` | 同上 | 含 `close_stack_prefix` / `unanchored_additions` 闭包 |
| `pin_prefix_limits` / `pin_base_possible` | 同上 | 已实现（H=5 的 `pin_families` 分支属 Phase 2） |
| `Tail` | `Solver4.cs` | 接回参考结构：`_start` → `stack_predecessors` → `pin_predecessors` → 递归 → 真实 Pin 复核 → `_finish` |
| `FinishWithStacks` | 同上 | 改为 `append_noncrystal` 原文（逐层真实 Stack + fold 逐格相等） |

### 效果

```
4q4l：判不可做 6,981 → 0（2,002,457 条全部可做，回放失败 0）
120 条：119 → 120
单例 P-P-P-P-:...：Solved，rank 1，11 ms（6 步尾部与参考实现逐行一致）
```

### Phase 2：4q5l 尾部（已完成）

| 函数 | 位置 | 说明 |
|---|---|---|
| `pin_families` | `Solver4InverseFamilies.cs` | 族 = `lower`(前四层逐格) + `top_crystals`(顶层晶体掩码)；含 `_source_patterns` / `pin_column_at` / `pin_column` / `_required_cap_contacts` / `pin_image_matches` / `PinFamily.members` |
| `cut_families` | 同上 | 按融合分量删除效果枚举，`CutFamily.members` |
| 五层 `_tail` 分支 | `Solver4.cs` | `pin_prefix_limits` → grounded `stack_predecessors` → `pin_families` → `_family_recipe` → 递归 |
| `optional_top` | `Solver4MinimalStart.cs` | 只在五层模板上使用 |

注明「推断/实现层选择」的 4 处（详见 `docs/solver4-report.md`）：
① `cut_families` 收口用真实 `ShapePhysics.Collapse` 代替 `rules.collapse`（同语义）；
② 内部断言 `RuntimeError` 改为「跳过候选 + debug note」；
③ `minimal_start` 两个切向用「转切点框架 + start=0」实现（同一划分）；
④ `optional_top` 用 `z == layers-1` 判定（五层下等价）。

结果：4q5l 前缀 100 万抽样 0 不可做、回放 0 失败；4q5l 双针见证 Solved（rank 2）。
## 6. 已知偏差与限制（如实记录）

1. **4q4l「恰 1 次尾针紧确」没复现**：论文门拱见证我们零尾针就做出来了（真实回放通过），
   2M 条里 rank ≥ 1 = 0。要么论文紧确性结论有误，要么我们复刻的见证图形与论文不完全一致。
2. **4q5l z4 保留晶双针见证做不到**：① 我们的 `Stack` 会碎掉上料里的晶体；② `pin_families` 未完整。
   影响：4q5l 可做判定偏保守。
3. **4q5l 模板二/三未实现**，半形做不出时如实报 `HalfUnproven`。
4. **半形原子停在「带柱列 S」**（论文定理 3 的层级），未展开到基础料完整步序。
5. **`H ≥ 6` 未支持**（报 `HalfUnproven`）。
6. **4q3l 未全枚举**（抽样 20.2 万）。

---

## 7. 数据与产物位置

```
D:\ShapezEditor\artifacts\solver4\     日志、失败 CSV、codes-120、summary（最大 240 KB）
E:\ShapeEditor-artifacts\tools\        Excel 验证产物
docs\solver4-report.md                 详细报告
docs\tmam-verification-01-first-case.md  第一例的完整分析
artifacts\tmp\tmam-txt\tmam-1..7.txt    论文 PDF 文本抽取
```

> D 盘空间紧张（约 11 GB 可用）：大数据集只读 E 盘原路径，**不要拷贝**。

---

## 8. 建议的下一步

1. 实现**底部针模板**（当前唯一系统性缺口），目标：4q4l 的 6,981 → 0，120 → 120；
2. 重跑 4q4l 全量 + 120 回归确认；
3. 补跑 4q3l 全枚举（约 1.5 小时）作为小层数完整证据；
4. 4q4l 收敛后再跑 4q5l 全量（251,177,410 条，约 10 小时）；
5. 再考虑 Solver6（ulong 32 格限制：6q4l=24 ✅、6q5l=30 ✅、6q6l=36 ❌）。
