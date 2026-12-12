# 列条件表 schema（阶段 B）

> 2026-12-12。定义 `artifacts/g5/v2-draft/conditions-v2-draft.json`（拆 hybrid）与
> `artifacts/g5/v2-draft/lift-v2-draft.json`（抬升）的结构、语义与求值顺序。
> 生成器：`artifacts/tmp/convert_to_columns.py`；校验器：`artifacts/tmp/verify_column_table.py`。
> 上游规格：`docs/tmam-g5-handoff.md` 第 3 节（阶段 B）；上游表：`artifacts/g5/R182/conditions.json`。

## 0. 一句话

```
层表 ：一行看【整层四列】，输出「拆哪几列」
列表 ：一行看【一列 + 它的三个邻列】，输出「这一列拆哪几格」
```

列表不是「按层表求值后再投影」，而是**另一套表**：键从「整层」缩到「一列 + 邻列」，
值从「列掩码」细到「列内五格掩码」。转换是纯机械的：一条层规则的动作掩码覆盖 k 列，
就变成 k 条列规则。

## 1. 角色（roles）

列表的键不写死 `q0..q3`，而是写**角色**。理由：`q1` 与 `q3` 镜像对称，共用一张表，
条件必须写成「朝 q0 侧 / 背 q0 侧」，不能写死象限号。

四个角色（对每一列都是这四个，映射不同）：

| 角色 | 含义 | q0 列 | q1 列 | q2 列 | q3 列 |
|---|---|---|---|---|---|
| `self` | 本列 | q0 | q1 | q2 | q3 |
| `nearQ0` | 朝 q0 侧邻列 | q1 | q0 | q1 | q0 |
| `farQ0` | 背 q0 侧邻列 | q3 | q2 | q3 | q2 |
| `opposite` | 对角列 `(self+2) mod 4` | q2 | q3 | q0 | q1 |

三点说明：

1. **为什么是四个而不是三个。** 任务书的读法是「q2 表 = 本列 + 两侧邻列」
   「q1/q3 表 = 本列 + 朝 q0 侧 + 背 q0 侧」，即每行只看三列。实测不行：现有层规则的
   `key.types` 是四列一起写的（`cTTT`、`*TTT`、`**TT` …），条件也常引用第四个象限。
   按列改写后 **83 / 187 条列规则**约束了 `opposite`（40 条在 `key.types` 里、63 条在条件里），
   丢掉它就会变成「约束更松 ⇒ 过匹配」，不再是等价转换。详见 `stats.md` 第 5 节。
2. **q1/q3 能共用一张表，是因为三个角色在绝对象限上完全重合**：q1 列与 q3 列的
   `nearQ0` 都是 q0、`farQ0` 都是 q2，只有 `self` / `opposite` 互换。
   所以 q13 表里的每一条行都带 `column`（`"q1"` 或 `"q3"`），求值时用那一列的映射。
3. **q2 与 q0 在镜像轴上。** 镜像（q1↔q3）会把 q2 的 `nearQ0`/`farQ0` 互换，
   所以一条 q2 行若 near/far 不对称，它就只覆盖一种朝向（不是错误，见 `stats.md` 第 6 节）。

## 2. 文件结构

```json
{
  "schema": "g5-column-table/1",
  "name": "G5-R182-columns-draft",
  "source": "artifacts/g5/R182/conditions.json",
  "note": "阶段 B 机械转换草稿 ……",
  "roles": {
    "names": ["self", "nearQ0", "farQ0", "opposite"],
    "desc": { "self": "本列", "nearQ0": "朝 q0 侧邻列", "farQ0": "背 q0 侧邻列",
              "opposite": "对角列 (q+2)%4（q2 表里是 q0）" },
    "map": {
      "q0": { "self": "q0", "nearQ0": "q1", "farQ0": "q3", "opposite": "q2" },
      "q1": { "self": "q1", "nearQ0": "q0", "farQ0": "q2", "opposite": "q3" },
      "q2": { "self": "q2", "nearQ0": "q1", "farQ0": "q3", "opposite": "q0" },
      "q3": { "self": "q3", "nearQ0": "q0", "farQ0": "q2", "opposite": "q1" }
    }
  },
  "typeWindowOrder": ["L4", "L3", "L2", "L1", "L0"],
  "semantics": { "...": "链的求解规则（continue 语义），见第 5 节" },
  "prefix-semantics": { "...": "规则 i 隐含 ¬C_1…¬C_{i-1}，见第 5 节" },
  "driver":   { "...": "见第 6 节（层驱动步骤）" },
  "tables": {
    "q2":  { "columns": ["q2"],       "rules": [ "...列规则..." ] },
    "q13": { "columns": ["q1", "q3"], "rules": [ "...列规则..." ] }
  }
}
```

