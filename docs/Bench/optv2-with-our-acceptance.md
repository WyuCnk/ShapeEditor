# 推理方 OPT_TAIL-v2 表用我们验收方式的验证报告

## 1. 摘要

把推理方 v2 的决策（I2 逐层剥离掩码、I4 抬升动作）从网表 `tables/opt_tail_v2.json`（`fused_v2` / `M8_SingleMux`，2,051 门）逐门求值出来，喂进我们自己的验收流程（I2 逐层 AC = 半边镜像白名单查表；I3 = fill → halves → pin-stack 比对目标；I4 = 网表抬升动作 → fill → halves → pin-stack 比对；I5 = 特殊集固定链），得到：

| 验证方式 | 范围 | 结果 |
|---|---|---|
| 推理方验收（`can_swap_build.valid`，C# 逐门移植） | 全量 251,177,410 × 8 朝向（含镜像） | **0 rejected / 0 miss** |
| **我们的验收 + 推理方 v2 决策** | 500k 切片 | **31,719 失败（6.34%）** |
| 我们的验收 + 推理方 v2 决策，只取他们的尾针分支（I3/I4/I5） | 前 1M 中的 3,179 条 | **0 失败** |
| 我们的验收 + 我们自己的表 | 全量 | 0 失败（基线 / 学到表均如此） |

**失败全部落在推理方网表的 M8 分支（含晶零尾针 / AC 类）上**：抽样的前 2,000 条失败记录（16,000 个朝向）的网表路由全部是 `M8`。首例为数据集 #6933。

结论：**推理方 v2 的 I2 表只在他们的架构下自洽**——AC 类由 M8（五层前缀闭包）直接接管，I2 表只对非 M8 的尾针图形负责；所以“照抄 I2 表 + 我们的半边查表验收”会把一部分 AC 类判成不可做。更关键的是：对他们的整机，这是“M8 分支能造”；但**他们的 I2 表本身对这部分 AC 图形的剥离决策是错的**（例 #6933：按表剥出的前态半边查表不过、顶针+堆叠也对不上），他们的验证没有检查“表的 I2 决策对 AC 类是否正确”（M8 分支直接计为可做、不复用 I2），所以他们的“全量覆盖”验证是整机级、不是表级——表单独交付时对 AC 类会拆错。

## 2. 资料与实现

### 2.1 推理方网表（权威版本）

- `tables/opt_tail_v2.json`：从 `refs/shapezPathAnalyzer`（commit `6a2bd2b`，`shapez2_tmam/circuits/opt_tail_v2.json`）复制；`version=fused_v2`、`module=M8_SingleMux`、2,051 门、D=70、63 输入、193 输出；`source_sha256=69ad77c6…`（即其 `opt_tail_minimal_netlist.json`）。
- 我们自己的 C# 逐门移植（`ShapeEditor.Tests/G5OptV2.cs`，`--g5 optv2`）：单图形（非位并行）求值，复刻 `Batch.classify`（对齐 → M8 → E5 → strip → I2 peel → kept → FastFill → G3 route → I4 moves → I5 特殊链 → `can_swap_build.valid`），每条记录跑 8 朝向（4 转向 × 2 方向，含镜像）。
- 一致性对拍：前 20,000 条 × 8 朝向的逐位路由签名与他们的 Python `Batch.classify` **0 差异**；前 1M 统计完全一致；全量结果见下表。

全量（C# 逐门，非位并行）与他们 Python 参考一致：

| 项 | C# 逐门 | Python 参考 |
|---|---:|---:|
| records | 251,177,410 | 251,177,410 |
| orientations | 2,009,419,280 | 2,009,419,280 |
| plain | 60,561,024 | 60,561,024 |
| M8 | 1,941,107,944 | 1,941,107,944 |
| I3 | 7,106,024 | 7,106,024 |
| I4 | 605,312 | 605,312 |
| I5 | 38,976 | 38,976 |
| rejected / miss | 0 / 0 | 0 / 0 |

