# ShapeEditor.Tools：Excel 竖式图导出（迁移报告）

日期：2026-12-01
范围：新增 `ShapeEditor.Tools` 项目（第三方包唯一落点）、移植旧项目 `Shapez2.Tools/Excel/*`、
CLI 接入（`export --format xlsx`、`verify --xlsx`）。
不改 Core 求解 / 物理逻辑，不写 UI，未执行任何 git 命令。

---

## 1. 结论

- 新增 `ShapeEditor.Tools`（`net10.0`，引用 Core + EPPlus 8.6.0），把旧项目
  「用 Excel 单元格矩阵画竖式图」的做法原样搬过来，输入改为 `ShapeDocument` / `ulong + ShapeConfig`（经 `ShapeBridge`）。
- 新增 `FailureReportExcelWriter`：一个 xlsx 里同时产出「失败清单」（机器可读）和「竖式图」（人工扫读）。
- CLI 接入两条命令：`export --format xlsx`（失败清单 CSV 或 bin → xlsx）、`verify --xlsx`（校验失败直接落 xlsx）。
- EPPlus 只出现在 `ShapeEditor.Tools.csproj` 的一个 `PackageReference` 上；Core / Cli / Tests 均无 PackageReference。
- 实测：24 条失败样例 + 1005 条跨 sheet 样例 + bin 样例 + `verify --xlsx` 全部通过；xlsx 用 openpyxl 逐项校验通过。
- 构建：Tools / Cli / Tests 三个项目 Release 构建全部成功，0 警告 0 错误。
- 测试：原有 264 项全部保留，新增 3 项 Tools 测试；本轮实跑 Tools 的 3 项 3/3 通过。
  全量套件因另一个并发任务正在改 Core/Tests，按负责人要求由其在合并后统一复跑（见 §6）。

---

## 2. 项目结构

```
ShapeEditor.Tools/
  ShapeEditor.Tools.csproj              PackageReference: EPPlus 8.6.0（全仓库唯一）
  Excel/
    CellInfo.cs                         移植（namespace 改动，逻辑不变）
    ExcelHelper.cs                      移植（WriteExcel / WriteMatrices / WriteMatrixToWorksheet，
                                        另加 WriteMatricesToPackage + 可选标题行 + EnsureLicense + SavePackage）
    ShapeExcelConverter.cs              移植（输入改为 ShapeDocument 或 ulong + ShapeConfig）
    ShapeExcelExporter.cs               移植（bin 读取改用 Core 的 ShapeSetStore）
    FailureReportExcelWriter.cs         新：失败清单 + 竖式图
    FailureRecord.cs                    新：失败清单一行（index/hex/shortCode/cells/stage/reason/expected/actual）
    FailureListCsv.cs                   新：失败清单 CSV → FailureRecord（hex 优先、shortCode 兜底）
```

### 2.1 与旧项目的移植对照

| 旧项目（只读参考） | 新项目 | 改动 |
|---|---|---|
| `Shapez2.Tools/Excel/CellInfo.cs` | `ShapeEditor.Tools/Excel/CellInfo.cs` | 仅 namespace |
| `Shapez2.Tools/Excel/ExcelHelper.cs` | `ShapeEditor.Tools/Excel/ExcelHelper.cs` | namespace；EPPlus 许可留在静态构造；新增「写进已有 package」「可选标题行」两个能力，平铺常量与间距原样保留 |
| `Shapez2.Tools/Excel/ShapeExcelConverter.cs` | `ShapeEditor.Tools/Excel/ShapeExcelConverter.cs` | 输入从 `Shape` 改为 `ShapeDocument` / `ulong + ShapeConfig`，走 `ShapeBridge.ToDocument`；展示规则（空白 / 顶 / 图 / 晶 + 浅红、顶层在上）逐条保留 |
| `Shapez2.Tools/Excel/ShapeExcelExporter.cs` | `ShapeEditor.Tools/Excel/ShapeExcelExporter.cs` | bin 读取从旧 `ShapeSetBinReader` 改为 Core 的 `ShapeSetStore.OpenBatches`；保留 values / documents 两个入口 |
| `Shapez2.Tools/Excel/TmamReportExcelWriter.cs` | `ShapeEditor.Tools/Excel/FailureReportExcelWriter.cs` | 只沿用「报告 + 竖式图」的结构思路；列与 sheet 按本次任务定义（旧项目是 TMAM 专有内容） |
| `Shapez2.Tools/Excel/MaskExcelConverter.cs` | 未移植 | Core 没有 TMAM mask 这一层概念，且本任务只要求失败图形 |
| `Shapez2.Tools/ShapeSetIO/*` | 未移植 | Core 的 `Storage/*` 已经有一等公民实现，不重复造 |