- **两张表**：`q2`（71 行）与 `q13`（116 行 = q1 58 + q3 58）。没有 q0 表：现有 117 条层
  规则的动作掩码里 q0 位从不出现。
- **`rules` 是链，按 `(layer 顶→底, order, column)` 排序**。同一 `order` 的行来自同一条
  源规则，求值时**一起生效或一起不生效**（见第 5 节）。

## 3. 一条列规则

真实例子（`L4#15` = C58-1，动作 `strip:0011` 覆盖 q2、q3，这里是被拆出来的 q2 那条）：

```json
{
  "id": "q2.L4.15",
  "source": "L4#15/q2",
  "ruleId": "L4#15",
  "branch": { "index": 1, "count": 2 },
  "column": "q2",
  "layer": "L4",
  "order": 15,
  "continue": false,
  "key": {
    "types":  { "self": "*****", "nearQ0": "*****", "farQ0": "*****", "opposite": "*****" },
    "enable": { "self": "*",     "nearQ0": "*",     "farQ0": "*",     "opposite": "*" }
  },
  "conditions": [
    { "at": { "layer": "L",  "role": "opposite" }, "flag": "right", "value": true,  "from": "P42" },
    { "at": { "layer": "L",  "role": "farQ0"    }, "flag": "left",  "value": true,  "from": "P23" },
    { "at": { "layer": "L0", "role": "opposite" }, "value": "empty",  "from": "inline" },
    { "at": { "layer": "L1", "role": "opposite" }, "value": "shape",  "from": "inline" },
    { "at": { "layer": "L1", "role": "farQ0"    }, "value": "shape",  "from": "inline" },
    { "at": { "layer": "L3", "role": "nearQ0"   }, "value": "pin",    "from": "inline" }
  ],
  "strip": "1....",
  "group": "C58",
  "note": "C58-1"
}
```

字段语义：

| 字段 | 类型 | 说明 |
|---|---|---|
| `id` | string | 表内唯一：`列.层.order` |
| `source` | string | **来源标注**：`层#order/列`，与任务书要求一致 |
| `ruleId` | string | 来源层规则：`层#order` |
| `branch` | object | 本条是源规则的第 `index` 个拆列分支，共 `count` 个 |
| `column` | enum | 本列：`q1` / `q2` / `q3`（机械转换下恒为单列；合并后可给数组） |
| `layer` | enum | 本行管的层：`L4`…`L0` |
| `order` | int | 层内优先级 = 源规则的 `order`，**决定链的顺序** |
| `continue` | bool | `true` = 命中后把 `strip` 并进结果并继续；`false` = 命中即停 |
| `key.types` | object | 每个角色一个**五字符窗口**，顺序 `L4 L3 L2 L1 L0`（顶→底）。字符：`T` 普通 / `c` 晶体 / `P` 顶针 / `.` 空 / `*` 任意 |
| `key.enable` | object | 每个角色一个 `1` / `0` / `*`：该角色在本行层上的「上方已拆」位 |
| `conditions` | array | 条件树，见第 4 节；全部为真才算命中 |
| `strip` | string | **值**：本列五格（`L4 L3 L2 L1 L0`）的掩码，`1` = 拆、`.` = 不拆 |
| `group` / `note` | string? | 从源规则带来的可读信息，不参与求值 |

**为什么 `types` 是五字符窗口而不是一个字符。** 一条层规则的 `key.types` 只约束**本层**
四列，所以机械转换只在窗口的 `layer` 那一格写字，其余四格是 `*`；
但列表这个 schema 本身要能表达「本列五格」，这正是阶段 C/D 要学的东西（「本列五格 + 邻列」）。
窗口顺序写死在 `typeWindowOrder` 里，不靠猜。

