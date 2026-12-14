# TMAM-G5 交接：阶段 B（列化）→ 阶段 E

> 2026-12-14 更新。写给接手的人：看这一篇就能继续。
> **本轮范围：列条件表收尾 → 最小规则 → 集成回归。外部推理方给的那套算法不在本轮范围内（已单独整理成报告，暂停）。**

项目：`D:\ShapezEditor`；分支 `main`；远端 `https://github.com/WyuCnk/ShapeEditor.git`。

## 0. 一句话现状

```
R184 = 全量 251,177,410 × 镜像 0 失败的已验证基准（111 拆 + 47 抬升）；
列条件表（160 条，q1/q3 折叠）已生成、已接进引擎、在 144,227 条历史失败图形上
与层表 behavior-hash 完全相同；
下一步：列条件表全量等价（B-2）→ 列级前缀优化（B-3）→ 阶段 C/D/E。
```

## 1. 已验证的事实（都可复现）

| 项 | 数值 | 产物 |
|---|---|---|
| 真值集 | 251,177,410（D4 镜像归一） | `E:\Shapez2.Next\...\unswappable-shapes.bin`（只读） |
| R184 规则数 | 111 拆 + 47 抬升 | `artifacts/g5/R184/conditions.json` |
| R184 全量 × 镜像 | failShape=0 / failMirror=0 / failEither=0，17,572.5 s | `artifacts/g5/FULL184MC/` |
| R184 全量动作哈希 | `0x24FEC5625CD63187` | `artifacts/g5/FULL184MC/actions.hash` |
| I5 特例计数 | 4,872（与外部独立穷举一致） | 同上 |
| 列条件表（折叠） | 160 条（q2 65 + q13 95，15 行 `columns:[q1,q3]`） | `artifacts/g5/v2-fold/conditions-v2-draft.json` |
| 列化 python 校验 | 139,722 条历史失败图形，0 差异 | `artifacts/g5/v2-fold/verify-report-all.md` |
| 层表 vs 列表（引擎） | 144,227 条，行为哈希同为 `0xAB00FDAD2959524F` | 实测 |
| 测试 | 449/449 通过（2 XFAIL） | `--test` |

### 删除规则的唯一依据：全量含镜像统计

`artifacts/g5/R182-MIRROR-FULL/rules-hit.tsv`（164 条规则）

```
hit == 0                 ⇒ 原图 + 镜像都不命中，可删（R184 这样删了 6 条）
hit == hit_mirror > 0    ⇒ 只靠镜像活着，必须保留（10 条）
```

**不要用切片做删除依据**：L4#13 在 52M–72M 切片 hit=0，但反例在 170,971,067。

## 2. 代码与开关清单

| 开关 | 作用 |
|---|---|
| `--g5 run --conditions <json>` | 主判定（层表） |
| `--table column --conditions <列json>` | 列条件表求值 |
| `--behavior-hash` | 行为摘要（outcome / rank / 每层掩码 / 抬升动作 / 失败阶段），**不含规则位置** |
| `--column-stats` | 列级统计 `column-stats.tsv`（577 行样例），供前缀优化 |
| `--action-hash` | 动作摘要（**含命中规则位置**，跨表不可比） |
| `--rules-hit` / `--prefix-redundancy` | 规则/前缀统计（含镜像列） |
| `--mirror-check` | 全量 + 镜像 |
| `--g5 phys --shape <code> --ops "pin;stack:..."` | 物理原语调试图（画图用） |

新增代码：`ShapeEditor.Core/Analysis/Tmam/G5/G5ColumnTable.cs`、`G5Predicates.cs` 里的 `enable` 谓词。

## 3. 实验计划

### E1（B-2 门禁）：列条件表全量 × 镜像等价

```powershell
# ① 层表基线（约 4.9 h）
ShapeEditor.Tests.exe --g5 run --file <data> --conditions artifacts\g5\R184\conditions.json `
  --mode full --fill fast --mirror-check --behavior-hash --threads 8 `
  --out artifacts\g5\BH-LAYER-FULL

# ② 列表（约 4.9 h）
ShapeEditor.Tests.exe --g5 run --file <data> --table column `
  --conditions artifacts\g5\v2-fold\conditions-v2-draft.json `
  --mode full --fill fast --mirror-check --behavior-hash --threads 8 `
  --out artifacts\g5\BH-COL-FULL
