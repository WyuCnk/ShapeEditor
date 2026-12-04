# TMAM-G5 实验框架（数据驱动 · 4q5l 特化）

> 2026-12-03。对应方案 `docs/tmam-g5-experiment-plan.md` v2。本文只描述**框架**怎么用，
> 不写死任何拆块条件——条件内容由每一轮的 `conditions.json` 决定。

---

## 1. 定位与硬约束

| | TMAM-S4（严格版） | TMAM-G5（本框架） |
|---|---|---|
| 打表 | 禁止 | **允许**（目的所在） |
| 表示 | ShapeDocument | ShapeDocument（**不 ulong 化**） |
| 条件 | 代码里的构造搜索 | **数据表 + 优先级链**（`conditions.json`） |
| 判定 | Solver4 | 复用 `Swappable.Test`（可交换判据），不改判定语义 |

约束（本轮实测遵守）：

- 不改 `Solver4` / `ShapePhysics`；
- 不做 ulong 化：全程 `ShapeDocument` + 对象模型；
- 条件全部来自 `conditions.json`，求值器里没有写死的拆块条件；
- 支撑标记严格按方案**附录 D**。

---

## 2. 代码结构

```
ShapeEditor.Core/Analysis/Tmam/G5/
  G5Model.cs       iteration / 动作 / 模式 / 局部键 / 层事实（G5KeyFacts）
  G5Plans.cs       规则 / 层表 / 槽位 / iteration 表
  G5Conditions.cs  谓词定义 + 整个 conditions.json 的解析 / 自检 / 表规模
  G5Precompute.cs  层初始化（hybrid / swapOnly）+ 支撑标记 + 主水晶塔象限 + 判据封装
  G5Predicates.cs  谓词库求值（位置 + 类型断言）+ 上下文
  G5Evaluator.cs   Solve：I0 / I1 路由、规则链、失败定位、反事实提示

ShapeEditor.Tests/
  G5Probe.cs       命令行入口 --g5 run ...（产物四件套）
  G5Tests.cs       框架单元测试（12 项，含附录 D 的支撑标记）
```

---

## 3. 数据模型

```
G5ConditionSet            整个 conditions.json
 ├ Name / BaseVersion
 ├ Predicates            Dictionary<string, G5PredicateDef>   谓词库（编号 P01…）
 └ Iterations            Dictionary<G5Iteration, G5IterationPlan>   I0…I4

G5IterationPlan
 ├ Layers                Dictionary<string, G5LayerPlan>     "L4" … "L0"（I0 用伪层 "L*"）
 └ Slots                 G5SlotPlan { S1 多层条件槽, S2 跨层 deny 槽 }（可空）

G5LayerPlan
 ├ Rules                 List<G5Rule>        有序 = 优先级
 └ Default               G5Action            默认 keep

G5Rule
 ├ Order / Key / Predicates / Action / Note

G5PredicateDef
 └ Id / Kind / Args / Note
```

### 3.1 局部键（`G5LocalKey`）

只描述**本层**的位模式，跨层信息交给谓词，键宽保持在 12–16 位。

| 字段 | 宽度 | 含义 |
|---|---|---|
| `types` | 0–8 bit | 4 个象限的类型约束：`T` 普通 / `c` 晶体 / `P` 针 / `.` 空 / `*` 任意（大写其它字母也按普通块） |
| `enable` | 0–4 bit | 4 个「上方已拆」位：`1` / `0` / `*` |
| `supports` | 0–4 bit | 4 个支撑标记的**层内存在性**：左 / 右 / 对角左 / 对角右 |
| `tower` | 0–2 bit | 本层含主水晶塔象限的块 / 本层含主象限的块 |
| `topCrystal` | 0–4 bit | 顶层晶体掩码（**只在顶层**参与比较，缺省 = 不比较） |

缺省字段 = 全任意，所以 `"key": {}` 是「任意本层」。

### 3.2 动作（`G5Action`）

| 写法 | 含义 |
|---|---|
| `keep` | 本层不拆，进入下一层 |
| `strip:0110` | 拆掉掩码里的象限（第一位 = 象限 0；也可写 `strip:0x6` / `strip:6`） |
| `reject` | 本图形在当前条件表下不可做 |

`strip` **允许强制连带**：拆掉的块不必自己满足条件。

### 3.3 谓词库（`G5PredicateDef`）

规则只引用编号，谓词库独立维护。`kind` 与参数：

| kind | 参数 | 说明 |
|---|---|---|
| `cellType` | `at`、`value`=empty/pin/crystal/shape、`quant`=any/all | 位置上类型断言；`at` 的象限可写 `*` 配合 `quant` |
| `stripped` | `at`、`value`=true/false | 该位置是否已被拆 |
| `support` | `at`、`flag`=left/right/diagLeft/diagRight、`value` | 支撑标记真假（需要预计算） |
| `tower` | `at`、`value`=mainCrystal/main/none | 主水晶塔象限 / 主象限关系 |
| `swappable` | `value`=ac/swappable | 整图可交换（复用现有判据） |

