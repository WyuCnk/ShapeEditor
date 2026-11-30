# P0 迁移报告：Shapez2.Next → ShapeEditor（2026-11-30）

> 任务书：`docs/prompt-for-main-agent-migration-p0.md`
> 设计：`docs/shapez2next-migration-design.md`
> 代码：`ShapeEditor.Core/{Bitwise,Collections,Engine,Storage,Research/Search}` + `ShapeEditor.Tests/MigrationP0*`
> 本文只报告事实与结论；**没有执行 git push，也没有产生 commit**。

---

## 0. 结论摘要

| 门禁 | 结果 |
|---|---|
| 任务 1 基础设施搬运（只改 namespace） | ✅ 21 个文件里 17 个除 namespace 外逐字节相同；4 个有意改动（3 个删 `Shape` 包装 + `ShapeCodec` 改 ulong API，见 §1.3） |
| 任务 2 `ShapeBridge` 单测 ①式 1000 例 ulong 往返 | ✅ 1000/1000 |
| 任务 2 单测 ②短代码往返 | ✅ 1000 个随机值 + 10 个回放样例逐字符相等 |
| 任务 2 单测 ③10 个回放样例逐格 | ✅ 结构逐格一致（颜色不可表示，见 §8） |
| 任务 3 差分：4 操作 + 分组/支撑/结晶 | ✅ **差异 0**（全量 30,161,353 次比对；任务书口径 7,434,460 次 ⊂ 覆盖范围） |
| 任务 3 上抬派生语料（不稳定输入） | ✅ 同模式配对差异 0（39,586 例 × 4 = 158,344 次） |
| 任务 3 穷举语料（2 层全枚举 + 3 层枚举） | ✅ 差异 0（8,954,653 次） |
| 任务 4 `ShapeSetStore` 格式兼容 | ✅ 7 个文件除 namespace 外逐字节相同 |
| 任务 5 旧 bin 数量 | ✅ corners 152 / halves 8,148 / shapes（含晶体）1,858,615 |
| 任务 5 两套 reader 序列（含顺序） | ✅ 我们的 reader ↔ 独立规范 reader ↔ **旧程序集 reader** 三方逐项相同 |
| 任务 5 搜索 4q4l 结果集合完全相等 | ✅ 逐项相等 + **raw/sorted bin 逐字节相同（SHA256 相同）** |
| 任务 5 四个数量 | ✅ 152 / 8,148 / 349,728,289 / 2,002,457 |
| 任务 5 峰值内存 ≤ 300 MB | ✅ 117.03 MB（旧 118.07 MB） |
| 任务 5 耗时 ≤ 2 分钟 | ❌ **2 分 55 秒**（同机旧项目 2 分 50.6 秒；66 秒基线是另一台机器的成绩，见 §7） |
| 推送 | ❌ **未推送**（按约定：门禁未全过 + 推送由你决定） |

> 唯一未过的是「耗时 ≤ 2 分钟」，而且**同一台机器上旧项目自己也过不了**（2:50.6）。
> 本机 CPU 是 Intel i7-2600（2011 年，4 核 8 线程 @3.4 GHz）；
> 归档基线 66 s 记录于 2026-05-30 的另一台机器（旧 summary 里的路径是 `F:\Code\...`）。
> 代码层面没有回归：同机同算法，迁移版比旧版慢 2.8%，内存高 0.45%。

---

## 1. 任务 1：搬基础设施（纯拷贝）

### 1.1 落地位置

| 旧 | 新 |
|---|---|
| `Shapez2.Core/Bitwise/*.cs` | `ShapeEditor.Core/Bitwise/*.cs` |
| `Shapez2.Core/Encoding/ShapeCodec.cs` | `ShapeEditor.Core/Bitwise/ShapeCodec.cs`（见 §1.3） |
| `Shapez2.Core/Collections/*.cs` | `ShapeEditor.Core/Collections/*.cs` |
| `Shapez2.Core/Engine/*.cs` | `ShapeEditor.Core/Engine/*.cs` |
| `Shapez2.Core/Config/ShapeConfig.cs` | `ShapeEditor.Core/Engine/ShapeConfig.cs` |
| `Shapez2.Core/Enums/*.cs` | `ShapeEditor.Core/Engine/Enums/*.cs` |
| `Shapez2.Core/Models/Shape.cs` | **不拷**（任务书要求；对象边界改由 `ShapeBridge` 负责） |
| `Shapez2.Core/Search/*.cs` | `ShapeEditor.Core/Research/Search/*.cs`（任务 6 需要，见 §1.3） |
| `Shapez2.Tools/ShapeSetIO/*.cs` | `ShapeEditor.Core/Storage/*.cs` |

