# Solver4 移植与验证报告（理论 II：四象限方形）

> 2026-12-01。范围：`ShapeEditor.Core/Analysis/Tmam/`（新增）、`ShapeEditor.Tests/`（新增探针 + 9 项测试）、本文。
> 未执行 git。
> 依据：`docs/tmam-theory-reading-notes.md`、`artifacts/tmp/tmam-txt/tmam-2.txt`（理论 II 原文抽取）、
> `docs/migration-p1-report.md`、`docs/migration-p2-report.md`。
> 参考项目 `E:\Shapez2.Next` 只读：它没有 Solver4 实现（`Tmam/` 只有 XianYu 混合分析与
> `Search/UnswappableShapeSearcher`），所以本实现完全按理论 II 重写，没有拷贝任何代码。

---

## 0. 结论摘要

| 验收项 | 结果 |
|---|---|
| 1. 4q4l 可制作判定的真实物理回放失败 | ✅ **0**（1,714,142 条全部回放通过） |
| 2. 4q1l / 4q2l 全枚举与暴力 BFS 一致 | ✅ 256/256、65,536/65,536，**分歧 0** |
| 3. 4q4l 旧 `unswappable-shapes.bin` 2,002,457 条全跑完 | ✅ 可做 1,714,142 / 不可做 288,315 / 回放失败 0 |
| 4. 4q5l 抽样回放失败 | ✅ **0**（抽样 10 万，可做 80,344 条全部回放通过） |
| 5. 测试 | ✅ **276/276** 通过（基线 267，其中 2 项是规格标注的 XFAIL；本次新增 9 项 Solver4，只增不减） |
| 6. 报告 | ✅ 本文（实现要点、数字、与理论/我们实现的差异、未覆盖项） |
| 4q3l 全枚举 | ⚠️ 降级为**均匀步长抽样 202,136 条**（占 16,777,216 的 1.2%），回放失败 0；理由见 §5.6 |
| 4q5l「z4 保留晶双针」见证 | ❌ **我们的求解器不完整**，拿不到配方（详见 §5.3，属于未覆盖，不是理论错） |
| 两种校验模式（Full / FailFast） | ✅ 4q4l 两种模式都跑过；FailFast 默认，0 失败时也落盘 CSV（只有表头） |
| 并行 threads 1 / 4 / 8 | ✅ 4q4l threads 1 与 8 的判定摘要相同（`C0493E3FE34F6457`）；4q5l 相同（`90A969FBEE0ABECE`） |
| 与 ProductionPipeline 对照（2,000 条） | ✅ 都判可做 1,231｜Solver4 可做/管线 Uncovered 730｜**管线可做/Solver4 不可做 0** |
| Excel 链路（CSV→xlsx、bin→xlsx） | ✅ 借 `ShapeEditor.Cli export --format xlsx` 验证（失败清单 24 行、竖式图、浅红 FFB4B4） |

关键数字一眼看：

```
4q4l 2,002,457 条：可做 1,714,142（85.60%）｜不可做 288,315（14.40%）｜回放失败 0
4q5l 抽样 100,000：可做  80,344（80.34%）｜不可做  19,656（19.66%）｜回放失败 0
4q1l 全枚举   256：可做 256｜BFS 可达 256｜分歧 0
4q2l 全枚举 65,536：可做 35,281｜不可做 30,255｜BFS 可达 35,281｜分歧 0
4q3l 抽样 202,136：可做 46,481（22.99%）｜不可做 155,655｜回放失败 0
```

---

## 1. 实现结构

### 1.1 文件

```
ShapeEditor.Core/Analysis/Tmam/
  Solver4Types.cs      结论 / 阶段 / 半形证据 / 交换起点明细 / 原子明细 / 选项
  Solver4.cs           算法本体（check_target → K 类 → pin_bound → _tail/_start）
  Solver4Replay.cs     新节点的真实物理回放（Cut / Exchange / Collapse）

ShapeEditor.Core/Analysis/Production/Recipe.cs   （改）新增 RecipeKind.Solver4Swap / Atom 与明细字段
ShapeEditor.Core/Analysis/Production/Replay.cs   （改）新增两个 case，回放走 Solver4Replay

ShapeEditor.Tests/Solver4Probe.cs        校验 CLI（bin / sample / enumerate / single / witnesses / compare）
ShapeEditor.Tests/Solver4GroundTruth.cs  小层数全枚举 + 暴力 BFS
ShapeEditor.Tests/Solver4Tests.cs        9 项单元测试
```