位置写法：`L` 本层、`L-1` / `L+1` 相对层、`L3` 绝对层号（0 起）；象限写 `q0`…`q3` 或 `q*`。
例如 `"at": "L-1:q2"`、`"at": "L+1:*"`。越界层一律当「空 / 未拆」，不报错。

一条规则命中 = **键命中 且 全部谓词为真**（AND）；按数组顺序第一条命中的生效，
都不命中走 `default`。**谓词不是键的一部分**，所以谓词写错只会让规则不命中，
不会静默改变别的规则的语义（`Validate` 会把这类错误列进 run.log）。

### 3.4 支撑标记（`G5SupportFlags`）

严格按方案**附录 D**：只算 `z = 1 .. H−1`（z0 接地、四标记全 false）；
标记 1/2 = 左右（邻块 ∈ {晶体, 普通} 且邻块下方非空，含顶针）；
标记 3/4 = 对角（只对普通块，且对角块 ∈ {晶体, 普通}、对角块下方非空）；
悬挂晶体按附录 D.4 处理（上方晶体把下方晶体视为空后重算 1/2，下方晶体 1/2 一律 false）。

**计算时机**：在 `swapOnly`（层初始化之后）上一次算好，拆除过程中不更新。
因此 hybrid 层（在 swapOnly 里已清空）的支撑标记恒为 false —— 这是附录 D 的口径。

---

## 4. 求值流程

```
Solve(doc, set)                     非 4 象限 ⇒ Unsupported
  I0：不拆任何东西，直接判「原图两半可交换」（Swappable.Test）
      命中 ⇒ AC 类，iteration = I0
  I1：层初始化 → 预计算 → 从上到下逐层查表 → AC 校验
      命中 ⇒ AC 类，iteration = I1
  I2/I3/I4：空表（或表里有内容但求值器未实现）⇒ 记 not-implemented，继续下一轮
  全部未命中 ⇒ Failed（结论里注明「I2–I4 未实现 ⇒ 不是穷尽否定」）
```

I1 细节：

```
hybrid   = 顶部连续的、不含晶体的非空层
swapOnly = 原图去掉 hybrid
enable   = {1,1,1,1}（累积：上层可拆是下层可拆的前提）
for L = 最高非空层 … L1:            # 底层 L0 留给 S1 槽
    facts = { 本层四象限类型, enable, 支撑标记存在性, 主水晶塔位, 顶层晶体掩码 }
    动作  = Table_L(facts, 谓词)
    reject ⇒ 本图形不可做
    strip  ⇒ 把掩码里的象限置空（允许强制连带）
             然后做一次 AC 校验：原图 − 已拆的块 可交换 ⇒ AC 类，停止
    enable &= 本层拆掉的掩码
```

失败阶段（写进 failures.csv 的 `layer` / matchedRule / candidateRules）：

| 阶段 | 含义 | 定位 |
|---|---|---|
| `no-strip` | 整轮一条都没拆（R1 的空表） | **第一个**查表的层（该加第一条 strip 规则的那层） |
| `ac-miss` | 拆过，但 AC 校验从未通过 | 最后一次拆块的层 |
| `reject` | 命中 reject 规则 | 命中层 |
| `i0-not-swappable` | I0 未命中（正常，这批数据本来就是不可交换集合） | 整图 |
| `empty` | 空图 | — |

AC 判据 = `Swappable.Test`（现有半边判据）+ 非空；**不构造完整配方**，也不跑物理回放。

---

## 5. 怎么加条件 / 怎么加谓词

### 5.1 加一条层规则（改 `conditions.json` 即可，不用改代码）

1. 看上一轮 `failures.csv` 的 `localKey` / `predicateBits` / `candidateRules`：
   `localKey` 是失败层的位事实，`candidateRules` 里的 `Pxx翻转→Rk` 就是「换个谓词取值就能命中第 k 条」。
2. 在对应 `iteration → layers → "L<层号>" → rules` 里加一条（**数组顺序即优先级**）：

```json
{ "order": 1, "key": { "types": "TT..", "enable": "1111" },
  "predicates": ["P01"], "action": "strip:1111", "note": "先按顶层空位拆" }
```

3. 键里不确定的位写 `*`；上层的 `enable` 通常是 `1111`，下层需要上层拆过才有 `enable`。
4. 重跑下一轮（产物目录换 `R<n+1>`），看 `summary.md` 的「与上轮差异」。

### 5.2 加一条谓词

在 `conditions.json` 的 `predicates` 里加一条，然后让规则 `predicates` 引用编号：

```json
"P05": { "kind": "cellType",
         "args": { "at": "L-1:q2", "value": "shape" },
         "note": "下面一层的 q2 是普通块" }
```

谓词是 AND 守卫，不会改变键的匹配宽度；`predicateBits` 会按编号顺序多出一位，
旧轮次的 failures.csv 仍然可读（位序在每轮 run.log 的「谓词表」里）。

### 5.3 删条件 / 做消融

删掉规则或把 `default` 改成 `keep`，重跑 FailFast 对比首例失败——
这正是方案 §5.2 说的「消融作为最终验证」。