命名空间按「只改前缀」处理：`Shapez2.Core.* → ShapeEditor.Core.*`、
`Shapez2.Tools.ShapeSetIO → ShapeEditor.Core.Storage`。
因此 `ShapeConfig` 的命名空间是 `ShapeEditor.Core.Config`、`ColorEnum/ShapeType` 是
`ShapeEditor.Core.Enums`、`Search` 是 `ShapeEditor.Core.Search`（文件放在 `Engine/`、`Engine/Enums/`、
`Research/Search/` 下，但 namespace 保持前缀替换，避免额外语义漂移）。

### 1.2 「只改 namespace」的机器核验

对每个拷贝文件做：源文件文本把 `Shapez2.Core.` 替换成 `ShapeEditor.Core.` 后，与新文件逐字符比较
（`-ceq`，区分大小写，含注释与空白）：

```
--- 21 个基础设施文件（17 个 IDENTICAL / 4 个有意改动）---
BitShapeOps / ShapeMaskResult / ShapeMasks / ShapeValueOps          IDENTICAL
PrimeHelper / ULongHashSet / ULongLongMap / ULongQueue              IDENTICAL
CollapseMode / CollapseResult / ShapeEngine / ShapeEngine.Grouping  IDENTICAL
ShapeEngine.TmamHelpers / SupportResult / ShapeConfig               IDENTICAL
ColorEnum / ShapeType                                               IDENTICAL
ShapeEngine.Collapse.cs / ShapeEngine.Operations.cs / ShapeEngine.Support.cs  CHANGED（删 Shape 包装）
ShapeCodec.cs                                                       CHANGED（改 ulong API）
--- 另外 12 个（Storage 7 + Search 5，见 §4/§5）---
ShapeSetHeader / ShapeSetFlags / ShapeSetBinReader / BinWriter      IDENTICAL
RawShapeSetReader / RawShapeSetWriter / ShapeSetSorter              IDENTICAL
SearchOptions / SearchOutputs / SearchResult / SearchStatistics     IDENTICAL
UnswappableShapeSearcher.cs                                         CHANGED（单层积木改 ulong 实现）
```

`ShapeMasks.cs` 逐位相同 ⇒ `TotalMask / BottomLayer / MaskX1 / MaskX2 / MaskAllCrystal /
MaskCut / MaskPin / MaskBottomLayerTop / MaskCorner / MaskFlip4A / MaskFlip4B` 全部未变，
`ulong` 位编码与 2 GB 旧数据的兼容基础没有动。

### 1.3 五处有意改动（都是「不拷 Models/Shape.cs」的直接后果）

1. **`ShapeEngine.Collapse/Operations/Support` 删除 `Shape` 对象包装**（7 个方法）。
   它们只是 `new Shape(Config, XxxValue(...))`，逻辑原样保留在 ulong 层。
   旧项目的 `Shape` 类不拷（任务书明确），对象/文本边界统一由 `ShapeBridge` + `ShapeDocument` 承担。
2. **`ShapeCodec` 的 `Parse/Format` 改为 ulong 版**：字符表 `ShapeToChar/ShapeFromChar/ColorToChar/ColorFromChar`
   原样保留；`Parse` 只解析结构字符（颜色占位跳过），`Format` 颜色用默认值（普通形状 `u`、晶体 `r`），
   并省略顶部连续空层（与编辑器 `ShortCodeExporter` 默认行为一致）。
3. **`UnswappableShapeSearcher.CreateTopLayerPieces` 改成 ulong 等价实现**：
   旧实现用 `Shape` 对象构造再取 `Value/Rotate`；现在用 `Repeat(Shape,2,len)` + `BitShapeOps.Rotate`。
   生成顺序（单 pin → 连续段 → 旋转 → 整层）与旧实现一致。
   **证据**：4q4l 搜索产出的 `shapes-raw.bin` 与旧项目逐字节相同 ⇒ pieces 顺序也未变。
4. **`Search/*` 纳入 P0**：任务 6 要跑搜索，但任务 1 清单没列 Search。
   按设计文档 §4 的映射把它放在 `Core/Research/Search/`，类名保留 `UnswappableShapeSearcher`
   （设计文档建议改名 `UnswappableSearchService`，P0 不为改名引入风险）。
5. **`ShapeEditor.Core.csproj` 加 `InternalsVisibleTo("ShapeEditor.Tests")`**：
   校准要直接读基准侧的 `PhysicsGrid.BuildGroups`（internal）。只放开可见性，**没有改任何 Physics 逻辑**。

---

## 2. 任务 2：`ShapeBridge`

文件：`ShapeEditor.Core/Bitwise/ShapeBridge.cs`

