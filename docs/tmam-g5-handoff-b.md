# TMAM-G5 交接：阶段 B（列化）进行中

> 2026-12-13 19:00。写给接手的人：看这一篇就能继续。
> 项目：`D:\ShapezEditor`；分支 `main`；远端 `https://github.com/WyuCnk/ShapeEditor.git`。

## 0. 一句话现状

```
R184 是「全量 251,177,410 × 镜像 = 0 失败」的已验证基准；
列条件表（160 条，q1/q3 折叠）已生成、已接进引擎、行为摘要与层表逐条一致；
下一步是「列级前缀优化」（阶段 B-3），之后是阶段 C/D/E。
```

## 1. 已验证的事实（都可复现）

| 项 | 数值 | 产物 |
|---|---|---|
| 真值集 | 251,177,410（D4 镜像归一） | `E:\Shapez2.Next\...\unswappable-shapes.bin` |
| R184 规则数 | 111 拆 + 47 抬升 | `artifacts/g5/R184/conditions.json` |
| R184 全量 × 镜像 | failShape=0 / failMirror=0 / failEither=0，17,572.5 s | `artifacts/g5/FULL184MC/` |
| R184 全量动作哈希 | `0x24FEC5625CD63187`（25,117,7410 条） | `artifacts/g5/FULL184MC/actions.hash` |
| I5 特例计数 | 4,872（与外部独立穷举一致） | 同上 |
| 列条件表（折叠） | 160 条（q2 65 + q13 95，其中 15 行 `columns:[q1,q3]`） | `artifacts/g5/v2-fold/conditions-v2-draft.json` |
| 列化 python 校验 | 139,722 条历史失败图形，0 差异 | `artifacts/g5/v2-fold/verify-report-all.md` |
| 层表 vs 列表（引擎） | 144,227 条，行为哈希同为 `0xAB00FDAD2959524F` | 实测 |
| 测试 | 449/449 通过（2 项 XFAIL） | `--test` |

### 全量含镜像统计（删除规则的唯一依据）

`artifacts/g5/R182-MIRROR-FULL/rules-hit.tsv`（164 条规则）

```
hit == 0                     ⇒ 原图+镜像都不命中，可删（R184 删了 6 条）
hit == hit_mirror > 0        ⇒ 只靠镜像活着，必须保留（10 条）
```

**不要再拿切片做删除依据**：L4#13 在 52M–72M 切片里 hit=0，但反例在 170,971,067。

## 2. 代码与开关清单

| 开关 | 作用 |
|---|---|
| `--g5 run --conditions <json>` | 主判定（层表） |
| `--table column --conditions <列json>` | 走列条件表求值（新） |
| `--column-eval direct\|mirror` | 列表后端（mirror = q3 用镜像图形求值，未实现或未验证） |
| `--behavior-hash` | 行为摘要（outcome/rank/每层掩码/抬升动作/失败阶段），**不含规则位置** |
| `--behavior-diff` | 两表差异定位 |
| `--column-stats` | 列级统计 `column-stats.tsv`（577 行），供前缀优化 |
| `--action-hash` | 动作摘要（**含命中规则位置**，跨表不可比） |
| `--rules-hit` / `--prefix-redundancy` | 规则/前缀统计（含镜像列） |
| `--mirror-check` | 全量 + 镜像 |
| `--g5 phys --shape <code> --ops "pin;stack:..."` | 物理原语调试图（教程画图用） |

新增代码：`ShapeEditor.Core/Analysis/Tmam/G5/G5ColumnTable.cs`、`G5Predicates.cs` 里的 `enable` 谓词。

## 3. 未完成 / 待决

1. **列条件表全量等价**（阶段 B-2 门禁）：只在 144,227 条上验证过，没跑全量 × 镜像。
2. **列级前缀优化**（B-3）：`column-stats.tsv` 已能产出，还没据此删谓词。
3. **OPT_JOINT 122 条表**（可选）：已抄完 `artifacts/g5/r182-optjoint/conditions.json`，规模与文档一致（32/18/19/9/4 + 40），但 5M 切片仍有 7,690 条失败（0.26%）。分歧点已定位到 L3：
   ```
   R184：L3 拆 0011（q2+q3）
   他们的表：L3 只拆 0001（q3）
   原因：他们删了 L3 的 C00 #2/#5，留下的 C00 规则把「已拆 1」写进条件；
         我们的 enable 传播里 L4 拆的是 q2/q3，q1 的 enable 为假 ⇒ 不命中
   ```
   推测他们的「已拆」记账口径与我们不同（或依赖「L4 拆完 → I3 早停」那套语义）。
