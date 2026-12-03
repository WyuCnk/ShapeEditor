# 固定尺寸结构体网格（Struct Grid）方案 · 严谨性分析

> 2026-12-02。讨论稿，未改代码。
> 背景：放弃 ulong 化（位运算技巧难以严格证明一致），改为在对象模型内提速。
> 本文评估「用固定尺寸结构体网格替代 `ShapeDocument`」能否**在保证严谨性的前提下降本增效**。

---

## 1. 三种方案的本质区别

| 方案 | 实现份数 | 一致性保障 | 预期提速 | 风险 |
|---|---|---|---|---|
| **A. ulong 位运算** | 2 份（对象 + 位） | 需要「局部规则穷举 + 组合引理」 | 3–5× | 高（位序、掩码、归一化） |
| **B. 结构体网格（平行实现）** | 2 份（对象 + 结构体） | 同 A（仍要证明两份等价） | 3–5× | 中高 |
| **C. 泛型内核 + 可插拔存储** | **1 份算法** + 2 份存储 | **只证存储（极小）** | 1.5–2.5× | **低** |
| **D. 只改 ShapeDocument 存储** | 1 份 | 构造上等价 | 1.2–1.5× | 很低 |

关键结论：

> **「结构体网格」本身不带来严谨性**——如果它是一份平行实现，证明负担和 ulong 一样。
> 严谨性来自 **「算法只写一份，存储可替换」**（方案 C）。

---

## 2. 方案 C：泛型内核 + 可插拔存储

### 2.1 结构

```csharp
// 单元格：类型 + 形状码 + 颜色（与 ShapeCell 字段一一对应）
public struct Cell { public CellKind Kind; public char Code; public char Color; }

// 存储抽象：只读索引 + 写入 + 克隆 + 尺寸
public interface IGrid<T> where T : struct, IGrid<T>
{
    int Layers { get; }
    int Parts { get; }
    Cell Get(int z, int q);
    void Set(int z, int q, Cell cell);
    T Clone();
}

// 物理内核：只写一次
public static class Physics<T> where T : struct, IGrid<T>
{
    public static T Collapse(T grid) { ... }   // 与现有 ShapePhysics 逐行同构
    public static (T West, T East) Cut(T grid, int rotation) { ... }
    public static T Pin(T grid) { ... }
    public static T Stack(T lower, T upper) { ... }
}
```

两个后端：

```csharp
// 参考后端：包住现有 ShapeDocument（行为完全不变）
public struct DocGrid : IGrid<DocGrid>
{
    private ShapeDocument _doc;
    public Cell Get(int z, int q) => _doc[z, q].ToCell();
    ...
}

// 快速后端：固定 20 格（5×4）内联存储，无堆分配
[InlineArray(20)]
public struct CellBuffer { private Cell _cell; }

public struct Grid20 : IGrid<Grid20>
{
    private CellBuffer _cells;
    public Cell Get(int z, int q) => _cells[z * 4 + q];
    ...
}
```

### 2.2 为什么这是严谨的

**引理 1（存储等价）**：`Grid20` 与 `DocGrid` 对同一个 `(z,q)` 返回/写入同一个 `Cell`。

- 索引公式 `z * Parts + q`，两种存储相同；
- `Cell` 字段一一对应（`Kind/Code/Color`）；
- 证明方式：**穷举验证**（每个后端 20 格 × 4 种类型 × 写入/读出 = 常数级），或直接由代码结构看出（一行索引）。

**引理 2（算法唯一）**：`Physics<T>` 的 IL 对 `T = DocGrid` 与 `T = Grid20` 是**同一份泛型代码**，
只有 `Get/Set/Clone` 的调用被替换。

- JIT 对 `where T : struct` 的单态泛型做特化，不产生虚调用；
- 若两个后端满足引理 1，则 `Physics<Grid20>` 与 `Physics<DocGrid>` 输出相同（结构归纳）。

**引理 3（参考后端不变）**：`DocGrid` 直接读写 `ShapeDocument`，`Physics<DocGrid>` 与现有 `ShapePhysics` 逐行同构 ⇒ 参考行为不变。

⇒ **一致性从「证明两套算法等价」降级为「证明两套存储等价」**，后者是常数级、可穷举的小命题。