```csharp
public static ulong ToValue(ShapeDocument shape, ShapeConfig config);
public static ShapeDocument ToDocument(ulong value, ShapeConfig config);
public static ShapeDocument ToDocument(ulong value, ShapeConfig config, int layerCount); // 校准用：裁到图形实际层数
public static string ToShortCode(ulong value, ShapeConfig config);
public static ulong FromShortCode(string code, ShapeConfig config);
```

编码约定（与旧项目逐位一致）：

```
每格 2 bit；index = layer * Part + part；layer 0 在最低位
00 Empty / 01 Pin / 10 普通形状 / 11 晶体
```

`ShapeDocument` 的 `CellType` 枚举顺序是 `Empty, Pin, Crystal, Shape`，**不能强转成 `ShapeType`**；
`ShapeBridge` 用显式 switch 映射（这是最容易踩的编码坑之一，见 §8）。

单测（`ShapeEditor.Tests/MigrationP0Tests.cs`）：

| 用例 | 内容 | 结果 |
|---|---|---|
| ① | 1000 个随机 ulong（`& TotalMask`）→ `ToDocument` → `ToValue` | 1000/1000 相等 |
| ①附 | 100 个 64 位全随机值 → 往返后等于 `value & TotalMask`（高位是图形之外的位） | 通过 |
| ② | 1000 个随机值：`ToShortCode → FromShortCode → ToShortCode` 逐字符相等 | 通过 |
| ②附 | 10 个仓库已有回放样例：颜色归一化后短路往返逐字符相等 | 通过 |
| ③ | 10 个回放样例：`FromShortCode → ToDocument` 与 `ShortCodeParser` 逐格 `Type` 相等，超短代码字符串相等 | 通过 |

10 个回放样例（全部取自仓库已有测试/文档，不是新造）：

```
--P-P-P-:CuP---Cu:--P-CuCu:crP---Cu:crCu----
crCu----:CuCu----:--Cu----:CuCu----:--------:crcr----:P-cr----:Cucr----
crCucrcr:CuCu----:--Cu----:CuCu----:--------:crcr----:P-cr----:Cucr----
CucrCu--:CuCuCu--:Cucrcr--:P-Cu----:Cucr----
CucrCu--:P-CuCu--:CuCuCu--:Cu--P---:CucrCu--
crCu--Cu:CuCu--Cu:crCu--cr:CuP-----:crCu----
crCu--Cu:CuCu--P-:CuCu--Cu:--P---Cu:crCu--Cu
CuCu----:P-------:CuCu----:Cu------:Cucr----
crCuCu--:crcrcr--:CuCu----:crcr----:P-cr----:Cucr----
CuP-P-P-:--Cu--P-:--P---P-:------P-:crCu--Cu
```

---

## 3. 任务 3：位运算物理引擎校准

### 3.1 方法

- **裁判**：`ShapePhysics` / `PhysicsGrid`（不做任何修改）。
- **待校准**：`ShapeEngine`（同样不做逻辑修改——本次校准结果本来就是 0 差异，没有需要修的地方）。
- **每个语料图形**比对：

| 操作 | 基准 | 待校准 | 说明 |
|---|---|---|---|
| 坍落 | `ShapePhysics.Collapse` | `CollapseValue` | 两种引擎模式各配对应裁判，见 §3.2 |
| 半破（西） | `ShapePhysics.Cut(...).West` | `CutValue` | |
| 半破（东） | `ShapePhysics.Cut(...).East` | `Rotate(CutValue(Rotate(v,half)), -half)` | 引擎只有西半接口；旋转 `half` 后切再转回 |
| 顶针 | `ShapePhysics.Pin` | `PinValue` | |
| 堆叠 | `ShapePhysics.Stack(坍落后的底料, 整层单层上料, heightLimit=Layer)` | `QuickStackWithEmptyValue` | 底料先坍落，与搜索的调用方式一致 |
| 粘连组（Grouped/Simplified） | `PhysicsGrid.BuildGroups` | `GroupBy` | 两套引擎实例各比一次；组集合排序后比较 |
| 支撑判定 | 本报告 §3.4 的格子级独立实现 | `GetSupportResult` | 四个掩码一起算一次比对 |
| 结晶 | `ShapePhysics.Crystallize(裁到图形层数的文档, 'r')` | `CrystallizeValue` | 文档尺寸只取图形实际层数，见 §6 |

- 文档尺寸约定：
  - 坍落/结晶：`ShapeBridge.ToDocument(value, config, max(1, LayersOf(value)))`；
  - 半破/顶针/堆叠：`ShapeBridge.ToDocument(value, config)`（完整 4 层）。
  这些选择不是"凑 0 差异"，而是两边接口语义的对齐点，逐条记在 §6。

### 3.2 关键实测结论：两种引擎模式各对应一种 Physics 模型