---

## 6. 运行入口

```powershell
# 只需要 dotnet run 一次（WPF 测试项目，编译一次后直接跑 exe 更快）
dotnet build ShapeEditor.Tests/ShapeEditor.Tests.csproj -c Release

# R1 基线：4q5l FailFast（跑到首个失败即停）
ShapeEditor.Tests.exe --g5 run `
  --file "E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l5\grouped\unswappable-shapes.bin" `
  --mode failfast --out artifacts/g5/R1

# 下一轮：改完 artifacts/g5/R1/conditions.json 后另存到 R2，再跑
ShapeEditor.Tests.exe --g5 run --file <bin> --conditions artifacts/g5/R2/conditions.json `
  --mode failfast --out artifacts/g5/R2

# 全量（失败少的时候才跑）
ShapeEditor.Tests.exe --g5 run --file <bin> --mode full --threads 8 --max-failures 100000 `
  --out artifacts/g5/R9
```

参数：

| 参数 | 默认 | 说明 |
|---|---|---|
| `--file` | 必填 | ShapeSet bin（只读，支持 E 盘） |
| `--conditions` | `<out>/conditions.json` | 条件表；缺省且文件不存在时写出内置 R1 基线 |
| `--mode` | `failfast` | `failfast` 串行、命中即停；`full` 批内可并行 |
| `--limit` | 不限 | 最多处理多少条记录 |
| `--threads` | 1 | 只影响 `full`（failfast 强制串行保证「首例」确定） |
| `--max-failures` | 100000 | failures.csv 行数上限 |
| `--out` | `artifacts/g5/R1` | 产物目录（相对仓库根） |

> 本机注意：并行 MSBuild 在这个环境会失败，构建请加 `-m:1 -nr:false`。

---

## 7. 每轮产物

`artifacts/g5/R<n>/`：

| 文件 | 内容 |
|---|---|
| `conditions.json` | 本轮条件表（从 `--conditions` 复制；缺失时写内置 R1 基线） |
| `run.log` | 表规模、谓词表（predicateBits 位序）、自检、判定分布、iteration 命中分布、失败阶段、尝试次数、命中位置分布、失败层分布、首例失败、机器可读指标 |
| `failures.csv` | `index,hex,shortCode,iteration,layer,localKey,predicateBits,matchedRule,candidateRules`（FailFast 1 行；Full 全部） |
| `summary.md` | 判定分布、表规模、失败阶段、首例失败、**与上轮差异**、下一步建议 |

`candidateRules` 是反事实提示：

- `P03翻转(1→0)→R2`：某个谓词取反后会命中第 2 条规则；
- `R4键差1位`：第 4 条规则只差 1 个键位就能命中。

---

## 8. R1 基线结果（4q5l FailFast）

```
处理 1 条；AC 0；失败 1
首例失败：index 0，hex 0000000000002A01，shortCode P-------:CuCuCu--
竖式图（顶层在前）....|....|....|TTT.|P...
I1 / no-strip；层 L1
localKey       types=TTT.;enable=1111;supports=0000;tower=00;topCrystal=0000
predicateBits  [1100]
matchedRule    default
candidateRules 层表为空（default keep）：本层需要新增 strip 规则
```

R1 的 I1 五层表全空 ⇒ 一条都不拆 ⇒ 失败阶段 `no-strip`，定位在第一个查表的层，
正是「该填第一条拆块条件」的位置。

## 9. 演示：加一条 strip 规则，首例失败图形变化

在 R1 的 `conditions.json` 上只加一条 L1 的无条件 strip 规则（其余不动），得到 `artifacts/g5/R2/`：

| | R1 | R2 |
|---|---|---|
| 规则条数 | 1 | 2 |
| 处理条数（FailFast 到首例失败） | 1 | 46 |
| AC 命中 | 0 | 45 |
| 失败阶段 | `no-strip` | `ac-miss` |
| 首例失败 index | 0 | **45** |
| 首例失败 hex | `0000000000002A01` | **`0000000000012A01`** |
| 首例失败图形 | `....\|....\|....\|TTT.\|P...` | `....\|....\|P...\|TTT.\|P...` |

即：L1 拆掉后，前 45 条两层图形都变成 AC 类；第 46 条多了一层 `P...`（z2），
L1 拆完仍不可交换 ⇒ `ac-miss`，下一轮要给 L2 加规则/谓词。

---

## 10. 已知边界（本轮不做的）

- `I2`（填充晶体）/ `I3`（抬升）/ `I4`（兜底表）只是**路由占位**：条件表可以写，
  但求值器记 `not-implemented`，不影响结论；
- 槽位 `S1` / `S2` 只解析、不执行；
- 强制连带的「兜底闭包」（归还后其下方仍被拆的块一起归还）未实现：
  目前 strip 只按掩码置空，连带语义留给后续轮次；
- AC 判据只用 `Swappable.Test`，不做交换回放/配方构造；
- FailFast 是**串行**的（保证「首例」确定）；Full 才并行。
