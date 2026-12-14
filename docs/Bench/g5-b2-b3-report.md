# TMAM-G5 阶段 B-2 → E 执行报告（Bench 机器）

> 机器：i5-12400F / 63.85 GB / Windows 11 25H2 / .NET SDK 10.0.303
> 仓库：`main` @ `43c9d25`（本轮从 `5b9679f` 前滚）
> 数据：`unswappable-shapes.bin` 251,177,410 条（36 字节头 + N×uint64，来自上一轮 ShapeBench 基准产物）

## 0. 基线

```
dotnet build ShapeEditor.Tests/ShapeEditor.Tests.csproj -c Release -m:1 -nodeReuse:false   # 59 s，0 警告 0 错误
ShapeEditor.Tests.exe --test
```

结果：**442/449 通过**（含 2 项规格 XFAIL）。差 7 项，全部是**缺开发机本地数据**，不是代码回归：

| 测试 | 缺什么 |
|---|---|
| 迁移:旧 bin 读回兼容 | `E:\Shapez2.Next\...\p4_l4\grouped\corners.bin` |
| 迁移:两套 reader 序列一致 | 同上 |
| 迁移:差分校准冒烟 | 差分语料（`artifacts/` 本地） |
| G5:单图形模式 | `artifacts/g5/R7/conditions.json` |
| G5:动作摘要确定性 / 上限 | `artifacts/g5/failures/R174full.bin` |
| G5:镜像规则计数 | `artifacts/g5/R182/conditions.json` |

## 1. T1 列条件表全量等价（阶段 B-2 门禁）✅

**命令**（`<data>` = `F:\Code\ShapezEditor\run\4q5l-hash\grouped\unswappable-shapes.bin`）：

```powershell
# ① 层表基线
$EXE --g5 run --file <data> --conditions tables/conditions-r184.json `
     --mode full --fill fast --mirror-check --behavior-hash --threads 8 --out out/bh-layer-full

# ② 列条件表（注意：必须显式给 --layer-table）
$EXE --g5 run --file <data> --table column `
     --layer-table tables/conditions-r184.json `
     --conditions tables/conditions-columns-folded.json `
     --mode full --fill fast --mirror-check --behavior-hash --threads 8 --out out/bh-col-full
```

**结果**

| 运行 | 处理 | failShape | failMirror | failEither | 墙钟 | behavior.hash |
|---|---|---:|---:|---:|---|---|
| 层表 R184 | 251,177,410 | 0 | 0 | **0** | 1:22:51 | `0xA76533375732CB5E` |
| 列条件表 | 251,177,410 | 0 | 0 | **0** | 1:20:20 | `0xA76533375732CB5E` |

两边 `behavior.hash` 逐位相同（count 501,051,162 = 251,177,410 × 2 − 自身镜像 1,303,658）。

**关键坑（跨机必踩）**：`tables/conditions-columns-folded.json` 的 `source` 字段写的是
`artifacts/g5/R182/conditions.json`（开发机本地路径，仓库里没有）。照抄文档命令跑列表时，
引擎会**静默地不带层表**（denyRules / default / S1S2 全空）并继续跑完，行为哈希因此不同：
实测 `0x0CDBA4BC5AC16887` vs 层表 `0xEEF434F6E500E566`（144k 历史集）。
补 `--layer-table tables/conditions-r184.json` 后立刻一致。**建议把 `--layer-table` 写进快照文档的命令里。**

**省时预检（已做）**：
- 历史失败集 144,227 条：两表哈希同为 `0xEEF434F6E500E566`
- 2000 万条切片：两边 0 失败、哈希同为 `0x5B0847F4612DA4A9`

## 2. T2 列级前缀优化（阶段 B-3）

### 2.1 统计（全量）

```powershell
$EXE --g5 run --file <data> --table column --layer-table tables/conditions-r184.json `
     --conditions tables/conditions-columns-folded.json --mode full --fill fast `
     --mirror-check --behavior-hash --column-stats --threads 8 --out out/col-stats-full
```

- 用时 1:20:21，0 失败，hash `0xA76533375732CB5E`（与 T1 一致）
- `column-stats.tsv` 577 行 = 160 条折叠规则 × 各自顶层谓词（无谓词的规则一行 `pred_index=-1`）
- `would_change == 0` 的行 393 行（其中含 20 行是无谓词规则的占位行）

### 2.2 删除判据的实测修正（重要）

文档写「顶层谓词 `would_change == 0` ⇒ 冗余可删」。直接照做**会把全量行为改坏**，原因有三个：

