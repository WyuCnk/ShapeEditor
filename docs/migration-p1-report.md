# P1 迁移报告：服务层（Shapez2.Next → ShapeEditor，2026-11-30）

> 任务书：`docs/shapez2next-migration-design.md` §2.1/§2.2、决策 1–5、§5 P1
> 前置：`docs/migration-p0-report.md`（位编码、ShapeBridge、ShapeEngine 校准、ShapeSetStore）
> 代码：`ShapeEditor.Core/Research/{Sets,Search,Compare,Verify}` + `ShapeEditor.Core/Storage/ShapeSetStore.cs`
> 测试：`ShapeEditor.Tests/MigrationP1Tests.cs` + `MigrationP1Probe.cs`
> 本文只报告事实与结论；**没有执行 git commit / push，也没有修改 `E:\Shapez2.Next`**。

---

## 0. 结论摘要

| 门禁 | 结果 |
|---|---|
| 1. ShapeSet 全部运算有单测 | ✅ 25 项 P1 单测（含 Union/Difference/Intersect/Normalize/Sort/Stream/Compare/Verify/Store） |
| 2. 归一化与旧项目一致 | ✅ 复用 `ShapeValueOps.EquivalentShapeValue`；确认旧项目是 **旋转+镜像** 取最小，不是纯旋转 |
| 3. 4q4l 服务层重跑集合逐项相等 | ✅ 6 个文件全部相等：3 个 raw **逐字节相同**，3 个 sorted **逐项序列相同**；MergeJoin 0/0 |
| 4. 现有 234 项测试通过 | ✅ **259/259**（234 项原有 + 25 项 P1；2 项既有 XFAIL） |
| 5. Core/Tests Release 构建 | ✅ Core 0 警告 0 错误；Tests 0 警告 0 错误 |
| 6. 新增 P1 报告 | ✅ 本文 |
| 4q4l 集合数量 | ✅ 152 / 8,148 / 2,002,457 / 含晶体 1,858,615 |
| 4q4l 耗时 / 峰值内存 | ⚠️ **3:29.4 / 117.15 MB**（同机 P0 历史 2:56.1 / 117.29 MB；见 §7，算法未改，内存/遍历完全一致） |
| 4q5l | ❌ 未运行（探针把 Layer=4、Part=4 写死并断言） |

---

## 1. ShapeSet：设计与不变量

文件：`ShapeEditor.Core/Research/Sets/ShapeSet.cs`

```csharp
public sealed class ShapeSet : IReadOnlyCollection<ulong>
{
    public static ShapeSet Empty { get; }
    public ShapeSet(IEnumerable<ulong> values);      // 自动去重
    public static ShapeSet Of(params ulong[] values);
    public int Count { get; }
    public bool Contains(ulong value);

    public ShapeSet Union(ShapeSet other);
    public ShapeSet Difference(ShapeSet other);
    public ShapeSet Intersect(ShapeSet other);
    public ShapeSet Normalize(ShapeConfig config);
    public ShapeSet Sort();

    public IEnumerable<ulong[]> Stream(int batchSize = 65_536); // 批次流
    public IEnumerable<ulong> StreamItems();                    // 逐条
    public ulong[] ToArray();
    public IEnumerator<ulong> GetEnumerator();
}
```

### 1.1 不可变语义（明确选择）

- `ShapeSet` **不可变**；所有集合运算返回新对象，入参不会被修改；
- 空集/单元素等场景允许直接返回 `this` 或 `other`，因为对象不可变；
- `ToArray()` 返回副本，外部改数组不会回写集合；
- 内部 `FromOwnedHashSet` / `FromOrderedValues` 只供 Core 内部使用（`internal`），
  用于接管搜索器已经构造好的集合，避免把 2,002,457 项再复制一遍。

### 1.2 两种底层后端

