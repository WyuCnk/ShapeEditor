# 给主智能体的提示词：半边工序 v4（抬升 → 各自做角 → 交换 → 拆柱跌落）

> 规格见 `half-side-v4-lift-corner-drop.md`。
> **本轮是删减**：去掉半边内的碎晶与三候选，覆盖靠「复用角工序」。

---

## 一、唯一判据

```
半边可得 ⟺ ① 两个角都能用【角工序】做出
           ② 交换后【拆掉两根支撑柱】+ 一次 Collapse == 目标半边
任一条不满足 ⇒ NotProducible（就是做不出，不是"未覆盖"）
```

---

## 二、流程（5 步）

```
HalfSolveV4(u, v):
  ① 逆提升：两列里「晶体正下方为空」的位置，把下方最近的普通格抬到晶体正下方
       （这一步可能让某列暂时带晶下间隙 —— 正是角工序能处理的）
  ② 各自做角：u、v 分别调【现有的角工序】（不要另写一套）
  ③ 交换：两个角产物拼到一起
  ④ 拆柱：去掉左柱 + 右柱
  ⑤ 跌落：一次真实 Collapse → 两列各自落定
      验收：两列逐格 == 目标半边
```

**注意 ⑤ 之后不要再补一次 Collapse**（对齐 physics 基准：一次结算）。

---

## 三、要删的东西

```
· 半边内的 Cut（候选 3 的碎晶）
· 爆破柱 / 保险丝柱
· 候选 1 / 候选 2 / 候选 3 的形态谓词
· 「半边候选」这个概念本身
```

保留：
```
· HalfWorkOrder 的数据结构（Steps / OperationText / Note）
· 半边装配（HalfAssembly）与交换链——它们用的是半边【输出】，不受影响
```

---

## 四、五步各自失败时的判定

| 失败点 | 判定 | Note 写法 |
|---|---|---|
| ① 抬不动（下方没有普通格可抬） | **NotProducible** | 「逆提升失败：Lx 无普通格可抬」 |
| ② 某个角做不出 | **NotProducible** | 「角 u/v 不可制作」+ 该角的 Uncovered 原因 |
| ⑤ 跌落 ≠ 目标 | **NotProducible** | 「拆柱跌落与目标不符：第 k 层期望 X 实际 Y」 |

**不要**再回退到碎晶/候选。

---

## 五、回归用例（必须逐条通过）

| # | 目标半边 | 期望 |
|---|---|---|
| 1 | `cT.T.cPT` \| `TTTT.ccc` | PASS |
| 2 | `cT.T..cPT` \| `TTTT..ccc` | PASS |
| 3 | `cT..T.cPT` \| `TTTTT.ccc` | PASS |
| 4 | `cT.T.cPPT` \| `TTTT.cccc` | PASS |
| 5 | `T.cT.T.cPT` \| `PPTTTT.ccc`（10 层） | PASS |
| 6 | `cT.T.cT.T.c`（配任意邻列） | **NotProducible** |
| 7 | 用户反例 A：`crcrCu--:CucrCu--:CucrCu--:--crCu--:crcrCu--:crCuCu--:CuCuCu--:crCuCu--:crcrcr--:CuCu----:crcr----:P-cr----:Cucr----` | PASS（方案2 能做到的那个） |
| 8 | 用户反例 B：`crCuCu--:CuCuCu--:crCuCu--:crcrcr--:CuCuCu--:crcrCu--:P-crCu--:CucrCu--:CuCuCu--:Cucrcr--:P-Cu----:Cucr----` | PASS（间隙不在针环下方的那个） |

> 第 7、8 条是推理方给的反例，用来证明「旧的两条限制条件」不成立。
> 若它们判 NotProducible，说明 v4 还没实现到位。

---

## 六、验收

```
1) 五条回归 PASS，第 6 条 NotProducible
2) 半边不再是"整图装配才算得出"：单例能独立跑出来
3) 229 个非 S 合法角重跑：成功数应显著 > 6，且失败的都写成 NotProducible
4) 3–9 层 + n=6/8 全量：失败数仍为 0（半边只影响 S ✘ 的角）
5) 测试数不减少，耗时不变差
```

---

## 七、报告

```
· 229 例的新结果（成功 / NotProducible 各多少）
· 第 7、8 条反例的输出
· 五步里哪一步失败最多（说明短板在哪）
· 删掉了多少行代码
```