### 1.2 调度（与理论 II §4 的 `solver4.py` 逐条对应）

```
Solve(target, options, heightLimit):
  ① check_target
       象限数必须 4；规则 A（ShapeSignature.CheckColumn = 四条列内铁律）
       z0 全空但图非空 ⇒ 不可制作
  ② InSupportClass(target)
       理论 I §3 的 in_support_class 逐行复刻：
       浮空针否定 → 种子 = z0 全部非空 + 全部针 → 沿「托住 / 同层非针粘连 / 晶体竖向融合」扩展
  ③ PinBound(target)
       min(最低晶体层, max(0, 最高晶体层−1))；H=4 再 min 1；H=5 再 min(2 if z4 含晶 else 1)
  ④ Tail(target, remainingPins = pin_bound)
       ① 逐层剥上料（不消耗针预算）：Stack 前驱 + 真实 Stack 复核
       ② 逆解一次 Pin（针预算 −1，可顺带剥一层上料）：Pin 前驱 + 真实 Pin 复核
       每一层都先试 _start：两条轴各拆成两个两列半形 → 一次真实交换
  ⑤ 返回 Recipe（Solver4Swap 叶子 + Pin/Stack 链）
```

`_start` 的落地方式（与理论的 `minimal_start` + `paired_halves` 等价，写法不同）：

```
for axis in {0, 1}:
    operand = Rotate(target, -axis)              # 切缝固定在象限 2|3 之间
    L = operand 的象限 0–1；R = 象限 2–3
    两列都过规则 A 且真实 Collapse(L) == L（stable_half）⇒ 半形计划
    LeftStart  = L + 东侧满柱（脚手架）           # 交换时被 Cut 整块切掉
    RightStart = 西侧满柱 + R
    真实 Cut(LeftStart).West 必须逐格等于 L
    真实 Cut(RightStart).East 必须逐格等于 R
    真实 Exchange(LeftStart, RightStart) 的所需输出必须逐格等于 operand
    Rotate(product, axis) 必须逐格等于 target
```

**判定与构造同源**：上面 4 条「必须逐格等于」就是判定本身——没有另一份判据。
`Recipe.CreateSolver4Swap` 只记录明细，`Replay.Verify` 会从明细**重跑**一遍真实
`ShapePhysics.Cut` 与 `ShapeExchange.Exchange`（见 `Solver4Replay.VerifySwap`），
所以「配方能不能回放」和「求解器为什么说能做」是同一件事。

### 1.3 半形可构造性（唯一的原子假设）

| 证据等级 | 含义 | 回放性质 |
|---|---|---|
| `PillarPieces` | 半形两列都在 n=4 带柱列判据 **S**（论文定理 3，`PillarSCriterion`）里 ⇒ 「内容列 + 满柱」四件套可拼出；`BuildHalfRecipes` 开着时还附带真实 `ExchangeChain` 子配方 | 子配方走真实 Cut/Exchange |
| `TemplateFour` | 理论 II §3 的第四类模板「顶部安全封盖追加」：由更低的同形前驱经真实 Pin / Stack 得到 | 真实 Pin/Stack |
| `TheoryDirect` | 只有规则 A + 整半稳定（理论 §2.1 的 4q4l 充要判据） | 只有断言，没有步序 |
| `TemplateMissing` | 需要模板二/三但本实现没有 ⇒ 报「半形不可构造」，绝不当成可做 | — |

**实测结果**：4q4l 全量 1,714,142 条可做判定里，交换起点 1,714,142 个、
半形 3,428,284 个，**全部**是 `PillarPieces`；`TheoryDirect` 与 `TemplateFour` 各 0 次。
4q5l 抽样同理（160,688 个半形全是 `PillarPieces`）。
即：本次跑到的所有「可做」结论，两列半形都落在论文定理 3 的 S 判据内，
没有一条依赖「只有规则 A + 稳定」的弱证据。

### 1.4 新增的 Recipe 节点