### 2.2 平铺布局（沿用旧项目常量）

`ExcelHelper` 里保持旧项目的常量，xlsx 的排布与旧项目一致：

| 常量 | 值 | 含义 |
|---|---|---|
| `MaxMatrixCols` | 10 | 每行最多 10 个竖式图 |
| `MaxMatrixRows` | 100 | 每个 sheet 最多 100 行竖式图（= 1000 个） |
| `RowSpacing` / `ColSpacing` | 1 / 1 | 图形之间空 1 行 / 1 列 |
| `DefaultCellWidth` / `DefaultCellHeight` | 3.0 / 18.0 | 单元格宽 / 高 |

失败报告在旧布局上只加了一样东西：**每个矩阵上方多 1 行标题**（`#序号 短代码`），
所以一个图形的纵向步长 = 1（标题）+ 4（层，4q4l 时）+ 1（空行）= 6 行；横向步长 = 4 + 1 = 5 列。

---

## 3. xlsx 结构

### 3.1 Sheet「失败清单」

- 第 1 行是列头，顺序固定：
  `index,hex,shortCode,cells,stage,reason,expected,actual`
- 第 2 行起一行一个失败；`index` 从 1 开始。
- 列宽：8 / 18 / 44 / 8 / 16 / 44 / 14 / 16；列头加粗。
- 字段含义：
  - `hex`：ulong 位编码，固定 16 位大写十六进制（与 `export --format csv` 的 hex 列一致）；
  - `shortCode`：旧项目短代码（`结构字符 + 颜色字符`，层之间用 `:`）；
  - `cells`：非空格子数（针 + 图 + 晶）；
  - `stage`：失败阶段（verify 里是实验名，CSV 里是原样字段）；
  - `reason`：失败原因；
  - `expected` / `actual`：期望 / 实际（没有内容时留空）。

### 3.2 Sheet「竖式图」

- `ExcelHelper.WriteMatricesToPackage` 负责平铺：10 个/行、100 行/sheet、超过 1000 个自动新建
  `竖式图2`、`竖式图3`……
- 每个图形：上方一行标题 `#<index> <shortCode>`，下面 4 行 × 4 列（4q4l）矩阵。
- 单元格文字：`顶`（Pin）/ `图`（Shape）/ `晶`（Crystal，浅红背景 RGB **255,180,180**）/ 空白（Empty）。
- 方向：**顶层在上**、底层在下（`ShapeExcelConverter` 对 row 做翻转，与旧项目一致）。
- 单元格边框为细线，宽 3 / 高 18（旧项目常量）。

坐标示例（4q4l，第一个图形）：

```
row 1        : #1 <shortCode>        ← 标题
row 2..5     : 4 层 × 4 象限竖式图
row 6        : 空行
row 7        : #11 <shortCode>       ← 第 2 行图形的标题
...
列：1..4 一个图形，列 6..9 下一个，列 11..14 …（列 5 / 10 / 15 … 是空列）
```

### 3.3 纯 bin 导出（`--format xlsx` 且输入是 bin）

