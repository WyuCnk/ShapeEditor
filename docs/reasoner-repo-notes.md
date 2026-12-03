# 推理方仓库速览（shapezPathAnalyzer / shapez2_tmam）

> 2026-11-21。只读克隆到 `%TEMP%\spa2`（**不在 D:\ShapezEditor 内**，未改、未提交、未推送）。
> 重新克隆：`git -c http.sslBackend=openssl clone --depth 1 <repo> <dst>`（默认 schannel 会失败）。

---

## 1. 最有价值：论文有 **Markdown 源**，不用再啃 PDF

```
docs/theory/01-model-and-invariants.md          (63 KB)
docs/theory/02-four-quadrants.md                (13 KB)
docs/theory/03-even-constructions.md            (16 KB)
docs/theory/04-cascades-and-forced-words.md     (27 KB)
docs/theory/05-alternating-reductions.md        (50 KB)
docs/theory/06-landing-and-capacity-bounds.md   (44 KB)
```

另有**完整证明**（比论文厚得多）：`docs/proofs/01-foundations.md`（189 KB）、
`02-four-quadrants.md`（173 KB）、`03-general-construction.md`（76 KB）、`04-stacking.md`（130 KB）、
`05-cascades.md`、`06-forced-words.md`（305 KB）、`07-reductions.md`（144 KB）、
`08-circuits.md`（233 KB）、`09-sources.md`。

**结论**：以后凡是「论文里 X 那句到底怎么证的」，直接查 `docs/proofs/*.md`。

---

## 2. `synthesis/` 是 Python 参考实现

```
physics.py          结算算子 F
corners.py          角工序
construct.py        构造原语（A–H 类）
solver4.py          四象限求解
inverse.py          逆推
half_catalog.py     半边目录
stack_reduction.py  堆叠约化（= 命题 3.1）
support.py          支撑关系
pin_constraints.py  顶针约束
prefix_closure.py   前缀闭包
recipe.py / stack_plan.py / orientation.py / examples.py
```

入口：

```bash
python main.py tmam2 synth "CuCu----:Cu------" --quadrants 4 [--height H] [--complete] [--instructions]
```

输出 JSON，`status ∈ {solved, unsolvable, unknown}`。

---

## 3. **关键信息：他们的求解器也不完备**

`synthesis/README.md` 原文：

> 两象限默认采用任意层数的完整直接判据；**其他象限采用快速局部构造**，
> 无晶体目标仍完整判定，**未覆盖的含晶体目标返回 `unknown`**。
> 仅 4q5l 可用 `--complete` 启用完整有界尾部逆推，**最坏搜索时间仍很大**。
> **六象限及通用参数尚无实用完整求解器**。

⇒ 两点推论：

1. **别指望照抄他们的 6 象限求解器**——他们没有；
2. 我们 6/8 象限「零失败」的实现，在覆盖面上其实**超过**他们的 Python 工具
   （他们返回 `unknown`，我们是真做出来了）。

---

## 4. 可直接对照的资产

| 资产 | 用途 |
|---|---|
| `docs/proofs/*.md` | 论文结论的完整证明来源 |
| `synthesis/physics.py` | 与他们核对结算算子 F 的语义 |
| `synthesis/construct.py` | 构造原语 A–H 的独立实现，可与我们的前态生成对账 |
| `synthesis/half_catalog.py` | 半边目录——可对照我们 229 例的覆盖 |
| `examples/4q-*.md` | 四象限逐例走查（含 `4q-3-N-N-C.md` 等） |
| `examples/6q-*.md` | 六象限 20+ 例（`6q-H`、`6q-V`、`6q-multicrystal-loop`…） |
| `reports/*.json` | 蓝图规模/指令统计 |

---

## 5. 建议的下一步

```
1) 读 docs/theory/03-even-constructions.md（对应我们 n≥6 的实现），核对定理 1.2 的「两刀」
2) 读 synthesis/construct.py 与前半边（half_*）部分，对照我们半边三候选
3) 用 synthesis/physics.py 的 F 与我们 Core 的 Pin/Cut/Collapse 跑同一组短代码，确认语义一致
4) examples/4q-3-N-N-C.md 这类逐例文档，可直接变成我们的回归用例
```

