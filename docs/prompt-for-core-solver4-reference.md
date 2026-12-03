# 给 Core 智能体的提示词：把推理方 Solver4 参考实现整理成对齐文档

> 背景：`docs/tmam-verification-status.md`、`docs/solver4-report.md`、`docs/tmam-verification-01-first-case.md`。
> 我们的 C# 移植已跑到「4q4l 剩 6,981 条判不可做」，怀疑缺的是参考实现里的若干辅助函数。
> **本轮只要文档，不要改我们的代码。**

---

## 一、现状（我们这边）

```
4q1l / 4q2l 枚举 × 暴力 BFS：逐条一致，分歧 0
4q4l 全量 2,002,457：可做 1,995,476 / 判不可做 6,981（全部 stage=tail）/ 回放失败 0
120 条已知误判：119 Solved，剩 1 条 stage=tail
```

已实现的（C#）：

```
Solver4.Solve / TryStart / TryStartMinimal / FinishWithStacks / _tail
Solver4MinimalStart.Build          （与参考实现逐格一致，已对齐）
Recipe.Rotation（轴 1 的 Cut 旋转，方案 B）
Solver4Replay（真实 Cut/Exchange 回放）
```

**缺定义、只有名字的**（论文 II 伪代码里只被调用）：

```
predecessors(target)            可剥离的 Stack 上料（一般层数）
stack_predecessors(...)         带 pin_prefix_limits 的版本
pin_predecessors(...)           逆解一次 Pin
pin_families(...)               按顶层晶体掩码 + 下方柱高分类
pin_prefix_limits(target)       尾部 Pin 前缀平移剪枝
minimal_start(...)              ✅ 已有（但要确认与参考实现一致）
_finish / recipe.append_noncrystal   ✅ 已按参考实现重写
```

---

## 二、要你做的事

### 任务 1：找到推理方的参考实现

推理方给的 Python 包（论文里反复引用）大致是：

```
shapez2_tmam/
  synthesis/
    physics.py          Rules.groups / collapse
    support.py          in_support_class
    corners.py          CornerBuilder.admissible / accepts_half
    inverse.py          前驱
    solver4.py          Solver4.solve / _start / _tail / _finish
    pin_patterns.py     pin_families
    half5.py            FiveLayerHalf（6q5l）
    half_catalog.py     HalfCatalog
```

请：
1. 找到它实际所在位置（路径）；
2. 列出与 Solver4 相关的文件清单（文件名 + 行数）；
3. 若某文件不存在/改名，如实说明。

### 任务 2：逐函数给出**原文**（不要改写、不要凭记忆）

对下面每个函数，贴出 Python 源码（原样，保留注释）：

```
_predecessors / predecessors
stack_predecessors
pin_predecessors
pin_families
pin_prefix_limits
minimal_start
_finish（含 recipe.append_noncrystal）
paired_halves（配对两半 + 交换的具体判定）
_start / _tail（完整版，含所有分支）
```

每个函数再补 3 行说明：

```
· 输入/输出（类型与语义）
· 前置条件（对目标图形的要求）
· 它依赖的其它函数
```

### 任务 3：回答一条具体图形

```
P-P-P-P-:----P-Cu:CuCu--Cu:crP-----
```

（4q4l；列底→顶：q0=P.Tc、q1=P.TP、q2=PP..、q3=PTT.；我们核过：合法、稳定、K 类通过）

请回答：

1. 参考实现判定 **Solved 还是 Unsolvable**？
2. 若 Solved：尾部用了什么操作序列（Pin / Stack / 其它）、每一步涉及哪一列/哪几格？
3. 若 Unsolvable：说明它卡在哪个函数的哪个条件（指向 Python 行号）。

> 这条能直接定「是我们没对齐，还是论文算法没覆盖」。

### 任务 4：确认三个已知偏差

1. **4q4l「恰 1 次尾针紧确」**：论文门拱见证我们零尾针就做出来了（真实回放通过），2M 条里 rank ≥ 1 = 0。
   请确认：参考实现里这个见证是否真的需要 1 次 Pin？还是我们的见证复刻有误（层序/朝向）？
2. **4q5l z4 保留晶双针见证**：我们做不出（`Stack` 会碎掉上料晶体、`pin_families` 未完整）。
   请确认参考实现里这条见证的构造步骤。
3. **底部针**：4q4l 的 6,981 条与 120 条的 1 条，特征都是「z0 有针且正上方同列为空」。
   请确认论文/参考实现是否包含「底部针」模板（把 z0 内容消失换针，而不是顶到 z1）。

### 任务 5：数据集口径

```
p4_l4/grouped/unswappable-shapes.bin      2,002,457
p4_l4/simplified/unswappable-shapes.bin   2,002,457
两者交集 1,858,615

p4_l5/grouped/unswappable-shapes.bin      251,177,410
```

请确认：

1. 这两份数据的语义差异（grouped vs simplified 的 collapse 模式？）；
2. 验证「可制作性」时该用哪一份；
3. 是否**所有**条目都应当判为可制作（我们目前按"全部可制作"口径，判不可做即失败）。

---

## 三、交付格式

输出一份 `docs/solver4-reference-alignment.md`，结构：

```markdown
# Solver4 参考实现对齐

## 0. 参考实现位置
（路径 + 文件清单）

## 1. 函数对照表
| 我们的 C# | 参考实现 Python | 文件:行 | 状态 |

## 2. 逐函数说明
### 2.1 predecessors
```python
（原文）
```
- 输入/输出：
- 前置条件：
- 依赖：

（其余函数同格式）

## 3. 具体图形判定
P-P-P-P-:... 的结论与构造

## 4. 三个已知偏差的确认

## 5. 数据集口径
```

## 四、注意

- **只要文档**，不要修改 `D:\ShapezEditor` 的代码；
- 贴代码要**原文**，不要"大意如此"；如果某函数在你那边也找不到，明确写「参考实现中未找到」；
- 若参考实现与论文伪代码不一致，**以参考实现为准**并指出差异；
- 我们需要的是能 1:1 翻译成 C# 的粒度——特别是 `pin_families` 的掩码分类规则和 `predecessors` 的生成条件。
