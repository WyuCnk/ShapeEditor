# TMAM-G5 交接：阶段 B（列化）→ 阶段 E

> 2026-12-14。写给接手的人（在**另一台机器**上工作）。
> 本文所有路径都相对**你的克隆根目录**，不要照抄别人的绝对路径。
>
> 仓库：`https://github.com/WyuCnk/ShapeEditor.git`（分支 `main`）
> 本轮范围：列条件表收尾 → 最小规则 → 集成回归。
> **外部推理方给的那套 122 条算法不在本轮范围内**（已单独整理成问题报告，等对方回复）。

## 0. 一分钟上手

```bash
git clone https://github.com/WyuCnk/ShapeEditor.git
cd ShapeEditor
dotnet build ShapeEditor.Tests/ShapeEditor.Tests.csproj -c Release -m:1 -nodeReuse:false
# 可执行文件（Windows）：ShapeEditor.Tests/bin/Release/net10.0-windows/ShapeEditor.Tests.exe
./ShapeEditor.Tests/bin/Release/net10.0-windows/ShapeEditor.Tests.exe --test
```

跑判定：

```bash
EXE=./ShapeEditor.Tests/bin/Release/net10.0-windows/ShapeEditor.Tests.exe
$EXE --g5 run --file <数据集.bin> --conditions tables/conditions-r184.json --mode full --fill fast
```

## 1. 当前状态

```
R184 = 全量 251,177,410 × 镜像 0 失败的已验证基准（111 拆 + 47 抬升）
列条件表（160 条，q1/q3 折叠）已生成、已接进引擎
在 144,227 条历史失败图形上，层表与列表的 behavior.hash 完全相同
449/449 测试通过（2 项规格 XFAIL）
```

下一步：列条件表全量等价（B-2）→ 列级前缀优化（B-3）→ 阶段 C/D/E。

## 2. 仓库里有什么（`tables/` 就是交接快照）

| 文件 | 内容 |
|---|---|
| `tables/conditions-r184.json` | **基准层表**（111 拆 + 47 抬升，0 失败） |
| `tables/conditions-columns-folded.json` | 列条件表（160 条，q13 折叠 15 行） |
| `tables/lift-columns-folded.json` | 列化的抬升表（160 行） |
| `tables/failures-history.bin` | 144,227 条历史失败图形（回归用，**不需要数据集**） |
| `tables/rules-hit-mirror-full.tsv` | 全量含镜像的规则命中统计（删规则的唯一依据） |

`artifacts/` 是本地工作目录（`.gitignore` 里），里面的东西**不在仓库**；
需要复现统计时长跑一次就能重新生成。

## 3. 数据集（重要：仓库里没有）

```
unswappable-shapes.bin
格式：36 字节头 + N 条 uint64（每条形一个 key），小端
规模：2,009,419,316 字节 = 36 + 251,177,410 × 8
来源：Shapez2.Next 仓库的 data/p4_l5/grouped/ 目录
```

它**不在本仓库**，也不由本仓库生成。如果你的机器上没有：

- 只做回归：用 `tables/failures-history.bin`（144,227 条，够验证"没退化"）
- 要做全量等价：需要从原始来源拿到这份 2 GB 文件（找项目负责人要，或从 Shapez2.Next 的
  `data/p4_l5/grouped/` 取）

> 没有数据集时，**不要**用切片结论当全量结论——这个项目已经因此翻过车（见第 6 节）。

## 4. 实验计划

### E1（B-2 门禁）：列条件表全量 × 镜像等价

```bash
EXE=./ShapeEditor.Tests/bin/Release/net10.0-windows/ShapeEditor.Tests.exe

# ① 层表基线（全量约 4.9 h）
$EXE --g5 run --file <数据.bin> --conditions tables/conditions-r184.json \
     --mode full --fill fast --mirror-check --behavior-hash --threads 8 \
     --out out/bh-layer-full

# ② 列条件表（全量约 4.9 h）
$EXE --g5 run --file <数据.bin> --table column \
     --conditions tables/conditions-columns-folded.json \
     --mode full --fill fast --mirror-check --behavior-hash --threads 8 \
     --out out/bh-col-full
```

判据：两边 `failEither = 0`，且 `behavior.hash` 完全相同。

省时路线：先 `tables/failures-history.bin`（144,227 条）+ 2000 万条切片，再上全量。

### E2（B-3）：列级前缀优化