| 引擎 | 裁判 | 全量语料差异 | 上抬派生语料差异 |
|---|---|---|---|
| `ShapeEngine.Grouped` | `Physics.Collapse(IncludeCycles)` | **0 / 2,010,757** | **0 / 39,586** |
| `ShapeEngine.Simplified` | `Physics.Collapse(FloorOnly)` | **0 / 2,010,757** | **0 / 39,586** |
| `Grouped` | `Physics.Collapse(FloorOnly)` | 0（语料都是稳定态） | 118 / 39,586（全是循环支撑） |
| `Simplified` | `Physics.Collapse(IncludeCycles)` | 0（同上） | 118 / 39,586（全是循环支撑） |

结论：`Grouped` 的「组依赖图 + 拓扑序」天然保留**循环支撑**（互为支撑的组永远不入队，因此不下落），
与 `IncludeCycles` 等价；`Simplified` 的「从地面向上传播支撑」与 `FloorOnly` 等价。
跨模式那 236 次差异是**两种物理模型本身的语义差异**，不是实现差异；上抬语料里能复现的最小例：

```
value=000000000B070B00
Grouped 引擎      = 000000000B070B00  （悬空环保持不动）
Physics(FloorOnly)= 0000000000080408  （无循环支撑，环下落）
```

### 3.3 语料与比对次数

| 语料 | 图形数 | 来源 |
|---|---:|---|
| `p4_l4/grouped/corners.bin` | 152 | 旧项目真实数据 |
| `p4_l4/grouped/halves.bin` | 8,148 | 旧项目真实数据 |
| `p4_l4/grouped/unswappable-shapes.bin` | 2,002,457 | 旧项目真实数据（其中含晶体 1,858,615） |
| **合计** | **2,010,757** | |

全量差分（15 类比对 × 2,010,757，其中结晶少 2 条空图形）：

```
比对次数：30,161,353
差异次数：0
耗时：1 分 09.7 秒（8 线程）
```

按任务书口径统计：

```
4 个操作 × 2,010,757 个图形            = 8,043,028 次
半破东西两半各算一次                   = 10,053,785 次
1,858,615 个含晶体图形 × 4 个操作      = 7,434,460 次（任务书要求 743 万，⊂ 上述覆盖）
```

### 3.4 三个派生量

- **粘连组划分**：`Grouped` 与 `Simplified` 两套引擎实例各 2,010,757 次，差异 0。
  比较的是「组的集合」（两边顺序都不保证，统一排序后逐掩码比较）。
- **支撑判定 `SupportResult`**：2,010,757 次，差异 0。
  基准是测试里按格子语义独立写的实现（不是把引擎的位运算抄一遍）：
  - 前提：本格是 Shape/Crystal 且正下方为空；
  - `Left`：前提 + 前一个象限是 Shape/Crystal 且其下方非空；
  - `Right`：前提 + 后一个象限是 Shape/Crystal 且其下方非空；
  - `OppositeLeft/Right`：前提 + 本格是普通形状 + 对侧下方非空 + 相邻侧下方为空 + 不是 Left/Right。
  第 0 层下方视为地面（非空）。
- **结晶**：2,010,755 次（空图形那 2 条没有文档表示，见 §6），差异 0。

### 3.5 额外语料（不是随机，是穷举/派生）

| 语料 | 图形数 | 比对次数 | 差异 |
|---|---:|---:|---:|
| 上抬 1 层的派生语料（corners+halves 全部 + shapes 每 64 个取 1） | 39,586 | 158,344 | 同模式 0（跨模式 236，见 §3.2） |
| 2 层全枚举（每格 4 种类型，4^8） | 65,536 | 983,039 | 0 |
| 3 层全枚举（每格 {空,顶针,普通形状}，3^12） | 531,441 | 7,971,614 | 0 |
| **合计** | 636,563 | **39,274,350**（含全量 30,161,353） | **0** |

上抬派生语料的作用：语料本身都是坍落稳定态，直接比坍落只能验证幂等；
整体上抬 1 层后才有「落点、侧向接触、整组下落」的可观测行为。
2 层全枚举覆盖了 4 象限 2 层下**所有**横向接触拓扑；3 层枚举覆盖了带顶针的全部落点组合。

### 3.6 六个高风险点逐个结论

