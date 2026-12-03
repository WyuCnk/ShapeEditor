# 给主智能体的提示词（半边工序：可手动测试的命令行入口）

> 把下面整段发给主智能体。

---

## 背景

半边工序（4 象限）目前只能靠 Web 渲染验证，迭代太慢。
本轮只做一件事：**加一个命令行入口，让用户手动敲图形、直接看判定与工序结果**。

规格见 `half-side-work-order-v2.md`（§1 管线位置、§2 等价条件、§3 双格、§4 环长度、§5 的 D、§8 伪代码）。

---

## 任务 1：加一个命令行测试入口

**不要**做成测试框架里的断言项（那要跑全量），要做成**交互式单例诊断**，类似现有的
`SHAPE_DIAG_COLUMNS` 那种开关。

### 1.1 调用方式

```
# 单例（两列目标，直接给列字符串）
ShapeEditor.Tests.exe --half "cT.T.cPT" "TTTT.ccc"

# 单例（用短代码给整个图形）
ShapeEditor.Tests.exe --half-shape "短代码"

# 批量（文件里每行一对目标列，制表符分隔）
ShapeEditor.Tests.exe --half-file D:\cases.txt
```

也可以走环境变量（如果 Test 工程不接命令行参数）：

```
$env:SHAPE_HALF = "cT.T.cPT|TTTT.ccc"
$env:SHAPE_HALF_FILE = "D:\cases.txt"
```

### 1.2 单例输出格式（**必须逐项打印**）

```
=== target u = cT.T.cPT ; v = TTTT.ccc ; layers = 8 ===

[判定]
  五项(u)      = true
  D(u) / F(u)  = false / false
  S(u)         = false          ← 期望 false（否则不该进半边）
  D(v) / F(v)  = true  / true
  最高晶体      u@6, v@8  （不等高 ✔）
  m            = 6
  r            = 3（u[3]=T, v[3]=T，TT ✔）
  r+1<m ✔ ; u[m-1]=. ✔ ; v[m-1]=. ✔
  HalfCriterion = PASS

[前态]
  Q1 = cTccTcPT
  Q2 = TTTcTccc
  Q3 = TTTc....
  Q4 = ........
  稳定性       = true
  四列五项     = true
  P1           = true

[操作] 半破（沿 Q1|Q2 与 Q3|Q4 之间）

[结果]
  u' = cT.T.cPT     期望 cT.T.cPT   ✔
  v' = TTTT.ccc     期望 TTTT.ccc   ✔
  VERDICT = PASS
```

失败时逐项标 `✘` 并给出**第一处差异**（第几层、期望什么、实际什么）。

### 1.3 批量输出格式

每行一条，便于 diff：

```
PASS  cT.T.cPT        | 8 层 | m=6 r=3 | Q=(cTccTcPT,TTTcTccc,TTTc....,........)
FAIL  xxx             | 原因：最高晶体等高
ERROR yyy             | 原因：五项(u) 不成立
```

最后一行汇总：

```
HALFTEST total=… pass=… fail=… error=…
```

---

## 任务 2：把判定接进半边入口（行为改动）

按 `half-side-work-order-v2.md` §1：

```
① 五项 → ② S 判据
   S ✔ ⇒ 单角路线
   S ✘ ⇒ 进入半边，且把 D/F 的失败原因传进去
③ 半边判定顺序（收紧版）：
   · D(u) ✘ ⇒ 不试「顶针」类候选（§5 的必要条件）
   · F(u) ✘ 且缺口是「短晶段 + 无相邻 TT」⇒ 先试 §2 的 TT 双格条件
   · §2 不通过 ⇒ 再试候选 1 / 候选 3
```

**要求**：这一条只加「提前排除」，不许降低现有覆盖——3–9 层失败数必须仍为 0。

---

## 任务 3：验收

```
1) 单例入口对下面四例输出 PASS（这是已知正确的四条）：
     cT.T.cPT   | TTTT.ccc
     cT.T..cPT  | TTTT..ccc
     cT..T.cPT  | TTTTT.ccc
     cT.T.cPPT  | TTTT.cccc
2) 十二层样例（**不是反例，必须能正常解析**）：
     cT.T.cTcccTc | TTTT.cccPT..
   要求：PASS，并把判定细节全部打印出来（m、r、TT 位置、r+1<m、m−1 两格是否全空），
   不要只给 PASS/FAIL —— 它是用来对照「旧条件（环必须由 v 提供）判错、新条件判对」的样本。
   参考值：u 最高晶体 @12，v 最高晶体 @8（不等高）；m = 6；r = 4（两层都是 T）；
           m−1 = 5 两层全空 ✔
3) S ✔ 的列走单角，不打印半边段落：
     cT.T.ccc | TTTT.ccc
4) 全量回归不变：3–9 层失败 = 0、耗时 ≤ 8 s
5) 入口在无参数时完全静默，不影响既有测试
```

---

## 任务 4：回报

```
· 入口的两种调用方式（截图或命令原文）
· 四例的完整输出（贴前两例即可）
· 十二层反例的输出
· 全量回归的数字
```