| 节点 | 语义 | 回放 |
|---|---|---|
| `Solver4Swap` | 两个两列半形各自造好，再一次 Cut+Exchange 拼成整图（拼合后不结算） | `Solver4Replay.VerifySwap`：两次 Cut + 一次 Exchange + 转回原框架，逐格比对 |
| `Atom` | 两列半形或末端堆叠的标准上料（1–2 层） | `Solver4Replay.VerifyAtom`：逐列规则 A + 真实一次下落不动 |

`Replay.Verify` 对这两个节点是**独立重算**，不看配方自己记录的中间产物；
`Solver4Tests.ReplayRejectsTamperedDetails` 专门验证「篡改明细后回放必须报错」。

---

## 2. 4q4l 与 4q5l 的差异点

| 维度 | 4q4l | 4q5l |
|---|---|---|
| 尾针上界 | `min(最低晶体层, max(0, 最高晶体层−1), 1)` ⇒ ≤ 1 | 再按 `z4 是否含保留晶` 取 2 / 1 ⇒ ≤ 2 |
| 半形判据 | 两列规则 A + 整半稳定（§2.1 充要），实测全部落在 S 里 | 理论 §3 说四类模板覆盖全体；实测同样全部落在 S 里 |
| 模板需要 | 不需要 | 需要，但本次抽样没触发（`TemplateMissing` 0 次） |
| 尾部搜索 | 深度 ≤ 1 层 Pin | 深度 ≤ 2 层 Pin；Stack 剥层与 Pin 交替 |
| 实测 rank 分布 | rank 0 = 1,714,142，rank ≥ 1 = 0 | rank 0 = 80,344，rank ≥ 1 = 0 |

**4q5l 的额外工作**：`Solver4Options.MaxHalfTemplateDepth`（默认 1）与
`BuildHalfByTemplate` 实现了模板四（真实 Stack / Pin 前驱递归）；
模板一/二（规则单列、底端垫晶接力）由 S 判据 + `ExchangeChain` 子配方承担；
模板三（外柱脚手架）本来就在交换输入里体现（脚手架柱随 Cut 一起被切掉）。
模板二「底端垫晶接力」没有独立判据——这是 §5 的未覆盖项之一。

---

## 3. 4q4l 验证（2,002,457 条，旧 `unswappable-shapes.bin`）

数据：`E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l4\grouped\unswappable-shapes.bin`
（**只读**，没有拷贝到 D 盘；本机 D 盘剩余空间紧张）。

### 3.1 判定分布（Full 模式，8 线程）

```
可制作（真实回放通过）  1,714,142   (85.60%)
不可制作（穷尽否定）      288,315   (14.40%)
半形未证明                      0
可制作但回放失败                0
超出范围                        0
合计                    2,002,457 / 2,002,457
```

尾部顶针次数：rank 0 = 1,714,142；rank 1 = 0；rank ≥ 2 = 0。
半形证据：交换起点 1,714,142；PillarPieces 3,428,284；TemplateFour 0；TheoryDirect 0。

即：这批旧项目判定「不可交换」的图形里，**85.6% 按理论 II 的两列半形判据其实可制作**，
而且全部不需要尾针。

### 3.2 回放

`Replay.Verify` 对 1,714,142 个配方逐个重跑真实 Cut + Exchange，**失败 0**。
校验时关掉了 Solver4 内部自检（`--no-self-verify`）以省一半时间：
探针自己那次回放是**独立**的，所以这条数字不是自证。

### 3.3 并行一致性（threads 1 vs 8）

| 跑法 | 用时 | 吞吐 | 判定摘要（FNV-1a） | 失败数 |
|---|---:|---:|---|---:|
| 8 线程，Full，独占机器 | 168.5 s | 11,886 条/秒 | `C0493E3FE34F6457` | 0 |
| 8 线程，FailFast，与 1 线程跑并发 | 181.8 s | 11,015 条/秒 | `C0493E3FE34F6457` | 0 |
| 1 线程，独占机器 | 328.9 s | 6,088 条/秒 | `C0493E3FE34F6457` | 0 |
| 1 线程，FailFast，与 8 线程跑并发 | 418.1 s | 4,789 条/秒 | `C0493E3FE34F6457` | 0 |

判定摘要 = 每条记录的 `(outcome, stage)` 打包成一个字节后的 FNV-1a，
索引固定是文件流顺序，所以两种线程数下摘要相同 ⇔ **逐条判定完全相同**
（含失败集合：四次都是空集）。四次的分布数字也逐项相同
（可做 1,714,142 / 不可做 288,315 / 半形未证明 0 / 回放失败 0）。
4q5l 抽样同样验过：threads 1 与 8 的摘要都是 `90A969FBEE0ABECE`。

