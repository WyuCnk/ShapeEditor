# P2 迁移报告：ShapeEditor.Cli（2026-11-30）

> 任务书：`docs/shapez2next-migration-design.md` §2.2、决策 3/4/5、§5 的 P2（第 281–296 行）
> 前置：`docs/migration-p0-report.md`、`docs/migration-p1-report.md`
> 代码：`ShapeEditor.Cli/*` + `ShapeEditor.slnx` + `ShapeEditor.Tests/CliCommandTests.cs`
> 本文只报告事实与结论；**没有执行 git commit / push**。

---

## 0. 结论摘要

| 验收项 | 结果 |
|---|---|
| 1. CLI Release 构建 | ✅ 0 警告 0 错误 |
| 2. search 4q4l 与旧项目 6 个文件 SHA256 全同 | ✅ 6/6 相同（逐字节） |
| 3. sort 旧 `shapes-raw.bin` 重跑 | ✅ 与旧 `unswappable-shapes.bin` 逐字节相同 |
| 4. compare 自身 | ✅ OnlyA=0 OnlyB=0 Both=2,002,457 |
| 5. verify canonical 全量 | ✅ 2,002,457 条，通过 2,002,457，失败 0 |
| 6. export 前 100 条 CSV | ✅ 表头 + 100 行，UTF-8 无 BOM |
| 7. 现有测试 | ✅ **264/264**（原 259 + 新增 5，2 项既有 XFAIL） |
| 8. 4q5l 拒绝 | ✅ 退出码 1，说明“4q5l 需 11 GB 内存” |
| 不跑 4q5l | ✅ 只执行了拒绝路径，没有启动搜索 |
| 不改 Core / 不写 UI / 不执行 git | ✅ |

---

## 1. 项目结构与命令清单

```
ShapeEditor.Cli/
  ShapeEditor.Cli.csproj          net10.0 console，只引用 ShapeEditor.Core
  Program.cs                      4 行：using + return CommandRegistry.Run(args)
  CommandRegistry.cs              name → ICommand、--help、Ctrl+C、退出码
  DataLayout.cs                   路径/文件命名（设计文档 §4 的 AppPaths 映射）
  Commands/
    SearchCommand.cs
    SortCommand.cs
    CompareCommand.cs
    VerifyCommand.cs
    ExportCommand.cs
  Infrastructure/
    ICommand.cs                    ICommand / CommandContext / ExitCodes
    OptionParser.cs                --key value / --key=value / --flag / --help
    ProgressReporter.cs            进度 + 内存 + 已用时间 + 取消兜底
    CommandArguments.cs            多命令共用的参数校验（新增小工具）
```

> 相对任务书目标结构，多出 `DataLayout.cs` 与 `Infrastructure/CommandArguments.cs` 两个小文件：
> 前者是设计文档 §4 明确要求的路径层，后者避免在 5 个命令里重复同样的校验。

命令：

```
search    运行不可交换图形搜索，写出 6 个与旧项目兼容的 bin
sort      读取 raw bin，排序 + 去重后写正式 bin（不做归一化）
compare   比较两个已排序 bin，输出 OnlyA / OnlyB / Both 计数
verify    按 ExperimentRegistry 的规则流式校验 bin，输出通过 / 失败统计
export    把 bin 导出成短代码 + 层/象限/晶体属性的 CSV 或 TXT
```

`--help` 实测（总帮助）：

```
ShapeEditor.Cli：Shapez2.Next 迁移后的研究命令行

用法:
  ShapeEditor.Cli <命令> [选项]
  ShapeEditor.Cli <命令> --help
  ShapeEditor.Cli --help

命令:
  search    运行不可交换图形搜索，写出 6 个与旧项目兼容的 bin
  sort      读取 raw bin，排序 + 去重后写正式 bin（不做归一化）
  compare   比较两个已排序 bin，输出 OnlyA / OnlyB / Both 计数
  verify    按 ExperimentRegistry 的规则流式校验 bin，输出通过 / 失败统计
  export    把 bin 导出成短代码 + 层/象限/晶体属性的 CSV 或 TXT

全局选项:
  --help, -h   显示总帮助或某个命令的帮助

退出码: 0 成功；1 参数 / 校验失败（含用户取消）；2 内部异常
```

