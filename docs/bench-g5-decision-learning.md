# G5 决策表优化：Bench 执行方案与提示词

> 本文件用于在 Bench 机（i5-12400F 6C12T / 64 GB）上执行"决策表压缩"实验。
> 本机（dev，16 GB）负责：正确性实验、条件维护、小样本测量。
> Bench 负责：全量（251,177,410 条）决策数据生成与决策列表学习。

---

## 1. 背景与目标

### 现状

- 4q5l 数据集：`unswappable-shapes.bin`，251,177,410 条，**全部可制作**。
- 当前算法（TMAM-G5）用**条件表**驱动：
  - I2 每层 strip 表：L4 27 条 / L3 24 / L2 16 / L1 16 / L0 4；
  - I4 抬升表 31 条；
  - fill / halves / stack / I5 特殊集为写死逻辑。
- 正确性：拟合前条件（R68）失败 1,502 条；拟合后（R86/R87）修好这 1,502 条，但误伤约 6.85 万条。
  两套条件取并集可覆盖全部图形，标签唯一（见 §2）。

### 目标

从零学习一套**更小、更可读**的决策表，替换现有的每层 strip 表（以及可能的抬升表），
要求：**在全量 251,177,410 条上零失配**。

### 为什么在 Bench

- 全量层决策：251,177,410 × 5 = **12.5 亿**条，原始约 11 GB（压缩后）；
- dev 机 16 GB 内存放不下，Bench 64 GB 可以整表驻留；
- 每次全量验证本机要 2.5 小时，Bench 更快（更多核心 / 更高主频）。

---

## 2. 标签定义（唯一、完备）

```
对每条图形：
  · 若它属于"拟合前失败集"（1,502 条）→ 用拟合后条件（R86）的决策序列
  · 否则                                → 用拟合前条件（R68）的决策序列
```

- 拟合前失败集：`artifacts/g5/failures/R68.bin`（1,502 条）
- 拟合后失败集：`artifacts/g5/failures/R87.bin`（70,024 条，含被误伤的）

> 注意：R87.bin 里的 70,024 条中，只有 1,502 条属于"需要特殊决策"的集合；
> 其余 68,522 条应使用 R68 的决策。生成标签时按 R68.bin 判定，别用 R87.bin。

---

## 3. 执行步骤

### 步骤 0：环境准备

```powershell
git clone <repo> D:\ShapezEditor    # 或直接从 dev 机同步
cd D:\ShapezEditor
dotnet build ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release -m:1 -nodeReuse:false
```

数据（从 dev 机复制或按原路径挂载，只读）：

```
E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l5\grouped\unswappable-shapes.bin
E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l5\grouped\halves.bin
```

### 步骤 1：全量决策数据生成

用探针把每条图形每层的 (局部键, mask) 流式导出（不要聚合，导出原始三元组）：

```powershell
ShapeEditor.Tests.exe --g5 run `
  --file <unswappable-shapes.bin> `
  --conditions artifacts\g5\R68\conditions.json `
  --mode full --fill fast `
  --decision-dump artifacts\bench\decisions.bin
```

要求（需先实现，见 §5）：`--decision-dump` 每条图形每层写一条定长记录：

```
uint64 key      // 局部键（位布局见 §5）
uint8  mask     // 该层最终 mask
uint8  layer    // 0..4
```

共 12.5 亿 × 10 B ≈ 12.5 GB。按层分文件更省内存（`decisions.L4.bin` 等）。

**特殊处理**：`R68.bin` 里的 1,502 条要用 R86 的决策，可以：

```
① 先用 R68 跑全量导出；
② 再用 R86 单独跑 R68.bin（1,502 条），把对应记录覆盖进导出文件。
```

### 步骤 2：可压缩性测量（不需要学习器）

对每层的 `(key → mask)` 做聚合：

```
· 不同键数
· 冲突键数（同 key 出现 ≥2 种 mask）
· 冲突样本数占比
· 覆盖 99% / 99.9% / 100% 样本分别需要多少键
```

**判定标准**：

| 冲突占比 | 结论 |
|---|---|
| 0 | 存在精确局部表，直接进入步骤 3 |
| <0.01% | 加特征（列剖面、fillable）后重测 |
| >0.1% | 局部表不可行，改为"两套表 + 分诊"方案 |

### 步骤 3：决策列表学习