1. `would_change` 只对 **continue=false** 的规则记录；continue=true 的规则恒为 0，删了就错。
2. 只在每个 (层, order, 源规则) 组的 **base row（最小列那一行）** 上插桩；折叠规则
   （`columns:["q1","q3"]`）的镜像行、同组其他分支行的谓词恒为 0。
3. 同一规则里**同时删多个** `would_change=0` 谓词会产生组合新命中（单删都安全，一起删不安全）。

实测证据（144k 历史集的 hash 应恒为 `0xEEF434F6E500E566`）：

| 裁剪方式 | 删除谓词 | 历史集 hash | 结论 |
|---|---:|---|---|
| 全表删 `wc=0` | 373 | `0x7FDD4C32813C86B5` | 错 |
| 只删 continue=false | 322 | `0x7FDD4C32813C86B5` | 仍错 |
| + 只删 base row 所属规则 | 147 | `0x688B959A9B86E7CD` | 仍错 |
| 逐规则单删（87 条实测安全）后合并 | 287 | `0x32A12A77AC9E6AE2` | 组合后失效 |
| 逐条增量验证（接受 70 条） | 204 | 历史集一致，**全量镜像失败**（首例 index 2,000,837，failShape=0 / failMirror>0） | 折叠规则的镜像行不受 base row 插桩保护 |
| **单列规则 + 各删 1 个** | **42** | **一致** | 见下 |

### 2.3 采用的裁剪（保守）

- 只裁 **单列规则**（`columns` 长度 1；折叠 q1+q3 规则不裁，避免镜像行失配）
- 只裁 **continue=false** 且是组内 base row 的规则
- 每条规则**最多删 1 个** `would_change=0` 的谓词（避免组内组合）

产物：`out/conditions-columns-pruned1.json` → 落到 `tables/conditions-columns-pruned.json`
（谓词 557 → **515**，规则数 160 不变）

复验（**全量 × 镜像，通过**）：
```powershell
$EXE --g5 run --file <data> --table column --layer-table tables/conditions-r184.json `
     --conditions tables/conditions-columns-pruned.json --mode full --fill fast `
     --mirror-check --behavior-hash --threads 8 --out out/bh-col-pruned1-full
```

| 项 | 值 |
|---|---|
| 处理 | 251,177,410 × 镜像 |
| failShape / failMirror / failEither | 0 / 0 / **0** |
| 墙钟 | 1:19:50 |
| behavior.hash | `0xA76533375732CB5E`（与 T1 基线相同） |

> 判据同 T1：`failEither = 0` 且 `behavior.hash` 仍是 `0xA76533375732CB5E` → **通过**。

### 2.4 整条规则删除

全量含镜像统计里 `hit == 0 && covered == 0` 的分支有 49 条，但它们**全部**与同 `ruleId`
的存活分支同组（如 `L4#10/q2` 死、`L4#10/q1` 活）。按「同源分支同生共死」，
**本轮不删任何整条规则**（删除数 = 0）。

## 3. T3 阶段 C：遍历分类落盘（工具已就绪）

新增子命令 `--g5 spans`（`ShapeEditor.Tests/G5Spans.cs`，提交 `15165ad`）：

```powershell
$EXE --g5 spans --file <data> --conditions tables/conditions-columns-folded.json `
     --layer-table tables/conditions-r184.json --out out/spans --threads 8