```
① --column-stats 产出 column-stats.tsv
② 逐条列规则：某个顶层谓词的 would_change == 0 ⇒ 冗余，可删
③ 删完复验：failEither = 0 且 behavior.hash 与删前逐位相同
④ 再删整条规则：hit == 0 且 covered == 0 才可删；
   同源分支（一条层规则拆出的 k 条列规则）必须"同生共死"
```

### E3（阶段 C）：遍历 + 分类落盘

```
① 按 (列, 层, 类型窗) 分组
② 每组落盘：样本数、正例数、反例数、命中的列规则集合
③ 产出 group-report.tsv + 每组少量代表短代码
```

### E4（阶段 D）：求最小规则

```
① 组内只有一类样本 ⇒ 规则恒真/恒假，写成常数
② 正反例都有 ⇒ 以各特征在正例上的公共取值为候选，用最小集合覆盖（ILP/贪心）
   求最简合取规则
③ 无解 ⇒ 记为"不可分对"，说明特征不足，需要补特征
参考：docs/tmam-g5-min-rule-ilp.md
```

### E5（阶段 E）：替换 + 集成回归

```
① 新表替换 R184，全量 × 镜像复验 0 失败
② 三前端一致性：ShapeEditor.Web / .Maui / .Wpf
③ 更新 docs/tmam-g5-conditions.md 与教程附录
```

## 5. 工具与开关

| 开关 | 作用 |
|---|---|
| `--g5 run --conditions <json>` | 主判定（层表） |
| `--table column --conditions <列json>` | 列条件表求值 |
| `--behavior-hash` | 行为摘要（outcome / rank / 每层掩码 / 抬升动作 / 失败阶段），**不含规则位置** |
| `--column-stats` | 列级统计 `column-stats.tsv`，供前缀优化 |
| `--action-hash` | 动作摘要（**含命中规则位置**，跨表不可比） |
| `--rules-hit` / `--prefix-redundancy` | 规则/前缀统计（含镜像列） |
| `--mirror-check` | 全量 + 镜像 |
| `--g5 phys --shape <code> --ops "pin;stack:..."` | 物理原语调试图（画图用） |

## 6. 坑（先看，都是真踩过的）

| 坑 | 说明 |
|---|---|
| 删除依据 | 必须用**全量含镜像**的 `hit == 0`（见 `tables/rules-hit-mirror-full.tsv`）；切片会骗人：L4#13 在 52M–72M 切片 hit=0，但反例在 170,971,067 |
| `--action-hash` 含规则位置 | 跨表比较必须用 `--behavior-hash` |
| 同表删规则 | 保留原 order 编号（`--keep-order`），否则动作哈希全变 |
| q1/q3 折叠 | 同一条层规则拆 q1+q3 用 `role-swap`（`self↔opposite`，flag 不变）；跨 order 孪生不能合并（非 continue 会让死规则复活） |
| 磁盘 | 不要写 `actions.bin`（4 GB），用 `--action-hash`；`--action-digest` 必须带 `--action-digest-limit` |
| 构建 | `-m:1 -nodeReuse:false`（多人/沙箱环境下 MSBuild 命名管道会失败） |
| 长跑 | 一次只跑一个；超 10 分钟会自动转后台 |
| 脚本编码 | `.ps1` 必须 UTF-8 **带 BOM**；`.sh`/python 用 UTF-8 无 BOM |

## 7. 不在本轮范围

外部推理方给的 122 条 `OPT_JOINT` 表：我们已复现，在 300 万条切片上有 7,690 条失败，
反例与逐层掩码对比见 `docs/report-to-reasoner-optjoint.md`，等对方回复后再处理。
**本轮不要动它。**

## 8. 关键文件索引（都在仓库里）

```
docs/tmam-g5-handoff-b.md            本文件
docs/prompt-for-bench.md             可直接复制的提示词
docs/g5-column-table-schema.md       列条件表 schema（四角色、前缀语义）
docs/g5-column-engine.md             列条件表接入引擎的说明
docs/prompt-for-executor-g5-2.0.md   五阶段计划（A~E）
docs/tmam-g5-min-rule-ilp.md         最小规则 / ILP 思路
docs/report-to-reasoner-optjoint.md  外部 OPT_JOINT 表的复现报告（暂停）

tables/                              交接快照（见表）
ShapeEditor.Core/Analysis/Tmam/G5/   判定引擎（含 G5ColumnTable.cs）
ShapeEditor.Tests/G5Probe.cs         命令行探针（所有 --g5 开关）
```