### 2.3 性能从哪来

| 来源 | 说明 |
|---|---|
| 去堆分配 | 每条记录不再 `new ShapeDocument` + 内部数组；`Grid20` 是 60 字节栈上值 |
| 去间接寻址 | 内联数组 + 常量索引，JIT 可全部内联 |
| 缓存局部性 | 20 格连续内存，远好于 `ShapeCell[,]` |
| 去虚调用 | 单态泛型 + `AggressiveInlining` |

预期：**1.5–2.5×**，具体取决于 `ShapePhysics` 内部有多少分配/间接。

比 ulong 慢（ulong 是位并行），但**不需要证明任何位运算**。

---

## 3. 方案 B（平行结构体实现）为什么不推荐

如果不动现有 `ShapePhysics`，另写一份 `StructPhysics`：

- 两份算法，任何一行写错都会产生差异；
- 证明负担 = ulong 方案：局部规则穷举 + 组合引理 + 搜索候选集等价；
- 性能上并没有比方案 C 更快（都受限于同样的循环结构）；
- 唯一好处是「不动老代码」——但这个好处会被证明成本吃掉。

---

## 4. 方案 D（只改 `ShapeDocument` 存储）作为廉价替代

不改算法，只把 `ShapeDocument` 内部的 `ShapeCell[,]` 换成分块/内联存储：

- 一份实现，构造上等价（只改字段布局）；
- 收益仅来自"少一次数组分配 + 更好局部性"，预计 **1.2–1.5×**；
- 改动面小（一个类内部），风险极低。

如果只想稳，选 D；如果要 2× 以上，选 C。

---

## 5. 实施步骤（方案 C）

### 阶段 1：抽出 `IGrid` + `DocGrid`

- `Physics<DocGrid>` 与现有 `ShapePhysics` 逐行对照重写（**不是新算法**，是同一算法的泛型化）；
- 验收：现有 303 项测试全过（`ShapePhysics` 保留为薄封装，内部调 `Physics<DocGrid>`）。

### 阶段 2：实现 `Grid20`

- `[InlineArray(20)]`，索引 `z*4+q`；
- 验收：与 `DocGrid` 的 `Get/Set` 穷举一致（20×4 组合）；
- `Physics<Grid20>` 与 `Physics<DocGrid>` 在 20k/1M 上逐条比对配方与判定。

### 阶段 3：热路径切换

- Solver4 / Replay 走 `Grid20`；
- `ShapeDocument` 只在入口/出口与报告转换；
- 验收：判定指纹与内容指纹不变；吞吐对比。

### 阶段 4（可选）：多规格

- `Grid20` 是 5×4 专用；其它规格（4×4、6×4）用 `CellBuffer` 的不同长度或一个 `GridN` 加尺寸字段；
- 因为算法是泛型，这里只多几个存储类型。

---

## 6. 严谨性检查清单

| 检查 | 方式 |
|---|---|
| 存储索引公式 | `z*Parts+q`，两后端相同（代码审查） |
| `Cell` 字段映射 | 穷举 4 类型 × 20 格 |
| 泛型内核唯一 | 代码审查（`Physics<T>` 只有一份） |
| 参考后端不变 | 303 项测试 + 4q4l/120 条指纹 |
| 快速后端等价 | 20k/1M 配方逐条比对（迁移期做，之后可只留测试） |
| 证书回放 | 保留（对象物理） |

---

## 7. 风险与代价

| 风险 | 说明 | 缓解 |
|---|---|---|
| 泛型代码膨胀 | 2 个实例化 | 可接受 |
| `InlineArray` 兼容性 | .NET 8+；我们是 .NET 10 | 无 |
| `ShapePhysics` 重构引入 bug | 泛型化时手滑 | 303 项测试 + 指纹 |
| 收益不及预期 | 若分配不是瓶颈，只有 1.3× | 先做分阶段计时再决定 |

---

## 8. 结论

> **方案 C 能把一致性证明从「两套算法等价」降到「两套存储等价」**，
> 后者是常数级、可穷举的小命题；
> 性能预期 1.5–2.5×，不是 ulong 的 3–5×，但**没有位运算的证明负担**。
>
> 若只需要 1.3×，方案 D（只改 `ShapeDocument` 存储）更省事。