（用时 1,914.3 s，12 线程；产物 `out/optv2-full/summary.json`，日志 `logs/optv2-full-cs.log`。）

### 2.2 用我们的验收方式跑推理方表

开关：`G5_OURS=1`（`G5Evaluator.ExternalStripMasks` / `ExternalLiftPlan` 两个钩子，`ShapeEditor.Tests/G5OptV2.cs` 里按形状从网表取值）。

- **I2**：每层的剥离掩码 = 网表的 `I2.peel`（strip 层整层 0xF），仍按我们引擎的流程逐层剥离并做 `G5AcCheck`（两半反方向/镜像白名单）。不加载他们的 `M8_single_mux` 结果。
- **I3**：对我们引擎的“前态”（原图 − 已拆）跑 `G5Pipeline.I3` = FastFill → halves → pin-stack（顶针 1 次 + 堆叠 hybrid + 与目标逐格比对）。
- **I4**：按网表对该形状的 `I4.move_*` 抬升动作构造 `G5LiftPlan`，再跑 `G5Pipeline.I4`（lift → fill → halves → pin-stack）。
- **I5**：我们的 `G5Special.Solve` 特殊集固定链。
- 表：`tables/conditions-optv2-ours.json`（占位：I2 无规则、无 deny、I4 空表）。其它 iteration（I0/I1）保持我们原样。
- 验收命令：

```
$env:G5_OURS='1'; $env:G5_NETLIST='tables\opt_tail_v2.json'
ShapeEditor.Tests.exe --g5 run --file <bin> --conditions tables\conditions-optv2-ours.json ^
  --mode full --fill fast --mirror-check --behavior-hash --threads 8 --limit 500000 --out out\smoke-optv2-ours
```

## 3. 结果

### 3.1 500k 切片（我们的验收 + 推理方决策）

| 项 | 值 |
|---|---:|
| 处理 | 500,000 |
| AC 命中 | 404,487 |
| simple 可做 | 63,794 |
| 失败 | **31,719（6.34%）** |
| failShape / failMirror / failEither | 31,719 / 31,719 / 31,719 |
| behavior.hash | 0xA58A78C269C250E5 |

（产物 `out/smoke-optv2-ours`。）

对比：更早用**文档抄来的 OPT_TAIL 表**（`tables/conditions-opt-tail-v2.json`）喂我们引擎，是 2,045 / 500k（0.41%）失败；我们自己的学得表 / 基线是 0。三条差异来源不同：
1. 文档表与网表本身不一致（例 #7326 逐层 peel 掩码有差，见前文沟通）；
2. 网表决策 + 我们的验收：AC 类按 M8 分支处理，I2 表不负责把它们剥到半边可交换，于是出现 6.34% 失败；
3. 我们自己的表按我们引擎的剥离轨迹学习/裁剪过，必然走到我们的 AC 判据。

### 3.2 尾针分支单独验证（前 1M 的 I3/I4/I5 记录）

从前 1M 条中取出**所有**网表路由为 I3/I4/I5 的 3,179 条记录（其中大部分是 I3），用同一套“我们的验收 + 推理方决策”跑，**全部通过**（AC 命中 3,179，失败 0；`out/smoke-optv2-ours-tail`）。

说明：这些尾巴图形用推理方 I2 剥离后，我们的半边白名单查表反而直接判成 AC（我们引擎的 AC 命中），不需要再走 I3/I4/I5；不管哪条路径，反正是我们验收认了。

### 3.3 失败仅出现在 M8 路由

- 失败记录前 2,000 条（`out/smoke-optv2-ours/failures.csv`，上限 2,000）× 8 朝向 → 16,000 个朝向，网表路由统计：`{'M8': 16000}`。
- 3.2 的尾针子集则 0 失败。

### 3.4 首例 #6933

