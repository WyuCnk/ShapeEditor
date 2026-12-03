# Shapez2.Next → ShapeEditor 迁移架构设计（2026-11-30）

> 对象：`E:\Shapez2.Next`（App / Core / Tools 三个项目）。
> 目标：把「不可交换图形全量搜索 + bin 存储 + 比较 + 校验 + Excel 导出」这套能力，
> 以一个**可长期维护的架构**并入 `D:\ShapezEditor`。
> 本文只设计，不改代码。

---

## 1. 现状诊断（针对 `Shapez2.App`）

### 1.1 结构

```
Program.cs (58 B)              → 直接转 AppCommands.Execute(args)
AppCommands.cs (~20 KB)        → 11 个命令 + 参数解析 + 路径拼接 + 汇总写出 + 报告命名
AppPaths.cs (1.9 KB)           → 目录布局（data/p4_l5/grouped/...）
Infrastructure/MemoryMonitor   → 内存阈值监控
Infrastructure/SummaryWriter   → 文本汇总
```

### 1.2 七个具体问题

| # | 问题 | 证据 |
|---|---|---|
| **1** | **上帝类**：一个 `AppCommands` 里塞了搜索、排序、比较、校验、Excel、报告命名 | 全部 `private static void RunXxx` 在同一文件 |
| **2** | **位置参数 + 手工索引**：`args[0]=命令, args[1]=layer, args[2]=part`，其余靠 `args[3]`/`args[4]` 猜 | `RunTmamVerify(args[3]=hybridMode, args[4]=tag)` |
| **3** | **数据集维度的命令爆炸**：每个命令都要 `grouped`/`simplified` 两个版本 | `grouped-search` / `simplified-search` / `grouped-sort` / … |
| **4** | **实验配置硬编码在 CLI 层** | `CreateCurrentStructuredExperimentRules()` 返回 new 出来的规则数组；被注释掉的规则族残留在源码里 |
| **5** | **路径即契约**：命令之间靠 `data/p4_l5/grouped/xxx.bin` 这些约定路径传递数据 | `AppPaths` + 每个 Run 里 `Path.Combine` |
| **6** | **业务与 IO 混在一起** | App 里既做 `WriteRaw`、又写 summary、又生成 Excel 报告名 |
| **7** | **条件编译藏功能** | `#if DEBUG` 包住 `tmam-debug` 整段 |

> 另有算法层问题（不计入架构）：搜索把 2.5 亿个 ulong 全放内存，峰值 11 GB。

---

## 2. 目标架构

### 2.1 分层

```
┌─────────────────────────────────────────────────────┐
│ 入口层（薄）                                          │
│   ShapeEditor.Cli (新 console 项目)                  │
│   ShapeEditor.Web / Wpf / Maui（已有，可复用同一服务）  │
└───────────────┬─────────────────────────────────────┘
                │ 只做：解析参数 → 调服务 → 打印结果
┌───────────────▼─────────────────────────────────────┐
│ 服务层（新）                                          │
│   ShapeEditor.Core/Research/                         │
│     Search/     不可交换图形搜索（BFS 闭包）            │
│     Sets/       ShapeSet 一等公民 + 集合运算/规范化     │
│     Verify/     批量校验（对 solver 做黑箱）            │
│     Compare/    两个 ShapeSet 求差                      │
│     Reports/    汇总文本、Excel 导出                    │
│   全部是纯内存 API：输入 ShapeSet，输出 ShapeSet/报告   │
└───────────────┬─────────────────────────────────────┘
                │
┌───────────────▼─────────────────────────────────────┐
│ 基础设施层                                            │
│   ShapeEditor.Core/Storage/   ShapeSetStore（bin 读写）│
│   ShapeEditor.Core/Bitwise/   ulong 位编码 + 掩码      │
│   ShapeEditor.Core/Physics/   （已有）ShapePhysics     │
│   ShapeEditor.Core/Models/    （已有）ShapeDocument    │
└─────────────────────────────────────────────────────┘
```

**关键原则**：服务层不认识"文件路径"，只认识 `ShapeSet`；
路径与命名交给入口层或 `Storage` 的显式参数。