**`key.enable` 是从层表直接搬过来的动态事实。** 它不是图形属性，而是「本行层上，
该列上方是否已被拆」的状态位。层表靠它表达「上层可拆是下层可拆的前提」；
列表必须原样保留，否则「同一列从上往下逐层决策」这件事就丢了。

## 4. 条件语言

一条列规则的条件是**合取**（`conditions` 数组全为真）。数组元素是三种原子 + 三种组合：

```json
{ "at": { "role": "self", "layer": "L" }, "value": "shape" }                       // 类型断言
{ "at": { "role": "self", "layer": "L" }, "value": "crystal", "negate": true }     // 取反
{ "at": { "role": "nearQ0", "layer": "L" }, "flag": "right", "value": false }      // 支撑标记
{ "at": { "role": "self", "layer": "L3" }, "stripped": true }                      // 已拆（deny 用）
{ "any": [ ... ] }   { "all": [ ... ] }   { "not": { ... } }                       // 组合（可嵌套）
```

- `at.layer` 写法与层表一致：`L` 本行层、`L-1` / `L+1` 相对层、`L0`…`L4` 绝对层。
- `at.role` 是本行的 `column` 对应的角色；求值时按 `roles.map[column]` 换成绝对象限。
- `value`：`empty` / `pin` / `crystal` / `shape`（大小写不敏感，也接受中文）。
- `flag`：`left` / `right` / `diagLeft` / `diagRight`，`value` 是布尔。
- `from`：`P01`…`P44`（从谓词库展开）或 `inline`（原来就内联写的），**只作溯源，不参与求值**。
- 类型与已拆状态**一律取原图 / 原图的 hybrid 集合**，与层表口径一致：
  拆块只把格子并入 hybrid，不改原图的类型表。

改写规则（机械）：

| 层表里的写法 | 列表里的写法 |
|---|---|
| `"at": "L2:q1"`（内联） | `"at": {"role": <q1 在本行的角色>, "layer": "L2"}` |
| `"P10"`（谓词库：support right@`L:q1` = false） | `{"at":{"role":…,"layer":"L"},"flag":"right","value":false,"from":"P10"}` |
| `{"any":[…]}` / `{"all":[…]}` / `{"not":…}` | 同结构，只递归改写里面的 `at` |
| `key.types = "cTTT"` | `types: { self/…/opposite 各自窗口的本层格 }` |

因为角色映射对每个绝对象限是**双射**，这一步严格无损：改写后的行在任一图形的任一视角下
与源规则的真值完全相同（这也是校验脚本能跑出 0 差异的原因）。

## 5. 顺序语义（else-if 链）与 `prefix-semantics`

> 这一节是**硬要求**：列表是链，不是并集。后续最小化（阶段 D）就靠它删冗余谓词。

```text
按 order 升序：
  continue=true  ：命中 ⇒ 把本行的 strip 并进本列结果，继续看后面
  continue=false ：命中 ⇒ 立即结束【本层】的扫描（不只是结束本列！）
  没命中         ：才轮到下一条非 continue 规则

⇒ 第 i 条非 continue 规则真正生效的条件里，隐含「前面都没命中」：
      C_i ∧ ¬C_1 ∧ ¬C_2 ∧ … ∧ ¬C_{i-1}
```

JSON 里分成两节（`conditions-v2-draft.json` 顶层）：

