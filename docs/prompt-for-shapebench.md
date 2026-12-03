# 给 ShapeBench 的提示词：搜索基准对比（哈希单线程 vs 位集+并行）

> 你是 **ShapeBench**，在 64 GB 内存的机器上跑 ShapeEditor 的搜索基准。
> **只跑实验、只报性能指标**；不改代码、不 push、不校验输出一致性（一致性已在开发机验证过）。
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

## 3. 不需要做的一致性校验

输出一致性已经在开发机验证过（哈希串行 与 位集并行：排序后的 `unswappable-shapes.bin` 逐字节一致，
4q5l 只有 `shapes-raw` 顺序不同）。**那边不需要再比对文件哈希**。

只需要记录一次**计数**做合理性核对：

```
遍历数 / corners / halves / shapes
```

与开发机相同即可（不同就说明跑错了，直接报告）。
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
| 模式 | 墙钟 | CPU | Peak Private | Peak WS | Managed | GC 暂停 | visited |
| hash-serial | | | | | | | |
| bitset-par8 | | | | | | | |

## 4q5l（251,177,410 条）
| 模式 | 墙钟 | CPU | Peak Private | Peak WS | Managed | GC 暂停 | visited |
| hash-serial | | | | | | | |
| bitset-par8 | | | | | | | |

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
| 说明 | 基线 | 更快更省内存 | 基线 | 更快更省内存 |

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