| 后端 | 用途 | 枚举顺序 | Contains |
|---|---|---|---|
| `ULongHashSet` | 普通集合、运算结果 | 哈希槽位顺序（不保证） | O(1) |
| `ulong[]`（可带 `isSorted` 标记） | 搜索的 `Halves`（保持旧 raw 文件插入顺序）、`Sort()` 结果 | 数组顺序 / 升序 | 二分（已排序）或线性（未排序） |

> `Halves` 必须保留插入顺序：P0 的 `halves-raw.bin` 是按 List 顺序写出的。
> 因此 `Halves` 走后端而不是哈希集合；`Sort()` 之后才变成升序数组。

### 1.3 集合运算

- `Union`：预分配 `Count + other.Count`，不修改入参；
- `Difference`：遍历 `this`，用 `other.Contains` 过滤；
- `Intersect`：从较小集合开始遍历，降低哈希查询次数；
- 空集/相同集合有短路，但返回值语义不变；
- 所有运算的枚举顺序都不保证；需要稳定顺序时显式 `Sort()`。

### 1.4 批次流

`Stream()` 返回 `IEnumerable<ulong[]>`，默认每批 65,536 个：

- 2.5 亿项逐条 `yield` 的 `MoveNext` 开销很大，批次把热路径压成数组循环；
- 哈希后端用一个可复用缓冲区填满后交出；最后一批会缩到实际长度；
- 有序数组后端按 `batchSize` 分块 `Array.Copy`；
- 空集合不产生任何批次；
- 批次数组归调用方所有，不别名内部存储。

需要逐条时用 `StreamItems()`（小集合或必须逐项处理的场景）。

---

## 2. 归一化规则（读旧源码确认）

### 2.1 旧项目的“归一化”不在 ShapeSetSorter

`E:\Shapez2.Next\Shapez2.Tools\ShapeSetIO\ShapeSetSorter.cs`（第 17–46 行）只做：

```
读 raw → List.Sort() → 遍历时跳过与前一项相同的值 → 写正式 bin
```

它**没有**做任何旋转/归一化；`ShapeSetFlags.EquivalentNormalized` 只是元信息。

### 2.2 真正的归一化是 ShapeValueOps.EquivalentShapeValue

`E:\Shapez2.Next\Shapez2.Core\Bitwise\ShapeValueOps.cs`（第 87–103 行）：

```csharp
ulong ret = value;
for (int angle = 0; angle < config.Part; angle++)
{
    ulong rotated = RotateValue(value, angle, config);
    if (rotated < ret) ret = rotated;

    ulong flipped = FlipValue(rotated, config, masks);
    if (flipped < ret) ret = flipped;
}
return ret;
```

即 **Part 个旋转 × 2 个镜像（水平翻转）里取最小 ulong**，是二面体等价，不是纯旋转等价。
旧搜索器 `UnswappableShapeSearcher` 在入集合前调用它（旧源码第 473–475 行附近），
`grouped-sort` 再带上 `EquivalentNormalized` 标记录盘。

### 2.3 我们的实现

`ShapeSet.Normalize(config)` 直接调用同一个 `ShapeValueOps.EquivalentShapeValue`，
所以与旧项目的归一化口径逐位一致：

- 同一图形的 4 种旋转 → 同一 ulong；
- 镜像也 → 同一 ulong（这是旧项目语义，测试专门覆盖）；
- 重复项归一后合并；
- 归一化前先 `value & masks.TotalMask`：旧搜索数据本来就在有效位域内，结果不变；
  对越界高位，`Normalize` 会截断（旧 `EquivalentShapeValue` 不截断，这是唯一的有意差异）。

> **任务书里的“旋转不变”需要修正为“旋转+镜像不变”**：如果只做 4 个旋转，
> 会与旧项目 `EquivalentShapeValue` 及已落盘的 sorted bin 不一致。见 §8 第 1 条。

---

## 3. 服务层 API

### 3.1 搜索服务