4. **阶段 C/D/E**：遍历+分类落盘、求最小规则、替换+集成回归。

## 4. 实验计划（按顺序）

### E1（B-2 门禁）：列条件表全量 × 镜像等价

```powershell
# ① 层表基线（4.9 h）——如果不想重跑，可直接用 R184 的 behavior-hash 存档（还没有，需要生成）
ShapeEditor.Tests.exe --g5 run --file <data> --conditions artifacts\g5\R184\conditions.json `
  --mode full --fill fast --mirror-check --behavior-hash --threads 8 `
  --out artifacts\g5\BH-LAYER-FULL

# ② 列表（4.9 h）
ShapeEditor.Tests.exe --g5 run --file <data> --table column `
  --conditions artifacts\g5\v2-fold\conditions-v2-draft.json `
  --mode full --fill fast --mirror-check --behavior-hash --threads 8 `
  --out artifacts\g5\BH-COL-FULL
```

判据：两边 `failEither = 0` 且 `behavior.hash` 完全相同。
省时方案：先跑 2000 万切片 + 全部失败集（`artifacts/g5/failures/all-history.bin`，144,227 条）。

### E2（B-3）：列级前缀优化

```
① --column-stats 跑全量（或先切片）
② 对每条列规则：若某个顶层谓词的 would_change == 0 ⇒ 该谓词可删
③ 删完重跑：0 失败 + behavior-hash 不变（与删前比）
④ 再对“整条规则”做一次：hit == 0 且 covered == 0 ⇒ 可删（注意同源分支同生共死）
```

### E3（可选）：OPT_JOINT 语义对账

```
① 先确认他们的「已拆 N」定义：是「上一层该列被拆」还是「本层该列已被拆」
② 若是后者，需要改 enable 传播并重验 R184（风险大）
③ 若只是表里少写了条件，用失败集反推补条件（保留 122 条规模）
```

### E4（阶段 C/D）：遍历 + 最小规则

见 `docs/tmam-g5-min-rule-ilp.md`：按 (列, 层, 类型) 分组 → 恒真/恒假/集合覆盖/不可分对。

### E5（阶段 E）：三前端集成回归

`ShapeEditor.Web` / `.Maui` / `.Wpf` 各跑一遍一致性用例。

## 5. 坑（务必先看）

| 坑 | 说明 |
|---|---|
| `--action-hash` 含规则位置 | 跨表比较必须用 `--behavior-hash`；同表删规则时也要保留 order 编号（`--keep-order`） |
| 删除依据 | 必须用**全量含镜像**统计的 `hit == 0`，切片会骗人 |
| 折 q1/q3 | 同一条层规则拆 q1+q3 时是 `role-swap`（`self↔opposite`，flag 不变）；跨 order 的孪生**不能**合并（非 continue 会让死规则复活） |
| 磁盘 | D 盘约 8 GB，不要写 `actions.bin`（4 GB）；用 `--action-hash`；`--action-digest` 必须带 `--action-digest-limit` |
| 构建 | `dotnet build ... -m:1 -nodeReuse:false`（否则 MSBuild 命名管道被沙箱拒） |
| 长跑 | 一次只跑一个；超过 10 分钟会自动转后台，用 `job_output` 取结果 |
| .ps1 脚本 | 必须带 UTF-8 BOM，否则 Windows PowerShell 按 GBK 解析中文报语法错 |
| 内联 python | 中文/引号容易被 PowerShell 吃掉，补丁写成 `.py` 文件再执行 |
| 数据文件 | `E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l5\grouped\unswappable-shapes.bin`（**只读**） |

## 6. 关键文件索引

```
docs/tmam-g5-handoff.md              老交接（阶段 A 时期）
docs/g5-column-table-schema.md       列条件表 schema（四角色、前缀语义）
docs/g5-column-engine.md             列条件表接入引擎的说明
docs/prompt-for-executor-g5-2.0.md   五阶段计划（A~E）
docs/tmam-g5-min-rule-ilp.md         最小规则/ILP 思路
docs/推理方最新的TMAM理论/r182-optimized-for-author (1).md   外部优化报告（OPT_JOINT/OPT_TAIL）

artifacts/g5/R184/conditions.json                 当前基准表
artifacts/g5/v2-fold/conditions-v2-draft.json     列条件表（160 条）
artifacts/g5/R182-MIRROR-FULL/                    全量含镜像统计
artifacts/g5/failures/                            历史失败集 + all-history.bin（144,227）
artifacts/g5/r182-optjoint/                       OPT_JOINT 抄表工具与产物
artifacts/tmp/convert_to_columns.py               层表 → 列表
artifacts/tmp/verify_column_table.py              两表等价校验（python 侧）
```
