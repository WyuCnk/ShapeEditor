# TMAM 算法验证 · 进展与待办（交接给 Core 智能体）

> 2026-12-01。整理当前状态：已完成什么、验证到哪一步、卡在哪、需要什么才能继续。
> 相关文档：`docs/solver4-report.md`、`docs/migration-p0-report.md`、`docs/migration-p1-report.md`、
> `docs/migration-p2-report.md`、`docs/migration-tools-report.md`、`docs/tmam-theory-reading-notes.md`。

---

## 1. 目标

把推理方（Core 智能体）的 TMAM 算法（论文 I–VII）移植进 `ShapeEditor.Core`，并在**真实数据集**上验证：

1. **判定正确**：对每个图形，算法说"可做/不可做"要与真实可制作性一致；
2. **构造正确**：说"可做"时给出的配方，必须能被真实 `ShapePhysics` 逐步回放并得到目标；
3. 验证通过的算法将来并入三端（Web/WPF/MAUI）的分析路径——**UI 不用改**，只换 Core 内部求解器。

---

## 2. 已完成的基础设施（可直接用）

| 项目 | 内容 | 状态 |
|---|---|---|
| **P0 迁移** | 位运算引擎（`Bitwise/Engine/Collections`）、`ShapeBridge`、`ShapeSetStore` | ✅ 与旧项目逐字节一致 |
| **P1 服务层** | `ShapeSet`（不可变、流式）、`UnswappableSearchService`、`ShapeSetComparer.MergeJoin`、`VerifyService` | ✅ 4q4l 集合逐项相等 |
| **P2 CLI** | `search / sort / compare / verify / export` + `--solver4` 校验入口 | ✅ 4q4l 6 个 bin SHA256 与旧项目相同 |
| **Tools** | EPPlus Excel 导出（失败清单 + 竖式图） | ✅ openpyxl 校验通过 |

### 关键路径

```
数据集（只读，不要拷）：
  E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l4\grouped\unswappable-shapes.bin   2,002,457 条
  E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l5\grouped\unswappable-shapes.bin   251,177,410 条
  （同目录还有 simplified\ 版本，两份内容不同）

算法：ShapeEditor.Core/Analysis/Tmam/Solver4.cs（4 象限）
回放：ShapeEditor.Core/Analysis/Tmam/Solver4Replay.cs + Production/Replay.cs
校验入口：ShapeEditor.Tests --solver4 bin|sample|enumerate|single|witnesses|compare
```

### 校验命令（默认 FailFast）

```powershell
# 4q4l 全量，按"数据集全部可制作"口径（判不可做 = 失败）
ShapeEditor.Tests.exe --solver4 bin `
  --file E:\...\p4_l4\grouped\unswappable-shapes.bin `
  --threads 8 --mode failfast --expect-producible

# 4q5l 全量（2.51 亿条，约 10 小时，流式 37 MB）
ShapeEditor.Tests.exe --solver4 bin `
  --file E:\...\p4_l5\grouped\unswappable-shapes.bin `
  --threads 8 --mode failfast --expect-producible --progress 5000000
```

`--mode full` 收集全部失败（受 `--max-failures`），`--format csv`（UTF-8 BOM）/`jsonl`；
并行按**连续分块**（`chunk = ceil(total/threads)`），每线程独立统计，FailFast 抢首个失败后取消全部。

---

## 3. 验证结果（已完成）

### 3.1 与暴力 BFS 的逐条一致性（强证据）

| 规格 | 条数 | 结果 |
|---|---|---|
| 4q1l | 256 | **逐条相等，分歧 0** |
| 4q2l | 65,536 | **逐条相等**（可做 35,281 / 不可做 30,255） |
| 4q3l | 16,777,216 | 未全枚举；均匀抽样 202,136 条，回放失败 0 |

### 3.2 4q4l 全量（2,002,457 条）

```
可做        1,714,142  （85.60%）
不可做        288,315  （14.40%）
回放失败            0
rank 0      1,714,142；rank ≥ 1 = 0
```

- 并行一致性：threads 1/4/8 的**判定指纹逐字符相同**（`002566B15C56B7F6-041E05A1C639F826`）；
- 吞吐（20 万子集）：1 线程 5,445/s、4 线程 10,933/s（2.01×）、8 线程 11,043/s（2.03×，4 线程已打满）；
- 全量耗时：8 线程 233.8 s、4 线程 243.1 s、1 线程 558.2 s；
- 与现有 `ProductionPipeline` 对照（2,000 条抽样）：
  `都判可做 1,231`｜`Solver4 可做而管线 Uncovered 730`｜**`管线可做而 Solver4 不可做 0`**。

### 3.3 4q5l 抽样（10 万，不跑 11 GB 搜索）

```
可做 80,344（80.34%）｜不可做 19,656｜回放失败 0
strict 模式 2 万条结果相同（没有一条依赖弱证据）
```

### 3.4 校验模式与并行（已按用户要求）

```
默认 FailFast：任一线程发现失败 ⇒ 抢首个 ⇒ 取消全部 ⇒ 只输出该条
Full：跑完汇总各线程局部统计
分块：连续 chunk，不重不漏（有单测）
```

---

## 4. 失败口径的变化（**当前用第二版**）

| 版本 | 失败定义 | 4q4l 结果 |
|---|---|---|
| 第一版（已废弃） | 只算「说可做但回放失败」 | 0 失败 |
| **第二版（现行）** | 数据集视为**全部可制作** ⇒ 判 `Unsolvable / HalfUnproven / Unsupported` **也算失败** | **288,315 个失败（14.4%）** |

第二版下 4q4l 前 20 万条的失败分布：

```
stage：start 15,309（59.6%）｜tail 10,388（40.4%）
       ruleA 0｜support 0｜template-missing 0｜replay 0
```