只有一个 sheet（名字沿用旧项目：`1`、`2`……），每个矩阵不带标题，其余平铺规则相同。
需要标题时用失败清单路径（见 §4）。

---

## 4. CLI 接入

### 4.1 `export --format xlsx`（采用任务书的第一个方案）

任务书给了两个可选项，这里实现的是**第一个**：`export` 增加 `--format xlsx`，
按 `--input` 的扩展名分流，而不是再加一个 `--failures` 选项。理由：

- 导出的本质就是「读一个输入 → 写一个输出」，一个 `export` 命令不用记两套参数；
- 失败清单 CSV 是这条链路的中间产物，用 `.csv` 后缀区分最直观；
- 纯 bin 导出和失败清单导出共用同一个 `--out` / `--limit`，命令面更小。

分流规则：

| 输入 | 输出 | 走的代码 |
|---|---|---|
| `*.csv`（失败清单 / 任意带 hex 或 shortCode 的图形 CSV） | 「失败清单」+「竖式图」两个 sheet | `FailureListCsv` → `FailureReportExcelWriter` |
| 其它（正式 ShapeSet bin） | 全部图形平铺成竖式图 | `ShapeExcelExporter` |

失败清单 CSV 本身不带尺寸，所以 `--layer` / `--part` 是必填；bin 的尺寸取文件头，
如果同时给了 `--layer/--part` 只做一致性校验（与 `verify` 的行为一致）。

示例：

```powershell
# 失败清单 CSV → 两个 sheet 的 xlsx
ShapeEditor.Cli export --input failures.csv --out failures.xlsx --format xlsx --layer 4 --part 4

# 正式 bin → 全部图形竖式图
ShapeEditor.Cli export --input data/p4_l4/grouped/unswappable-shapes.bin --out shapes.xlsx --format xlsx
```

失败清单 CSV 的表头可以是：

- `index,hex,shortCode,cells,stage,reason,expected,actual`（本报告的格式）；
- 本命令自己导出的 `export --format csv`（`index,hex,shortCode,nonEmptyLayers,...`）；
- 只含 `hex` 或 `shortCode` 的简化 CSV（缺列按默认值补：`cells` 现算、`index` 用行号）。

`hex` 优先；`hex` 缺失或非法时才用 `shortCode` 解析（颜色会被忽略，因为 ulong 不存颜色）。

### 4.2 `verify --xlsx <path>`

```powershell
ShapeEditor.Cli verify --file data/p4_l4/grouped/unswappable-shapes.bin `
  --experiment canonical --xlsx failures.xlsx