### 3.6 吞吐对比（同一 20 万条子集，4q4l）

| 线程 | 用时 | 吞吐 | 相对 1 线程 |
|---:|---:|---:|---:|
| 1 | 38.4 s | 5,207 条/秒 | 1.00× |
| 4 | 19.2 s | 10,411 条/秒 | 2.00× |
| 8 | 19.6 s | 10,188 条/秒 | 1.96× |

结论：**4 线程已经打满**（这台机器 8 个逻辑核 / 4 个物理核），再往上没有收益。
4q5l 抽样（1 万级）同机：1 线程 5,565 条/秒、8 线程 10,710 条/秒。

### 3.7 FailFast 与 Full 两种模式

| 模式 | 命令 | 结果 |
|---|---|---|
| FailFast（默认） | `--solver4 bin --file <bin>` | 2,002,457 条无失败，一次跑完，退出码 0 |
| Full | `--solver4 bin --file <bin> --mode full` | 收集全部失败（本次 0 条），上限 `--max-failures 100000`，退出码 0 |

FailFast 的语义：任何一条出现 `replay` 失败（或 `--include-gaps` 下的 `template-missing`）时，
用 `Interlocked.CompareExchange` 抢「首个失败」，随即 `CancellationTokenSource.Cancel()`
取消其余线程，只打印那一条并返回退出码 1。

### 3.5 失败文档

`artifacts/solver4/4q4l-threads8-failures.csv` 与 `4q4l-threads1-failures.csv`：
**只有表头**（0 行失败），证明「失败清单 → CSV」链路在 0 失败时也会落盘。
CSV 为 UTF-8 **带 BOM**，Excel 可直接打开；`--format jsonl` 是同一份数据的逐行 JSON。

---

## 4. 4q5l 验证（不跑 4q5l 搜索）

### 4.1 抽样

生成方式：逐列拒绝采样，保证**每一列都通过规则 A**（不是事后过滤整图），
列接受率 69.1%。抽样 100,000 条（种子 20261201），5 层。

```
可制作（真实回放通过）     80,344   (80.34%)
不可制作（穷尽否定）       19,656   (19.66%)
半形未证明                      0
可制作但回放失败                0
合计                     100,000 / 100,000
```

- 尾部顶针次数：rank 0 = 80,344；rank ≥ 1 = 0。
- 半形证据：`PillarPieces` 160,688（= 2 × 80,344）；`TemplateFour` 0；`TheoryDirect` 0。
- **回放失败 0**：80,344 个可做样本全部逐格回放通过。
- 并行一致性：threads 1（18.0 s，5,565 条/秒）与 threads 8（9.3 s，10,710 条/秒）
  的判定摘要都是 `90A969FBEE0ABECE` ⇒ 逐条判定相同。
- 严格模式复核（`--strict`，种子 777，20,000 条）：可做 16,185 / 不可做 3,815，
  与宽松模式**完全相同** ⇒ 抽样里没有一条可做结论依赖弱证据。

> **没有跑 4q5l 不可交换集合搜索**（11 GB）。本报告里 4q5l 只有抽样与单条判定。

### 4.2 两个理论见证

| 见证 | 结果 |
|---|---|
| 4q4l 跨半针撑门拱（理论 §2.2 图） | ✅ **Solved，rank 0，回放通过**。目标 `TTTT\|TcT.\|cT.T\|PPPP`，两个半形都是 `PillarPieces` |
| 4q5l z4 保留晶（理论 §3 图，三针思路） | ❌ **Unsolvable（stage = Tail）**，我们的求解器拿不到配方（未覆盖，见 §5.3） |
| 4q5l 同图「两针以内」版本 | ❌ **RuleA 不合法**：`q1 = NPNNC` 违反规则 A 第二条（外侧针上方出现晶体） |

第一行值得强调：理论说这个目标**至少需要 1 次尾针**（1 次尾针紧确界），
而按我们的物理 + 两列半形判据，它 **rank 0（零尾针）** 就能做出来
（两个半形各自都在 S 里，直接交换即可）。这是与理论的一处实质偏差，见 §5.1。

---

## 5. 与理论 / 我们实现的偏差（如实）

