# 推理方参考实现覆盖性验证（4q5l 全量数据集）

> 2026-12-15。目的：验证 `推理方` 的算法能否**完全覆盖**我们的 4q5l 全量数据集
> `unswappable-shapes.bin`（251,177,410 条，D4 轨道，全部为可做图形）。
> 结论：**能完全覆盖**（按他们的参考实现口径）：251,177,410 条全部被判为可解，
> `unsolvable / rejected / bad_prefix = 0`，且分类计数与他们的文档逐项一致。

## 1. 做法

1. 克隆他们的仓库：`https://github.com/MengLeiFudge/shapezPathAnalyzer`
   到 `F:\Code\ShapezEditor\refs\shapezPathAnalyzer`（只读，未修改其内容）。
   2026-12-15 他们推送后已拉到最新 `6a2bd2b`。
   **该克隆与 Rust 工具链都在仓库外（`F:\Code\ShapezEditor\refs\`），
   不在 ShapeEditor 的 git 仓库里**；ShapeEditor 仓库不跟踪 `refs/`，不会混入提交。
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

### 2.2 OPT_TAIL-v2 网表本身的验证（他们 2026-12-15 推送 `6a2bd2b` 后）

他们推送后，仓库里出现了 `shapez2_tmam/circuits/opt_tail_scan.py`（按普查轨道核对
OPT_TAIL-v2 网表选支）、`opt_tail_v2.py` / `opt_tail_v2.json`（`version=fused_v2`、
`module=M8_SingleMux`、`gates=2051`，sha256 `96ff3884…`）。

**做法**：把我们的 251,177,410 条数据集转成他们 `opt_tail_scan` 的轨道格式
（低位 40 位 = 四列各 10 位，字节 5 放 tag，全部标 1 = positive），用他们 `Batch`
位并行核跑全量；每条记录按他们的 scan 一样检查 **4 个旋转 × 2 个方向（含镜像）**
共 8 个朝向。

**结果**（`logs/reasoner-optv2-full-scan.log`，`refs/optv2-full.json`）：

```json
{"records":251177410,
 "plain":60561024,"M8":1941107944,"I3":7106024,"I4":605312,"I5":38976,
 "rejected":0,"miss":0,"orientations":2009419280,"class_sum":2009419280}
```

- `orientations = 8 × 251,177,410 = 2,009,419,280`，`class_sum = orientations`：
  每个朝向都被且只被一个分支接受；**`rejected = 0`，`miss = 0`**；
- 计数除以 8 后与我们的基线迭代分布对照：

| v2 分支 | 每条记录（D4） | 我们的 G5 全量 |
|---|---:|---:|
| plain（无晶体） | 7,570,128 | simple 7,570,128 ✅ |
| M8（AC 闭包） | 242,638,493 | I2 242,638,493 ✅ |
| route.I3 | 888,253 | I3 888,265（差 12） |
| route.I4 | 75,664 | I4 75,652（差 12） |
| I5 | 4,872 | I5 4,872 ✅ |

  12 条差异只是 v2 网表把 12 个图形分到 I4、我们引擎分到 I3，**两边都通过验证**，
  不影响「全量可解」；
- 另外用他们自己的 `python -m shapez2_tmam.circuits.opt_tail_scan tracks-1m.bin`
  跑了 1M 条（带 `Auditor` 六槽回放抽查）：`sample_errors=0`，
  `positive_plain/M8/I3/I4` 的抽样回放都是 `WAIT` 且 branch 与分类一致；
- **结论**：`OPT_TAIL-v2` 网表在我们的 **全量 251,177,410 条 × 4 旋转 × 2 方向（镜像）**
  上全部通过（0 miss / 0 rejected），覆盖成立。
- 耗时：全量 8 朝向 251M 条用他们 `Batch` 位并行核约 **9.2 分钟**（单进程 Python）；
  轨道转换文件 1.87 GB。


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

- 本次先后验证了：
  1. 他们的**参考实现**（Rust census：五层前缀闭包 + 有界尾部搜索，§2、§2.1）；
  2. 他们后来推送的 **`OPT_TAIL-v2` 网表**本身（`opt_tail_scan.py` + `opt_tail_v2.json`，
     `fused_v2` / `M8_SingleMux` / 2051 门，§2.2）。
- 注意：v2 网表验证是**按我们数据集**（251,177,410 条 D4 × 8 朝向）做的；
  他们文档里对 v2 的正式核验是“按普查轨道（尾针 1,902,621 C4）验证选支 +
  抽查六槽回放”，没有把 AC 全集逐条跑过网表（这次我们补上了）。
- 若要验证 `OPT_JOINT`（方案一）表本身，仍需像之前那样把表重新抄进我们的引擎跑全量；
  这是 `report-to-reasoner-optjoint.md` 的工作线（当时 3M 切片 7,690 条失败，
  他们回复根因是我们引擎 `enable &= peeled` 与他们的 `open = peeled` 的差异）。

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