| # | 结论 | 证据 |
|---|---|---|
| ① 落点：每片在本列向下找落点，不穿过固定格/已落格 | **引擎此处正确** | 上抬 39,586 例同模式 0 差异；2 层/3 层穷举 596,977 例 0 差异；逐例 `--Cu----:--Cu----:--------:Cu------` → `CuCu----:--Cu----` |
| ② 下落中新产生的侧向接触**不合并** | **引擎此处正确** | `CollapseGrouped` 只对 `GroupBy(fall)`（当前下落组自身）重新分组，全代码没有「与其它组横向合并」的路径；碰撞判定 `(supported & groupFall) \| (fallingArea & groupFall)` 按位置而非分组。逐例：p0 的悬空片经过 p1 静止塔（第 0/1 层）旁，仍落到第 0 层而不是被合并后停在塔侧 |
| ③ 顶针：删掉触顶的晶体融合组**整组** | **引擎此处正确** | `BreakCrystalsValue(value, MaskBottomLayerTop)` 以顶层全部晶体为种子，沿晶体网络（环形左右 + 上下）洪泛整组删除；2,010,757 例顶针 0 差异；逐例 `cr------×4` → `P-------` |
| ④ 顶针：针按**删除前**的底层掩码补 | **引擎此处正确** | `PinValue` 先算 `pins = ~empty & MaskPin`（用原始 value 的 empty mask），**之后**才 `BreakCrystalsValue`；逐例同上：底格晶体被整组删掉，仍换来一枚针 |
| ⑤ 半破：跨缝的晶体融合组先识别、整组删 | **引擎此处正确** | `BreakCrystalsValue(value, ~MaskCut)` 用「东半晶体」播种洪泛，跨缝组从西半看也整组消失；单侧组保留。逐例 `cr--cr--:--------:--crcr--:--------` → 西 `cr------`、东 `----cr--`；2,010,757 × 2 方向 0 差异 |
| ⑥ 交换：拼合后**不再结算**重力 | **不属于引擎**（`ShapeExchange` 是纯拼接，不调用 `Collapse`） | 现有测试 `PhysicsBaselineAlignTests.ExchangeDoesNotSettleAfterMerge` 在本次全量测试中通过（234/234） |

> 校准过程中**没有修改 `ShapePhysics`，也没有修改 `ShapeEngine` 的逻辑**：
> 30,161,353 次全量比对从一开始就是 0 差异。

---

## 4. 任务 4/5：`ShapeSetStore` 与兼容性验证

### 4.1 格式（与旧项目完全一致）

```
Magic      8 bytes  "SZ2SET01"
Version    int32
Layer      int32
Part       int32
Count      int64
Flags      int32
Reserved   int32
Data       Count * uint64（小端）
```

Header = 36 字节。三个旧文件的大小与 count 完全对得上：

| 文件 | 字节数 | count |
|---|---:|---:|
| corners.bin | 1,252 | 152 |
| halves.bin | 65,220 | 8,148 |
| unswappable-shapes.bin | 16,019,692 | 2,002,457 |

### 4.2 三方 reader 逐项（含顺序）相同

1. 我们的 `ShapeSetBinReader`；
2. 测试里按格式规范独立实现的最小 reader（`MigrationP0Tests.SpecBinReader`，不复用 Storage 代码）；
3. **旧项目的 `Shapez2.Tools.ShapeSetIO.ShapeSetBinReader`**（反射加载 `artifacts/old-baseline` 里拷来的旧 DLL）。

三个文件、全部 2,010,757 项，三方逐项相同（`corner 152 / halves 8,148 / shapes 2,002,457`）。

### 4.3 四个数量

```
corners = 152                    ✅
halves  = 8,148                  ✅
shapes（文件条数）  = 2,002,457   ✅
shapes（含晶体子集）= 1,858,615   ✅
```

> ⚠️ 任务书里「排序后唯一 shapes = 1,858,615」与文件实际条数 **2,002,457** 是两个不同的量：
> 旧项目的 `grouped-sort` 只做排序+去重，不做 OnlyCrystal 过滤（flags 只是元信息）；
> `1,858,615` 是旧项目 `compare` 用 `onlyCrystal:true` 过滤后的交集数量
> （见 `data/p4_l4/diff/compare-summary.txt` 的 `Shape_Intersection=1858615`）。
> 本次两种口径都核对了：bin 文件条数 2,002,457；含晶体子集 1,858,615。

---

## 5. 任务 6：4q4l 全量搜索

**只跑了 4 象限 4 层。探针里把配置写死为 `(4, 4)` 并在运行时断言，不存在跑到 4q5l 的入口。**

### 5.1 数量与结果

| 指标 | 旧项目（归档） | 本迁移 |
|---|---:|---:|
| Elapsed | 1 分 06.30 秒 | **2 分 55.35 秒**（第二次 2 分 56.06 秒） |
| TraversedCount | 349,728,289 | **349,728,289** |
| CornerCount | 152 | **152** |
| HalfCount | 8,148 | **8,148** |
| RawShapeCount | 2,002,457 | **2,002,457** |
| 含晶体（compare 交集） | 1,858,615 | **1,858,615** |
| PeakPrivateMemory | 118.07 MB | **117.03 MB**（第二次 117.29 MB） |
| PeakWorkingSet | 137.68 MB | **131.48 MB**（第二次 131.68 MB） |
| PeakManaged | 98.61 MB | **102.88 MB** |