```json
"semantics": {
  "name": "else-if 链",
  "desc": "表是按 order 升序求值的链：continue=true 的命中把「本列拆哪几格」并进本列结果并继续看后面；continue=false 的命中立即结束本层扫描；只有前面的规则都没命中，才轮到后面那条非 continue 规则。",
  "continueTrue":  "命中 ⇒ 并进结果，继续看后面的规则（掩码并集）",
  "continueFalse": "命中 ⇒ 立即结束【本层】的扫描（跨列生效，不只是本列）",
  "noHit":         "才轮到下一条非 continue 规则"
},
"prefix-semantics": {
  "desc": "第 i 条非 continue 规则真正生效的条件里，隐含了「前面都没命中」这个前提：C_i ∧ ¬C_1 ∧ ¬C_2 ∧ … ∧ ¬C_{i-1}。这是后续最小化（阶段 D）删冗余谓词的依据。",
  "formula": "C_i ∧ ¬C_1 ∧ … ∧ ¬C_{i-1}",
  "implications": [
    "rules 数组是链，不是并集：不要按 layer / column 重排成无序集合。",
    "同源分支：同一条层规则拆出来的 k 条列规则（source 相同、order 相同、branch.count = k）在层内共享一次命中判定，一起生效或一起不生效。",
    "前缀可省条件：后一条非 continue 规则可以省掉「前面某条规则已经排除掉」的条件；阶段 B 故意不做这个优化，保持一一对应。"
  ],
  "example": [
    "【示意，规则号是构造的】若同一层里先后有",
    "  R_a : types=*T**  ∧ P08 ∧ P09 ∧ P14            → strip:0100",
    "  R_b : types=*T**  ∧ P08 ∧ P09 ∧ P14 ∧ P15      → strip:0100",
    "则 R_b 的约束集是 R_a 的真超集：只要 R_b 成立，R_a 一定先命中并停下，R_b 永远走不到（死规则）。",
    "反过来，把 R_b 写成更弱的合取式时，「被 ¬C_a 保证为假」的那些条件就是可以省掉的。",
    "【R182 里的真实情况】静态检查没有找到任何「后一条约束 ⊇ 前一条」的对（0 对），",
    "只有 8 对「后一条约束 ⊆ 前一条」（全在 L4，例如 L4#21 的 {P42,P23} ⊆ L4#15 的 {P42,P23 + 四个内联条件}）。",
    "阶段 B 一律不动。"
  ]
}
```

一个具体的小例子（**构造**的，用来演示前缀怎么省条件；R182 里没有现成的超集对）：

```text
同一层，order 7 与 order 20：

  R7  : types=*T**  ∧ P08 ∧ P09 ∧ P14           → strip:0100   （非 continue）
  R20 : types=*T**  ∧ P08 ∧ P09 ∧ P14 ∧ P15     → strip:0100   （非 continue）

R20 的谓词集是 R7 的超集 ⇒ 只要 R20 成立，R7 一定先命中并停下
⇒ R20 在这条链上永远走不到（死规则，直接删）。

反过来，若把 R20 写成更弱的
  R20' : types=*T** ∧ P41 ∧ P42
那么 R20' 成立时 ¬C_7 必须为真，而 ¬C_7 = ¬(types=*T** ∧ P08 ∧ P09 ∧ P14)；
如果前缀已经保证 types≠*T**，R20' 里的类型条件就是多余的 —— 这就是「后一条规则靠前缀省条件」。

阶段 B 两种都不做：R7 / R20 / R20' 都原样保留，差异留给阶段 D 去删。
```

（R182 的实际可优化量级见 `stats.md` 第 9 节：超集对 0、子集对 8、同 key 只差 ≤2 谓词 5 对。）

**三条落地约束**（写代码 / 改表时必须遵守）：

1. `rules` 保持链顺序，永远不要把它当无序集合求值。
2. `source` + `branch` 是「同源同生共死」的凭据：一条层规则的 k 条列行共享一次命中判定。
   机械转换里这一点自动成立（同源行的条件逐字相同），但**合并 / 化简之后必须显式维护**。
3. 前缀是「省条件」的依据，不是「省规则」的许可：删掉一条规则会改变后面所有规则的
   前缀，必须按阶段 E 的门禁逐条验证。

## 6. 求值顺序 —— `driver`

列表不是纯按列独立求值的。层表有三条**整层**语义，必须由 driver 承载：

| # | 语义 | 为什么不能按列独立 |
|---|---|---|
| A1 | 首命中即停（`continue: false`） | 一条规则命中会压掉**整层**后续规则，包括管别的列的规则 |
| A2 | `continue: true` 的并集 | 并集是整层掩码，跨列 |
| A3 | `enable-zero` 剪枝 | 判据是 `enable[q1] \| enable[q2] \| enable[q3]`，三列一起看 |

driver 伪代码（与 `artifacts/tmp/verify_column_table.py` 的实现一致）：