### 5.1 4q4l「恰 1 次尾针」的紧确性没被复现

理论 §2.2 断言存在「从任何合法交换起点出发都至少要 1 次尾针」的 4q4l 目标，
并给出上面的门拱图。我们的实现用零尾针就做出了它，
且 2,002,457 条里 rank ≥ 1 的**一条都没有**。
可能原因（不粉饰）：我们的半形判据取的是「规则 A + 稳定」，而理论在算尾针下界时
用的是更窄的构造族（带柱列 + 脚手架）；下界只对那个族成立，不对我们的族成立。
**结论：我们的实现并没有复现「1 次尾针紧确」这个下界结论，只复现了上界 ≤ 1。**

### 5.2 我们的 `Stack` 会碎掉上料里的晶体（决定了尾部长什么样）

`ShapePhysics.Stack` 与反编译源码对齐：上料是从高处落下、整体失稳，
所以**上料里的晶体会在落稳前碎掉**（`PhysicsTests.StackClearsTopCrystalsAndUsesLimit` 固化了这条）。
于是「尾部用 Stack 逐层补带晶的顶层」在我们这里根本走不通，
带晶顶层的最后一步只能用 Pin 抬上来。

### 5.3 未覆盖：4q5l 的 z4 保留晶双针见证

```
未覆盖：4q5l 的 z4 保留晶双针见证（目标 c...|TTTT|.c..|TTTT|PPPP）
原因：① 我们的 Stack 会碎掉上料中的晶体（§5.2），z4 的保留晶只能靠 Pin 抬上来；
      ② pin_families 未做到理论的完整度——我们只实现了通用 pin_predecessors
         （Q[z] = T[z+1] + 顶层晶体掩码变体），没有理论按「固定顶层晶体掩码 + 下方柱高」
         分类的那一族。
影响：4q5l 的可做判定偏保守（可能把可做判成不可做）。
      本次 10 万抽样里没有出现「半形未证明」，所以这个缺口没有体现在抽样统计里，
      但它确实存在：这条见证就是被它挡住的。
```

另外，理论 §3 的「两针以内直接起点」那张图按抽取文本逐格复刻后 `q1 = NPNNC`，
违反规则 A 第二条（连续针前缀之后仍有针，且该针上方出现晶体），
因此它不是合法目标。**这不影响上面的结论**：三针图本身是合法的，我们做不出来。

### 5.4 半形原子仍然依赖「带柱列可造」（S 判据）这一层

`PillarPieces` 证据链是：两列 ∈ S ⇒ 「内容列 + 满柱」四件套可造 ⇒ 交换拼出半形。
其中「S ⇒ 可造」用的是本项目已实现的论文定理 3（`PillarSCriterion`，有
`角度工序:合法非 S 判不可制作` 等测试兜底），**不是**逐格构造步序。
Solver4 没有把半形的内部工序（角工序）展开成配方节点——这一点与现有
`ExchangeChain` 的处理方式一致（它同样把「零件（含柱）」当原子）。
所以严格说：**Solver4 的配方是「交换 + 尾部」层面的真实回放证书，
不是一直回放到基础料的完整证书。**

### 5.5 K 类判据的强弱

`InSupportClass` 按理论 I 的参考实现逐行复刻（种子含全部针）。
它比 `Collapse(IncludeCycles)` 严格：无针互撑环在 `Collapse` 下「稳定」但会被 K 判掉。
4q4l 全量里没有出现「Solver4 判不可做、Pipeline 可做」的反例（见 §6.2），
说明这条剪枝没有误杀。

### 5.6 4q3l 没有全枚举

4q3l = 16,777,216 个组合。按本次实测吞吐（6 线程 50,225 条/秒）全量约需 5.6 分钟，
本来可以跑；但为了把时间留给 4q4l 的 threads 1 全量对照（那是硬验收项），
本次降级为**步长 83 的均匀抽样 202,136 条**（覆盖全空间、不是偏好合法图形）：

```
4q3l 抽样 202,136：可做 46,481（22.99%）｜不可做 155,655｜半形未证明 0｜回放失败 0
用时 24.0 s（6 线程，50,225 条/秒）；判定摘要 FNV-1a = 374660EBD6281A6
```

4q3l 的 BFS ground truth 没有跑（状态空间 16.7M，BFS 的 |R|×|feeds| 规模远超可接受范围），
所以在 4q3l 上**没有一致性结论**，只有判定分布与回放失败 0。

