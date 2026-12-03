# 给主智能体的提示词：P0 地基（Shapez2.Next → ShapeEditor 迁移）

> 设计见 `shapez2next-migration-design.md`。**本轮只做 P0**，不写 CLI、不改 UI、不动现有算法。
> 源码在 `E:\Shapez2.Next`（**只读，不要修改它**）。

---

## ⚠️ 两条硬性警告

```
1. 迁移完成后只允许跑【4 象限 4 层】的搜索。
   【绝对不要跑 4 象限 5 层】—— 它会吃 11 GB 内存，机器会爆。
2. 不要修改 E:\Shapez2.Next 里的任何文件。只读、只拷贝。
```

---

## 任务 1：搬基础设施（纯拷贝，自包含）

从 `E:\Shapez2.Next\Shapez2.Core` 拷到 `D:\ShapezEditor\ShapeEditor.Core`：

```
Bitwise\*.cs            → ShapeEditor.Core\Bitwise\
Collections\*.cs        → ShapeEditor.Core\Collections\
Engine\*.cs             → ShapeEditor.Core\Engine\
Encoding\ShapeCodec.cs  → ShapeEditor.Core\Bitwise\ShapeCodec.cs
Config\ShapeConfig.cs   → ShapeEditor.Core\Engine\ShapeConfig.cs
Enums\*.cs              → ShapeEditor.Core\Engine\Enums\
Models\Shape.cs         → 【不要直接拷】见任务 2
```

**要求**：

```
· 只改 namespace（Shapez2.Core.* → ShapeEditor.Core.*）
· 不改任何逻辑、不改字段名
· obj/ 目录不要拷
· 保持 ulong 位编码与掩码常量逐位不变（这是 2 GB 数据的兼容基础）
```

---

## 任务 1.5：`ShapeBridge`（两套表示互转）

`Shapez2.Core.Models.Shape` 与我们的 `ShapeDocument` 是两套表示，需要桥接：

```csharp
// ShapeEditor.Core/Bitwise/ShapeBridge.cs
public static class ShapeBridge
{
    public static ulong ToValue(ShapeDocument shape, ShapeConfig config);
    public static ShapeDocument ToDocument(ulong value, ShapeConfig config);
    public static string ToShortCode(ulong value, ShapeConfig config);
    public static ulong FromShortCode(string code, ShapeConfig config);
}
```

单测：

```
① 往返：1000 个随机 ulong → ToDocument → ToValue ⇒ 必须等于原值
② 短代码往返：code → FromShortCode → ToShortCode ⇒ 逐字符相等
③ 用 10 个已有回放样例（如 `--P-P-P-:CuP---Cu:--P-CuCu:crP---Cu:crCu----`）
   确认转换后图形与我们的短代码表示逐格一致
```

> ⚠️ 编码顺序（象限顺时针/逆时针、层的方向、颜色位）是最容易出错的地方，
> 单测 ① ② 必须过。

---

## 任务 2：**校准位运算物理引擎**（以 Core 的 `ShapePhysics` 为基准）

### 2.1 定位

迁移项目里的物理逻辑（`ShapeEngine.Collapse/Operations/Support/Grouping`）是**位运算压缩版**，
为搜索提速、牺牲可读性，**且已知有问题**。Core 里的 `ShapePhysics` 是**校准过的基准**。

```
❌ 不要把两套合成一套通用实现
✅ 两套并存：Physics = 裁判；Engine = 快速实现，校准到与 Physics 逐位一致
```

### 2.2 校准方法：差分测试

**语料**（用旧项目已跑出的真实数据，不要随机）：

```
p4_l4\grouped\corners.bin              152 个
p4_l4\grouped\halves.bin             8,148 个
p4_l4\grouped\unswappable-shapes.bin 1,858,615 个
```

**对每个图形、每种操作，两边各跑一次，逐格比对**：

| 操作 | Core（基准） | Engine（待校准） |
|---|---|---|
| 坍落 | `ShapePhysics.Collapse` | `ShapeEngine.CollapseValue` |
| 半破 | `ShapePhysics.Cut` | `ShapeEngine.CutValue` |
| 顶针 | `ShapePhysics.Pin` | `ShapeEngine.PinValue` |
| 堆叠 | `ShapePhysics.Stack` | `ShapeEngine.QuickStackWithEmptyValue` |

**外加三个派生量**（压缩实现最容易在这三处出错）：

```
· 粘连组划分（Grouped 与 Simplified 两种模式都要比）
· 支撑判定 SupportResult
· 结晶 Crystallize
```

### 2.3 六个高风险点（逐个确认）