```text
层初始化：hybrid = 顶部连续、不含晶体的非空层（整层并入，不查表）
enable = {1,1,1,1}

for L = swapOnly 的最高非空层 … L0:
    if 原图第 L 层为空:  continue
    if (enable[q1] | enable[q2] | enable[q3]) == 0:  break        # A3
    本层掩码 = 0
    for 每个 order 组（q2 表与 q13 表按 order 交错，同 order 的行一组）:
        命中 = 组内任一行的 (key 五层窗口 + enable + conditions) 全为真
        if 命中:
            本层掩码 |= 组内命中行的 strip 对应的象限位                    # A2
            if not 组的 continue:  break                                  # A1
    把掩码位对应的非空格并入 hybrid
    逐层 AC 校验（成立即停，本实验不验证物理，见校验脚本说明）
    enable[q] &= 掩码位 q
最后按层跑 denyRules（阶段 B 未转换，沿用层表）
```

两个必须注意的点：

- **同 order 组是原子的**：不能因为拆列而让兄弟行各自抢先后。
- **`strip` 的落点是「本列在本行层的那一格」**：`strip="1...."` + `layer="L4"` + `column="q2"`
  ⇒ 拆 `(L4, q2)`。校验脚本会强制 `strip` 的唯一置位必须落在 `layer` 上，防止写错层。

## 7. 动作：`strip` 怎么表达

`strip` 是五字符（`L4 L3 L2 L1 L0`）的**本列**掩码：

| 层表动作 | 列规则 | `strip` |
|---|---|---|
| `strip:0100` 只拆 q1 | q1 行 | `"1...."`（若在 L4） |
| `strip:0011` 拆 q2、q3 | 两条行（q2、q3） | 各自 `"1...."`（若在 L4） |
| 未来的「合并」动作 | 一条行 | 例如 `"11..."` = 本列 L4 与 L3 一起拆 |

机械转换下每行**恰好一位**，所以「一一对应、方便逐条核对」；但格式本身允许一次拆多格，
阶段 D 求出来的规则可以直接用（例如「本列上部连续两格一起拆」）。

`q0` 不出现在任何 `strip` 里（现有掩码的 q0 位恒为 0），所以没有 q0 表。

## 8. 抬升表（`lift-v2-draft.json`）

```json
{
  "schema": "g5-lift-column-table/1",
  "roles": { "...": "同列条件表" },
  "semantics": { "name": "else-if 链",
                 "desc": "抬升表是 first-match-wins：按 order 升序，第一条命中的规则决定本列抬到第几层（或本列不抬）；后面的规则不再看。" },
  "prefix-semantics": { "formula": "C_i ∧ ¬C_1 ∧ … ∧ ¬C_{i-1}",
                        "desc": "第 i 条规则真正生效的条件里隐含「前面都没命中」。" },
  "driver": { "steps": ["for column in q0..q3: 按 order 扫该列的行；第一条命中的行给出本列抬到第几层或本列不抬"] },
  "rules": [
    {
      "id": "I4.12.q0",
      "source": "I4#12/q0",
      "ruleId": "I4#12",
      "branch": { "index": 1, "count": 2 },
      "column": "q0",
      "order": 12,
      "key": { "types": { "self": "*****", "...": "*****" }, "enable": null },
      "conditions": [
        { "at": { "layer": "L3", "role": "self"   }, "value": "empty", "from": "inline" },
        { "at": { "layer": "L2", "role": "self"   }, "value": "shape", "from": "inline" },
        { "at": { "layer": "L0", "role": "self"   }, "value": "shape", "from": "inline" }
      ],
      "stop": false,
      "moves": [ { "from": "L2", "to": "L3" }, { "from": "L0", "to": "L2" } ],
      "from": "L0",
      "to": "L3",
      "group": "C17-1b"
    }
  ]
}
```

- **值 = 本列抬到第几层**：`to`（链的最高目标层），`from`（链的最低起始层），
  `moves` 保留原始分段（无损）。
- **`stop: true` 的行**：这条规则命中但**不移动本列**，而后面还有规则会移动它。
  这类行是 first-match-wins 逼出来的：`q0` 的行链里必须知道「前面某条规则已经把我截住了」，
  否则会跳过它、误用后面那条规则的抬升。共 85 行（抬升行 75 + 停止行 85 = 160）。
- 抬升规则原来没有局部键（只有条件），所以机械草稿的 `key.types` 全 `*`；
  「本列五格 + 本列下方 + 邻列支撑标记」这个键留给阶段 C/D 从样本里materialize。