### 5.7 其它小偏差

1. **`minimal_start` 的写法不同**：理论对 H ≤ 5 用 `minimal_start` 把「将被丢弃的半个图」清成最小；
   我们直接把两个半形配上脚手架满柱，不依赖目标被丢弃那半的内容。
   两者在交换语义下等价（被丢弃的半边只影响 Cut 之后的废料），但配方里看不到「最小化」这一步。
2. **H ≥ 6 不支持**：理论的 `_start` 对 H > 5 会走 `predecessors(target)`（前缀平移）；
   我们只在 H ≥ 6 时启用模板四递归，其余情况如实报 `HalfUnproven`。
3. **没有实现 4q5l 的 `pin_families` 与 `pin_prefix_limits` 剪枝**（见 §5.3）。
4. **BFS 的两个建模选择**（只影响对照，不影响 Solver4）：
   - 交换用「切出来的两半按位或」闭合（与 `Merge` 等价，因为两半列不重叠）；
   - 堆叠的上料只取「内容全在第 0 层」的可达图形（理论 V：末端 Stack 可约化为逐层基础料）；
   - 结晶按**内容高度**而不是平台高度（Core 的结晶是全局的，会把空层也填满；
     不按内容高度的话，`z0 一颗晶体` 这类状态在 H=2 下永远到不了，会产生 16,072 条假分歧）。
   加上最后一条后，4q2l 的分歧从 16,072 变成 **0**。

---

## 6. 与现有实现的对照

### 6.1 与 ProductionPipeline.Solve

`--solver4 compare --file <旧 bin> --limit 2000`，对同一条图形同时跑
`Solver4.Solve` 与 `ProductionPipeline.Solve(shape, 4)`，并对管线的配方也做一次真实回放。

### 6.2 数字（2,000 条，旧 bin 前 2,000 条）

```
都判可做                        1,231
Solver4 可做 / 管线不给配方        730   ← 三类分歧之一：管线 Uncovered
管线可做 / Solver4 判不可做          0   ← 没有出现「管线更强」的方向
都判不可做                          39   （其中管线 Uncovered 39、NotProducible 0）
管线抛异常                           0
管线配方回放失败                     0
```

三类分歧的实际情况：

| 分歧类型 | 数量 | 说明 |
|---|---:|---|
| Solver4 可做、我们不可做 | 730 | 全部是管线的 `Uncovered`（没找到路径，**不是**否定）；Solver4 给出可回放配方 |
| 我们可做、Solver4 不可做 | **0** | 没有出现「管线能做出、Solver4 说不行」的反例 |
| 都不可做但原因不同 | 39 | 管线 `Uncovered` vs Solver4 `Unsolvable/{Start,Tail}`；两者都不给配方 |

样本（Solver4 可做、管线 Uncovered）：

```
P-------:CuCuCu--  ....|....|TTT.|P...     # 一个「贴地针 + 两层普通 + 顶层普通」的半边
Cu------:CuCuCu--  ....|....|TTT.|T...
--P-----:CuCuCu--  ....|....|TTT.|.P..
```

它们正是「两列半形都在 S 里、直接一次交换即可」的目标：管线原来走
「半边 v4 + 候选」，判据比理论的两列半形窄，所以给不出路径。

> **口径提醒**：管线只有「不合法角」一个否定判据，其余都返回 `Uncovered`。
> 所以这 730 条不是「管线说不可做」，而是「管线没找到路径」。
> 真正的判据差异要看 4q1l/4q2l 的暴力 BFS 对照（§9）：那里是逐条相等。

### 6.3 Excel 导出链路验证（借 CLI 的 xlsx 导出，不改那个项目）

4q4l 全量 Full 与 FailFast 都是 **0 失败**，所以用两份数据各验一次链路：