每个子命令的完整 `--help` 见 `artifacts/tmp/cli-help-all.log`。
`search --help` 会明确写出输出到 `<out>/<dataset>/`，以及“4q5l 始终拒绝”。

---

## 2. 六个命令的实际运行结果

所有命令统一先设置：

```powershell
$env:TEMP='D:\ShapezEditor\artifacts\tmp'; $env:TMP=$env:TEMP
```

旧项目数据有两份逐字节相同的副本：

- `E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l4\grouped`（原始旧项目输出）；
- `artifacts/old-baseline/data/p4_l4/grouped`（P0 时拷到仓库内的只读副本，供无 E: 环境使用）。

本次 6 个文件的 SHA256 对**两份都核对过**，结果相同；下表的“旧项目”哈希两边一致。

### 2.1 search（4q4l / grouped）

```powershell
dotnet ShapeEditor.Cli\bin\Release\net10.0\ShapeEditor.Cli.dll `
  search --layer 4 --part 4 --dataset grouped --out artifacts\tmp\cli-p4_l4
```

```
配置：4q4l / grouped
遍历：349,728,289
corners：152
halves：8,148
shapes：2,002,457
搜索耗时：00:02:51.4791919
峰值内存：131.83 MB（工作集 149.45 MB，托管 102.75 MB）
输出目录：artifacts\tmp\cli-p4_l4\grouped
退出码：0
```

6 个文件与旧项目的 SHA256：

| 文件 | 字节 | SHA256 | 相同 |
|---|---:|---|---|
| corners-raw.bin | 1,216 | 7CE489406C07AAE5C46A57419C1C07B9516CFB42FB811C72642AD7DF8B414A4B | ✅ |
| halves-raw.bin | 65,184 | 18FE80608A4FDB3E3509DFF734F9DA856C919AE4EF1C4048F4E548B69E3A1F32 | ✅ |
| shapes-raw.bin | 16,019,656 | FB6AB84CE51FD4145ABB407606B0BD8A2BF49937CF0A3141B82C349CA67DD73E | ✅ |
| corners.bin | 1,252 | 6BA4504EEF66B72E2D86508A9B6A176B656F3D2946E56CC85D689122E9ED0B0A | ✅ |
| halves.bin | 65,220 | 94E9E0C8C6BCD56024F56198BA66F82F547197272224EE4E89F4C13722DBEDA3 | ✅ |
| unswappable-shapes.bin | 16,019,692 | F312B47178F673D984106BF845B6398AD179B42A7297D35B0046021DD28A8CA6 | ✅ |

这是**逐字节相同**，不是“数量相等”：raw 文件的哈希枚举顺序、sorted 文件的插入顺序、
header 的 flags 全部一致。

### 2.2 sort

```powershell
dotnet ShapeEditor.Cli\bin\Release\net10.0\ShapeEditor.Cli.dll `
  sort --raw artifacts\old-baseline\data\p4_l4\grouped\shapes-raw.bin `
       --out artifacts\tmp\cli-sort-final\unswappable-shapes.bin --layer 4 --part 4
```

```
读取 2,002,457 条；去重后 2,002,457 条；排序后 2,002,457 条。
flags：Sorted, Unique, OnlyCrystal, EquivalentNormalized
文件大小：16,019,692 字节
峰值内存：82.45 MB
耗时：约 0.8 s
退出码：0