- 记录值：`0x00000000002B0B01`；canonical rotation 0；短代码 `P-------:crCu----:crCuCu--`。
- 竖式图（顶层在上，q0..q3 从左到右）：

```
z4  ....
z3  ....
z2  cTT.
z1  cT..
z0  P...
```

- 推理方网表对它的决策（从网表求值）：`E5=0`、`route=M8`；`I2.peel` 为 L2 `0101`、L1 `0001`、L0 `0001`（L3/L4 是空层上 0111，无影响）。
- 按这些剥离掩码，实际只拆掉 L2q1（图），**前态**：

```
z4  ....
z3  ....
z2  c.T.
z1  cT..
z0  P...
```

- 我们的验收：半边镜像白名单查表不通过（方向 1 左半命中、右半不中；方向 2 左半不中、右半中）；I3 fill/halves/pin-stack 对不上目标；I4 用网表的 move（`L1q1→L2`、`L1q2→L2`）时 `lift@q2` 源层 L1q2 为空直接失败；I5 特殊链比对不一致 → 最终 Failed。
- 同一条记录用我们的基线表（`tables/conditions-columns-pruned.json` + `conditions-r184.json`）是 **I2 命中（AC）**，说明图形本身可做；差别只在于“按谁的表去剥”。

### 3.5 该图形的六槽复演与 M8 路由占比

- 用他们的 `opt_tail_audit` 跑 #6933（短代码 `P-------:crCu----:crCuCu--`）：

```
{'target': 'P-------:crCu----:crCuCu--', 'branch': 1, 'phase': 'WAIT', 'steps': 27,
 'cycles': 184, 'acknowledged': 27,
 'trace': ['CUT0', 'REPLAY', 'FINISH', 'WRITE', 'WAIT'],
 'result': 'P-------:crCu----:crCuCu--'}
```

  `branch=1` 即他们的 **M8** 分支（他们的编码：plain=0、M8=1、I3=3、I4=4、I5=5）；整机用 M8 分支确实造得出这条。**但他们的 I2 表对它的剥离决策是错的**（剥出的前态半边查表不过、I3/I4/I5 也过不了），只是整机走 M8 分支绕开了它。
- 前 500k 的网表路由（C# 逐门，按朝向计数）：plain 510,352 / **M8 3,475,208** / I3 14,152 / I4 288 / I5 0（≈ 434,401 条 M8 记录，按 8 朝向折算）；我们的验收在这 500k 上失败 31,719 条，约等于 **M8 类的 7.3%** 走不出我们的“半边查表/顶针+堆叠”路径。
- 对照：用文档 §5 的 OPT_TAIL 表版本（`tables/conditions-opt-tail-v2.json`，即 v2 网表之前的规则 + 我们的少量 v2 文本改动）在 `G5_OPT_V2=1`（他们 open=peeled 语义）下跑 #6933：**AC 命中 1、失败 0**。也就是说 v2 网表相对该表改动后，对 #6933 的 I2 剥离从“能到 AC”变成了“到不了 AC”；这符合“v2 优化是在 M8 会先接管 AC 类的前提下做的”这一解释。

## 4. 分析：这算不算“他们验证方式有问题”？

推理方 v2 的验收路径（`opt_tail_scan.Batch.classify`）：

- 先看 M8：`first = M8_single_mux.valid(raw, cut=0) | M8_single_mux.valid(raw, cut=1)`；`tail = crystals & ~first`。
- 只有 `tail`（非 M8 尾针图形）才走 I2 peel → kept → FastFill / G3 / I4 / I5，并用 `valid = tail & can_swap_build.valid(core)` 作为验收。
- `routes.M8 = crystals & first` **不经过 `can_swap_build.valid`**（也不经过我们的半边查表白名单）；`accepted = plain | M8 | I3 | I4 | I5`。

所以：