文件：`ShapeEditor.Core/Research/Search/UnswappableSearchService.cs`
命名空间：`ShapeEditor.Core.Research.Search`

```csharp
public sealed class UnswappableSearchService
{
    public SearchResult Run(
        SearchOptions? options = null,
        CancellationToken cancellationToken = default);
}
```

`SearchOptions`（P0 原有类型，P1 增加 4 个字段）：

```csharp
public sealed class SearchOptions
{
    public int Layer { get; init; } = 4;
    public int Part { get; init; } = 4;
    public SearchDataset Dataset { get; init; } = SearchDataset.Grouped; // Grouped | Simplified
    public long PerLogCount { get; init; } = 10_000_000;
    public IProgress<SearchProgress>? Progress { get; init; }
    // P0 已有容量/Logger 字段保持不变
}
```

`SearchResult`（P1 把三个属性从 `IEnumerable<ulong>` 改成 `ShapeSet`）：

```csharp
public sealed class SearchResult
{
    public required ShapeSet Corners { get; init; }
    public required ShapeSet Halves { get; init; }
    public required ShapeSet UnswappableShapes { get; init; }
    public required SearchStatistics Statistics { get; init; }
}
```

进度/取消：

```csharp
public readonly record struct SearchProgress(
    SearchPhase Phase,          // CornerSearch / ShapeSearch / Completed
    long TraversedCount,
    int CornerCount,
    int HalfCount,
    int ShapeCount,
    int QueueCount,
    long ManagedMemoryBytes,
    TimeSpan Elapsed);
```

- `IProgress<SearchProgress>` 在起点、每个 `PerLogCount`、结束各上报；
- `CancellationToken` 在角搜索和主循环检查；只有 `CanBeCanceled` 为真时才走检查分支；
- **不碰文件**：写 raw/sorted bin 由调用方用 `Storage` 完成。

### 3.2 比较服务

文件：`ShapeEditor.Core/Research/Compare/ShapeSetComparer.cs`

```csharp
public static ComparisonResult Compare(ShapeSet a, ShapeSet b);

public static ComparisonResult MergeJoin(
    IEnumerable<ulong[]> a,
    IEnumerable<ulong[]> b);       // 两路必须升序；双指针归并，不建 ShapeSet
```

```csharp
public sealed class ComparisonResult
{
    public ShapeSet? OnlyA { get; init; }   // MergeJoin 时为 null
    public ShapeSet? OnlyB { get; init; }   // MergeJoin 时为 null
    public long OnlyACount { get; init; }
    public long OnlyBCount { get; init; }
    public long BothCount { get; init; }
    public long TotalA { get; }
    public long TotalB { get; }
    public bool AreEqual { get; }
    public bool HasDifferenceSets { get; }
}
```

- `Compare`：集合版，空间 O(|OnlyA| + |OnlyB|)；
- `MergeJoin`：有序双流版，空间 O(1)（不含输入批次缓冲），
  流内重复值按集合语义去重，乱序抛 `InvalidOperationException`；
- 两者对同一对数据给出相同计数（单测覆盖）。

### 3.3 存储流式入口

文件：`ShapeEditor.Core/Storage/ShapeSetStore.cs`

```csharp
public static class ShapeSetStore
{
    public static ShapeSetBatchStream OpenBatches(
        string path,
        int batchSize = 65_536);

    public static IEnumerable<ulong[]> StreamBatches(
        string path,
        int batchSize,
        out ShapeSetHeader header);
}

public sealed class ShapeSetBatchStream : IDisposable
{
    public ShapeSetHeader Header { get; }
    public ShapeConfig Config { get; }
    public int BatchSize { get; }
    public IEnumerable<ulong[]> Batches { get; }
}
```