```
① 落点：每片在本列向下找落点，不穿过固定格/已落格
② 下落中新产生的侧向接触【不合并】—— Core 已校准，位运算版极易写成合并
③ 顶针：删掉【触顶的晶体融合组整组】，不是只删那一格
④ 顶针：针按【删除前】的底层掩码补
⑤ 半破：跨缝的晶体融合组先识别、整组删
⑥ 交换：拼合后【不再结算】重力
```

### 2.4 处理原则

```
· Engine 与 Core 不一致 ⇒ 改 Engine
· 若发现 Core 也有问题 ⇒ 只记录到报告，【不要自行改 Core】
  （Core 服务 Web/Wpf/Maui 三端，改动需单独评审）
```

### 2.5 验收

```
· 1,858,615 个语料图形 × 4 种操作 = 743 万次比对，差异数必须为 0
· 若无法一次跑完，允许分片（每片 10 万），但最终必须全覆盖
· 报告里给出：语料规模、比对次数、差异数（应为 0）、
  以及每个高风险点的结论（"引擎此处正确/已修正"）
```

---

## 任务 3：`ShapeSetStore`（bin 读写，格式必须兼容）

从 `E:\Shapez2.Next\Shapez2.Tools\ShapeSetIO` 拷到 `ShapeEditor.Core\Storage\`：

```
ShapeSetHeader.cs / ShapeSetFlags.cs / ShapeSetBinReader.cs / ShapeSetBinWriter.cs
RawShapeSetReader.cs / RawShapeSetWriter.cs / ShapeSetSorter.cs
```

**格式必须与旧项目完全一致**——现有 `data` 目录里有 2 GB 已跑好的数据，不能作废。

---

## 任务 4：兼容性验证（**本轮的硬门禁**）

用旧项目已产出的文件做基准（在 `E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data`）：

```
读 p4_l4\grouped\corners.bin          （1.2 KB）
读 p4_l4\grouped\halves.bin           （65 KB）
读 p4_l4\grouped\unswappable-shapes.bin（16 MB）
```

**必须逐项相等**：

```
· corners 数量 = 152
· halves  数量 = 8,148
· shapes  数量 = 1,858,615（排序 + 等价归一化 + OnlyCrystal 之后的唯一值）
· 逐项比对：两套 reader 读同一文件 → 序列完全相同（含顺序）
```

---

## 任务 5：跑一次 4 象限 4 层全量搜索

**只跑 4q4l**（见顶部警告）。

基线（旧项目实测，用于对比）：

| 指标 | 旧项目 |
|---|---|
| Elapsed | **1 分 06 秒** |
| TraversedCount | 349,728,289 |
| CornerCount | 152 |
| HalfCount | 8,148 |
| RawShapeCount（统计值） | 2,002,457 |
| 排序后唯一 shapes | 1,858,615 |
| PeakPrivateMemory | **118 MB** |
| PeakWorkingSet | 138 MB |

**验收**：

```
① 结果集合与旧项目【完全相等】（不是数量相等，是逐项集合相等）
② 耗时 ≤ 2 分钟（旧 66 s，允许 2 倍余量）
③ 峰值内存 ≤ 300 MB（旧 118 MB）
④ corners=152 / halves=8148 / shapes=1,858,615 全对得上
```

---

## 任务 6：推送

**只有任务 4、5 全部通过才可以推送 GitHub。**

```
推送内容：
  · ShapeEditor.Core/Bitwise、Collections、Engine、Storage
  · ShapeBridge + 单测
  · 一份 docs/migration-p0-report.md（写清：耗时、内存、四项数量、集合是否完全相等）

提交信息建议：
  feat(core): migrate bitwise engine + shapeset storage from Shapez2.Next (P0)
```

**不通过就不要推**，把差异贴出来。

---

## 交付报告（必须逐项回答）

```
1) 物理校准：语料多少、比对多少次、差异数（必须 0）
2) 六个高风险点各自的结论（引擎此处正确 / 已修正 / 引擎与 Core 谁对）
3) 有没有发现 Core 自己的问题（只记录，不修改）
4) 四个基线数量对不对（152 / 8148 / 1858615）
5) 集合是否【完全相等】（逐项比对，不是数量比对）
6) 耗时 / 峰值内存 vs 旧项目（66 s / 118 MB）
7) 是否已推送（是/否 + commit hash）
8) 编码层面有没有坑（单元格顺序、颜色位、掩码差异）
```

---

## 附：不要做的事

```
✗ 不要跑 4q5l（11 GB 会爆）
✗ 不要修改 E:\Shapez2.Next
✗ 不要把两套物理合成一套通用实现
✗ 不要修改 Core 的 ShapePhysics（发现它有问题只记录）
✗ 不要顺手写 CLI 或改 UI（那是 P1/P2）
✗ 不要优化搜索算法（先保证一致，再谈优化）
✗ 不要删 Tests 里的现有入口（P3 再做）
```