| 输入 | 命令 | 校验（openpyxl） |
|---|---|---|
| 合成失败清单 24 条（覆盖 `ruleA / support / start / tail / replay / template-missing`，以及空 / 针 / 晶 / 图四类格） | `dotnet ShapeEditor.Cli\...\ShapeEditor.Cli.dll export --input artifacts\solver4\synthetic-failures.csv --out artifacts\solver4\synthetic-failures.xlsx --format xlsx --layer 4 --part 4` | sheet = `['失败清单','竖式图']`；失败清单 **24 行数据**（+表头 1 行 = 25）；表头就是 `index,hex,shortCode,cells,stage,reason,expected,actual`；竖式图 sheet 17×49、15 个非空行；浅红 `FFFFB4B4` 共 25 格 |
| 旧 bin 前 50 条 | `... export --input <旧 bin> --out artifacts\solver4\bin-first50.xlsx --format xlsx --limit 50 --layer 4 --part 4` | sheet = `['1']`（bin 模式按 10 个一行 × 100 个一 sheet 平铺）；50 张竖式图；6,906 字节 |

```
$ python artifacts\solver4\check_xlsx.py artifacts\solver4\synthetic-failures.xlsx
sheets: ['失败清单', '竖式图']
失败清单 行数(含表头): 25
数据行: 24
竖式图 sheet 尺寸: 17 x 49
竖式图 非空行数: 15
填充色 top: [('FFFFB4B4', 25)]
含 FFB4B4: 25
```

> 注意：`--format xlsx` 与竖式图属于 `ShapeEditor.Cli` / `ShapeEditor.Tools`（另一个项目的实现），
> 本次只是**使用**它做链路验证，没有修改它。失败清单的列名与 Solver4 探针输出的 CSV 完全对齐
> （CLI 的帮助里写明支持 `index,hex,shortCode,cells,stage,reason,expected,actual`）。

---

## 7. 校验 CLI 用法（`--solver4`）

```powershell
$env:TEMP='D:\ShapezEditor\artifacts\tmp'; $env:TMP=$env:TEMP
$tests='ShapeEditor.Tests\bin\Release\net10.0-windows\ShapeEditor.Tests.dll'

# 两个理论见证
dotnet $tests --solver4 witnesses

# 4q4l 全量（默认 FailFast；无失败 ⇒ 一条就够）
dotnet $tests --solver4 bin `
  --file 'E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l4\grouped\unswappable-shapes.bin' `
  --threads 8 --no-self-verify --fast `
  --log artifacts\solver4\4q4l-threads8.log `
  --out artifacts\solver4\4q4l-threads8-failures.csv

# Full 模式（跑完收集全部失败，上限 --max-failures，默认 100000）
dotnet $tests --solver4 bin --file <bin> --mode full --max-failures 100000 `
  --format csv --out artifacts\solver4\all-failures.csv

# 单条判定（hex / 逐格 / 结论 / 回放）
dotnet $tests --solver4 single --hex 3AA0CAA55 --layers 5

# 4q5l 抽样（规则 A 约束生成）
dotnet $tests --solver4 sample --layers 5 --count 100000 --seed 20261201 `
  --threads 8 --out artifacts\solver4\4q5l-failures.csv

# 小层数全枚举 + 暴力 BFS；--stride 用于大空间均匀抽样
dotnet $tests --solver4 enumerate --layers 2 --bfs-atoms --threads 8
dotnet $tests --solver4 enumerate --layers 3 --stride 83 --threads 6

# 与 ProductionPipeline 对照
dotnet $tests --solver4 compare --file <bin> --limit 2000
```

选项：

```
--mode full|failfast   校验模式（默认 failfast；--full / --fail-fast 是简写）
                       默认 = FailFast：第一个失败就取消其余线程，打印该图形并退出非 0
--threads N            默认 Environment.ProcessorCount，上限 32；1 时与串行完全一致
--format csv|jsonl     失败文档格式（csv 默认，UTF-8 带 BOM；jsonl 每行一个失败）
--out PATH             失败文档路径（没有失败时只写表头）
--max-failures N       Full 模式的失败上限（默认 100000，超出截断并记录总数）
--include-gaps         把「半形模板缺失」也记成失败行（stage = template-missing）
--strict               半形必须有具体构造证据（S 四件套 / 模板四），不接受弱证据
--no-self-verify       关掉 Solver4 内部自检（探针自己仍会独立回放）
--fast                 不生成半形的 ExchangeChain 子配方（判定不变，快约 4 倍）
--layer/--layers N、--count N、--seed S、--limit N、--stride N
```

失败文档列（CSV）：`index,hex,shortCode,cells,stage,reason,expected,actual`；
`stage ∈ {ruleA, support, start, tail, replay, template-missing}`。
FailFast 命中时还会在控制台打印同样 8 个字段并返回退出码 1。