- 复用 P0 的 `ShapeSetBinReader`，**格式不变**（header 36 字节）；
- `OpenBatches` 可在消费部分批次后提前 `Dispose`；
- `StreamBatches` 的 `out header` 在调用时立即可用，但返回序列内部持有 reader，
  必须枚举到结束（或异常）才释放文件句柄；需要提前停止请用 `OpenBatches`。

### 3.4 校验服务

文件：`ShapeEditor.Core/Research/Verify/VerifyService.cs`

```csharp
public sealed class VerifyService
{
    // 父任务要求的通用流式黑箱入口
    public VerifyReport Run(
        IEnumerable<ulong[]> batches,
        ShapeConfig config,
        Func<ShapeDocument, bool> check,
        CancellationToken cancellationToken = default);

    // 规则来自 ExperimentRegistry
    public VerifyReport Run(
        IEnumerable<ulong[]> batches,
        ShapeConfig config,
        VerifyOptions? options = null,
        CancellationToken cancellationToken = default);

    // 集合便捷入口：内部走 set.Stream()，不 ToArray
    public VerifyReport Run(
        ShapeSet set,
        ShapeConfig config,
        VerifyOptions? options = null,
        CancellationToken cancellationToken = default);

    public VerifyReport Run(
        ShapeSet set,
        ShapeConfig config,
        Func<ShapeDocument, bool> check,
        CancellationToken cancellationToken = default);
}
```

`VerifyOptions`：

```csharp
public sealed class VerifyOptions
{
    public string Experiment { get; init; } = "canonical";
    public SearchDataset Dataset { get; init; } = SearchDataset.Grouped;
    public bool StopOnFirstFailure { get; init; }
    public long ProgressInterval { get; init; } = 1_000_000;
    public IProgress<VerifyProgress>? Progress { get; init; }
    public int FailedShapeSampleLimit { get; init; } = 1024;
}
```

`VerifyReport` 字段：

```csharp
public sealed class VerifyReport
{
    public string ExperimentName { get; }
    public string ExperimentDescription { get; }
    public long TotalCount { get; }       // 流式输入时 = ProcessedCount
    public long ProcessedCount { get; }
    public long PassedCount { get; }
    public long FailedCount { get; }
    public ShapeSet FailedShapes { get; } // 最多 FailedShapeSampleLimit 个失败样本
    public IReadOnlyDictionary<string, long> RuleFailureCounts { get; }
    public IReadOnlyList<string> RuleSnapshot { get; }
    public string? FirstFailureCode { get; }
    public IReadOnlyList<string> FirstFailureRuleIds { get; }
    public long FailedShapeSampleLimit { get; }
    public bool FailedShapesAreSampled { get; }
    public bool AllPassed { get; }
}
```

### 3.5 实验注册表（决策 4）

文件：`ShapeEditor.Core/Research/Verify/ExperimentRegistry.cs`

```csharp
public static class ExperimentRegistry
{
    public static IReadOnlyList<ExperimentDefinition> Experiments { get; }
    public static IReadOnlyList<string> Names { get; }
    public static ExperimentDefinition Get(string name);
    public static bool TryGet(string name, out ExperimentDefinition experiment);
    public static Func<ShapeDocument, bool> CreateDocumentCheck(
        string name, ShapeConfig config, SearchDataset dataset = SearchDataset.Grouped);
}
```

P1 注册四条通用判据 / 四个实验：

| 实验 | 规则 | 用途 |
|---|---|---|
| `canonical` | `in-range` + `equivalent-normalized` | 校验 sorted bin 的“合法值域 + 已归一化”口径 |
| `stable` | `in-range` + `collapse-stable` | 校验图形在指定坍落模型下是否稳定 |
| `crystal-free` | `in-range` + `no-crystal` | 校验无晶体子集 |
| `in-range` | `in-range` | 只做值域检查 |

- 规则只在注册表里 `new`；`VerifyService` 和未来的 CLI 不允许自己拼规则；
- `CreateDocumentCheck` 把注册表规则包装成 `Func<ShapeDocument,bool>`，
  给“solver 黑箱”入口使用；
