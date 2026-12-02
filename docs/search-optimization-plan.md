# 搜索优化实施方案：分层位集 visited + 并行 BFS

> 2026-12-02。**排队中**：等 4q5l 全量校验（正在跑）与高度放开任务完成后再开工。
> 参考：`docs/search-inspiration-from-cpp-solver.md`、`E:\ShapeBench-refs\shapez2-solver`。

---

## 1. 目标

| 指标 | 现在 | 目标 |
|---|---:|---:|
| 4q4l 搜索 | 81 s（单线程） | **15–20 s** |
| 4q5l 搜索 | ~1–2 h，3.2 GB visited | **25–35 min，~0.6 GB visited** |
| 4q4l 输出 | 6 文件 SHA 固定 | 串行模式保持 SHA；并行模式改为集合相等 |

---

## 2. 改动 A：分层位集 visited

### 现状

```csharp
ULongHashSet _shapes;   // 9 B/槽；4q5l 3.2 GB
```

### 目标结构

```csharp
// 键空间：4q5l 的有效位 ≤ 40 bit（2 bit/格 × 20 格）
// 分层 trie：<8,8,8,8,8> 五层，每层 fanout 256
// 层 0..3 是"是否存在"的位图（1 bit/节点），层 4 是叶子位
sealed class HierarchicalBitset
{
    ulong[] _root;               // 256 × 256 = 64K 个中层节点按需分配
    // 或：分段数组，每段 2^13 bit，段按前缀索引
    bool TryAdd(ulong value);    // CAS 置位，返回是否新值
    bool Contains(ulong value);
    long Count { get; }
}
```

要点：

- **只对用到的前缀分配**（4q5l 的 251M 个值会占满大部分前缀，但仍然远小于哈希表）；
- 估算：251M 值 / 8 bit ≈ 32 MB 的叶子位 + 中间层 ≈ **0.5–0.8 GB**；
- `TryAdd` 用 `Interlocked.Or`/CAS，天然支持并行；
- 保留 `ULongHashSet` 作为"串行参考模式"的实现（SHA 门槛用）。

验收：

```
同一 4q4l 搜索：输出 6 文件 SHA256 与现在完全一致
内存峰值：4q4l 84 MB → 期待更低；4q5l 实测
```

---

## 3. 改动 B：并行 BFS

### 现状结构

```csharp
while (_queue.Count > 0 || _nextHalf < _halves.Count)
{
    if (_nextHalf < _halves.Count)
        for (int i = 0; i <= _nextHalf; i++)      // ← 可并行
            Combine(_halves[i], variants) → ProcessShape(...)
    else
        ProcessShape(_queue.Dequeue(), ...)
}
```

### 并行方案（保持语义）

```
① 波内并行：for i 分块给 T 个线程
   - 每线程：组合 → Combinable → canonical
   - TryAdd(visited) 命中新值 ⇒ 放入线程本地候选队列
② 波末串行收尾：
   - 按线程顺序合并候选（可再排序保证确定性）
   - 对每个候选：ProcessShape
③ 队列部分保持串行（占比小）
```

**语义安全**：`ProcessShape` 对同一 value 幂等（代码注释已声明），
所以最终集合与执行顺序无关；只有 `shapes-raw` 的写入顺序会变。

### 输出顺序的处理

| 模式 | 顺序 | 用途 |
|---|---|---|
| `--parallel 1`（串行） | 与现在完全一致 | 4q4l SHA 回归 |
| `--parallel N`（并行） | 非确定 | 生产；比较用**排序后集合** |

排序阶段本来就要排序，所以输出 `shapes.bin` 仍然一致；只有 `shapes-raw` 不同。

### 并行度

- 默认 `Environment.ProcessorCount`；
- 4q5l 的内存带宽会成为瓶颈，预期 **3–5×**（不是 8×）。

---

## 4. 改动 C（可选）：可交换配对只计数

```
种子生成时先判定"是否字典序最小配对"
不是 ⇒ 跳过（另一轮会处理）
是 ⇒ 计入 swappable 计数，不入 visited
```

预期省 5–10% 遍历。

---

## 5. 改动 D（可选）：热操作微优化

| 操作 | 占比 | 做法 |
|---|---:|---|
| Cut ×4 | 31.5% | Part=4 专用常量掩码；合并取出相同 mask |
| Enqueue | 28.6% | 位集后自然下降 |
| QuickStack | 10.9% | topEmpty 8 位索引预计算 piece 掩码 |
| Pin | 10.3% | 顶层无晶体时跳过 BreakCrystals |

---

## 6. 验收

| 项 | 要求 |
|---|---|
| 4q4l 串行 SHA | 6 文件与基线**逐字节一致** |
| 4q4l 并行 | 集合相等（排序后比较），计数一致 |
| 4q3l | 与串行结果集合相等 |
| 4q5l 抽样 | 与旧项目前 N 条比对（集合相等） |
| 内存 | 4q5l visited 实测 ≤ 1 GB |
| 测试 | 全绿（当前 305+） |
| 计时 | 4q4l 串行/并行、4q5l 抽样 |

---

## 7. 风险

| 风险 | 缓解 |
|---|---|
| 位集键空间假设（≤2^40） | 4q 系列最大 4q8l=32 格=2^64 位满；4q 只用 2^(2L·4)，4q6l=2^48，需 6 层 trie（可配置层数） |
| 并行顺序变化 | 保留串行模式做 SHA 回归；文档写明 |
| 内存带宽瓶颈 | 先测 4 线程与 8 线程的实际缩放 |
| 与现有 `--stride/--skip` 交互 | 位集与并行不影响读路径 |
