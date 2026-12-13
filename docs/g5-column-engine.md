# 列条件表接入判定引擎（阶段 B-2）

> 2026-12-13。把 `artifacts/g5/v2-fold/conditions-v2-draft.json`（q13 95 行折叠表）
> 接进 `G5Evaluator` 的 I2，并给出行为级等价性与列级统计。
> 规格：`docs/g5-column-table-schema.md`；阶段说明：`docs/tmam-g5-handoff.md` 第 3~5 节。

## 1. 结构

| 文件 | 作用 |
|---|---|
| `ShapeEditor.Core/Analysis/Tmam/G5/G5ColumnTable.cs` | 列表的解析 / 折叠展开 / 一层求值 / 列统计 |
| `G5Evaluator.cs` | `Solve(..., columnTable, columnStats)`；I2 的层扫描换成列表 |
| `ShapeEditor.Tests/G5Probe.cs` | `--table` / `--layer-table` / `--column-eval` / `--behavior-hash` / `--behavior-diff` / `--column-stats` |
| `ShapeEditor.Tests/G5Tests.cs` | 4 条单测（解析 / 同生共死 / 折叠=展开 / 行为摘要） |

### 1.1 求值顺序（与层表一致）

```
层初始化 hybrid（不看表）→ 预计算 → 支撑标记
for L = swapOnly 顶 … L0:
    空层跳过
    if (enable[q1] | enable[q2] | enable[q3]) == 0: 停止（enable-zero，剪枝口径不变）
    for 每个 order 组（q2 表与 q13 表按 order 交错；同 order 的行 = 同一条源规则）:
        组内**全部**行命中 ⇒ 本层掩码 |= 组内各行的 strip 位；否则整组不生效
        组 continue=false 且命中 ⇒ 结束本层扫描
    L4 落地后 L3q0 支撑定向重算（不变）
    enable[q] &= 掩码位 q
denyRules（沿用层表，未列化）→ S1/S2 → I3/I4
```

driver 一行没改：`G5ColumnTableSet.Evaluate()` 返回与层表同型的
`G5Evaluator.ChainHit`，所以 **enable 链 / 剪枝 / 逐层 AC / 定向重算 / deny / 槽位** 全部复用。

### 1.2 角色与镜像展开

- 角色 → 绝对象限按 schema 的 `roles.map`（`self` / `nearQ0` / `farQ0` / `opposite`）。
- `key.types` 是**五层窗口**（`L4 L3 L2 L1 L0`），`key.enable` 是单字符位；
  两者都按角色换算，不写死象限。
- `columns: ["q1","q3"]` 的折叠行（`mirror: "role-swap"`）展开成两列：
  镜像列把条件/键里的角色 **self ↔ opposite**（`nearQ0` / `farQ0` 不动）、
  支撑标记 **不翻**。因为 q3 的角色映射本身就把 self/opposite 指到 q1/q3，
  换名之后落到的绝对象限与字面列完全一致。
- 旧写法（`column` 一行一列）原样支持；`mirror: "flag-swap"`（角色不变、标记翻转，
  即「镜像图形后求值」）也保留，当前表不用。

### 1.3 同源分支同生共死

同 order 的行属同一条源规则，是**原子组**：组内任一行不成立 ⇒ 整组不生效；
全部成立 ⇒ 组内所有列一起并入掩码（不是「各自抢先后」）。
加载时还会校验：同 order 组里 `continue` 必须一致、`ruleId` 必须相同，否则直接报错。

### 1.4 denyRules

列条件表不携带 denyRules。列模式下载入一份层表（`--layer-table`，缺省用列表 JSON 的
`source`）只提供 `denyRules` / `default` / `S1/S2`，层扫描仍走列表 —— 与
`verify_column_table.py`「两表共用同一份 deny」口径一致。

## 2. 行为级等价性

`--behavior-hash` 的摘要只含行为：

```
outcome、成功 iteration、rank、
I2 每层实际拆掉的 4 位掩码（L4…L0）、
I4 抬升动作（LiftOutcome / move 数 / moves 滚动摘要）、
失败阶段（iteration + stage 文本）
```

**不含**规则 order / 层号 / 命中位置。滚动方式与 `--action-hash` 相同（FNV-1a 64，
每条记录喂 `shapeKey + digest`；镜像不是自身时再喂一次镜像摘要）。

基准一律 `--fill fast`（R184 全量 0 失败那次用的填充实现；`--fill old` 在
`artifacts/g5/failures` 之外还有既有失败，与本轮改动无关）。

（数值见下节「门禁结果」，跑完自动回填。）

## 3. 列级统计 `--column-stats`

```
column  order  group  source  evaluated  hit  covered  pred_index  pred_text  would_change
```

- 一行 = 一条**折叠后**的列规则的一个顶层谓词；无谓词的规则写一行 `pred_index=-1`。
- `evaluated / hit / covered` 是该规则的三计数（原图 + 镜像合计），口径同 `rules-hit.tsv`。
- `would_change` 与 `--prefix-redundancy` **完全一致**：规则前缀没命中（能走到本组）、
  键成立、非 continue、该谓词为假、其它顶层谓词全成立 ⇒ 删掉它这条规则就会命中。
- 折叠行只统计一次，`column` 列写 `q1+q3`，`source` 带层号（`L4#10/q1`）。

## 4. 镜像后端（`--column-eval mirror`）的结论

`mirror` 后端把 q1 规则按「镜像图形」语义展开到 q3（角色不变、标记翻转），
q3 自己的行整条丢弃。**它与层表不等价**，原因有两条（与实现无关）：

1. q1 规则与它的 q3 孪生 **order 不同**（例：L4 的 q1 在 14、q3 在 13）。
   层表按 order 交错，order 13 的非 continue 一旦命中就结束整层扫描 ⇒ order 14 永远不生效。
   镜像方案里 q1 规则与它的镜像各自成链、各按 q1 的 order 求值 ⇒ 上述「死规则」复活，
   掩码多拆一列。
2. 同源多列（`strip:0111`）要求两列**同时**拆，而跨规则孪生是**两套独立断言**；
   把两者混进同一条链时，要么要求过严（同生共死把两个网格条件一起判），
   要么过松（各链独立后停不下来）。

实测（R101.bin 6,240 条，含镜像）：`mirror` 后端 4,453 / 6,240 条与层表行为不一致，
且失败数 4,627 对层表的 204。⇒ **q13 保持 95 行（direct），不做 55 行镜像精简。**

## 5. 构建与测试

```
dotnet build ShapeEditor.slnx -c Release -m:1 -nodeReuse:false
```

（本机 MSBuild 多节点会走命名管道，被沙箱拒绝；单节点即可。）

测试：449/449 通过（原 445 + 新增 4）：
- 列表解析（旧 `column` / 新 `columns`+`mirror`）
- 列表组同生共死（role-swap 两列一起拆；flag-swap 缺一列则整组不拆）
- 折叠表（95 行）与展开表（110 行）逐层掩码 0 差异（2,000 条真实图形 / 10,000 个层决策）
- 行为摘要不含规则位置（换位置/层号摘要不变；换掩码/阶段摘要变）