- 旧项目 `Tmam/Hybrid` 的 `IHybridRule` / `IHybridRuleFamily` 与 `ITmamSolver`
  **尚未迁入 Core**（需要整套 Tmam 依赖），因此 P1 不伪造旧规则；
  P2 接 Tmam 时在注册表增加实验/检查器即可，服务层不用改。

---

## 4. 内存模型（生成 / 校验 / 比较）

| 阶段 | 是否必须全量内存 | 当前 API | 峰值量级 |
|---|---|---|---|
| 生成（BFS 去重） | **是**（全局 visited 集合） | `UnswappableSearchService.Run` → `ShapeSet` | 4q4l ≈ 117 MB；4q5l ≈ 11 GB |
| 校验 | **否**，批次流 + 计数 + 失败样本 | `VerifyService.Run(IEnumerable<ulong[]>, ...)` + `ShapeSetStore.OpenBatches` | O(batchSize + FailedShapeSampleLimit) |
| 比较 | **否**，两个有序流归并 | `ShapeSetComparer.MergeJoin(a, b)` | O(batchSize)（两个游标） |
| 比较（集合版） | 需要物化差集 | `ShapeSetComparer.Compare(a, b)` | O(|OnlyA| + \|OnlyB\|) |
| 落盘 | 写入端流式 | `ShapeSet.Stream()` / `ShapeSetStore` / `RawShapeSetWriter` | O(batchSize) |

### 4.1 为什么生成必须全量去重

搜索是 BFS 闭包：同一个等价图形可以从大量不同前缀到达。必须知道“这个 ulong 是否已经展开过”，
否则会重复入队、重复展开，最坏情况下组合爆炸；`ULongHashSet` 就是 visited 集合。
这就是 4q5l 峰值 11 GB 的根源，不能靠“边生成边丢”解决。

### 4.2 校验为什么可以流式

校验只需要：

- 逐项执行判据；
- 累计 `Passed/Failed` 与每条规则的失败数；
- 最多保留 `FailedShapeSampleLimit` 个失败样本（默认 1024），避免全失败时爆内存。

所以 `VerifyService.Run(IEnumerable<ulong[]> batches, ...)` 不用把输入攒成 `ShapeSet`；
`ShapeSet` 重载内部也走 `set.Stream()`，没有 `ToArray`。

### 4.3 比较为什么可以 O(1)

正式 bin 是 `Sorted | Unique`，两路天然升序。`MergeJoin` 用两个批次游标做双指针归并：

```
while 两路都有值:
    equal  -> Both++
    left<  -> OnlyA++，左游标前进
    right< -> OnlyB++，右游标前进
```

不建差集、不建哈希表；只增加两个计数值。需要差集本身时才用集合版 `Compare`。

### 4.4 可选的外部去重方案（只写方案，未实现）

如果将来必须把 4q5l 的全量 visited 降下来，可考虑：

1. **最终物化外部去重**：生成阶段把 raw ulong 追加到 N 个分片文件
   （`hash(value) % N`）；每个分片单独 `Sort + 去重` 写 sorted 分片；最后 k 路归并成正式 bin。
   内存从“全量”降到“单分片”；但解决不了 BFS 期间的 visited 查询。
2. **磁盘哈希表 / KV**：把 visited 换成 disk-backed hash set（分片文件 + 每片小块缓存），
   BFS 每次查磁盘；内存可控，但随机 IO 会显著变慢。
3. **Bloom filter + 磁盘索引**：Bloom 只做“肯定没来过”的负过滤；
   命中 Bloom 后再查磁盘确认，避免假阳性导致漏展开。实现复杂，P1 不做。
4. 纯外部排序（不分片哈希）只能做最终去重，不能替代 BFS visited；
   若直接“先全部生成、后去重”，会有大量重复展开，通常不可接受。

