# 给 ShapeBench 的提示词：搜索基准对比（哈希单线程 vs 位集+并行）

> 你是 **ShapeBench**，在 64 GB 内存的机器上跑 ShapeEditor 的搜索基准。
> **只跑实验、只报指标**；不改代码、不 push、不比对旧项目数据集。
> 仓库：https://github.com/WyuCnk/ShapeEditor
> 本提示词对应提交：`1b1e5e5`（拉取后记录 `git rev-parse HEAD`）

---

## 0. 任务

在**同一台机器**上，对 **4q4l** 和 **4q5l** 各跑两种模式，记录耗时/内存/输出一致性：

| 模式 | 命令参数 |
|---|---|
| A. 哈希单线程 | 默认（不加 `--bitset` / `--parallel`） |
| B. 位集 + 并行 8 | `--bitset --parallel 8` |

**每种模式跑完都要记录**：墙钟、CPU 时间、Peak Private、Peak Working Set、
Managed 峰值、GC 次数与暂停、visited 占用、遍历数、corners/halves/shapes 数量、6 个文件 SHA256。

---

## 1. 准备

```powershell
git clone https://github.com/WyuCnk/ShapeEditor.git
cd ShapeEditor
git rev-parse HEAD
dotnet --version          # 需要 .NET 10 SDK

$env:TEMP="$PWD\artifacts\tmp"; $env:TMP=$env:TEMP
dotnet build ShapeEditor.Cli\ShapeEditor.Cli.csproj -c Release -m:1 -nodeReuse:false
```

记录机器信息：CPU 型号 / 物理核 / 逻辑核 / 内存 / 磁盘 / OS 版本。

**只构建 Core + Cli**，不要构建 MAUI/WPF/Blazor。

---

## 2. 四组实验（一次只跑一组，跑完再跑下一组）

输出目录任选空间充足的盘（4q5l 每组约 4.5 GB，两组共约 9 GB）。

### A1. 4q4l 哈希单线程

```powershell
ShapeEditor.Cli.exe search --layer 4 --part 4 --dataset grouped `
  --out D:\run\4q4l-hash
```

### B1. 4q4l 位集 + 并行 8

```powershell
ShapeEditor.Cli.exe search --layer 4 --part 4 --dataset grouped `
  --bitset --parallel 8 --out D:\run\4q4l-bp
```

### A2. 4q5l 哈希单线程

```powershell
ShapeEditor.Cli.exe search --layer 5 --part 4 --dataset grouped --allow-huge `
  --out D:\run\4q5l-hash --memory-log D:\run\4q5l-hash\memory-log.txt
```

### B2. 4q5l 位集 + 并行 8

```powershell
ShapeEditor.Cli.exe search --layer 5 --part 4 --dataset grouped --allow-huge `
  --bitset --parallel 8 --out D:\run\4q5l-bp --memory-log D:\run\4q5l-bp\memory-log.txt
```

> 4q5l 哈希单线程峰值约 9–10 GB，位集并行约 7–9 GB。64 GB 机器足够。

---

## 3. 输出比对（每组跑完立刻做）

对 A 与 B 的输出目录（`<out>\<dataset>\`）逐文件算 SHA256：

```
corners-raw.bin / corners.bin / halves-raw.bin / halves.bin
shapes-raw.bin / unswappable-shapes.bin
```

期望：

- **4q4l**：6 个文件**全部一致**（位集顺序日志装得下）；
- **4q5l**：`shapes-raw.bin` **可能顺序不同**（位集顺序日志超预算），
  其余 5 个一致；`unswappable-shapes.bin`（排序后）必须一致。

如果不一致，报告差异（文件名 + 两个哈希 + 文件大小）。

---

## 4. 汇报格式（严格按表）

```
## 机器
CPU：
物理核 / 逻辑核：
内存：GB
磁盘：GB 可用
OS：
.NET：
commit：

## 4q4l（约 200 万条）
| 模式 | 墙钟 | CPU | Peak Private | Peak WS | Managed | GC 暂停 | visited | 6 文件 SHA |
| hash-serial | | | | | | | | |
| bitset-par8 | | | | | | | | |

## 4q5l（251,177,410 条）
| 模式 | 墙钟 | CPU | Peak Private | Peak WS | Managed | GC 暂停 | visited | 6 文件 SHA |
| hash-serial | | | | | | | | |
| bitset-par8 | | | | | | | | |

## 一致性
4q4l：6/6 一致？ 不一致的文件：
4q5l：一致的 5 个？ shapes-raw 是否顺序不同：

## 计数核对
遍历数 / corners / halves / shapes（两种模式是否一致）

## 备注
（异常、失败、内存告警等）
```

---

## 5. 参考数据（开发机，i7-2600 级 / 16 GB）

只能用来判断数量级是否合理，不要作为必须匹配的目标。

| 项 | 4q4l 哈希 | 4q4l 位集并行 | 4q5l 哈希 | 4q5l 位集并行8 |
|---|---:|---:|---:|---:|
| 墙钟 | 1:43 | 0:55 | 2:43:46 | 1:29:51 |
| Peak Private | 83 MB | 107 MB | 9.51 GB | 6.77 GB |
| visited | 24 MB | 8.5 MB | 3.01 GB | 938 MB |
| 6 文件 SHA | 基线 | 全一致 | 基线 | 5 一致 + shapes-raw 顺序不同 |

---

## 6. 硬约束

| 约束 | 说明 |
|---|---|
| 不要改代码 | 只跑、只记录 |
| 不要 push | 仓库只读 |
| 一次只跑一组 | 不要并行跑多组实验 |
| 内存保护 | Peak Private > 24 GB 立即中止并报告 |
| 磁盘保护 | 剩余 < 10 GB 停止 |
| 不跑校验 | 4q5l 全量校验由另一台机器负责 |

---

## 7. 完成后

把上面的汇报表格原样发回来（不要自己下结论，只报数字）。