SHA256 = F312B47178F673D984106BF845B6398AD179B42A7297D35B0046021DD28A8CA6
与旧 unswappable-shapes.bin：相同
```

语义：`RawShapeSetReader → ShapeSet → Sort()`，只排序 + 去重，**不做归一化**。
flags 是旧项目 `grouped-sort` 的元信息约定，不参与过滤；没有它 header 就会不同、无法逐字节相同。

### 2.3 compare

自身比较（任务书验收）：

```powershell
dotnet ShapeEditor.Cli\bin\Release\net10.0\ShapeEditor.Cli.dll `
  compare --a artifacts\old-baseline\data\p4_l4\grouped\unswappable-shapes.bin `
          --b artifacts\old-baseline\data\p4_l4\grouped\unswappable-shapes.bin
```

```
A：...unswappable-shapes.bin（2,002,457 条）
B：...unswappable-shapes.bin（2,002,457 条）
OnlyA = 0
OnlyB = 0
Both  = 2,002,457
结论：两个集合完全相等
退出码：0
```

补充：

- CLI 搜索输出与旧文件比较：`OnlyA=0, OnlyB=0, Both=2,002,457`；
- 差集模式实测（`corners.bin` vs `halves.bin`）：`OnlyA=49, OnlyB=8,045, Both=103`，
  差集文本写入 `artifacts/tmp/cli-compare-diff.txt`（UTF-8 无 BOM）；
- 未排序检测：对没有 `Sorted` 标记的 bin 返回退出码 1，提示“请先用 sort 生成正式 bin”；
  数据真正乱序时 `MergeJoin` 抛 `InvalidOperationException`，同样翻译成该提示。

主比较使用 `ShapeSetComparer.MergeJoin`（O(1) 内存）；只有显式 `--out` 需要差集内容时，
才用集合版 `Compare` 物化差集，计数仍以 MergeJoin 为准，并断言两者计数一致。

### 2.4 verify

全量 canonical：

```powershell
dotnet ShapeEditor.Cli\bin\Release\net10.0\ShapeEditor.Cli.dll `
  verify --file artifacts\old-baseline\data\p4_l4\grouped\unswappable-shapes.bin `
         --experiment canonical
```

```
总数：2,002,457（文件头）；本次处理上限：2,002,457
已处理：2,002,457
通过：2,002,457
失败：0
耗时：00:00:02.6006757
峰值内存：19.01 MB（工作集 36.27 MB，托管 6.62 MB）
规则：Experiment=canonical；Rule[in-range]；Rule[equivalent-normalized]
失败样本：无
退出码：0
```

对 CLI 自己 search 出来的 `unswappable-shapes.bin` 再跑一次全量：同样 2,002,457 / 0 失败。

取消路径（与 Ctrl+C 共用同一个 `CancellationToken`）：

```powershell
dotnet ShapeEditor.Cli\bin\Release\net10.0\ShapeEditor.Cli.dll `
  verify --file ...\unswappable-shapes.bin --experiment canonical `
         --cancel --cancel-after 100000 --progress 100000
# verify 已取消：已处理 100,000 条（最后进度）；未完成全部校验。
# 退出码：1
```

`--limit 1000` 实测：处理 1,000 条、通过 1,000、失败 0、退出码 0。

数据路径严格按要求：`ShapeSetStore.OpenBatches` 流式读 →
`VerifyService` 内部 `ShapeBridge.ToDocument` → `ExperimentRegistry.CreateDocumentCheck` 的规则。
CLI 没有 `new` 任何规则；规则快照/描述全部来自 `ExperimentDefinition`。

### 2.5 export

```powershell
dotnet ShapeEditor.Cli\bin\Release\net10.0\ShapeEditor.Cli.dll `
  export --input artifacts\old-baseline\data\p4_l4\grouped\unswappable-shapes.bin `
         --out artifacts\tmp\cli-export-100-final.csv --limit 100 --format csv