算法（贪心集合覆盖 + CEGIS 修复）：

```
1. 按样本数从多到少遍历键；
2. 用"最简谓词合取"覆盖当前键（谓词从现有词汇表取：types/enable/支撑标记/格子类型）；
3. 移除已覆盖样本，重复直到覆盖 99%；
4. 剩余样本逐条生成窄规则（精确匹配）；
5. 全量验证：若某条图形被规则判成错误 mask → 作为反例加入，回到 2。
```

约束：

```
· q1↔q3 镜像：学一半，自动生成另一半；
· 每条规则 ≤6 个谓词（可读性）；
· 输出格式与现有 conditions.json 完全一致（可直接被引擎加载）。
```

### 步骤 4：验证

```powershell
ShapeEditor.Tests.exe --g5 run `
  --file <unswappable-shapes.bin> `
  --conditions artifacts\bench\learned.json `
  --mode full --fill fast `
  --failures-bin artifacts\bench\learned-failures.bin `
  --out artifacts\bench\verify
```

要求：失败 **0** 条，用时记录（性能不能比现有表差 20% 以上）。

### 步骤 5：产出一份报告

```
docs/bench-g5-report.md：
  · 学习前/后的规则条数对比（每层）
  · 每层冲突率与关键统计
  · 全量验证结果（条数、用时、吞吐）
  · 学出来的规则表（完整打印）
  · 与手工表的差异总结
```

---

## 4. 验收标准

```
1. 学出来的表在全量 251,177,410 条上失败 0；
2. 规则总数比现有（87 条层规则 + 31 条抬升）少 ≥30%；
3. 每条规则 ≤6 个谓词，且满足 q1↔q3 镜像；
4. 全量用时不超过现有表的 1.2 倍；
5. 报告齐全，可直接合入仓库。
```

---

## 5. 需要先实现的工具（dev 机完成）

- [ ] `--decision-dump <path>`：流式导出 (key, mask, layer)；
- [ ] `--decision-stats <path>`：聚合统计（键数/冲突/覆盖分布）。

局部键位布局（64 位）：

```
bits  0.. 7   本层 4 格类型（每格 2 位：0=空,1=普通,2=顶针,3=晶体）
bits  8..11   本层 enable 4 位
bits 12..19   上层 4 格类型
bits 20..27   下层 4 格类型
bits 28..43   本层支撑标记 1..4（各 4 位）
bits 44..46   层号
```

---

## 6. Bench 提示词（直接粘贴给 Bench 上的 agent）

```
你在 Bench 机（64 GB 内存）上工作，仓库已 clone 到 D:\ShapezEditor，
数据在 E:\Shapez2.Next\...\data\p4_l5\grouped\（只读）。

任务：按 docs/bench-g5-decision-learning.md 执行 G5 决策表压缩实验。

要求：
1. 先读该文档，确认工具（--decision-dump / --decision-stats）已实现；
   如果没有，先实现并写单测，再继续。
2. 严格按 §3 步骤执行；每步产物写到 artifacts\bench\。
3. 步骤 2 的冲突率结果先报告给我，等我确认后再做步骤 3 的学习。
4. 全量验证必须失败 0 条才算成功；有失败就把失败集导出并报告。
5. 不要修改 E: 盘任何文件；不要 push 到远程，只提交本地。
6. 报告用中文，数据要贴具体数字（条数、占比、用时、吞吐）。

先做完步骤 1 和 2，把统计结果贴出来。
```

---

## 7. 时间预估

| 步骤 | 内容 | 预计 |
|---|---|---|
| 0 | 环境 + 编译 | 30 分钟 |
| 1 | 全量决策导出 | 2–3 小时（12.5 GB IO） |
| 2 | 聚合 + 统计 | 30 分钟 |
| 3 | 学习（多轮） | 1–2 天 |
| 4 | 全量验证（每轮） | 1.5–2 小时 |
| 5 | 报告 | 2 小时 |

---

## 8. 风险与止损

```
· 冲突率 >0.1%  ⇒ 局部表不可行，止损，转"两套表 + 分诊"
· 学出来规则数 ≥ 现有表 ⇒ 说明已接近内在复杂度，止损，转"消融死规则"
· 全量验证反复出现少量失败 ⇒ 用 CEGIS 补规则；若补到规则数超过现有表，止损
```