```

- 全量校验（不是 stop-on-first-failure）结束后，把 `VerifyReport.FailedShapes` 写成 xlsx；
- `stage` = 实验名（例如 `canonical`），`reason` = `未通过实验「canonical」的规则`，
  `expected` = `通过`，`actual` = `失败`；
- `VerifyService` 的黑箱入口最多保留 1024 个失败样本；失败数超过时，xlsx 只含样本，
  命令会额外打印「失败 N 条，xlsx 只包含保留的 M 个样本」的提示（真实失败数仍看 `失败：N`）；
- 0 个失败时也会生成工作簿（「失败清单」只有列头、「竖式图」空 sheet），方便留档。

---

## 5. 实测结果

环境：Windows，`dotnet 10.0.401`，TEMP/TMP 指向 `D:\ShapezEditor\artifacts\tmp`。

> **产物位置**：本轮 xlsx / CSV / 脚本 / 日志**已归档到 `E:\ShapeEditor-artifacts\tools\`**
> （由主会话执行搬移；生成时受沙箱写权限限制先落在 `D:\ShapezEditor\artifacts\tmp\xlsx-check\`，
> 随后原样搬走，字节数一致）。本报告以下路径均按归档后的 E 盘位置书写，合计约 **0.3 MB**。
>
> 目录内容：`failures.xlsx`（24 条样例）、`failures-1005.xlsx`（跨 sheet 样例）、
> `bulk-shapes.xlsx`（bin → 竖式图）、`verify-failures.xlsx`（verify --xlsx）、
> `failures.csv` / `failures-1005.csv`、`make_failure_sample.py` / `make_bulk.py` /
> `validate_xlsx.py`、`validate.log` / `verify-run.log`、`bulk.bin` / `bulk-raw.bin` / `bulk2.xlsx`。
>
> 三个脚本是「绝对路径输入/输出」的小工具，直接在 E 盘运行即可；改输出目录只需改各自顶部的
> `OUT` / `out_dir` 常量（不依赖仓库）。
> NuGet 的 `artifacts/nuget-feed`（19.8 MB，本地离线源）与 `artifacts/nuget-packages`
> （89.8 MB，包缓存）按要求留在 D 盘，合计约 110 MB。

### 5.1 24 条失败样例（覆盖空 / 针 / 晶 / 图）

生成脚本 `E:\ShapeEditor-artifacts\tools\make_failure_sample.py`：4q4l，24 行，
第 1 行是全空图形，第 2/3/4 行分别是单针 / 单晶 / 单图，其余是混合与生成样例。

> 下面命令行/输出按**归档后的 E 盘路径**重述：生成时输出写在 D 盘临时目录
> （沙箱只允许写仓库盘），随后连同脚本、日志一起原样搬到 E 盘，文件字节数一致
> （`failures.xlsx` 8,331 B、`failures-1005.xlsx` 93,344 B、`verify-failures.xlsx` 6,272 B）。

```
ShapeEditor.Cli export --input E:\ShapeEditor-artifacts\tools\failures.csv ^
  --out E:\ShapeEditor-artifacts\tools\failures.xlsx --format xlsx --layer 4 --part 4

export 完成（xlsx / 失败清单）：
  输入：E:\ShapeEditor-artifacts\tools\failures.csv
  输出：E:\ShapeEditor-artifacts\tools\failures.xlsx（xlsx）
  尺寸：4x4（16 格）
  失败：24 条
  sheet：失败清单（24 行）、竖式图（1 个）
  文件大小：8,331 字节
```

### 5.2 openpyxl 打开校验（`E:\ShapeEditor-artifacts\tools\validate_xlsx.py`，退出码 0）

```
[1] 打开工作簿：E:\ShapeEditor-artifacts\tools\failures.xlsx
    sheet 列表 = ['失败清单', '竖式图']
[2] 失败清单
    列头 = ['index', 'hex', 'shortCode', 'cells', 'stage', 'reason', 'expected', 'actual']
    数据行数 = 24（期望 24）
    第 1 行 = (1, '0000000000000000', '--------:--------:--------:--------', 0, '空-fail', '空图形：全空', '通过', '失败')
[3] 竖式图
    标题数量 = 24（期望 24）
    顶 = 41，图 = 108，晶 = 62
    带背景色的格子 = 62，背景 RGB = FFFFB4B4
    #2 单针位置 = row 5, col 6（标题在 row 1, col 6）
    标题行分布 = [(1, [1, 6, 11, ... 46]), (7, [1, 6, ...]), (13, [1, 6, 11, 16])]
结论：全部校验通过
```

逐项结论：

| 校验点 | 结果 |
|---|---|
| 「失败清单」行数 = 失败数 | 24 / 24 |
| 列头 = `index,hex,shortCode,cells,stage,reason,expected,actual` | 完全一致 |
| 短代码四类格子 | `顶` 41 个、`图` 108 个、`晶` 62 个，均能读到 |
| 晶体背景色 | 62 个「晶」全部 `FFFFB4B4`（RGB 255,180,180），且只有「晶」有背景色 |
| 竖式图数量 = 失败数 | 标题 `#1..#24` 共 24 个 |
| 方向（顶层在上） | 单针图形 `#2` 的「顶」落在矩阵最后一行（row 5，标题在 row 1） |
| 平铺间距 | 第 1 行标题列 = 1, 6, 11 …（4 格 + 1 空列）；标题行 = 1, 7, 13（标题 + 4 层 + 1 空行） |