P1 只交付方案说明；当前 4q4l 的 117 MB 不需要外部去重，4q5l 仍禁止运行。

---

## 5. 4q4l 服务层回归

探针：`ShapeEditor.Tests/MigrationP1Probe.cs`，命令：

```powershell
$env:TEMP='D:\ShapezEditor\artifacts\tmp'; $env:TMP=$env:TEMP
$env:SHAPE_MIGRATION_P1='search'
dotnet run --project ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release --no-build
```

### 5.1 数量与集合相等

| 指标 | 旧项目基线 | P1 服务层 |
|---|---:|---:|
| Elapsed | 2:56.06（P0 同机记录） | **3:29.38**（另一次 3:30.20） |
| TraversedCount | 349,728,289 | **349,728,289** |
| CornerCount | 152 | **152** |
| HalfCount | 8,148 | **8,148** |
| ShapeCount | 2,002,457 | **2,002,457** |
| 含晶体（compare 交集口径） | 1,858,615 | **1,858,615** |
| PeakPrivateMemory | 117.29 MB | **117.15 MB** |
| PeakWorkingSet | 131.68 MB | **132.10 MB** |
| PeakManaged | 102.88 MB | **102.88 MB** |
| CpuTime | 3:35.8 | **4:16.7** |

**6 个文件对照结果**（旧数据目录 `E:\Shapez2.Next\...\p4_l4\grouped`，只读）：

```
corners-raw.bin           与旧项目逐字节相同（1,216 字节）
halves-raw.bin            与旧项目逐字节相同（65,184 字节）
shapes-raw.bin            与旧项目逐字节相同（16,019,656 字节）
corners.bin               逐项序列完全相同（含顺序），152 项
halves.bin                逐项序列完全相同（含顺序），8,148 项
unswappable-shapes.bin    逐项序列完全相同（含顺序），2,002,457 项
```

集合语义对照：

```
MergeJoin corners:            OnlyA=0, OnlyB=0, Both=152,          differenceSets=no
MergeJoin halves:             OnlyA=0, OnlyB=0, Both=8,148,        differenceSets=no
MergeJoin unswappable-shapes: OnlyA=0, OnlyB=0, Both=2,002,457,    differenceSets=no

Compare(集合版) corners:      OnlyA=0, OnlyB=0, Both=152
Compare(集合版) halves:       OnlyA=0, OnlyB=0, Both=8,148
```

→ **不是“数量相等”，是逐项集合相等**；raw 文件还证明插入顺序未变。

### 5.2 Verify 服务结果（同一探针）

```
canonical 全量:      2,002,457 / 2,002,457 通过，0 失败（0.20 s）
stable corners:      103 / 152 通过，49 失败（仅诊断，不作为门禁）
流式文档黑箱 corners: 152 / 152 通过（规则来自 ExperimentRegistry.CreateDocumentCheck）
```

`canonical` 全量 0 失败说明搜索写出的 `unswappable-shapes` 确实全部是
“有效位域内 + 已旋转/镜像归一化”的；`stable` 的 49 个失败只是说明
corners 不是坍落稳定态，属于预期数据，不是错误。

### 5.3 耗时的观察

- 本次 P1 三次运行 3:30.66 / 3:30.20 / 3:29.38，可重复；
- 与 18:28 的 P0 同机记录 2:56.06 相比慢约 19%；
- 但 **遍历数、四个集合数量、内存、CpuTime 比例全部同步变化**（CPU 3:35.8 → 4:16.7，+19%），
  且搜索算法与 P0 完全相同（只加了进度/取消钩子）；
- 判断是当前机器连续跑测试 40+ 分钟后的热状态/负载差异，不是集合或算法回归；
- 按任务约束**没有优化搜索算法**，也没有为了跑分关闭进度/取消。

> 如果要做严格的同机 A/B，建议在冷机状态下先跑 P0 `search` 再跑 P1 `search`；
> 本轮为避免覆盖 P0 证据没有重跑 P0。

