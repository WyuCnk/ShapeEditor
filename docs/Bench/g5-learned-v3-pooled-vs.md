# G5 学得表 v3：同层池化 + 值集原子（112 条规则）

> 逐条人读规则见 [g5-learned-v3-pooled-vs-rules.md](g5-learned-v3-pooled-vs-rules.md)；表文件 `tables/conditions-learned-v3-pooled-vs.json`。

## 1. 摘要

| 项 | 值 |
|---|---:|
| 规则行数 | **112**（q1 41 / q2 30 / q3 41） |
| 按层 | L4 33 / L3 18 / L2 29 / L1 20 / L0 12 |
| 条件原子（掩码级：一个带掩码的类型/支撑/取值集合条件算 1） | **299**（类型单值 110 + 支撑 77 + 取值集合 112） |
| key 约束 | **116**（112 条「本列 enable=1」固定筛选 + 4 条其他象限「已拆」约束） |
| 合计约束（掩码级） | **415**；若按展开值级算：叶 456 + key 116 = 572 |
| 条件/规则 | 平均 2.67（0..7） |
| 含取值集合原子的规则 | 62 / 112 |
| JSON 大小 | 681.8 KB（含元数据/默认 key/note 等冗余字段） |
| 学习方式 | `--g5 minrule --spans out/spans-v3-full --post-init --pool-types --value-sets`（14 组池化，5.9 分钟） |
| 生成表 | `tools/rules-to-column-table.ps1`（跨类型同条件合并；q1/q3 进 q13 列角色折叠表） |
| 500k 验证 | `failEither=0`，`behavior.hash=0x43785CF5D535377A`（基线） |
| 全量 T5（251,177,410 + mirror） | **通过**：AC 243,607,282 + simple 7,570,128；I2 242,638,493 / I3 888,265 / I4 75,652 / I5 4,872；**failEither=0**；`behavior.hash=0xA76533375732CB5E`（与基线相同） |

## 2. 规则语义与结构

- **特征（87 维）**：类型 20（4 个角色 × L0..L4）+ 支撑标记 64（4 角色 × L1..L4 × 4 个标记）+ 同层其他象限 enable 3。`--post-init`：类型与支撑特征取「层初始化清空后」的形状（`ClearInitLayers`），与本引擎层初始化口径一致。
- **筛选（不是特征）**：本列 `enable=1`；由构建器写成 key 的 `enable.self="1"`。另有 4 条规则带其他象限的「已拆」约束（key.enable 非 `*`），写在人读表的「已拆」列。
- **列折叠**：列 q1、q2、q3 分开学习（共 14 组：q1/q3 各 5 层、q2 4 层）；构建器把 q1/q3 放进 `q13` 表、用角色 `self / nearQ0 / farQ0 / opposite` 表示（本表人读版已把角色还原成实际象限）。
- **规则是“纯”的**：每条规则在学习样本上不命中任何反例；因此 112 条规则全部 `continue=true`，同一 (列, 层) 内所有命中规则的剥离掩码按位或。该表实际不使用「首条命中即停」的优先级语义（格式支持，但没有 stop 行）。
- **覆盖范围**：本表只学/只覆盖 **I2 剥离**。我们的全量跑法是 `--table column --conditions 本表 --layer-table tables/conditions-r184.json`：deny、I4 抬升（47 行）、I3/I4 管线、I5 特殊链与 AC 半边白名单（halves.bin）仍来自引擎与层表/代码。

各组行数：

| 列 | L4 | L3 | L2 | L1 | L0 | 合计 |
|---|---:|---:|---:|---:|---:|---:|
| q1 | 16 | 6 | 7 | 6 | 6 | 41 |
| q2 | 1 | 6 | 15 | 8 | 0 | 30 |
| q3 | 16 | 6 | 7 | 6 | 6 | 41 |

镜像对称性：q1 与 q3 在 L0..L3 完全镜像相等（各 6/6/7/6 对），L4 的 16+16 条不完全镜像相等。若要折叠 q1/q3（像推理方镜像模板那样），L0..L3 可直接折掉 25 行，L4 最多折掉部分；上限大约 **112 → 87 行左右**（纯镜像折叠，语义不变，需改构建器/引擎的镜像规则格式）。

## 3. 与本项目其它版本对比

| 版本 | 行数 | 掩码级/值级约束 | 500k | 全量 T5 |
|---|---:|---:|---|---|
| A 压缩 | 179 | 870（值级） | 过 | 过（hash 0xB2F082A47EE1813F） |
| B（post-init） | 178 | 863（值级） | 过 | 过（hash 0xC09C20BA293D2662） |
| B 跨类型合并 | 168 | 852（值级） | 过 | 过（同 B） |
| 池化 | 154 | 646（值级） | 过 | 过（hash 0xA76533375732CB5E = 基线） |
| **池化+值集原子** | **112** | **572 值级 / 415 掩码级** | 过 | **过（hash = 基线）** |

（A/B 的 hash 与基线不同但迭代分布一致；池化起与基线行为逐条一致。）

## 4. 复现

