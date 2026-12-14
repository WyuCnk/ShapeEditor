# 交给 Bench 的提示词（阶段 B-2 → E）

> 直接整段复制发给接手的人/agent。

---

你在 `D:\ShapezEditor`（.NET 10 / C# / 中文注释与提交）继续 Shapez2 万能制造机判定器的工程化工作。

## 先读（按顺序）

1. `docs/tmam-g5-handoff-b.md` —— **交接主文档**：现状、数字、E1~E5、坑
2. `docs/g5-column-table-schema.md` —— 列条件表 schema（四角色 / 前缀语义）
3. `docs/g5-column-engine.md` —— 列条件表已接入引擎的说明
4. `docs/prompt-for-executor-g5-2.0.md` —— 五阶段总计划（A 全覆盖 / B 列条件 / C 遍历分类 / D 最小规则 / E 集成回归）
5. `docs/tmam-g5-min-rule-ilp.md` —— 阶段 D 的最小规则 / ILP 思路

## 当前状态

`R184`（111 拆 + 47 抬升）在全量 251,177,410 × 镜像上 **0 失败**，是唯一可信基准。
列条件表（160 条，q1/q3 折叠）已接入引擎；在 144,227 条历史上失败图形上，
层表与列表的 `behavior.hash` 完全相同（`0xAB00FDAD2959524F`）。
449/449 测试通过。

## 你的任务（按顺序，每步都要给数字）

### T1 列条件表全量等价（阶段 B-2 门禁）

```
① 层表基线：--conditions artifacts\g5\R184\conditions.json --mirror-check --behavior-hash
② 列表：    --table column --conditions artifacts\g5\v2-fold\conditions-v2-draft.json
            --mirror-check --behavior-hash
判据：failEither = 0，且两边 behavior.hash 完全相同
```

省时路线：先 `artifacts\g5\failures\all-history.bin`（144,227 条）+ 2000 万条切片，再全量（各约 4.9 小时）。

### T2 列级前缀优化（阶段 B-3）

```
① --column-stats 产出 column-stats.tsv
② 逐条列规则：某个顶层谓词 would_change == 0 ⇒ 冗余，可删
③ 删完复验：failEither = 0 且 behavior.hash 与删前逐位相同
④ 再删整条规则：hit == 0 且 covered == 0 才可删；
   同源分支（一条层规则拆出的 k 条列规则）必须"同生共死"
```

### T3 阶段 C：遍历 + 分类落盘

```
① 按 (列, 层, 类型窗) 分组
② 每组落盘：样本数、正例数、反例数、命中的列规则集合
③ 产出 group-report.tsv + 每组少量代表短代码
```

### T4 阶段 D：求最小规则

```
① 组内只有一类样本 ⇒ 规则恒真/恒假，写成常数
② 正反例都有 ⇒ 以各特征在正例上的公共取值为候选，用最小集合覆盖（ILP/贪心）
   求最简合取规则
③ 无解 ⇒ 记为"不可分对"，说明特征不足，需要补特征
```

### T5 阶段 E：替换 + 集成回归

```
① 新表替换 R184，全量 × 镜像复验 0 失败
② 三前端一致性：ShapeEditor.Web / .Maui / .Wpf
③ 更新 docs/tmam-g5-conditions.md 与教程附录
```

## 硬性规矩（违反会白跑几小时）

```
· 删除规则的唯一依据：全量含镜像统计的 hit == 0
  （artifacts/g5/R182-MIRROR-FULL/rules-hit.tsv）；切片会骗人
· 跨表比较只能用 --behavior-hash；--action-hash 含规则位置，不可比
· 同一张表删规则时保留原 order 编号（--keep-order），否则动作哈希全变
· q1/q3 折叠 = 同规则 role-swap（self↔opposite，flag 不变）；
  跨 order 的孪生不能合并（非 continue 会让死规则复活）
· 构建：dotnet build -c Release -m:1 -nodeReuse:false
· 长跑一次只跑一个；超过 10 分钟会自动转后台，用 job_output 取
· .ps1 必须带 UTF-8 BOM；python 补丁写成 .py 文件跑，别内联（中文会被吃）
· D 盘只剩约 8 GB，别写 actions.bin（4 GB），用 --action-hash
· 数据：E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l5\grouped\unswappable-shapes.bin（只读）
```

## 不在本轮范围

外部推理方给的 122 条 `OPT_JOINT` 表（`artifacts/g5/r182-optjoint/`）已复现，
在 300 万条切片上有 7,690 条失败；反例见 `docs/report-to-reasoner-optjoint.md`，
等对方回复后再处理。**本轮不要动它。**

## 交付

```
· 每个任务：命令 + 数字（失败数 / behavior.hash）+ 产物路径
· 改代码就提交（中文 message），说明改了什么、为什么
· 有分歧或失败：贴反例（短代码 + 两表掩码），不要"改到能跑"却不解释
```

---

## 附：为什么这么谨慎

这个项目已经踩过三次坑，每次代价都是几小时的全量跑：

1. **切片删规则**：只统计原图 → 删掉只在镜像上命中的 L4#13 → 镜像验证失败，全量作废
2. **动作哈希当行为哈希**：删规则后重新编号 → 哈希全变，误判成"行为变了"
3. **折叠语义搞错**：q1/q3 同规则折叠用了 flag-swap（应为 role-swap）→ 12/15 行错

所以：**凡是"看起来等价"的改动，都必须用全量 + 镜像 + behavior-hash 证明。**
