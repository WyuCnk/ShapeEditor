# 交给 Bench 的提示词（阶段 B-3 → E）

> 直接复制下面整段发给接手的人/agent。

---

你在 `D:\ShapezEditor`（.NET 10，C#，中文注释/提交）继续一个 Shapez2 万能制造机判定器的工程化工作。

## 先读这些（按顺序，别跳）

1. `docs/tmam-g5-handoff-b.md` —— **本次交接主文档**：现状、数字、实验计划 E1~E5、坑
2. `docs/g5-column-table-schema.md` —— 列条件表 schema（四角色 / 前缀语义）
3. `docs/g5-column-engine.md` —— 列条件表已接入引擎的说明
4. `docs/prompt-for-executor-g5-2.0.md` —— 五阶段总计划（A 全覆盖 / B 列条件 / C 遍历分类 / D 最小规则 / E 集成回归）
5. `docs/推理方最新的TMAM理论/r182-optimized-for-author (1).md` —— 外部优化报告（仅作参考，见下）

## 当前状态（一句话）

`R184`（111 拆 + 47 抬升）已在全量 251,177,410 × 镜像上跑到 **0 失败**，是唯一可信基准；
列条件表（160 条，q1/q3 折叠）已接入引擎，在 144,227 条历史上失败图形上与层表行为摘要**完全相同**；
下一步是**列级前缀优化**。

## 你的任务（按顺序做，每步给出数字）

### T1 列条件表全量等价（阶段 B-2 门禁）

```
① 层表基线：--conditions artifacts\g5\R184\conditions.json --mirror-check --behavior-hash
② 列表：    --table column --conditions artifacts\g5\v2-fold\conditions-v2-draft.json
            --mirror-check --behavior-hash
判据：两边 failEither = 0，且 behavior.hash 完全相同
```

省时：先 `artifacts\g5\failures\all-history.bin`（144,227 条）+ 2000 万切片，再全量（各约 4.9 h）。

### T2 列级前缀优化（阶段 B-3）

```
① --column-stats 产出 column-stats.tsv（已有 577 行的样例）
② 逐条列规则：某个顶层谓词 would_change == 0 ⇒ 该谓词冗余，可删
③ 删完必须复验：failEither = 0 且 behavior.hash 与删前**逐位相同**
④ 再做整条规则的删除：hit == 0 且 covered == 0 才可删；
   注意同源分支（同一条层规则拆出的 k 条列规则）必须"同生共死"
```

### T3 可选：OPT_JOINT 122 条表

`artifacts/g5/r182-optjoint/conditions.json` 已按外部文档抄好（32/18/19/9/4 + 40，22 谓词），
但 5M 切片还有 7,690 条失败（0.26%）。分歧点已定位到 L3：

```
R184：L3 拆 0011（q2+q3）
他们的表：L3 只拆 0001（q3）
原因：他们删了 L3 的 C00 #2/#5，留下的 C00 规则把「已拆 1」写进条件；
      我们的 enable 传播里 L4 拆 q2/q3，q1 的 enable 为假 ⇒ 不命中
```

先弄清他们的「已拆 N」到底指什么（上一层该列被拆 / 本层该列已被拆），
再决定是补条件还是改 enable 传播。**不要为了凑 122 条去改 R184 的已验证语义。**

## 硬性规矩（违反会白跑几小时）

```
· 删除规则的唯一依据：全量含镜像统计的 hit == 0（artifacts/g5/R182-MIRROR-FULL/rules-hit.tsv）
  切片会骗人：L4#13 在 52M–72M 切片 hit=0，但反例在 170,971,067
· 跨表比较只能用 --behavior-hash；--action-hash 含规则位置，不可比
· 同一张表删规则时保留原 order 编号（--keep-order），否则动作哈希全变
· 折 q1/q3：同一条层规则拆 q1+q3 用 role-swap（self↔opposite，flag 不变）
  跨 order 的孪生不能合并：非 continue 的会让死规则复活
· 构建：dotnet build -c Release -m:1 -nodeReuse:false
· 长跑一次只跑一个；超过 10 分钟会自动转后台，用 job_output 取
· .ps1 必须带 UTF-8 BOM；python 补丁写成 .py 文件跑，别用内联（中文会被吃）
· D 盘只剩约 8 GB，别写 actions.bin（4 GB），用 --action-hash
· 数据：E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l5\grouped\unswappable-shapes.bin（只读）
```

## 交付

```
· 每个任务：命令 + 数字（失败数 / behavior.hash）+ 产物路径
· 改代码就提交（中文 commit message），说明改了什么、为什么
· 有分歧/失败：贴反例（短代码 + 两表掩码），不要"改到能跑"却不解释
```

---

## 附：为什么这么谨慎

这个项目已经踩过三次坑，代价都是几小时的全量跑：

1. **切片删规则**：只统计原图 → 删掉只在镜像上命中的 L4#13 → 镜像验证失败，全量作废
2. **动作哈希当行为哈希**：删规则后重新编号 → 哈希全变，误判成"行为变了"
3. **折叠语义搞错**：q1/q3 同规则折叠用了 flag-swap（应为 role-swap）→ 12/15 行错

所以：**凡是"看起来等价"的改动，都必须用全量 + 镜像 + behavior-hash 证明**。