1. **他们的全量“0 miss / 0 rejected”是“他们验收口径”的结果**：M8 分支被直接计为可做，根本不会检查“按 I2 表剥完后是否到达我们半边白名单可接受的状态”。因此拿 I2 表 + 我们的验收，就只能覆盖 `tail` 那一部分。
   - 换言之，他们的验证是**整机级**的（M8 分支直接通过/复演），没有验证**表级**正确性：对 #6933 这类 M8 图形，整机确实能造（audit `branch=1`、WAIT、27 步），但 I2 表给它的剥离是错的。如果“表”是交付物、要能被别的实现（比如我们）照表执行，他们现有的全量验证并不能保证表在 AC 类上正确——这正是“他们验证方式有问题”的具体表现。
2. **不能因此断言 M8 判据是错的**：我们抽样复演过（`opt_tail_audit`，前 1M 抽样 `sample_errors=0`，且 #7326 这类 M8 外/内的样本 branch=3 顺利 WAIT），且用我们自己的基线表这些被我们判失败的 M8 图形照样可做（#6933 即如此）。所以他们的 M8 结论与我们的“可做”结论相同，只是**证明方式/构造路径不同**。
3. 真正可疑的是**验证口径不对齐**：如果“真实验收”就是我们这种（半边镜像查表 + 前态顶针+堆叠比对目标），那他们的 v2 表在没有 M8 步骤时覆盖率只有约 93.7%（尾针部分 100% 通过，AC 类 6.3% 失败）；他们公布的“全量覆盖”依赖一个未在表中体现的 M8 闭包判据。换言之，**不把 M8 也搬过来，“照抄他们的表”是通不过我们的验收的**。
4. 另外，此前发现文档 §5 的 OPT_TAIL 表与推送的 `fused_v2` 网表在 I2 掩码上不一致（#7326：L3 起不同），也说明“他们的表/文档/网表”三者的版本对应关系需要他们确认；这本身不直接说明验证方式错，但会让人无法用文档独立复现他们的结论。

## 5. 复现

- 构建：`dotnet build ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release -o artifacts\checkbuild4`
- 网表接线/全量：`--g5 optv2 --file <bin> --out out\optv2-full --threads 12`（`tables/opt_tail_v2.json`）
- 我们的验收 + 推理方决策：见 §2.2 命令
- 尾针子集构造：`refs/make_tail_subset.py`（未入库；从 `refs/tracks-1m.bin` 的前 1M 取 I3/I4/I5 记录写 `refs/bin-1m-tail.bin`）
- 关键文件：`ShapeEditor.Tests/G5OptV2.cs`、`tables/opt_tail_v2.json`、`tables/conditions-optv2-ours.json`、`out/smoke-optv2-ours/`、`out/smoke-optv2-ours-tail/`、`out/optv2-full/`
- 相关提交：`3ba005a`（网表 C# 逐门移植 + `--g5 optv2`）、`ff10dfa`（`G5_OURS=1` 用网表决策驱动我们的验收）

## 6. 待决/下一步

- 反馈给推理方：**表的 I2 部分对 AC/M8 类存在错误剥离**（例 #6933；前 500k 的 M8 类约 7.3% 在“照表剥离 → 半边查表/顶针+堆叠”下走不通），而他们现有的全量验证是整机级（M8 分支直接通过、不复用 I2 表），所以没有暴露这一点。需要他们明确：M8 五层前缀闭包是否属于“表/交付物”的一部分、是否要给出相应的表规则；或者修正 I2 表使它对 M8 类也正确。
- 要按“他们的算法 + 我们的验收”要求全量通过，需要把 **M8 五层前缀闭包**作为我们的 AC 步骤一起移植（或明确接受他们的 M8 判据）；
- 或者只采用他们的尾针表（I3/I4 部分），AC 仍走我们自己的剥离路径；
- 需要的话可以把 500k 的 6.34% 失败扩展到全量确认（预计约 1,590 万条 D4 记录量级，仅 M8 路由）。
