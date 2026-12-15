# 推理方参考实现覆盖性验证（4q5l 全量数据集）

> 2026-12-15。目的：验证 `推理方` 的算法能否**完全覆盖**我们的 4q5l 全量数据集
> `unswappable-shapes.bin`（251,177,410 条，D4 轨道，全部为可做图形）。
> 结论：**能完全覆盖**（按他们的参考实现口径）：251,177,410 条全部被判为可解，
> `unsolvable / rejected / bad_prefix = 0`，且分类计数与他们的文档逐项一致。

## 1. 做法

1. 克隆他们的仓库：`https://github.com/MengLeiFudge/shapezPathAnalyzer`
   到 `F:\Code\ShapezEditor\refs\shapezPathAnalyzer`（只读，未修改其内容）。
2. 他们的参考实现是 Rust（`shapez2_tmam/synthesis/_specialized_zero_scan.rs` +
   `_specialized_tail.rs` + `_specialized_guard/pin_image/pin_physics.rs`）与
   Python（`shapez2_tmam/synthesis/*`）。
   - 在 `refs\rust` 装了最小 Rust 工具链（rustc 1.100.1），
     用 `rustc -O --edition 2024` 编译了他们的零尾针普查程序 `zero_scan.exe`；
   - 另编译了自己加的 `_our_scan.rs`（复制他们的 census 源码，只把 main 换成
     读我们 bin + 分类计数）：它直接调用他们同一套 `classify()`（I1 = 五层前缀闭包）
     与 `_specialized_tail::classify()`（尾针搜索），每个形状输出 I0/I1/I3/I4/unsolvable/rejected/bad_prefix 之一。
3. 形状编码转换：我们的 bin 每格 2bit（0 空 / 1 顶针 / 2 普通 / 3 晶体），
   他们的列字（column word，每列 5 层 ×2bit）是 0 空 / 1 普通(N) / 2 顶针(P) / 3 晶体(C)，
   逐格映射后送进他们的 `classify`。

## 2. 全量结果：251,177,410 / 251,177,410 全部覆盖

日志 `logs/reasoner-cover-scan.log` 最后一行：

```json
{"processed":251177410,"rejected":0,"i0":0,"i1":250208621,"bad_prefix":0,"i3":968645,"i4":144,"unsolvable":0,"examples":[]}
```

| 类别 | 数量（D4 轨道） | 他们的文档 §2.1 |
|---|---:|---:|
| I1（AC，五层前缀闭包） | 250,208,621 | 250,208,621 ✅ |
| I3（一尾针） | 968,645 | 968,645 ✅ |
| I4（两尾针） | 144 | 144 ✅ |
| unsolvable | **0** | — |
| rejected / bad_prefix / I0 | 0 / 0 / 0 | — |
| 合计 | 251,177,410 | 251,177,410 ✅ |

- 我们的数据集**全部被他们的参考实现判为可解**：I1 250,208,621 +
  I3 968,645 + I4 144；没有任何形状落入 unsolvable / rejected / bad_prefix。
- 这三类计数与他们 `r182-optimized-for-author.md` §2.1 的 D4 列**逐项相等**。
- 单进程扫 2.512 亿条用时约 5 分钟（`i1` 走前缀闭包很快，尾针搜索只落到 96.9 万条上）。

### 2.1 镜像侧同步验证（后补）

给扫描器加了「同一形状的镜像（`q1↔q3` 交换）也分类一遍」并重跑全量：

```json
{"processed":251177410,
 "counts":[0,0,250208621,968645,144,0,0],
 "mirror_counts":[0,0,250208621,968645,144,0,0],
 "mirror_mismatch":0,"examples":[]}
```

- 数组顺序：`[rejected, i0, i1, i3, i4, unsolvable, bad_prefix]`；
- 原图与镜像的分类计数**完全相同**，`mirror_mismatch = 0`（251,177,410 对全部一致）；
- 日志 `logs/reasoner-cover-scan-mirror.log`。因此「镜像侧」也已覆盖，没有不对称。


## 3. 附：全宇集普查也与文档一致

用他们编译好的 `zero_scan.exe 5 0 0`（无尾针模式、5 个 worker）跑了一遍 4q5l 全宇集：

```json
{"line":"total","height":5,"start":0,"end":476,"column_count":476,"workers":5,
 "orbits":12834227825,"weighted_oriented":51336683775,
 "i0":6232704904,"i1":498745023,"rejected_k":4412579187,"residual":1690198711,"bad_prefix":0}
```

- 含可行列 476 个，加权定向 51,336,683,775 = 476^4，C4 轨道 12,834,227,825；用时 432 s。
- `i0 = 6,232,704,904`、`i1 = 498,745,023`（C4）与文档 §2.1 逐项一致；
- `residual = 1,690,198,711` 是未通过前缀闭包的残余（含不可做图形与尾针图形），
  尾针模式才把它们分成 I3/I4/unsolvable——这也解释了为什么全量尾针普查是必要的。

## 4. 口径与边界（重要）

- 本次验证的是**他们的参考实现**（Rust census：五层前缀闭包 + 有界尾部搜索），
  **不是**最终优化后的 `OPT_TAIL-v2` 规则表/门级网表。
  优化器与 `opt_tail_minimal_netlist.json` 的生成代码**不在这个公开仓库里**
  （仓库里搜不到 `r182` / `OPT_JOINT` / `OPT_TAIL` / `fused_v2` 字样）；公开仓库只有
  synthesis、circuits、formal（Lean 证明）、reports 等。
  因此：
  - `OPT_TAIL-v2` 表本身在他们文档里只对**尾针全量** 1,902,621 C4 与
    **AC 抽样** 1,238,623 做过零漏解验证；
  - 但这次说明：他们的**参考算法**（闭包 + 尾针搜索）在 4q5l 的这 251M 上
    是全覆盖的。
- 若还要验证 `OPT_TAIL-v2`/`OPT_JOINT` 的**表/网表**本身（而不是参考实现），
  需要另找他们的优化器代码，或像之前那样把表重新抄进我们的引擎跑全量；
  这就是之前 `report-to-reasoner-optjoint.md` 的工作线（当时 3M 切片 7,690 条失败，
  他们回复的原因是我们引擎的 `enable &= peeled` 与他们的 `open = peeled` 差异）。

## 5. 复现

```powershell
# 克隆 + 编 Rust 工具链（已在本机做好，RUSTUP_HOME/CARGO_HOME 在 refs\rust）
# 编译他们的普查：
cd refs\shapezPathAnalyzer\shapez2_tmam\synthesis
rustc -O --edition 2024 _specialized_zero_scan.rs -o ..\..\..\zero_scan.exe
# 全宇集普查（约 432 s）：
refs\zero_scan.exe 5 0 0

# 我们的全量数据集分类（约 5 分钟）：
refs\our_scan.exe run\4q5l-hash\grouped\unswappable-shapes.bin 0 0
```