### 2.2 新增项目

```
ShapeEditor.Cli/                     ← 新 console (net10.0)
  Program.cs                         5 行，转给 CommandRegistry
  Commands/
    SearchCommand.cs                 一个命令一个类
    SortCommand.cs
    CompareCommand.cs
    VerifyCommand.cs
    ExportCommand.cs
  Infrastructure/
    OptionParser.cs                  --layer 4 --part 5 --dataset grouped
    ProgressReporter.cs              进度 + 内存 + 取消
  CommandRegistry.cs                 name → ICommand
```

**为什么单独建 CLI 而不是塞进 Tests**：
Tests 是断言驱动、跑全量；研究任务是"跑两小时、看结果文件"，两者生命周期完全不同。
（我们现在已经吃过一次亏：半边测试被迫做成 `--cards` 塞进 Tests。）

---

## 3. 五个核心设计决策

### 决策 1：**保留 ulong 位编码**，只在边界转 `ShapeDocument`

```
· 搜索要跑 2.7e10 次遍历、存 2.5 亿个图形 ⇒ 必须用 ulong，不能用对象
· 我们的 ShapeDocument 是对象模型，适合 UI 与逐步构造，不适合做集合
⇒ 分工：Bitwise 层做搜索与集合；ShapeDocument 只在
        「单例可视化 / 报告 / 导出」时转换
```

**需要一层适配器**：

```csharp
public static class ShapeBridge
{
    public static ShapeDocument ToDocument(ulong value, ShapeConfig config);
    public static ulong FromDocument(ShapeDocument shape, ShapeConfig config);
    public static string ToShortCode(ulong value, ShapeConfig config);
}
```

> ⚠️ 这是整个迁移最大的风险点：两边对「晶体/普通格/针/空」的编码顺序必须逐位对齐，
> 否则 2 GB 已有数据会全部失效。

### 决策 2：`ShapeSet` 是一等公民

```csharp
public sealed class ShapeSet : IReadOnlyCollection<ulong>
{
    public static ShapeSet Empty { get; }
    public bool Contains(ulong value);
    public ShapeSet Union(ShapeSet other);
    public ShapeSet Difference(ShapeSet other);
    public ShapeSet Normalize(ShapeConfig config);   // 等价归一化
    public ShapeSet Sort();
}
```

- 所有服务 API 签名都只出现 `ShapeSet`；
- 磁盘格式（bin）由 `ShapeSetStore` 负责，**保持与旧项目兼容**（否则 2 GB 数据作废）。

### 决策 3：数据集维度用参数，不用命令名

```
旧：grouped-search / simplified-search / grouped-sort / …
新：search --dataset grouped|simplified
    sort   --dataset grouped|simplified
```

等价于把「命令 × 数据集」的二维矩阵压成一维。

### 决策 4：实验配置外置为**注册表**

```csharp
// Core/Research/Verify/ExperimentRegistry.cs
public static class ExperimentRegistry
{
    public static IReadOnlyList<IHybridRule> StructuredRules { get; }   // 现在硬编码的那批
    public static IReadOnlyList<IHybridRuleFamily> Families { get; }
}
```

- CLI 只传 `--experiment structured-family`；
- 启用了哪些规则由注册表决定，并写进报告（现在已有 `GetRuleSnapshot()`，保留）；
- **禁止**在 CLI 里 `new` 规则；**禁止**留着注释掉的规则块。

### 决策 5：长任务基础设施统一成 `ProgressReporter`

```
现在：MemoryMonitor 只在搜索里用，其他命令没有进度、不能取消
目标：所有长任务（search / verify）统一：
      · 每 N 次输出进度 + 内存
      · Ctrl+C 取消（CancellationToken）
      · 结束时产出一致格式的 summary
```

---

## 3.5 决策 6：**两套物理引擎并存，Core 的为基准**

迁移项目里有一套**位运算压缩过的物理逻辑**（`ShapeEngine.Collapse/Operations/Support/Grouping`），
为性能牺牲了可读性，**且已知有问题**。Core 里的 `ShapePhysics` 是**校准过的**。