### 5.3 超过 1000 个：自动新建 sheet

`E:\ShapeEditor-artifacts\tools\failures-1005.csv`（1005 行）→
`E:\ShapeEditor-artifacts\tools\failures-1005.xlsx`：

```
sheet：失败清单（1,005 行）、竖式图（2 个）
```

openpyxl 复核：`竖式图` 1000 个标题、`竖式图2` 5 个标题，合计 1005；失败清单 1005 行。
sheet 名依次为 `失败清单`、`竖式图`、`竖式图2`。

### 5.4 bin → xlsx

```
ShapeEditor.Cli export --input E:\ShapeEditor-artifacts\tools\bulk.bin ^
  --out E:\ShapeEditor-artifacts\tools\bulk-shapes.xlsx --format xlsx

导出：9 个图形
sheet：1 个（10 个/行 × 100 行 = 1,000 个/sheet）
文件大小：5,114 字节
```

openpyxl 读到 1 个 sheet（名字 `1`，与旧项目一致）。

### 5.5 verify --xlsx

```
ShapeEditor.Cli verify --file E:\ShapeEditor-artifacts\tools\bulk.bin ^
  --experiment canonical --xlsx E:\ShapeEditor-artifacts\tools\verify-failures.xlsx

  失败：7 条
  失败 xlsx：E:\ShapeEditor-artifacts\tools\verify-failures.xlsx（7 行清单 + 7 个竖式图）
```

openpyxl 复核：失败清单 7 行、竖式图 7 个标题；首行
`[1, '0000000038899AAC', '--crCuCu:...', 12, 'canonical', '未通过实验「canonical」的规则', '通过', '失败']`。
（`verify` 因为确有失败而按约定返回退出码 1。）

---

## 6. 构建与测试

```
$env:TEMP='D:\ShapezEditor\artifacts\tmp'; $env:TMP=$env:TEMP
```

| 命令 | 结果 |
|---|---|
| `dotnet build ShapeEditor.Tools\ShapeEditor.Tools.csproj -c Release -m:1` | 成功，0 警告 0 错误 |
| `dotnet build ShapeEditor.Cli\ShapeEditor.Cli.csproj -c Release -m:1` | 成功，0 警告 0 错误 |
| `dotnet build ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release -m:1` | 成功，0 警告 0 错误 |

（构建时加了 `-nodeReuse:false` 规避命名管道报错，任务书的原命令在不加该参数时同样成功。）

测试：原有 264 项全部保留，新增 3 项 Tools 测试（`ShapeEditor.Tests/ToolsTests.cs`）：

- `Tools:竖式图单元格规则`：空 / 针 / 晶 / 图 的文字、晶体浅红、顶层在上；
- `Tools:失败清单 CSV 读取`：hex 优先、shortCode 兜底、缺列补默认值；
- `Tools:失败清单 xlsx 结构`：生成的 zip 里 `workbook.xml` 同时含「失败清单」「竖式图」，并能读到「顶 / 晶 / 图」和标题。

本轮实跑（只跑 Tools 自己的 3 项）：

```
$env:SHAPE_TEST_FILTER='Tools:'
dotnet run --project ShapeEditor.Tests -c Release --no-build

  PASS  Tools:竖式图单元格规则
  PASS  Tools:失败清单 CSV 读取
  PASS  Tools:失败清单 xlsx 结构

3/3 通过，用时 1246 ms
```