---

## 6. F 语义对账（synthesis/physics.py vs 我们的 Core）

| 项 | 他们的实现（physics.py 注释原文） | 我们的 Core | 一致？ |
|---|---|---|---|
| 重力结算 | 「用静止组及落点公式计算一次重力，最后截高，**不合并下落中的新接触**」 | `Collapse`：反复下移直到稳定 | **语义意图一致**（他们的表述更精确，见下） |
| 顶针 Pin | 「按**删前底层掩码**补针，删除顶层及相连融合组，再上移、结算」 | 同样：先记 L1 是否非空 → 补针 → 上移 → 删越界晶体连通块 → 坍落 | ✔ |
| 半破 Cut | 「分别返回索引前半和后半，两个出口**独立处理**原晶体融合与重力」 | 删除跨界晶体连通块 → 取保留侧 → 坍落 | ✔ |
| 交换 Exchange | 「先分别半切，再交叉合并；**不在拼接后额外结算重力**」 | 需核对：若我们在合并后又跑了 Collapse，结果可能不同 | ⚠️ **待核** |
| 上料抬高 | 「将上料提高高度上限加一层，统一结算并截高；**不预删上料晶体**」 | 待核 | ⚠️ 待核 |

**最重要的一条**：他们明确写「**不合并下落中的新接触**」——
这正是我们讨论过的那条引理（单格只能在本列受挡，新出现的侧面接触不使它停住）。
⇒ **两边对物理的理解是同一条**，之前跨团队的对账不需要重做。

**唯一要核的差异**：`Exchange` 之后是否再结算。若我们多跑了一次 Collapse，
在「交换后恰好形成新的侧向粘连」的形态上会出现分歧。

---

## 7. **对齐基准**：以他们的 `physics.py` 为准（来自游戏反编译源码）

用户确认：推理方的物理操作**都是从游戏反编译代码来的** ⇒ **以它为准，我们向它对齐**。

### 7.1 结算（collapse / F）

```
用「静止组 + 落点公式」算一次，最后按高度上限截断
【不合并下落过程中新产生的接触】
```

⇒ 下落中的新侧向接触**不使其停住**；挡停只能来自本列正下方或地面。

### 7.2 顶针（pin）

```python
original = cells(shape)
fused    = 晶体融合组(original)                       # 在【删除前】算
vanished = ∪{ group | group 里有任何格在 z == height-1 }   # 触顶的整组
cells    = { (z+1, q): cell  for (z,q) in original
             if z < height-1  and  (z,q) ∉ vanished }   # 先删触顶组，再整体上移
cells   += { (0, q): PIN  for (z,q) in original if z == 0 } # 针按【删前】底层掩码补
return collapse(cells)
```

**两个关键点**：
1. 针的位置按**删除前**的底层掩码；② 触顶的**融合组整组**删除（不只是那一格）。

### 7.3 半破（cut）

```
fused = 晶体融合组(整个图形)        # 在【切之前】算
前半  = collapse({ 格 | q < n/2 }, fused)
后半  = collapse({ 格 | q ≥ n/2 }, fused)
```

⇒ 跨界晶体组先被识别，再各自坍落。

### 7.4 堆叠（stack）

```
上料整体抬到 z + height + 1
统一结算一次并截高
【不预删上料的晶体】
```

### 7.5 交换（swap / exchange）

```
前半A/后半A ← cut(A)
前半B/后半B ← cut(B)
交叉合并（前半A+后半B、前半B+后半A）
【合并后不再额外结算重力】
```

### 7.6 需要核对的四处

| # | 检查点 | 若不一致的后果 |
|---|---|---|
| 1 | `Pin` 是否删掉**所有** z ≥ height−1 的格（不只是晶体） | 顶部普通格残料 |
| 2 | `Pin` 的针是否按**删前**底层掩码补 | 针位错一格 |
| 3 | `Stack` 是否「上料抬到 z+height+1 再统一结算」 | 落点不同 |
| 4 | `Exchange` 后是否**不再**跑重力 | 交换后的新粘连会造成分歧 |