```
❌ 不要合成一套通用实现（Core 的要服务三端，不追求性能；迁移项目的为搜索提速，追求位运算）
✅ 两套并存：
     · ShapeEditor.Core/Physics/*         = 【基准/裁判】（可读、已校准）
     · ShapeEditor.Core/Engine/*          = 【快速实现】（位运算）
     · 迁移者的责任：把 Engine 校准到与 Physics 逐位一致
```

### 校准方式：差分测试（差分 = 同一输入，两个实现，结果必须相同）

**语料**（不用随机，用已有真实数据）：

```
· p4_l4/grouped/corners.bin          152 个
· p4_l4/grouped/halves.bin           8,148 个
· p4_l4/grouped/unswappable-shapes.bin  1,858,615 个
```

**对每个语料图形，逐一比对四个操作**：

| 操作 | Core 侧 | Engine 侧 | 必须一致 |
|---|---|---|---|
| 坍落 | `ShapePhysics.Collapse` | `ShapeEngine.CollapseValue` | 逐格 |
| 半破 | `ShapePhysics.Cut` | `ShapeEngine.CutValue` | 两侧都要 |
| 顶针 | `ShapePhysics.Pin` | `ShapeEngine.PinValue` | 逐格 |
| 堆叠 | `ShapePhysics.Stack` | `ShapeEngine.QuickStackWithEmptyValue` | 逐格 |

**同时比对三个派生量**（它们最容易在压缩实现里出错）：

```
· 粘连组划分（Grouped / Simplified 两种坍落模式都要比）
· 支撑判定（SupportResult）
· 结晶（CrystallizeValue）
```

### 已知的高风险点（校准时要专门看）

```
① 落点计算：是否"每片在本列向下找落点、不穿过固定格/已落格"
② 下落中的新侧向接触【不合并】（Core 已校准；位运算版容易写成合并）
③ 顶针：删"触顶的晶体融合组"整组，而不是只删那一格
④ 顶针：针按【删除前】的底层掩码补
⑤ 半破：跨缝的晶体融合组要先识别、整组删
⑥ 交换：拼合后【不再结算】重力
```

**处理原则**：

```
· 若 Engine 与 Core 不一致 ⇒ 改 Engine（Core 是基准）
· 若发现 Core 也有问题 ⇒ 先记录到报告里，不要自行改 Core（Core 服务三端，改动要单独评审）
```

---

## 4. 旧 → 新映射表

| 旧（Shapez2.Next） | 新（ShapeEditor） | 说明 |
|---|---|---|
| `Shapez2.Core/Bitwise/*` | `Core/Bitwise/*` | 原样搬（位运算自包含） |
| `Shapez2.Core/Engine/ShapeEngine*` | `Core/Engine/*` | 原样搬；后续可考虑与 `ShapePhysics` 合并 |
| `Shapez2.Core/Collections/*` | `Core/Collections/*` | 原样搬（ULongHashSet 等） |
| `Shapez2.Core/Encoding/ShapeCodec` | `Core/Bitwise/ShapeCodec` | 与 `ShapeBridge` 合并 |
| `Shapez2.Core/Search/UnswappableShapeSearcher` | `Core/Research/Search/UnswappableSearchService` | 去掉 `_engine` 构造依赖外的 IO 假设 |
| `Shapez2.Core/Tmam/**` | `Core/Research/Verify/**` | 规则/求解器/混合分析 |
| `Shapez2.Tools/ShapeSetIO/*` | `Core/Storage/*` | bin 格式**保持兼容** |
| `Shapez2.Tools/Compare/*` | `Core/Research/Compare/*` | |
| `Shapez2.Tools/Verify/*` | `Core/Research/Verify/*` | |
| `Shapez2.Tools/Excel/*` | `Core/Research/Reports/*` | 唯一依赖第三方（EPPlus/ClosedXML）的地方，可拆到独立包 |
| `Shapez2.App/AppCommands` | `ShapeEditor.Cli/Commands/*` | 一个命令一个类 |
| `Shapez2.App/AppPaths` | `ShapeEditor.Cli/DataLayout.cs` | 路径只在 CLI 层 |
| `Shapez2.App/Infrastructure/*` | `ShapeEditor.Cli/Infrastructure/*` | |