**关于全量套件**：本轮有另一个任务在并发修改
`ShapeEditor.Core/Analysis/Tmam/Solver4*`、`Production/Replay.cs`、`Recipe.cs` 与
`Tests/Solver4*`（负责人已知）。全量跑会在中途被打断，且「角工序:构造 G 规格例子」的
`单角耗时 < 50 ms` 断言受 JIT 首次调用 + 并发负载影响（我用一个**只引用 Core、不引用 Tools**
的独立 probe 复现：首次 56–71 ms、后续 0 ms），与本次 Tools 改动无关。
按负责人要求，全量 264+3 项由其在并发任务结束后统一复跑；本报告只对 Tools 的 3 项负责。


---

## 7. EPPlus 许可

- EPPlus 5 起是双许可：**Polyform Noncommercial**（非商业免费）/ 商业许可。
- 与旧项目 `Shapez2.Tools` 完全一致，在 `ExcelHelper` 的静态构造函数里声明：

```csharp
static ExcelHelper()
{
    ExcelPackage.License.SetNonCommercialPersonal("WyuCnk");
}
```

- `FailureReportExcelWriter` 直接 `new ExcelPackage()`，会在写之前先调用
  `ExcelHelper.EnsureLicense()` 触发静态构造，保证许可只设置一处。
- **商用需要**向 EPPlus 购买商业许可，或换用其它库；本项目按非商业个人使用。

---

## 8. 「EPPlus 只放在 Tools」的证明

全仓库 `*.csproj` 里，EPPlus 只出现一次 `PackageReference`（Web / Maui 里另有两个与本次无关的
原有 `PackageReference`，分别是最前端的 WASM 包和 MAUI / SkiaSharp）：

```
$ grep -rn "PackageReference" --include=*.csproj .
ShapeEditor.Tools\ShapeEditor.Tools.csproj:19: <PackageReference Include="EPPlus" Version="8.6.0" />
ShapeEditor.Cli\ShapeEditor.Cli.csproj:18:      （注释：这里不出现任何 PackageReference）
ShapeEditor.Tests\ShapeEditor.Tests.csproj:27:  （注释：测试项目本身不出现任何 PackageReference）
ShapeEditor.Web\ShapeEditor.Web.csproj:12-13:   Microsoft.AspNetCore.Components.WebAssembly*（原有，与 Tools 无关）
ShapeEditor.Maui\ShapeEditor.Maui.csproj:87-89: Microsoft.Maui.Controls / Logging.Debug / SkiaSharp（原有，与 Tools 无关）
```

`using OfficeOpenXml` 与许可调用也只出现在 Tools 里：

```
ShapeEditor.Tools\Excel\ExcelHelper.cs:1:               using OfficeOpenXml;
ShapeEditor.Tools\Excel\ExcelHelper.cs:2:               using OfficeOpenXml.Style;
ShapeEditor.Tools\Excel\FailureReportExcelWriter.cs:1:   using OfficeOpenXml;
ShapeEditor.Tools\Excel\ExcelHelper.cs:52:              ExcelPackage.License.SetNonCommercialPersonal("WyuCnk");
```

依赖关系：`Cli → Tools → EPPlus`、`Tests → Tools → EPPlus`，
Core 对 EPPlus 没有任何直接或间接引用（Core 不引用 Tools）。
`ShapeEditor.Cli.csproj` / `ShapeEditor.Tests.csproj` 里只有 `ProjectReference`。

---

## 9. 环境适配（本机特有，与代码无关）

这台机器有两个限制，会影响 `dotnet restore`，这里如实记录：

1. **schannel 无法完成 TLS 握手**（`SEC_E_NO_CREDENTIALS`），`dotnet` / `curl` 访问不了 nuget.org；
   Python（OpenSSL）可以。
2. 用户级 NuGet 全局缓存（`C:\Users\yx\.nuget\packages`）在当前受限写环境下**不可写**。

处理方式（只影响本机还原，不改变包引用语义）：

- 用 Python 从 nuget.org 下载 EPPlus 8.6.0 + 13 个依赖的 `.nupkg` 到 `artifacts/nuget-feed/`
  （`artifacts/` 已在 `.gitignore` 里，这些二进制不进仓库）；