```

判据：两边 `failEither = 0`，且 `behavior.hash` 完全相同。
省时：先 `artifacts\g5\failures\all-history.bin`（144,227）+ 2000 万切片，再上全量。

### E2（B-3）：列级前缀优化

```
① --column-stats 跑全量（或先切片）
② 逐条列规则：某个顶层谓词的 would_change == 0 ⇒ 该谓词冗余，可删
③ 删完必须复验：failEither = 0 且 behavior.hash 与删前逐位相同
④ 再做整条规则的删除：hit == 0 且 covered == 0 才可删
   同源分支（同一条层规则拆出的 k 条列规则）必须"同生共死"
```

### E3（阶段 C）：遍历 + 分类落盘

```
① 按 (列, 层, 类型窗) 分组，把全量图形逐条归类到组
② 每一组落盘：组的样本数、正例/反例数量、该组命中的列规则集合
③ 产出 group-report.tsv + 每组的少量代表样本（短代码）
用途：为阶段 D 的"恒真/恒假/需区分"判定提供数据
```

### E4（阶段 D）：求最小规则

```
① 组内只有一类样本 ⇒ 该规则恒真或恒假，直接写成常数
② 正反例都有 ⇒ 以各特征在正例上的公共取值为候选，用最小集合覆盖（ILP/贪心）求最简合取规则
③ 无解 ⇒ 记为"不可分对"，说明特征不足，需要补特征后重新采样
参考：docs/tmam-g5-min-rule-ilp.md
```

### E5（阶段 E）：替换 + 集成回归

```
① 用最小规则生成新表，替换 R184，全量 × 镜像复验 0 失败
② 三前端一致性：ShapeEditor.Web / .Maui / .Wpf 各跑一遍同一批用例
③ 更新文档：docs/tmam-g5-conditions.md 与教程附录
```

## 4. 坑（先看）

| 坑 | 说明 |
|---|---|
| `--action-hash` 含规则位置 | 跨表必须用 `--behavior-hash`；同表删规则保留 order 编号（`--keep-order`） |
| 删除依据 | 全量含镜像 `hit == 0`；切片会骗人 |
| q1/q3 折叠 | 同一条层规则拆 q1+q3 用 `role-swap`（`self↔opposite`，flag 不变）；跨 order 孪生不能合并（非 continue 会让死规则复活） |
| 磁盘 | D 盘约 8 GB，不要写 `actions.bin`（4 GB）；用 `--action-hash`；`--action-digest` 必须带 `--action-digest-limit` |
| 构建 | `dotnet build -c Release -m:1 -nodeReuse:false` |
| 长跑 | 一次只跑一个；超过 10 分钟自动转后台，用 `job_output` 取 |
| .ps1 脚本 | 必须带 UTF-8 BOM（否则 Windows PowerShell 按 GBK 解析中文报语法错） |
| 内联 python | 中文/引号会被 PowerShell 吃掉，补丁写成 `.py` 文件再执行 |
| 数据文件 | `E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l5\grouped\unswappable-shapes.bin`（只读） |

## 5. 不在本轮范围

外部推理方给了一套 122 条的 `OPT_JOINT` 表（`artifacts/g5/r182-optjoint/`）。
我们已复现并发现它在 300 万条切片上有 7,690 条失败，反例与逐层掩码对比见
`docs/report-to-reasoner-optjoint.md`，等对方回复后再处理。**本轮不要动它。**

## 6. 关键文件索引

```
docs/tmam-g5-handoff-b.md            本文件
docs/g5-column-table-schema.md       列条件表 schema（四角色、前缀语义）
docs/g5-column-engine.md             列条件表接入引擎的说明
docs/prompt-for-executor-g5-2.0.md   五阶段计划（A~E）
docs/tmam-g5-min-rule-ilp.md         最小规则 / ILP 思路
docs/report-to-reasoner-optjoint.md  外部 OPT_JOINT 表的复现报告（暂停，等对方回复）

artifacts/g5/R184/conditions.json                 当前基准表
artifacts/g5/v2-fold/conditions-v2-draft.json     列条件表（160 条）
artifacts/g5/R182-MIRROR-FULL/                    全量含镜像统计
artifacts/g5/failures/all-history.bin             144,227 条历史失败图形
artifacts/tmp/convert_to_columns.py               层表 → 列表
artifacts/tmp/verify_column_table.py              两表等价校验（python 侧）
```