---

## 5. 实施阶段

### P0：地基（不动现有代码）

```
1) 搬 Bitwise + Collections + Engine + ShapeCodec（无依赖，直接拷）
2) 写 ShapeBridge + 单测：
     · ulong ↔ ShapeDocument 往返 1000 例
     · 与旧项目同一批短代码逐位一致
3) 搬 ShapeSetStore，写兼容性测试：
     · 读旧 data 目录里最小的 corners.bin（1.2 KB），逐项与旧 reader 结果一致
```

**验收**：`corners.bin`（4q4l）读出的 152 个图形，与旧项目输出**逐字节一致**。

### P1：服务层（纯内存）

```
4) ShapeSet（集合运算 + 归一化）
5) UnswappableSearchService（BFS 闭包）——不碰文件
6) Compare / Verify 服务——输入输出都是 ShapeSet
7) 单测：用旧项目已跑出的 4q4l 结果（2,002,457 个）做回归：
     重跑 4q4l 搜索，结果集合必须完全相等（不是"数量相等"，是集合相等）
```

**验收**：4q4l 重跑 ≈66 s，集合完全一致；4q5l 抽样 100 万项一致。

### P2：CLI

```
8) ShapeEditor.Cli + OptionParser（--layer/--part/--dataset/--out/--experiment）
9) 五个命令类：search / sort / compare / verify / export
10) ProgressReporter（进度 + 内存 + 取消）
```

**验收**：

```
ShapeEditor.Cli search --layer 4 --part 4 --out data/p4_l4
ShapeEditor.Cli verify --layer 4 --part 5 --dataset grouped --experiment structured
```

产出与旧项目同名同格式的文件。

### P3：清理与复用

```
11) 把 UI（Web/Wpf）接上服务层：图形列表直接来自 ShapeSet
12) 删掉 Tests 里临时的 --cards / SHAPE_DIAG_* 入口（改由 CLI 承担）
```

---

## 5.5 迁移后的运行约束（**必须遵守**）

```
✅ 可以跑：4 象限 4 层（4q4l）
❌ 不要跑：4 象限 5 层（4q5l）
```

原因：4q5l 的搜索峰值内存 **11.08 GB**（遍历 2.69e10 次、产出 2.5 亿个图形、bin 2.0 GB），
在普通开发机上会把内存打爆。4q4l 只有 118 MB / 66 秒，可以随时重跑。

**推送条件**（P0 的验收门禁）：

```
① 4q4l 结果与迁移前【完全一致】（集合逐项相等，不是数量相等）
② 耗时与内存占用与迁移前【差不多】
       基准：66 秒 / 峰值 118 MB
       允许：≤ 2 分钟 / ≤ 300 MB
③ 满足 ①② ⇒ 推送到 GitHub
```

---

## 6. 风险

| 风险 | 影响 | 对策 |
|---|---|---|
| **编码不一致** | 2 GB 数据作废、4q5l 结论推翻 | P0 的兼容性测试是**硬门禁**，不过不进 P1 |
| **两套 Engine 语义不同** | 搜索结果与 `ShapePhysics` 冲突 | P0 加"同一批短代码，两边 Cut/Pin/Stack 结果一致"测试 |
| **Excel 依赖** | 引入第三方包增加部署体积 | 拆成可选包，CLI 启动时不加载 |
| **2.5 亿集合的内存** | 迁移后仍要 11 GB | 服务层支持"流式消费"（`IEnumerable<ulong>`）+ 分片落盘，P2 再优化 |

---

## 7. 一句话

> **把 `AppCommands` 拆成「命令类（薄）→ 服务（纯内存）→ 存储/位运算（基础设施）」三层；
> 位编码与 bin 格式保持不变以保证 2 GB 数据可用；
> 用 4q4l/4q5l 的**集合完全相等**做迁移正确性的唯一硬指标。**