两次独立运行的结果集合都与旧项目逐字节相同（可重复）；第二次测得
`CpuTime=3:35.8`（含并发 GC 后台线程），说明瓶颈是单线程计算 + 分配，而不是外部干扰。

### 5.2 集合是否完全相等：是（而且逐字节相等）

- `corners-raw.bin`、`halves-raw.bin`、`shapes-raw.bin`：与归档旧数据**逐字节相同**
  （SHA256 相同；raw 是无序哈希表枚举顺序，逐字节相同说明插入顺序与哈希布局也一致）。
- `corners.bin`、`halves.bin`、`unswappable-shapes.bin`：**逐项序列完全相同（含顺序）**。
- 追加控制实验：把旧项目二进制拷到 `artifacts/old-baseline`，在**同一台机器**上重跑
  `grouped-search 4 4` + `grouped-sort 4 4`，6 个文件与我们的输出 SHA256 全部相同。

SHA256（前 16 位，完整值见 `artifacts/migration-p0/evidence.txt`）：

```
corners-raw.bin           7CE489406C07AAE5...
halves-raw.bin            18FE80608A4FDB3E...
shapes-raw.bin            FB6AB84CE51FD414...
corners.bin               6BA4504EEF66B72E...
halves.bin                94E9E0C8C6BCD560...
unswappable-shapes.bin    F312B47178F673D9...
```

### 5.3 耗时/内存对比（同机控制实验）

| 指标 | 归档基线（另一台机器） | 旧项目（本机） | 本迁移（本机） | 迁移 vs 同机旧 |
|---|---:|---:|---:|---:|
| Elapsed | 66.30 s | 170.56 s | 175.35 s / 176.06 s | **+2.8% / +3.2%** |
| PeakPrivate | 118.07 MB | 116.50 MB | 117.03 / 117.29 MB | **+0.45% / +0.68%** |
| PeakWorkingSet | 137.68 MB | 131.19 MB | 131.48 / 131.68 MB | +0.22% / +0.37% |
| CpuTime | — | — | 215.8 s | 并发 GC 后台线程占一部分 |

本机：Intel Core i7-2600 @ 3.40 GHz，4 核 8 线程，`ProcessorCount=8`，.NET 10.0.401。

**结论**：
- 结果、内存都过门禁；**耗时不过**（2:55 > 2:00）。
- 但同机旧项目也过不了（2:50.6 > 2:00），且本迁移只慢 2.8%～3.2%（在测量噪声内）。
- 66 秒基线来自另一台更快的机器；只要不优化搜索算法（任务书明确禁止），本机不可能进 2 分钟。

---

## 6. Core 自身问题记录（**只记录，未修改**）

1. **`ShapePhysics.Crystallize` 以「文档尺寸」为范围，`ShapeEngine.CrystallizeValue` 以「图形实际层数」为范围。**
   4 层文档 + 2 层图形时，基准会填满 4 层、引擎只填 2 层。
   本次校准把基准文档裁到 `LayersOf(value)`，两者逐位一致（2,010,755 例 0 差异）。
   → 使用约定：调用 `ShapePhysics.Crystallize` 前必须先把文档裁到图形实际层数。
2. **空图形（0 层）没有 `ShapeDocument` 表示**（`ShapeDocument` 至少 1 层）。
   对 `value == 0`：引擎按「0 层」返回原值，基准按「1 层空文档」把第一层填满。
   这是表示边界，不是引擎错误；差分里跳过这 2 条（corners/halves 各 1 条）并在 §3.4 记明。
3. **`ShapePhysics.Collapse` 的 `IncludeCycles` / `FloorOnly` 是两种物理模型，不是性能开关。**
   引擎的 `Grouped` / `Simplified` 分别精确对应它们（§3.2）。
   若把两种引擎模式混用同一个裁判，会得到 118/39,586 的「假差异」——这是校准方法上的坑。
4. **`ShapePhysics.Stack` 内部会先 `Collapse` 底料，并按 `heightLimit` 做超上限截断**；
   `ShapeEngine.QuickStackWithEmptyValue` 既不坍落底料也不截断。
   校准必须把「已坍落的底料」交给基准，否则会拿两种不同操作对比。
5. **`ShapePhysics.Cut` 返回的东半保留原象限位置**（`parts[half..]` 不回转），
   而引擎只有西半接口。桥接东半必须 `Rotate(half) → CutValue → Rotate(-half)`；
   直接拿 `CutValue` 比东半会全错。
6. **`PhysicsGrid.BuildGroups` 是 internal**，基准侧的「粘连组划分」没有公开 API；
   本次只加了 `InternalsVisibleTo`，没有改 Physics。