- `q0` 在抬升表里是合法列（基块抬升），所以抬升表有四列（q0 47 / q1 46 / q2 20 / q3 47 行）。

## 9. 无损性：117 + 47 条怎么逐条表达

| 项 | 条数 | 说明 |
|---|---:|---|
| 层规则 | 117 | 每条都变成 1–3 条列规则 |
| 列规则 | 187 | q1 58 / q2 71 / q3 58 / q0 0 |
| 抬升规则 | 47 | 每条都变成 1–4 条列行（加停止行共 160 行） |

**当前表里没有一条「无法机械转换」的规则**，判据（转换器逐条强制，违例直接抛错）：

1. 动作必须是 `strip:四位掩码`，且掩码里 q0 位为 0；
2. 条件的 `at` 必须是「层 + 具体象限」，不能是 `q*`、不能带 `quant`
   （整图聚合断言无法定位到某一列）；
3. 不能出现 `swappable`（整图可交换判据）、`fillable`（填充判据）、`tower` 键
   —— 它们不是「某一格」的事实；
4. `key` 只能有 `types` / `enable`；
5. `enable` 里为 `1` 的位必须落在**同一条规则的动作掩码**里。
   这条最关键：它保证「跨列的 enable 前提」只会指向同组的兄弟行，
   不会出现「要判断 q1 得先知道 q2 拆没拆、而 q2 又依赖 q1」的死锁。
   R182 已逐条验证 117/117 满足。

将来若出现违反 2/3/5 的规则，**不要硬转**：按交接文档要求列进 `stats.md` 的
「不可机械转换」清单并说明原因，交给人工决定是拆表还是改表。

转换器自带**自检**（不通过直接报错退出，绝不静默出半成品）：

- 每条层规则的拆列行恰好覆盖它的动作掩码列（不多不少）；
- 每行的 `layer` / `continue` / `strip` 置位都与源规则一致；
- 每条抬升规则拆出的行的 `moves` 与源规则按列分组后的 `moves` 逐字相同。

## 10. 阶段 B 没做的事

| 项 | 留给谁 |
|---|---|
| 删零命中条件 | 阶段 A 的 `rules-hit.tsv` → 阶段 B 的前置步骤（本次未做，`rules-hit.tsv` 不在本仓库快照里） |
| 合并镜像孪生 / 合取化简 | 阶段 D / F（`stats.md` 第 7、9 节给了余量） |
| `denyRules` 的列化 | 本阶段不转，层表与列表共用同一份实现 |
| 抬升表的「本列五格」键 | 阶段 C/D 从样本里学 |
| 物理 / AC / 填充 / 抬升的求值 | 校验脚本只复刻「拆 hybrid」这一段（见 `verify-report.md`） |

## 11. 与阶段 C/D 的衔接

- **阶段 C**：分组是 `(列, 层, 类型)`，正负样本就是「这一列这一格拆 / 不拆」。
  列表的 `strip` 正好是这个语义，所以 `label` 可以直接从列表的行算出来；
  `key.types` 的五层窗口 + 四个角色就是特征位。
- **阶段 D**：每个分组求一条合取规则，写回本 schema 的一行即可
  （`key.types` 填五层窗口、`conditions` 填剩下的非类型条件、`strip` 填本列掩码），
  不需要改结构。
- **顺序语义**：阶段 D 求出的规则必须放回同一条链里验证（`order` / `continue`），
  因为规则的正确性依赖前缀（第 5 节）。

## 12. 参考实现

| 文件 | 作用 |
|---|---|
| `artifacts/tmp/convert_to_columns.py` | R182 → `conditions-v2-draft.json` / `lift-v2-draft.json` / `stats.md` |
| `artifacts/tmp/verify_column_table.py` | python 复刻「拆 hybrid」（canonical 旋转 / 层初始化 / 支撑标记 / enable 链 / 谓词 / deny），逐层逐列比对层表与列表的掩码 |
| `artifacts/g5/v2-draft/stats.md` | 条数统计 + 角色使用 + 可优化空间 + 不可机械转换清单 |
| `artifacts/g5/v2-draft/verify-report.md` | 等价性校验结果与差异明细 |