```powershell
# 1) 学规则（14 组池化 + 值集原子）
ShapeEditor.Tests.exe --g5 minrule --spans out\spans-v3-full --out out\rules-v3-pooled-vs `
  --post-init --pool-types --value-sets
# 2) 生成列条件表
powershell -File tools\rules-to-column-table.ps1 -Rules out\rules-v3-pooled-vs\strip-rules.jsonl `
  -Template tables\conditions-columns-folded.json -Out out\conditions-learned-v3-pooled-vs.json
# 3) 验证
ShapeEditor.Tests.exe --g5 run --file <data.bin> --table column `
  --conditions tables\conditions-learned-v3-pooled-vs.json --layer-table tables\conditions-r184.json `
  --mode full --fill fast --mirror-check --behavior-hash --threads 12 --out out\<run>
```

- 产物：表 `tables/conditions-learned-v3-pooled-vs.json`；规则 JSONL `out/rules-v3-pooled-vs/strip-rules.jsonl`；学习日志 `logs/T14-minrule-pooled-vs.log`；500k `out/smoke-v3-pooled-vs`；全量 `out/bh-learned-v3-pooled-vs-full`（日志 `logs/T15-learned-v3-pooled-vs-full.log`）。
- 提交：`6f03365`（池化学习）、`0955861`（值集原子）、本表与文档。

## 5. 与推理方 v2 表的体量对比（同口径）

| 指标 | 我们的 112 行 | 推理方 v2 机读表 |
|---|---:|---:|
| 行数 | 112（未镜像折叠；可折到 ≈87） | 116（PEEL 76 + LIFT 40；模板 64） |
| 条件字面量（掩码级） | 415（含 key；仅剥离） | 369（PEEL 260 + LIFT 109） |
| 其中剥离部分 | 415 | 260（PEEL） |
| 覆盖 | 仅 I2 剥离（I4 抬升另用 r184 47 行） | PEEL + LIFT；M8/E5/I5/FastFill/G3/can_swap_build 在方程/网表 |
| 交付物形态 | JSON 表 + C# 引擎 + halves.bin | 5.5 KB 文本表 + 生成器/解释器 + 39 KB 网表（2,051 门） |

要点：表内容同源（推理方表=优化器产物；我们是学习+压缩产物），行数接近；我们的剥离表比他们 PEEL 行多（112 vs 76）、字面量多（415 vs 260）；他们的表还包含 LIFT，M8 等逻辑在网表里。

## 6. 要不要继续做「精确最小化」？——评估

**当前表的最优性边界**：这是「纯规则并集」的 DNF 覆盖（每条规则不命中反例，同层取并）。对这种语义，精确最小化=在每个 (列,层) 组内求**最小 DNF 覆盖**（对所有正例样本、排除所有反例样本的 prime implicants/set cover）。它不能利用「前面 stop 行的排除能力」。

**潜力**

- 我们的表相对推理方 PEEL（76 行 / 260 字面量）多约 47% 行、60% 字面量；但差距主要来自**语义**：他们的表是带 stop 的优先链，规则可以“非纯”（靠前面的停止行排除反例），所以能压得更短；纯 DNF 精确最小化达不到 76 行那个量级。
- 贪心顺序覆盖 + 合并/泛化/删冗余已经做了；平均每条规则只有 2.67 个条件，纯 DNF 的精确最小化预期收益有限：**乐观估计行数 112 → 85~100、字面量 415 → 330~380**，而且未必能全拿（精确 set cover 在样本上的最优解不等价于全空间最优）。
- 可确定收益的是 **q1/q3 镜像折叠**（L0..L3 可折 25 行 → ≈87 行），语义不变、比较安全；成本是改构建器与引擎的镜像规则格式（中等）。

**成本/风险**

- 精确最小化实现：需要按组枚举 prime implicants（87 维、样本数从几百到几万量级）并做精确 set cover（分支定界/整数规划）；本身代码量不小，求解时间未知。
- 每次优化都要 500k + **全量 T5（约 1.6 小时）+ 镜像**复验，因为行为哈希/迭代分布可能改变。
- 收益是“表更小/更易读/查表稍快”，对正确性没有收益（当前 112 行已全量通过、行为与基线逐条一致）。

**建议**

1. 若目标是“表尽量小”：先做 **q1/q3 镜像折叠**（收益确定、可直接省 ~25 行），再决定是否碰精确最小化。
2. **精确最小化只做小规模原型**：挑行数最多的两组（q1_L4 16 行、q2_L2 15 行）做精确最小化试验，统计行数/字面量能降多少；降幅 < 15~20% 就停在贪心+压缩，不再投入。
3. 若真想逼近推理方的 76 PEEL 行，应当做的是 **带 stop 的优先链（decision list）学习**（允许非纯规则、靠停止行排除反例），而不是纯 DNF 的精确最小化；那是另一个算法目标，工作量更大。
4. 也可以通过表格式压缩（镜像折叠 + 去掉冗余的默认 key/note 元数据）把 JSON 体积压小，但这只是格式层面，不影响规则数。
