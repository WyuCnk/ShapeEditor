# 推理方仓库更新（2026-12-02）：只有文档，代码没变

> 重新拉取到 `%TEMP%\spa5`（sparse checkout），与上一份 `spa4` 逐文件比对。

---

## 1. 结论先说

```
· synthesis/（65 个 .py）—— 【零差异】
  算法、函数、参数全部没动
· 最近一次提交：b80ca39「修复叶端发生器相位切换时的寄存器清空」
  —— 属于电路/蓝图（circuits）侧，与 Solver4 无关
· 变化全在 docs/：论文重写 + 补齐完整证明
```

⇒ **对我们要对齐的东西没有任何新结论。**

---

## 2. docs/ 的变化

### 2.1 论文重写（结构与详略）

| 文件 | 旧行数 | 新行数 |
|---|---|---|
| `theory/zh/02-four-quadrants.md` | 175 | **468** |
| `theory/zh/01-model-and-stability.md` | 改动 | — |
| `theory/03-six-quadrants-4l.md`、`04-six-quadrants-5l.md`、`05-general-synthesis.md` | 改动 | — |
| `theory/zh/06-wide-frontiers.md`、`07-cascades-and-bounds.md` | **新增** | — |

新版理论 II 的骨架变成「从外包边界到构造集 → 三档难度 → 各自的正面构造」，
把原来的结论重排成论文体，**判据与界没变**：

```
· R(4,H) ⊆ K ∩ A（必要条件，第 I 篇）
· 两列半形：四层/五层满足「规则 A + 整体稳定」即充要
· 尾部顶针：四层至多 1、五层至多 2（紧确）
```

### 2.2 **新增完整证明卷**（这才是真正有价值的）

```
docs/proofs/01-foundations.md          物理与不变量
docs/proofs/02-four-quadrants.md       四象限任意高度
docs/proofs/03-general-construction.md 六象限四层/五层、任意宽度
docs/proofs/04-stacking.md             堆叠
docs/proofs/05-cascades.md             级联
docs/proofs/06-forced-words.md         整图、半切、首针、落地与容量
docs/proofs/07-reductions.md           约化
docs/proofs/08-circuits.md             电路
docs/proofs/09-sources.md              来源
```

`proofs/README.md` 是一张**按主题索引到具体小节**的表，例如：

| 主题 | 入口 |
|---|---|
| 目标逆推与真实半形 | `02-four-quadrants.md#s02-16`（四象限任意高度）、`03-general-construction.md#s03-13`（六象限五层） |
| 真实半切等价 | `03-general-construction.md#s03-16-cut` |
| 整图/半切/首针 | `06-forced-words.md#s06-13` |

**以后凡是「论文里这句话怎么证的」，直接查 `docs/proofs/`，不用再猜。**

### 2.3 英文版 PDF 与 SVG 图

```
docs/papers/en/*.pdf   7 篇英文
docs/papers/zh/*.pdf   7 篇中文
docs/assets/*.svg/png/txt  图与数据
```

---

## 3. 对我们当前工作的影响

| 事项 | 影响 |
|---|---|
| `pin_predecessors` / `pin_families` / `stack_predecessors` 的对齐 | **无影响**（源码没变） |
| 那 6,981 条 `stage=tail` 失败 | **无影响**（还是要补 pin 逆推的枚举） |
| 想验证「某结论为什么成立」 | **大幅改善**：现在有完整证明可查 |
| 4q5l 双针见证 | 可以在 `proofs/` 里找对应小节确认构造 |

---

## 4. 建议

```
1) 我们的实现继续按 spa5（= spa4）的 synthesis 对齐，代码不用重读
2) 遇到「这个界/判据凭什么」的问题，查 docs/proofs/
3) 把 spa5 的 docs/proofs/ 作为长期参考保留（比 PDF 好搜）
```