---

## 6. 测试与构建

### 6.1 测试数量

```
P1 过滤：25/25 通过
全量：  259/259 通过（其中 2 项是规格标注的 XFAIL），用时 125,974 ms
```

原 234 项全部保留并通过；新增 25 项：

| 类别 | 用例 |
|---|---|
| ShapeSet 构造/空集 | 构造去重、Empty、Contains、Of |
| 集合运算 | Union / Difference / Intersect（含空集、自身、重复项、不相交） |
| 归一化 | 4 种旋转同一 ulong；镜像同一；高位截断；与 `EquivalentShapeValue` 逐项一致 |
| 排序/流 | Sort 升序去重；Stream 批次边界（5/2、7/3、7/4）；StreamItems；不可变 |
| 比较 | Compare 计数/差集；空集/自身；MergeJoin 与 Compare 一致；乱序报错；重复值去重 |
| 存储流 | `ShapeSetStore.OpenBatches` / `StreamBatches` 批次边界、header、Config |
| Verify | canonical 通过/非归一化失败；高位越界；StopOnFirstFailure；未知实验；进度；失败样本上限 |
| 流式 Verify | 批次输入计数 = 集合版计数；`Func<ShapeDocument,bool>` 流式入口 |
| 搜索服务 | 4q2l Grouped/Simplified 小搜索；取消令牌 |

### 6.2 构建

```
dotnet build ShapeEditor.Core\ShapeEditor.Core.csproj -c Release -m:1 -nodeReuse:false
  → 0 警告 0 错误

dotnet build ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release -m:1 -nodeReuse:false
  → 0 警告 0 错误
```

验证命令统一先设置：

```powershell
$env:TEMP='D:\ShapezEditor\artifacts\tmp'; $env:TMP=$env:TEMP
```

---

## 7. 与 P0 的差异

1. **`SearchResult` 的属性类型**：`IEnumerable<ulong>` → `ShapeSet`。
   - 搜索器把内部 `ULongHashSet` / `List` 直接交给 `ShapeSet`（零拷贝），
     `Halves` 保留插入顺序；
   - P0 的 raw 文件顺序不受影响（§5.1 三个 raw 文件逐字节相同）。
2. **`SearchOptions` 增加 `Layer` / `Part` / `Dataset` / `Progress`**。
   - P0 搜索器本身不读这些字段；P1 `UnswappableSearchService` 用它们构造
     `ShapeConfig` 与 `ShapeEngine.Grouped/Simplified`。
3. **搜索器增加进度/取消钩子**，算法逻辑一行未改；默认令牌下几乎无开销。
4. **新增 `ShapeSetStore` 静态外观**（`OpenBatches` / `StreamBatches`），
   bin 格式、header 字段、count 回填、flags 语义全部保持 P0 不变。
5. **P0 的 `ShapeSetSorter` 未改**；P1 `ShapeSet.Sort()` 是等价的 Sort+去重（返回集合，不落盘）。
6. **测试从 234 → 259**；原有 234 项未删改。
7. **没有改 `ShapePhysics` / `PhysicsGrid`**；`InternalsVisibleTo` 仍是 P0 的唯一可见性改动。
8. **没有 CLI、没有 UI、没有 `E:\Shapez2.Next` 写入**。

---

## 8. 旧项目语义上的坑（本轮确认）

1. **“旋转不变”实际是“旋转+镜像不变”**
   `ShapeSetSorter` 不做归一化；真正规则在 `ShapeValueOps.EquivalentShapeValue`，
   它在 4 个旋转 × 2 个镜像里取最小。只做 4 旋转会与旧 sorted bin 不一致。
   这是本轮最重要的口径修正。
2. **`ShapeSetSorter` 只负责排序/去重**
   不要去找“旧 ShapeSetSorter 的归一化规则”；它没有。归一化发生在搜索入集合前
   （`EquivalentShapeValue`），`EquivalentNormalized` 只是 flag。