```

```
导出：100 条
文件大小：7,048 字节（表头 + 100 行）
```

CSV 前 3 行：

```text
index,hex,shortCode,nonEmptyLayers,topLayer,quadrants,filledCells,shapeCells,pinCells,crystalCells,hasCrystal
0,0000000000002A01,P-------:CuCuCu--,2,2,1|3|0|0,4,3,1,0,false
1,0000000000002A02,Cu------:CuCuCu--,2,2,1|3|0|0,4,4,0,0,false
```

`--format txt` 也实测通过（5 条样例，见 `artifacts/tmp/cli-export-5.txt`）。
没有引入任何第三方包；UTF-8 无 BOM。

### 2.6 4q5l 拒绝

```powershell
dotnet ShapeEditor.Cli\bin\Release\net10.0\ShapeEditor.Cli.dll `
  search --layer 4 --part 5 --dataset grouped --out artifacts\tmp\cli-should-not-exist
```

```
参数错误：4q5l 需 11 GB 内存，禁止执行；本 CLI 只允许 4q4l（--layer 4 --part 4）。
退出码：1
输出目录未创建：True
```

逻辑：

```csharp
if (layer == 4 && part == 5)
    throw new CommandLineException("4q5l 需 11 GB 内存，禁止执行；...");

if ((layer != 4 || part != 4) && !options.Has("allow-huge"))
    throw new CommandLineException("只允许 4q4l；当前 ... 需要 --allow-huge（4q5l 永远不会被放行）");
```

即：

- `4q5l` **始终**拒绝，即使给了 `--allow-huge`；
- 其他非 `4q4l` 配置必须显式 `--allow-huge`，避免手误；
- 拒绝发生在任何搜索/建目录之前，不会留下半成品。

---

## 3. 基础设施

### 3.1 OptionParser

- 支持 `--key value`、`--key=value`、`--flag`、`--help/-h`；
- 每个命令声明自己的 `OptionDefinition[]`，未知参数/缺值/重复/位置参数一律报错；
- 报错时打印该命令的完整用法，退出码 1。

### 3.2 ProgressReporter

- 每 N 条打印：「已处理/总数、速率、峰值内存（私有/工作集/托管）、已用时间」；
- 后台线程每 200 ms 采样峰值内存，短命令与长命令共用；
- N 通过 `--progress` 覆盖；
- 取消不在这里处理：命令把 `CancellationToken` 传给 Core，`ProgressReporter`
  记录“最后进度”，取消时打印已处理数量；
- `CommandRegistry` 第一次 Ctrl+C 只取消令牌，第二次才强制终止；
- `--cancel/--cancel-after` 是让取消路径可自动验证的诊断开关，与 Ctrl+C 共用同一条路径。

### 3.3 退出码

| 码 | 含义 |
|---:|---|
| 0 | 成功（`--help` 也是 0） |
| 1 | 参数错误 / 校验失败（含 verify 发现失败、用户取消） |
| 2 | 内部异常（未预期 IO / 逻辑错误，打印堆栈） |

---

## 4. 构建与测试

```powershell
$env:TEMP='D:\ShapezEditor\artifacts\tmp'; $env:TMP=$env:TEMP

dotnet build ShapeEditor.Cli\ShapeEditor.Cli.csproj -c Release -m:1 -nodeReuse:false
# 已成功生成；0 警告 0 错误

dotnet build ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release -m:1 -nodeReuse:false
# 已成功生成；0 警告 0 错误

dotnet ShapeEditor.Tests\bin\Release\net10.0-windows\ShapeEditor.Tests.dll
# 264/264 通过（其中 2 项是规格标注的 XFAIL），用时 99,059 ms
```

新增 5 项命令级测试（`ShapeEditor.Tests/CliCommandTests.cs`）：

```
CLI:4q5l 被拒绝
CLI:未知参数打印用法
CLI:sort 排序去重
CLI:compare 自身比较
CLI:export CSV 可读
```

原 259 项未删改，总数 259 → 264（只增不减）。

---

## 5. 与设计文档 / 任务书的偏差