即**静态判据零误杀**，全部卡在「没有合法交换起点 / 尾部穷尽」⇒ 缺的是构造能力。

---

## 5. 第一例失败图形（关键线索）

```
index       24,576        （前 7 条判可做；4q4l 与 4q5l 全量命中同一图形）
hex         00000000012B8AB2
shortCode   Cu--crCu:CuCu--Cu:crCuCu--:P-------
cells       P...|cTT.|TT.T|T.cT      ← 顶层在前 z3..z0
逐列(底→顶)  q0=TTcP  q1=.TT.  q2=c.T.  q3=TT..
```

### 我们对它的独立核查

```
stable = True
Collapse(shape) == shape      ← 稳定
四列全合法（规则 A）           ← 合法
K 类                          ← 通过
```

### 两个求解器的结论

| 求解器 | 结论 | 原因 |
|---|---|---|
| 移植的 Solver4 | Unsolvable（stage=start） | 两条轴切开后各有一个半边单独不稳；`pin_bound = 0`（最低晶体在 z0）；剥顶层后仍无解 |
| 现有 `ProductionPipeline` | Uncovered | 半边装配两条轴都失败（一侧半边可得、另一侧不可得） |

### 这说明什么（两种可能，尚未定论）

**A. 数据集里并非全部可制作**
`unswappable-shapes.bin` 的语义是「无法靠交换两个稳定半边做出来」，**不等于「可制作」**。
旧项目的 TMAM 验证产物 `p4_l4\tmam\` 是**空目录**，没有 ground truth。

**B. 论文 Solver4 还缺四个辅助函数**
论文 II 伪代码只给了 `solve` / `_start` / `_tail`，以下四个**只被调用、没有定义**：

```
minimal_start(...)         起点降格/去顶（让两半可各自稳定）
pin_prefix_limits(target)  尾部 Pin 前缀平移剪枝
pin_families(...)          按顶层晶体掩码 + 下方柱高分类
predecessors(...)          可剥离上料前驱（一般层数）
```

`minimal_start` 很可能正是处理"半边依赖另一半支撑"的机制。

---

## 6. 当前卡点（需要 Core 智能体回答/提供）

1. **判定 A 还是 B**：
   `Cu--crCu:CuCu--Cu:crCuCu--:P-------`（4q4l）到底**可不可制作**？
   - 若**不可制作** ⇒ 数据集含非可制作图形，"判不可做 = 失败"的口径要撤回，改用旧项目的 TMAM 标签（但 `p4_l4/tmam` 是空的）；
   - 若**可制作** ⇒ 请给一条构造步骤（或指明依赖哪个缺失函数）。
2. **四个辅助函数的定义**，或 **Python 参考实现**（`shapez2_tmam/synthesis/solver4.py`、`corners.py`、`pin_patterns.py`）。
   本机已搜：`shapez2_tmam` 目录不存在、`solver4.py` 不存在、旧项目只有另一套 `XianYuTmamSolver`。
3. **数据集口径**：`grouped` 与 `simplified` 两份 `unswappable-shapes.bin` 内容不同（4q4l 交集 1,858,615 / 并集各 2,002,457），验证时该用哪一份、是否都视为"可制作"。

---

## 7. 已知偏差与限制（如实记录，未粉饰）

1. **4q4l「恰 1 次尾针紧确」没复现**：论文的门拱见证我们零尾针就做出来了（真实回放通过），2M 条里 rank ≥1 = 0。要么论文的紧确性结论有误，要么我们复刻的见证图形与论文不完全一致（层序/朝向）。
2. **4q5l z4 保留晶双针见证做不到**：原因 ① 我们的 `Stack` 会碎掉上料里的晶体（与反编译源码一致）；② `pin_families` 未做到论文完整度。影响：4q5l 可做判定偏保守。
3. **4q5l 模板二/三未实现**，半形做不出时如实报 `HalfUnproven`。
4. **半形原子停在「带柱列 S」**（论文定理 3 的层级），未展开到基础料完整步序。
5. **`H ≥ 6` 未支持**（报 `HalfUnproven`）。
6. **4q3l 未全枚举**（降级为 20.2 万抽样）；按实测吞吐全量约 5.6 分钟，随时可补。

---

## 8. 数据与产物位置

```
D:\ShapezEditor\artifacts\solver4\        4q4l/4q5l 的日志、失败 CSV（单文件 <20 KB）
E:\ShapeEditor-artifacts\tools\           Excel 验证产物（xlsx/CSV/脚本）
docs\solver4-report.md                    详细报告（32 KB）
docs\tmam-theory-reading-notes.md         七卷精读笔记
artifacts\tmp\tmam-txt\tmam-1..7.txt      论文 PDF 的文本抽取（便于检索）
```

> D 盘空间紧张（约 11 GB 可用）：大数据集只读 E 盘原路径，**不要拷贝**。

---

## 9. 建议的下一步（给 Core 智能体）

1. 先回答 §6 的三个问题（尤其第一例图形可不可制作）；
2. 若结论是 B：提供 `minimal_start` / `pin_prefix_limits` / `pin_families` / `predecessors` 的定义或参考实现；
3. 我们按定义实现后，重跑：
   ```
   --solver4 bin --file ...p4_l4... --expect-producible --mode failfast --threads 8
   ```
   看「首个失败」是否后移、288,315 是否下降；
4. 迭代到 4q4l 全量 0 失败，再跑 4q5l 全量（251,177,410 条，约 10 小时）；
5. 4q4l/4q5l 收敛后，再考虑 Solver6（受 ulong 32 格限制：6q4l=24 ✅、6q5l=30 ✅、6q6l=36 ❌）。