未发现 `ShapePhysics` 与游戏语义冲突的问题；在 2,010,757 个真实语料 + 596,977 个穷举图形上，
引擎与基准逐位一致。

---

## 7. 交付报告 8 条（逐项回答）

1. **物理校准：语料多少、比对多少次、差异数**
   语料 2,010,757 个（152 + 8,148 + 2,002,457）；全量比对 **30,161,353** 次，**差异 0**。
   按任务书口径（1,858,615 个含晶体图形 × 4 操作）= **7,434,460** 次，差异 0（⊂ 全覆盖）。
   另有上抬派生 158,344 次（同模式 0）、穷举 8,954,653 次（0）。合计 39,274,350 次，差异 0。
2. **六个高风险点**：①～⑤ 全部「引擎此处正确」，没有需要修正的地方；⑥ 不属于引擎，
   由 `ShapeExchange`（纯拼接）+ 现有测试保证。逐条证据见 §3.6。
3. **Core 自身问题**：6 条，见 §6（结晶范围、空图形表示、两种 Collapse 模型、Stack 语义、
   Cut 东半方向、BuildGroups 可见性）。**均未修改 Core**。
4. **四个基线数量**：corners=152 ✅，halves=8,148 ✅，shapes 文件条数=2,002,457 ✅，
   含晶体=1,858,615 ✅。注意任务书把「2,002,457（文件条数）」与「1,858,615（含晶体子集）」
   混写成了同一个指标，见 §4.3。
5. **集合是否完全相等**：是。sorted bin 逐项相等（含顺序）；raw 与 sorted 共 6 个文件
   与归档旧数据、以及与本机重跑的旧项目输出 **SHA256 全部相同**（§5.2）。
6. **耗时/峰值内存 vs 旧项目**：耗时 2:55.35 vs 归档 1:06.30（**未过 ≤2 分钟**）；
   峰值内存 117.03 MB vs 118.07 MB（**过 ≤300 MB**）。
   同机控制：旧项目 2:50.56 / 116.50 MB ⇒ 迁移版 +2.8% / +0.45%，无性能回归。详见 §5.3。
7. **是否已推送**：**否**。没有 commit、没有 push。原因：耗时门禁未过（且是硬件上限），
   按你的约定「即使通过也先报告，由我决定推送」。
8. **编码层面有没有坑**：有，见 §8。

---

## 8. 编码层面的坑

1. **`CellType` 与 `ShapeType` 的枚举顺序不同**
   `CellType = {Empty, Pin, Crystal, Shape}`，`ShapeType = {Empty=0, Pin=1, Shape=2, Crystal=3}`（对应 bit `00/01/10/11`）。
   直接 `(ShapeType)(int)cell.Type` 会把晶体和普通形状互换。`ShapeBridge` 用显式 switch 映射，
   并用 1000 例随机往返覆盖。**这是本轮最容易踩的坑。**
2. **ulong 不存颜色**
   旧 `ShapeCodec` 的 `Shape`/`Color` 对象 API 在 P0 不存在了。`ToShortCode` 使用默认色
   （普通形状 `u`、晶体 `r`），`FromShortCode` 忽略颜色字符。
   因此回放样例的「逐格一致」只能比**结构**（超短代码 / 逐格 `Type`），不能比颜色；
   带非默认色（如 `cg`、`cu`）的样例颜色会归一化成 `u/r`。
3. **层与象限顺序**
   `index = layer * Part + part`，`layer 0` 是最低位、也是短代码的第一段；
   短代码省略顶部连续空层（编辑器 `ShortCodeExporter` 的默认行为）。
   `ToShortCode` 与 `FromShortCode` 都按这个约定，10 个样例逐字符/逐格通过。
4. **旋转方向**
   `BitShapeOps.Rotate(x, n)[p] = x[(p - n) mod Part]`。
   所以「前一个象限」是 `Rotate(x, Part-1)`、「对侧」是 `Rotate(x, Part/2)`。
   `SupportResult` 的 `Left/Right` 与半破东半都依赖这个方向，写反会全错。
5. **半破的 `MaskCut` 方向**
   `MaskCut` = 每层前 `Part/2` 个象限（西半）。引擎的 `CutValue` 只产出西半；
   东半必须旋转后再切、切完转回（§6 第 5 条）。
6. **4q4l 只有 32 个有效 bit**
   `CellCount = 16`、`BitCount = 32`。`ulong` 高 32 位不属于图形；
   任意 64 位值往返必须先 `& TotalMask`。单测 ①附专门覆盖了这一点。
7. **bin 格式的 header 是 36 字节**（不是 24/32）
   `8 + 4 + 4 + 4 + 8 + 4 + 4`；Reserved 字段必须写 0。
   旧文件大小与 count 的整除关系可用它验证（§4.1）。