```

- 9 个 (列,层) × 3 类型 × 2 标签 = **54 个 TSV**（`shape\tlabel\ttype`，shape 存 canonical 值）
- q2 只记原图并逐条校验镜像一致性；q1 取「拆了 q1 的那一份」，都不拆取 ulong 较小者
- 附 `group-sizes.tsv`（每组正/反/结论：恒真/恒假/需区分/空）、`mirror-check.tsv`
- 20 万条烟测：59,186 条/秒，q2 镜像不一致 0，54 个文件齐全

**全量运行**（`out/spans-full`，用 T2 裁剪表 `tables/conditions-columns-pruned.json`）：

| 项 | 值 |
|---|---|
| 处理 | 251,177,410 条，59.4 分钟，70,452 条/秒 |
| 记录总数 | 2,243,199,835（正例 112,077,083 / 反例 2,131,122,752） |
| 空格子跳过 | 17,396,855 |
| q2 镜像不一致 | **0** |
| 产物 | 56 个文件，约 44 GB（54 组 + group-sizes + mirror-check） |

> 说明：第一版全量（旧二进制）的分组类型取自 **raw 象限**、标签却来自 **canonical 掩码**，
> 两者不一致（记录 2,241,199,643，正例 208,350,180）；已删除并用 canonical 版二进制重跑，
> 上表为 v2 数据。`--g5 spans` 现在落盘 canonical 值 + canonical 类型。

## 4. T4 阶段 D：求最小规则

新增子命令 `--g5 minrule`（`G5MinRule.cs`，提交 `2943dfd` + `b384bb9` + `fcd3d80`）：

- 特征（只保留**表里能表达**的）：
  - 四角色 × 五层类型（20）
  - 四角色 × 五层 × 四支撑标记（**80**，`G5Precompute.ComputeSupports(canonical)`，初始支撑标记）
  - 「上方已拆」enable（4 角色 × 5 层，有效为 `layer >= 规则层`）——按引擎语义是 **AND**
    （初值 true，逐层 `&=` 掩码位，且空层 / 顶层 hybrid 不参与，需带「被评估层」seen 掩码）
  - 「该层是否被评估」seen（5 层，`layer >= 规则层`）——I2 在层初始化 AC 的图形不进逐层循环
- 候选条件 = 特征在正例上的公共取值；贪心集合覆盖；不可分记 `unseparable.tsv`
- 采样上限：`--max-pos N`（默认不限）、`--max-neg N`（默认 2,000,000）
- 读入时 ulong 位层面 canonical 化（幂等）；正例/反例特征并行提取

**v2 spans 上的运行**（随机蓄水池抽样 maxPos=200,000 / maxNeg=200,000，4.6 分钟）：

| 项 | 值 |
|---|---|
| 分组 | 27（24 需区分 + 3 恒假） |
| 恒真 | 1 |
| 恒假 | 7 |
| 需区分且求出规则 | **9** |
| 不可分（特征不足） | **10** |
| 产物 | `out/rules-full/strip-rules.tsv`、`strip-rules.jsonl`、`unseparable.tsv` |

> 第一版采样（取文件前 N 条：500k/200k）得到 15 条规则 / 4 组不可分，但那是**采样偏差**：
> 文件前部反例偏容易。改蓄水池随机抽样后，反例覆盖更真实，不可分组上升到 10 组、规则降到 9 条。
> 这也印证了文档的「切片会骗人」——采样版规则只能当草稿。

**当前结论**：在当前特征集（类型 20 + 支撑 80 + enable 20 + seen 5 = 125 维）下，
随机反例中有 10 个组的「不可分对」——例如 `q1_L0_t2`、`q1_L1_t2`、`q1_L2_t1`、`q1_L3_t1`、
`q1_L4_t1`、`q2_L1_t1`、`q2_L1_t2`、`q2_L2_t1`、`q2_L2_t2`、`q2_L3_t1`。
按文档属「特征不足，需要补特征、重跑 C/D」。候选缺口：
- L4 落地后的 **L3q0 支撑定向重算**（`SupportsOverride`）——当前特征用的是初始支撑标记
- 同层内先后顺序相关的动态状态（当前表里没有 `stripped` 条件，但不是不可能）

## 5. T5 阶段 E：替换 + 集成回归（未通过）

- 建表脚本 `tools/rules-to-column-table.ps1`：`strip-rules.jsonl` → 列条件表 JSON
  （q1 组进 q13 表 `columns:["q1","q3"]` + `mirror:"role-swap"`；q2 组进 q2 表；
  全 `continue=true`；enable 特征 → `key.enable`；更高层 enable → `stripped` 原子；
  seen 特征 → 自身层恒真 / 其他层跳过）
- 草稿表：`out/conditions-learned.json`（随机采样版规则：q2 1 条 + q13 9 条）
- 历史集 144,227 条复验：`0x943D547DB423F764` ≠ 基线 `0xEEF434F6E500E566`；前 N 条采样版
  曾在前 20,000 条一致（`0xB798AEA22E2A323F`），全量不一致（`0x56F44D6136D11547`）
  ⇒ **未通过**（原因：10 组特征不足无规则 + 采样规则仍有偏差）

三前端（Web/Maui/Wpf）一致性与文档更新：未做（被 T4 挡住）。

## 6. 复现脚本

```
tools/prune-column-table.ps1     按 column-stats 裁剪（含 continue / base row 判断）
tools/prune-safety-test.ps1      逐规则在历史集上实测安全
tools/prune-greedy.ps1           逐条增量验证（历史集）
tools/rules-to-column-table.ps1  T4 jsonl → 列条件表 JSON
```