1. **多两个小文件**：`DataLayout.cs`（设计文档 §4 的 AppPaths 映射）与
   `Infrastructure/CommandArguments.cs`（共用参数校验）。不影响分层与语义。
2. **compare 的 `--out` 差集**：`MergeJoin` 只返回计数，无法给出差集值；
   CLI 只在需要差集时物化两个 `ShapeSet` 再用集合版 `Compare`，并断言计数与 MergeJoin 一致。
   只关心计数时仍是 O(1) 内存。没有为此改 Core。
3. **verify 使用文档黑箱入口**：按任务书“ShapeBridge.ToDocument 转 ShapeDocument”的要求，
   走 `VerifyService.Run(IEnumerable<ulong[]>, config, Func<ShapeDocument,bool>)` +
   `ExperimentRegistry.CreateDocumentCheck`。该入口不提供“每条规则失败数”，
   所以输出是整体通过/失败 + 规则快照 + 失败短代码样本；对 canonical 全量结果无影响。
4. **search 峰值内存 131.83 MB**（P1 探针 117.15 MB）：CLI 在保留搜索结果的同时写 6 个文件，
   且 sorted 落盘前有一次 `ShapeSet.Sort()` 的数组复制。仍远低于 300 MB 门禁。
   搜索耗时 2:51.5（P1 同机 3:29.4），遍历数/四个集合数量完全一致，算法未改。
5. **search 的 `--out` 是根目录**：实际写入 `<out>/<dataset>/`，与旧项目
   `data/p4_l4/grouped` 布局一致；验收输出因此是
   `artifacts/tmp/cli-p4_l4/grouped/`。
6. **sort 额外提供 `--flags`**：默认按输出文件名推断旧项目 flags；
   提供覆盖能力，不改变默认行为（验收未使用）。
7. **额外诊断选项**：`--progress`、`--samples`、`--cancel/--cancel-after`。
   都有默认值，不影响任务书给出的命令形式。
8. **没有修改 Core**：搜索、集合、比较、校验、存储全部只调用 P1 API；
   没有新增/修改 Core 方法。没有写 UI，没有执行 git。

---

## 6. 复现 / 产物

```powershell
cd D:\ShapezEditor
$env:TEMP='D:\ShapezEditor\artifacts\tmp'; $env:TMP=$env:TEMP

dotnet build ShapeEditor.Cli\ShapeEditor.Cli.csproj -c Release -m:1 -nodeReuse:false
$cli='ShapeEditor.Cli\bin\Release\net10.0\ShapeEditor.Cli.dll'
$old='artifacts\old-baseline\data\p4_l4\grouped'

dotnet $cli search --layer 4 --part 4 --dataset grouped --out artifacts\tmp\cli-p4_l4
dotnet $cli sort --raw "$old\shapes-raw.bin" --out artifacts\tmp\cli-sort-final\unswappable-shapes.bin --layer 4 --part 4
dotnet $cli compare --a "$old\unswappable-shapes.bin" --b "$old\unswappable-shapes.bin"
dotnet $cli verify --file "$old\unswappable-shapes.bin" --experiment canonical
dotnet $cli export --input "$old\unswappable-shapes.bin" --out artifacts\tmp\cli-export-100-final.csv --limit 100
dotnet $cli search --layer 4 --part 5 --out artifacts\tmp\cli-should-not-exist
```

产物（`artifacts/tmp/`）：

```
cli-p4_l4/grouped/               最终 4q4l 的 6 个 bin（与旧项目 SHA256 全同）
cli-sort-final/                  sort 输出（与旧 unswappable-shapes.bin 相同）
cli-export-100-final.csv         前 100 条 CSV
cli-export-5.txt                 TXT 格式样例
cli-compare-diff.txt             compare 差集文本
cli-search-final2.log            最终 search 完整日志
cli-help-all.log                 5 个命令的 --help
cli-full-tests-final.log         264/264
```