- 仓库根 `NuGet.config` 增加本地源 `local-artifacts`（nuget.org 仍保留），
  该文件已加入 `.gitignore`，**不进仓库**；
- `Directory.Build.props` 里的包缓存覆盖带 `Exists('artifacts/nuget-feed')` 条件：
  只有本机这种「离线源存在」的环境才把 `RestorePackagesPath` 指到 `artifacts/nuget-packages`
  并关掉漏洞数据查询；联网机器没有该目录时条件不成立，完全走默认全局缓存，行为与以前一致。

```xml
<PropertyGroup Condition="Exists('$(MSBuildThisFileDirectory)artifacts/nuget-feed')">
  <RestorePackagesPath>$(MSBuildThisFileDirectory)artifacts/nuget-packages</RestorePackagesPath>
  <NuGetAudit>false</NuGetAudit>
</PropertyGroup>
```

**别人克隆仓库后**：`ShapeEditor.Tools.csproj` 里就是普通的
`<PackageReference Include="EPPlus" Version="8.6.0" />`，联网环境直接
`dotnet build ShapeEditor.Tools\ShapeEditor.Tools.csproj` 会从 nuget.org 正常还原，
不需要 `artifacts/nuget-feed`、也不需要 `NuGet.config`。
本机的这些适配（本地离线源、`RestorePackagesPath` 覆盖、`NuGetAudit=false`）都只在
`artifacts/nuget-feed` 存在的条件下生效，**联网机器完全不受影响**。

另外按任务书要求，构建时始终覆盖 `TEMP` / `TMP`，并加 `-m:1 -nodeReuse:false` 规避命名管道报错。


---

## 10. 边界与未做

- 未改 Core 的求解 / 物理逻辑；未写 UI。
- xlsx 导出需要把图形全部载入内存（Excel 本身不适合超大数据）：
  `export --format xlsx` 支持 `--limit`，超过 20 万条会打印分批提示；
  `verify --xlsx` 受 `VerifyService` 的 1024 样本上限约束（会打印提示）。
- 旧项目的 `MaskExcelConverter`（TMAM mask 上色）没有移植：Core 没有对应概念，
  本次验收只需要失败图形的竖式图。

---

## 11. 运行记录

| 项目 | 值 |
|---|---|
| 构建（Tools / Cli / Tests，Release） | 3/3 成功，0 警告 0 错误 |
| Tools 测试 | 3/3 通过（日志 `D:\ShapezEditor\artifacts\tmp\tools-tests.log`，构建期日志留在 D 盘） |
| 24 条失败样例 xlsx | `E:\ShapeEditor-artifacts\tools\failures.xlsx`，8,331 字节 |
| openpyxl 校验 | 退出码 0，全部断言通过（`E:\ShapeEditor-artifacts\tools\validate.log`） |
| 1005 条跨 sheet | `E:\ShapeEditor-artifacts\tools\failures-1005.xlsx`，sheet = 失败清单 / 竖式图 / 竖式图2 |
| bin → xlsx | `E:\ShapeEditor-artifacts\tools\bulk-shapes.xlsx`，1 个 sheet（名字 `1`），9 个图形 |
| verify --xlsx | `E:\ShapeEditor-artifacts\tools\verify-failures.xlsx`，7 行清单 + 7 个竖式图（verify 按约定返回 1） |
| verify 控制台日志 | `E:\ShapeEditor-artifacts\tools\verify-run.log` |
| 全量测试 | 因并发任务，按负责人要求在并发结束后由负责人统一复跑 |

xlsx / CSV / 脚本 / 日志**已归档到 `E:\ShapeEditor-artifacts\tools\`**（由主会话搬移，
合计约 0.3 MB）；D 盘只保留 NuGet 离线源与包缓存（`artifacts/nuget-feed` 19.8 MB +
`artifacts/nuget-packages` 89.8 MB，约 110 MB）以及构建/测试临时日志。