8. **`1,858,615` 的来源**
   不是文件条数（2,002,457），是 `compare` 的 `onlyCrystal` 交集。
   如果把 1,858,615 当成 `unswappable-shapes.bin` 的条数去验收，会误判为「少了 143,842 个」。

---

## 9. 与任务书的差异 / 需要你决策的点

1. **耗时门禁**：本机（i7-2600）旧项目自己就是 170.6 s。要满足「≤2 分钟」，只能
   （a）换更快的机器验收，或（b）允许 P1 之后优化搜索算法（本轮任务书禁止）。
   我按「门禁未过 ⇒ 不推送」处理。
2. **`1,858,615` 的口径**：见 §4.3，建议在任务书里改成
   「含晶体子集 = 1,858,615；文件条数 = 2,002,457」。
3. **`Shape` 对象包装被删除**：7 个 `Shapexxx(Shape)` 方法不在 P0。如果 P1 需要对象 API，
   建议在 `ShapeBridge` 里补 `ToShapeDocument/FromShapeDocument`，而不是把旧 `Shape` 类搬进来。
4. **`ShapeCodec` 变成 ulong API**：颜色信息在 ulong 里不存在是设计约束；若将来要保留颜色，
   需要给 `ShapeBridge` 增加 `(ulong, color map)` 重载，而不是恢复 `Shape` 类。
5. **`Search/*` 被纳入 P0**：任务 6 需要它；如果不想让 Core 里出现 Research 目录，
   可以把它移到 Tools/独立工程（但 4q4l 门禁依赖它）。

---

## 10. 复现方式 / 产物

```powershell
cd D:\ShapezEditor
$env:TEMP='D:\ShapezEditor\artifacts\tmp'; $env:TMP=$env:TEMP

dotnet build ShapeEditor.Core\ShapeEditor.Core.csproj -c Release -m:1 -nodeReuse:false
dotnet build ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release -m:1 -nodeReuse:false

# 常规测试（现在是 234 项，含 7 项迁移测试）
dotnet run --project ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release --no-build

# 探针（只在这些环境变量存在时进入）
$env:SHAPE_MIGRATION_P0='compat';           dotnet run --project ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release --no-build
$env:SHAPE_MIGRATION_P0='calibrate';        dotnet run --project ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release --no-build
$env:SHAPE_MIGRATION_P0='lifted';           dotnet run --project ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release --no-build
$env:SHAPE_MIGRATION_P0='exhaustive';       dotnet run --project ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release --no-build
$env:SHAPE_MIGRATION_P0='search';           dotnet run --project ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release --no-build
$env:SHAPE_MIGRATION_P0='all';              dotnet run --project ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release --no-build
```

产物（`artifacts/migration-p0/`）：

```
compat.log / calibrate.log / lifted.log / exhaustive.log / search.log
search-run2-console.log（第二次搜索，验证可重复）
data/（本次 4q4l 的 raw + sorted bin）
full-tests.log（234/234 通过）
evidence.txt（SHA256 对照表）
```

控制实验（旧项目二进制，只读拷贝到 `artifacts/old-baseline`，**E: 盘未写入**）：

```
artifacts/old-baseline/           旧 App/Core/Tools 的 DLL（从 E: 拷贝）
artifacts/old-baseline/data/      旧项目在本机跑出的 4q4l 数据（用于 SHA256 对照）
```

---

## 11. 没有做的事（按任务书要求）

- ❌ 没有跑 4 象限 5 层（4q5l）。探针把 `(Layer=4, Part=4)` 写死并断言。
- ❌ 没有修改 `E:\Shapez2.Next` 的任何文件（只读 + 拷贝；旧程序是从 D: 的副本运行的）。
- ❌ 没有修改 `ShapePhysics` / `PhysicsGrid`（只加了 `InternalsVisibleTo`）。
- ❌ 没有把两套物理合成一套（Engine 与 Physics 并存，Physics 是裁判）。
- ❌ 没有写 CLI、没有改 UI。
- ❌ 没有优化搜索算法。
- ❌ 没有删除 Tests 里的现有入口（只新增 7 个测试 + 1 个探针）。
- ❌ 没有 git push / commit。

补充：`ShapeEditor.Web` 的完整 `build` 在本沙箱里因 WASM 的 MSBuild task host
（需要命名管道）无法启动而失败，报 `MSB4216 / MSB4027`；用 `-t:Compile` 编译 Web 的 C# 是通过的，
`ShapeEditor.Core` / `ShapeEditor.Presentation` 也重新构建成功。这是环境限制，不是本次迁移引入的编译错误。
`ShapeEditor.Maui` 需要 MAUI workload，本轮没有构建（任务书只要求 Core + Tests）。
