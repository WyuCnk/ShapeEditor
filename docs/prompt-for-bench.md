# 交给 Bench 的提示词

> 你在另一台机器上工作：先 `git clone`，然后**按相对路径**读文件。
> 下面整段可以直接复制。

---

你在一个 Shapez2 万能制造机判定器项目上继续工程化工作。仓库：
`https://github.com/WyuCnk/ShapeEditor.git`（分支 `main`）。

## 0. 先克隆、构建、跑测试

```bash
git clone https://github.com/WyuCnk/ShapeEditor.git
cd ShapeEditor
dotnet build ShapeEditor.Tests/ShapeEditor.Tests.csproj -c Release -m:1 -nodeReuse:false
./ShapeEditor.Tests/bin/Release/net10.0-windows/ShapeEditor.Tests.exe --test
```

期望：**449/449 通过**（2 项是规格标注的 XFAIL）。
（Windows 上可执行文件是 `.exe`；其他平台按构建产物调整路径。）

## 1. 先读这些（都在仓库里，按顺序）

1. `docs/tmam-g5-handoff-b.md` —— **交接主文档**：现状、数字、数据集说明、E1~E5、坑
2. `docs/g5-column-table-schema.md` —— 列条件表 schema（四角色 / 前缀语义）
3. `docs/g5-column-engine.md` —— 列条件表已接入引擎的说明
4. `docs/prompt-for-executor-g5-2.0.md` —— 五阶段总计划
5. `docs/tmam-g5-min-rule-ilp.md` —— 阶段 D 的最小规则 / ILP 思路

## 2. 交接快照 `tables/`

```
tables/conditions-r184.json              基准层表（111 拆 + 47 抬升，全量 0 失败）
tables/conditions-columns-folded.json    列条件表（160 条）
tables/lift-columns-folded.json          列化抬升表
tables/failures-history.bin              144,227 条历史失败图形（回归用，不需要数据集）
tables/rules-hit-mirror-full.tsv         全量含镜像的规则命中统计
```

## 3. 数据集（仓库里没有，注意）

全量判定需要 `unswappable-shapes.bin`：36 字节头 + 251,177,410 条 `uint64`，
共 2,009,419,316 字节，来自 Shapez2.Next 的 `data/p4_l5/grouped/`。

```
有数据集  → 可以跑全量等价（E1）
没有数据集 → 只用 tables/failures-history.bin 做回归（144,227 条）
             但不要用切片/小样本结论冒充全量结论（这个项目翻过车）
```

## 4. 当前状态

`R184`（111 拆 + 47 抬升）在全量 251,177,410 × 镜像上 **0 失败**，是唯一可信基准。
列条件表（160 条，q1/q3 折叠）已接入引擎；在 144,227 条历史失败图形上，
层表与列表的 `behavior.hash` 完全相同（`0xAB00FDAD2959524F`）。

## 5. 你的任务（按顺序，每步都要给数字）

### T1 列条件表全量等价（阶段 B-2 门禁）

```bash
EXE=./ShapeEditor.Tests/bin/Release/net10.0-windows/ShapeEditor.Tests.exe
# ① 层表基线（全量约 4.9 h）
$EXE --g5 run --file <数据.bin> --conditions tables/conditions-r184.json \
     --mode full --fill fast --mirror-check --behavior-hash --threads 8 --out out/bh-layer-full
# ② 列表（全量约 4.9 h）
$EXE --g5 run --file <数据.bin> --table column \
     --conditions tables/conditions-columns-folded.json \
     --mode full --fill fast --mirror-check --behavior-hash --threads 8 --out out/bh-col-full
```

判据：`failEither = 0` 且两边 `behavior.hash` 完全相同。
省时：先 `tables/failures-history.bin` + 2000 万条切片。

### T2 列级前缀优化（阶段 B-3）

```
① --column-stats 产出 column-stats.tsv
② 逐条列规则：顶层谓词 would_change == 0 ⇒ 冗余，可删
③ 复验：failEither = 0 且 behavior.hash 与删前逐位相同
④ 再删整条规则：hit == 0 且 covered == 0 才可删
   同源分支（一条层规则拆出的 k 条列规则）必须"同生共死"
```

### T3 阶段 C：遍历 + 分类落盘

```
按 (列, 层, 类型窗) 分组；每组落盘 样本数 / 正例数 / 反例数 / 命中规则集合
产出 group-report.tsv + 每组少量代表短代码
```

### T4 阶段 D：求最小规则

```
组内单类 ⇒ 恒真/恒假，写成常数
正反例都有 ⇒ 公共取值为候选，最小集合覆盖（ILP/贪心）求最简合取规则
无解 ⇒ 记"不可分对"，说明特征不足
```

### T5 阶段 E：替换 + 集成回归

```
新表替换 R184 → 全量 × 镜像 0 失败
三前端一致性：ShapeEditor.Web / .Maui / .Wpf
更新 docs/tmam-g5-conditions.md 与教程附录
```

## 6. 硬性规矩（违反会白跑几小时）

```
· 删除规则的唯一依据：全量含镜像统计的 hit == 0（tables/rules-hit-mirror-full.tsv）
  切片会骗人：L4#13 在 52M–72M 切片 hit=0，但反例在 170,971,067
· 跨表比较只能用 --behavior-hash；--action-hash 含规则位置，不可比
· 同一张表删规则时保留原 order 编号（--keep-order）
· q1/q3 折叠 = 同规则 role-swap（self↔opposite，flag 不变）；跨 order 孪生不能合并
· 构建：dotnet build -c Release -m:1 -nodeReuse:false
· 长跑一次只跑一个；超 10 分钟会转后台
· 不要写 actions.bin（4 GB），用 --action-hash
· .ps1 必须 UTF-8 带 BOM；python/其他脚本 UTF-8 无 BOM
```

## 7. 不在本轮范围

外部推理方给的 122 条 `OPT_JOINT` 表已经复现，300 万条切片上有 7,690 条失败；
反例与逐层掩码对比见 `docs/report-to-reasoner-optjoint.md`，等对方回复后再处理。
**本轮不要动它。**

## 8. 交付

```
· 每个任务：命令 + 数字（失败数 / behavior.hash）+ 产物路径
· 改代码就提交（中文 message），说清改了什么、为什么
· 有分歧或失败：贴反例（短代码 + 两表掩码），不要"改到能跑"却不解释
```

---

## 附：为什么这么谨慎

这个项目已经踩过三次坑，每次代价都是几小时的全量跑：

1. **切片删规则**：只统计原图 → 删掉只在镜像上命中的规则 → 全量镜像验证失败，整轮作废
2. **动作哈希当行为哈希**：删规则后重新编号 → 哈希全变，误判成"行为变了"
3. **折叠语义搞错**：q1/q3 同规则折叠用了 flag-swap（应为 role-swap）→ 12/15 行错

所以：**凡是"看起来等价"的改动，都必须用全量 + 镜像 + behavior-hash 证明。**