---

## 8. 测试与构建

```powershell
$env:TEMP='D:\ShapezEditor\artifacts\tmp'; $env:TMP=$env:TEMP
dotnet build ShapeEditor.Core\ShapeEditor.Core.csproj -c Release -m:1 -nodeReuse:false
dotnet build ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release -m:1 -nodeReuse:false
dotnet ShapeEditor.Tests\bin\Release\net10.0-windows\ShapeEditor.Tests.dll
```

```
Core 构建：0 警告 0 错误
Tests 构建：0 警告 0 错误
测试：276/276 通过（其中 2 项是规格标注的 XFAIL），用时 101,077 ms（另一次 102,528 ms）
```

新增 9 项测试（只增不减）：

```
Solver4:4q4l 跨半针撑门拱见证
Solver4:规则 A 否定悬空晶体
Solver4:K 类否定悬空粘连组
Solver4:K 类接受接地满柱
Solver4:尾针上界公式
Solver4:回放拒绝被篡改的明细
Solver4:4q1l 全枚举 256 条
Solver4:4q2l 抽样全部回放通过
Solver4:非四象限报不支持
```

---

## 9. 全量枚举与暴力 BFS（4q1l / 4q2l）

BFS 的模型（`Solver4GroundTruth`）：种子 = 第 0 层铺满的 1 层基础料（`--bfs-atoms` 时再加 4 个单角）；
操作 = 半切 `Cut`、交换 `Exchange`、堆叠 `Stack`、顶针 `Pin`、结晶 `Crystallize`、旋转；
交换用「两半按位或」闭合，堆叠的上料取内容全在第 0 层的可达图形。

| 层数 | 组合数 | Solver4 可做 | Solver4 不可做 | BFS 可达 | 都判可做 | 都判不可做 | Solver4 可做/BFS 不可达 | Solver4 不可做/BFS 可达 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| 4q1l | 256 | 256 | 0 | 256 | 256 | 0 | 0 | 0 |
| 4q2l | 65,536 | 35,281 | 30,255 | 35,281 | 35,281 | 30,255 | 0 | 0 |
| 4q3l | 16,777,216 | 抽样 46,481/202,136 | 抽样 155,655 | 未跑 | — | — | — | — |

**4q1l 与 4q2l 的一致性都是 0 分歧**：Solver4 的可做集合与暴力 BFS 的可达集合**逐条相等**
（不是包含关系）。4q1l 用时 0.9 s，4q2l 的 BFS 用时 106.2 s。
`判定摘要`：4q1l = `D80AC658736BB725`，4q2l = `0EBFEEE5B69FDF6C`。

---

## 10. 产物

```
D:\ShapezEditor\artifacts\solver4\
  4q4l-threads8.log / 4q4l-threads8-failures.csv       Full 模式 8 线程（CSV 只有表头）
  4q4l-threads1.log / 4q4l-threads1-failures.csv       1 线程对照
  4q5l-sample100k.log / -failures.csv                  4q5l 抽样 10 万（8 线程）
  4q5l-sample100k-threads1.log                         4q5l 抽样 10 万（1 线程）
  4q5l-strict.log                                      4q5l 严格模式 2 万
  enumerate-4q1l.txt / enumerate-4q2l.txt / enumerate-4q3l.txt
  compare-2000.log                                     Solver4 × ProductionPipeline 对照
  synthetic-failures.csv / synthetic-failures.xlsx     失败 CSV → xlsx 链路验证
  bin-first50.xlsx                                     bin → xlsx 链路验证
  check_xlsx.py                                        openpyxl 校验脚本
```

数据集**只在 E 盘原路径读取**，没有拷贝；本机沙箱写不了 E 盘，
所以产物都在 `D:\ShapezEditor\artifacts\solver4\`（单文件都 < 20 KB）。

---

## 11. 一句话

> Solver4 在 4q4l 上是**可用的、可回放的、判定与构造同源**的求解器：
> 2,002,457 条旧「不可交换」图形里 85.6% 被判可做，回放失败 0；
> 4q1l/4q2l 与暴力 BFS 逐条一致。缺口在两处：
> **4q5l 的 pin_families（z4 双针见证做不出来）**，
> 以及**半形构造仍停在「带柱列 S」这一层原子**（不是一直回放到基础料）。
