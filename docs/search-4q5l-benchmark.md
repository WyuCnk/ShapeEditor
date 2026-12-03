# 4q5l grouped 搜索 · 本机复现记录

> 2026-12-03。本机（Windows，i7-2600 级别，16 GB）用 ShapeEditor.Cli 重跑 4q5l grouped 搜索，
> 与旧项目 `E:\Shapez2.Next\...\data\p4_l5\grouped` 逐字节对比。

## 命令

```powershell
ShapeEditor.Cli.exe search --layer 5 --part 4 --dataset grouped --allow-huge `
  --out D:\ShapezEditor\artifacts\search-4q5l `
  --memory-log D:\ShapezEditor\artifacts\search-4q5l\memory-log.txt
```

## 结果

| 项 | 本机 | 旧项目（i7-11700K / 32 GB） |
|---|---:|---:|
| 遍历数 | **26,933,274,584** | 26,933,274,584 |
| corners | 476 | 476 |
| halves | 67,674 | 67,674 |
| shapes | **251,177,410** | 251,177,410 |
| 墙钟（搜索） | 02:43:46 | 02:04:03 |
| 墙钟（含落盘） | 02:44:57 | — |
| CPU 时间 | 02:42:59 | — |
| Peak Private（搜索） | 9.51 GB | 11.11 GB |
| Peak Private（含落盘） | 10.17 GB | — |
| Peak Working Set | 7.41 / 9.29 GB | 10.07 GB |
| Managed 峰值 | 8.15 / 10.02 GB | 7.95 GB |
| GC | Gen0=55 / Gen1=21 / Gen2=5，暂停 0.708 s | — |

## 6 文件 SHA256：**全部与旧项目一致**

```
corners-raw.bin          一致
corners.bin              一致
halves-raw.bin           一致
halves.bin               一致
shapes-raw.bin           一致
unswappable-shapes.bin   一致
```

> 包括 `shapes-raw.bin`（2.0 GB）与 `halves-raw.bin` 的**顺序**都一致。
> 说明优化后的搜索（去分配、合并 queueSet、旋转复用、fastmod 等）在 4q5l 上
> 与旧实现逐字节等价——不只是集合相同。

## 结论

1. 4q5l 数据集可在本机完整复现，**2 小时 44 分、峰值 9.5 GB**；
2. 旧机器快 32%（CPU 新两代），但内存高 14%；
3. 搜索优化（4q4l 2.11×）在 4q5l 上主要体现在内存与分配上，墙钟受单线程与算法固有遍历量限制。

---

## 位集 + 并行 8 线程（同一数据集）

命令：

```powershell
ShapeEditor.Cli.exe search --layer 5 --part 4 --dataset grouped --allow-huge `
  --bitset --parallel 8 --out <dir2> --memory-log <dir2>\memory-log.txt
```

### 结果对比

| 指标 | 哈希单线程 | 位集 + 并行8 | 倍数 |
|---|---:|---:|---:|
| 墙钟（搜索） | 02:43:46 | **01:29:51** | **1.83×** |
| 墙钟（含落盘） | 02:44:57 | 01:30:43 | 1.82× |
| CPU 时间 | 02:42:59 | 03:17:48 | 并行更耗 CPU |
| Peak Private（搜索） | 9.51 GB | **6.77 GB** | 0.71× |
| Peak Private（含落盘） | 10.17 GB | 8.66 GB | 0.85× |
| Peak Working Set | 7.41 / 9.29 GB | 6.60 / 8.05 GB | — |
| Managed 峰值 | 8.15 / 10.02 GB | 6.05 / 7.89 GB | 0.74× |
| GC 暂停 | 0.708 s | 5.342 s | 并行分配更多 |
| **visited 占用** | **3.01 GB** | **937.94 MB** | **0.31×** |
| 集合合计 | 4.93 GB | 2.83 GB | 0.57× |
| 遍历数 / halves / shapes | 26,933,274,584 / 67,674 / 251,177,410 | 完全相同 | — |

### 文件对比

| 文件 | 结果 |
|---|---|
| corners-raw.bin | 一致 |
| corners.bin | 一致 |
| halves-raw.bin | 一致 |
| halves.bin | 一致 |
| **shapes-raw.bin** | **顺序不同**（位集顺序日志超预算，按升序写出） |
| unswappable-shapes.bin | 一致 |

> `shapes-raw.bin` 仅顺序不同；正式输出 `unswappable-shapes.bin`（排序后）逐字节一致。
> 排序后的集合与哈希单线程完全相同。

### 结论

1. **墙钟 1.83×**（8 线程只跑出约 2.2 核的效率，瓶颈是串行 Enqueue/Combinable）；
2. **visited 内存降到 31%**（3.01 GB → 938 MB），整体峰值降到 71%；
3. 排序后的输出与哈希单线程**逐字节一致**；
4. 代价：GC 暂停从 0.7 s 增到 5.3 s（并行分配多）。