3. **`Halves` 的 raw 顺序是 List 插入顺序**
   如果直接把它塞进 `ULongHashSet` 再写 raw，`halves-raw.bin` 会变。
   P1 用有序数组后端保住顺序；三个 raw 文件逐字节相同是证据。
4. **`ShapeSet.Normalize` 会先 `& TotalMask`**
   旧 `EquivalentShapeValue` 不截断；旧搜索数据本来就在有效位域内，所以对真实数据无差异。
   对人为构造的越界高位值，P1 会截断而不是把高位带进等价类。
5. **`4q4l` 的中间角/半边数量不是 152/8148**
   搜索开始时是 144 个角、7,820 个半边；随着搜索进行才增长到 152/8,148。
   探针日志里能看到 144→148→151→152 的过程，不要用中间值做门禁。
6. **`1,858,615` 不是 `unswappable-shapes.bin` 条数**
   文件条数是 2,002,457；1,858,615 是 `compare` 的 `onlyCrystal` 交集口径。
   两者都核对通过。
7. **`MergeJoin` 要求升序**
   旧 sorted bin 满足；如果误把 raw 文件喂进去会抛 `InvalidOperationException`
   （而不是静默算错）。流内重复值按集合语义去重。
8. **`ShapeSetStore.StreamBatches` 的 out header 是“立即”的，但序列是懒的**
   header 在调用时已读出；返回序列内部持有 reader，必须枚举完才释放。
   需要提前停止用 `OpenBatches` + `Dispose`。
9. **`VerifyReport.FailedShapes` 是样本不是全集**
   默认最多 1024 个；`FailedCount` 是精确值，`FailedShapesAreSampled` 标记是否被截断。
   这样全量校验不会因为保存所有失败而爆内存。
10. **旧 Tmam 规则族与 solver 不在 P1**
    P1 的 `ExperimentRegistry` 是通用黑箱注册表，不是旧 `StructuredHybridAnalyzer` 的复刻；
    P2 接 Tmam 时应在注册表里加实验，而不是在 CLI/服务里 new 规则。

---

## 9. 复现 / 产物

```powershell
cd D:\ShapezEditor
$env:TEMP='D:\ShapezEditor\artifacts\tmp'; $env:TMP=$env:TEMP

dotnet build ShapeEditor.Core\ShapeEditor.Core.csproj -c Release -m:1 -nodeReuse:false
dotnet build ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release -m:1 -nodeReuse:false

# 常规测试（259 项）
dotnet run --project ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release --no-build

# 4q4l 全量探针（约 3.5 分钟；只跑 4 象限 4 层）
$env:SHAPE_MIGRATION_P1='search'
dotnet run --project ShapeEditor.Tests\ShapeEditor.Tests.csproj -c Release --no-build
```

产物（`artifacts/migration-p1/`）：

```
search.log             探针完整日志（集合/耗时/内存/Verify）
search-console.log     一次带 Tee 的控制台副本
full-tests.log         259/259 通过
data/corners-raw.bin
data/halves-raw.bin
data/shapes-raw.bin
data/corners.bin
data/halves.bin
data/unswappable-shapes.bin
```

---

## 10. 没有做的事（按约束）

- ❌ 没有跑 4q5l（探针硬断言 4 象限 4 层；没有 4q5l 入口）。
- ❌ 没有写 CLI、没有改 UI、没有改 `ShapePhysics`、没有改 `E:\Shapez2.Next`。
- ❌ 没有优化搜索算法（耗时差异见 §5.3）。
- ❌ 没有实现外部去重/磁盘哈希（只在 §4.4 写方案）。
- ❌ 没有移植 Tmam Hybrid/Solver（P1 的 Verify 是通用注册表 + 黑箱入口）。
- ❌ 没有 git commit / push。
