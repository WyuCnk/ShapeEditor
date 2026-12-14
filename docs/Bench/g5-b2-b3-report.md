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
| 处理 | 251,177,410 条，58.3 分钟，71,753 条/秒 |
| 记录总数 | 2,241,199,643（正例 208,350,180 / 反例 2,032,849,463） |
| 空格子跳过 | 19,397,047 |
| q2 镜像不一致 | **0** |
| 产物 | 56 个文件，43.83 GB（54 组 + group-sizes + mirror-check） |

分组结论：24 个「需区分」、3 个「恒假」（q1_L0_t1、q1_L0_t3、q2_L0_t1/t2/t3 中除 q1_L0_t2 外全恒假），无「恒真」组。

> 注：此次全量是用早一版二进制（落盘 raw 值，未 canonical 化）跑的；T4 读入时会统一做一次
> canonical 化（幂等），不影响特征与标签的对齐。

## 4. T4 阶段 D：求最小规则

新增子命令 `--g5 minrule`（`G5MinRule.cs`，提交 `2943dfd` + `b384bb9` 改进）：

- 特征（只保留**表里能表达**的）：四角色 × 五层类型（20）+ 四角色 × 五层 × 四支撑标记（80）
  + 四角色 × 本行层「上方已拆」（4，进 `key.enable`；更低层是未来状态，不参与）
- 候选条件 = 特征在正例上的公共取值；贪心集合覆盖排除反例；不可分记 `unseparable.tsv`
- 读入时在 ulong 位层面 canonical 化（旧版 spans 落的是 raw 值）；正例/反例特征并行提取
- 采样上限：`--max-pos N`（默认不限）、`--max-neg N`（默认 2,000,000）

**全量 spans 上的运行（采样：maxPos=500,000 / maxNeg=200,000）**，14.3 分钟：

| 项 | 值 |
|---|---|
| 分组 | 27（24 需区分 + 3 恒假） |
| 恒假 | 5（q1_L0_t1、q1_L0_t3、q2_L0_t1/t2/t3） |
| 需区分且求出规则 | **10** |
| 不可分（特征不足） | **12** |
| 产物 | `out/rules-full/strip-rules.tsv`、`strip-rules.jsonl`、`unseparable.tsv` |

求出的规则（节选）：`q1_L4_t1 = nearQ0@L4∈{crystal}`、`q2_L3_t1 = opposite@L3∈{crystal}`、
`q1_L4_t3 = self@L4∈{empty|pin}`、`q2_L1_t3` 6 个条件。

不可分的 12 组全部落在 L1/L2 层（q1_L1_t1、q1_L1_t2、q1_L2_t1/t2/t3、q1_L3_t2/t3、
q2_L1_t1/t2、q2_L2_t1/t2/t3 中除 q2_L1_t3 外），原因统一是
「该反例在全部特征上都落在正例取值范围内」——**当前 104 维特征不足以区分**；
按文档应补特征（例如其他列的拆状态、同层先后顺序等表内可表达的动态事实）后重跑 C/D。

> 采样正例（前 50 万）会让允许取值集合偏窄，规则可能过严；这只能作为草稿。

## 5. T5 阶段 E：替换 + 集成回归（未通过，草稿已备）

- 建表脚本 `tools/rules-to-column-table.ps1`：`strip-rules.jsonl` → 列条件表 JSON
  （q1 组进 q13 表 `columns:["q1","q3"]` + `mirror:"role-swap"`；q2 组进 q2 表；
  全 `continue=true`；enable 特征进 `key.enable`）
- 草稿表：`out/conditions-learned.json`（q2 4 条 + q13 6 条规则）
- 历史集 144,227 条复验：`behavior.hash = 0xE807FDB19A612B15`，
  **≠ 基线 `0xEEF434F6E500E566`** ⇒ 未通过（原因：12 组无规则 + 采样正例致规则过严）

三前端（Web/Maui/Wpf）一致性与文档更新：未做（被 T4 特征不足挡住）。

## 6. 复现脚本

```
tools/prune-column-table.ps1     按 column-stats 裁剪（含 continue / base row 判断）
tools/prune-safety-test.ps1      逐规则在历史集上实测安全
tools/prune-greedy.ps1           逐条增量验证（历史集）
tools/rules-to-column-table.ps1  T4 jsonl → 列条件表 JSON
```
