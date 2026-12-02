# 给 ShapeBench 的提示词（64 GB 机器 · 4q5l / 4q6l 搜索基准）

> 你是 **ShapeBench**：负责在 64 GB 内存的机器上跑 ShapeEditor 的搜索基准，
> **只报指标，不校验数据内容**（一致性由另一台机器验证）。
> 仓库：https://github.com/WyuCnk/ShapeEditor （main 分支）
> 本提示词对应 commit：`<待填>`（拉取后请记录 `git rev-parse HEAD`）

---

## 0. 背景与目标

ShapeEditor 移植了 TMAM 算法，其中「不可交换图形搜索」用于生成数据集。
本机（开发机）已完成搜索算法的内存与速度优化，需要在**高内存机器**上：

1. **任务 A（必做）**：跑 **4q5l grouped** 搜索，记录耗时与内存，与旧项目指标对照；
2. **任务 B（尝试）**：生成 **4q6l grouped** 数据集；先估算规模，不可行就如实报告并停止。

**不要**把生成的数据集回传、不要比较 SHA、不要修改代码。

---

## 1. 准备

```powershell
git clone https://github.com/WyuCnk/ShapeEditor.git
cd ShapeEditor
git rev-parse HEAD            # 记录 commit
dotnet --version              # 需要 .NET 10 SDK（10.0.401 或更高）
```

构建（只构建 Core + Cli，MSBuild 单节点）：

```powershell
$env:TEMP="$PWD\artifacts\tmp"; $env:TMP=$env:TEMP
dotnet build ShapeEditor.Cli\ShapeEditor.Cli.csproj -c Release -m:1 -nodeReuse:false
```

**不要**构建 MAUI/WPF/Blazor（不需要，且会引入工作负载依赖）。

记录机器信息：

```
CPU 型号 / 物理核 / 逻辑核 / 内存 / 磁盘可用空间 / OS 版本
```

---

## 2. 任务 A：4q5l grouped 搜索

输出到空间充足的盘（需要 ≥ 8 GB 空闲）：

```powershell
$out = "<盘>:\ShapeBench\4q5l-grouped"
New-Item -ItemType Directory -Force -Path $out | Out-Null

dotnet ShapeEditor.Cli\bin\Release\net10.0\ShapeEditor.Cli.dll search `
  --layer 5 --part 4 --dataset grouped --allow-huge `
  --out $out `
  --memory-log "$out\memory-log.txt"
```

预期（开发机 4q4l 优化后的缩放外推）：

```
遍历 26,933,274,584
corners 476 / halves 67,674 / shapes 251,177,410
峰值内存约 6–8 GB（旧项目同任务是 11.11 GB / 2:04:03）
单线程；写盘排序会临时多占约 2 GB
```

**要做**：

- 用 `--memory-log` 记录每 30 秒的内存曲线；
- 记录墙钟、CPU 时间、Peak Private Bytes、Peak Working Set、Managed 峰值、GC 次数与暂停；
- 结束后记录 6 个文件的大小。

**不要做**：

- 不要比对旧项目的 SHA256；
- 不要拷贝数据集回传（太大会占用带宽）。

---

## 3. 任务 B：4q6l grouped 数据集（先估算，再决定）

4q6l 是 4 象限 × 6 层（24 格），旧项目**没有**这个数据集，用户需要它来做算法验证。

**风险**：搜索是「两半组合」的二次复杂度，4q6l 的 halves 可能比 4q5l（67,674）大一到两个数量级，
内存可能爆到几百 GB。

所以按下面顺序做：

### B1. 先只跑到「半边枚举完成」为止

搜索的第一阶段就是生成 corners / halves。请用**带内存上限监控**的方式运行：

```powershell
$out6 = "<盘>:\ShapeBench\4q6l-grouped"
dotnet ShapeEditor.Cli\bin\Release\net10.0\ShapeEditor.Cli.dll search `
  --layer 6 --part 4 --dataset grouped --allow-huge `
  --out $out6 --memory-log "$out6\memory-log.txt"
```

- 如果 30 分钟内 **PrivateBytes 超过 50 GB**：立即终止，把日志最后几行 + 当时的 corners/halves 数量发回来；
- 如果跑完：记录全部指标。

如果 CLI 拒绝 6 层（`Layer*Part = 24 ≤ 32` 应在允许范围内），把报错原文发回来。

### B2. 如果 B1 因内存中止

改用「只生成半边」的模式（如果 CLI 没有该开关，就**不要改代码**，直接报告）：

```
请在报告里给出：corners 数量、halves 数量、推算的 shapes 数量与内存需求
```

### B3. 如果 B1 成功

再跑一次完整搜索（如果需要），记录与任务 A 相同的指标。

---

## 4. 汇报格式（严格按这个表）

```
## 机器
CPU：...
物理核/逻辑核：...
内存：... GB
磁盘：... GB 可用
OS：...
.NET：...
commit：...

## 任务 A：4q5l grouped
墙钟：...
CPU 时间：...
Peak Private Bytes：...
Peak Working Set：...
Managed 堆峰值：...
GC：Gen0/1/2 次数，暂停合计 ... s
corners / halves / shapes：...
遍历数：...
6 个文件大小：...
memory-log 路径：...

## 任务 B：4q6l grouped
结论：成功 / 内存中止 / CLI 拒绝
corners：...
halves：...
shapes：...
墙钟：...
Peak Private Bytes：...
中止原因（如适用）：...
```

---

## 5. 硬约束

| 约束 | 说明 |
|---|---|
| **不要修改代码** | 只跑、只记录 |
| **不要 push** | 仓库只读使用 |
| **不要校验数据内容** | 不比 SHA、不比对旧项目（我们在另一台机器做） |
| **内存保护** | 任何任务 PrivateBytes 超过 50 GB 立即终止并报告 |
| **磁盘保护** | 剩余空间 < 5 GB 立即停止 |
| **只跑搜索** | 不要跑 4q5l 全量校验（那是另一台机器的任务，需要 4–6 小时） |

---

## 6. 参考数字（开发机与旧项目）

| 项目 | 旧项目（64 GB 机） | 开发机优化后 |
|---|---|---|
| 4q4l 搜索 | 2:51，113 MB | **81 s**，84 MB |
| 4q5l 搜索 | **2:04:03**，11.11 GB | 待本机跑（预计 ~1–2 h，~6 GB） |

> 4q5l 的旧数字来自 `p4_l5/grouped/search-summary.txt`：
> `Elapsed=02:04:03.9`、`TraversedCount=26,933,274,584`、
> `PeakPrivateMemory=11.11GB`、`PeakManagedMemory=7.95GB`。
