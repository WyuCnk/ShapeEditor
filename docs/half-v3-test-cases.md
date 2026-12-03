# 半边 v3 测试图形（可直接粘贴）

> 2026-11-21。全部已用当前 Core 实测：`--cards` 汇总 `verified=5/5`（除标注的兜底/失败例）。
> 拼法：**Q1 = u、Q2 = v**，Q3/Q4 空（这就是"只造了一个半边"的整图）。

## 怎么测

```powershell
.\ShapeEditor.Tests.exe --cards "短代码"
.\ShapeEditor.Tests.exe --half "u" "v"
```

或直接粘进 Web 分析页。

---

## 一、v3 主路径（推荐先看这几条）

| # | 层 | 目标半边 | 看点 | 短代码 |
|---|---|---|---|---|
| 1 | 8 | `cT.T.cPT` \| `TTTT.ccc` | 最小 v3 两列：两个角产物 + 对角爆破柱 | `crCu----:CuCu----:--Cu----:CuCu----:--------:crcr----:P-cr----:Cucr----` |
| 2 | 10 | `T.cT.T.cPT` \| `PPTTTT.ccc` | 底部两枚针；v3 前态 = 你之前给的那套 | `CuP-----:--P-----:crCu----:CuCu----:--Cu----:CuCu----:--------:crcr----:P-cr----:Cucr----` |
| 3 | 9 | `cT..T.cPT` \| `TTTTT.ccc` | 角产物中段有洞，v3 抬升后仍自停 | `crCu----:CuCu----:--Cu----:--Cu----:CuCu----:--------:crcr----:P-cr----:Cucr----` |
| 4 | 9 | `cT.T.cPPT` \| `TTTT.cccc` | 双针尾 | `crCu----:CuCu----:--Cu----:CuCu----:--------:crcr----:P-cr----:P-cr----:Cucr----` |
| 5 | 12 | `cT.T.cTcccTc` \| `TTTT.cccPT..` | 长层 + 顶部尾部 | `crCu----:CuCu----:--Cu----:CuCu----:--------:crcr----:Cucr----:crcr----:crP-----:crCu----:Cu------:cr------` |
| 6 | 12 | `cT.T.cT.Tccc` \| `TTTT.cccccPT` | 论文候选 2 的形态，现由 v3 命中 | `crCu----:CuCu----:--Cu----:CuCu----:--------:crcr----:Cucr----:--cr----:Cucr----:crcr----:crP-----:crCu----` |
| 7 | 9 | `TcT.T.cPT` \| `TTTTT.ccc` | 底格是针的相邻形态 | `CuCu----:crCu----:CuCu----:--Cu----:CuCu----:--------:crcr----:P-cr----:Cucr----` |

## 二、兜底对照（v3 未命中，走旧候选 3）

| # | 层 | 目标半边 | 说明 | 短代码 |
|---|---|---|---|---|
| 8 | 9 | `cT.T..cPT` \| `TTTT..ccc` | v3 探测 `ReplayRejected`，退回旧候选 3；卡片仍是 `FromTightColumns` + 1 个碎晶 | `crCu----:CuCu----:--Cu----:CuCu----:--------:--------:crcr----:P-cr----:Cucr----` |

## 三、失败对照（半边不可得）

| # | 层 | 目标半边 | 说明 | 短代码 |
|---|---|---|---|---|
| 9 | 10 | `cT.T.cccTc` \| `TTTT..cccc` | `BuildHalf = null`；卡片里半边卡/交换卡显示"未验证" | `crCu----:CuCu----:--Cu----:CuCu----:--------:cr------:crcr----:crcr----:Cucr----:crcr----` |

---

## 四、预期变化（v3 命中时）

| 项 | v3 前态 | 说明 |
|---|---|---|
| 角1/角2 产物 | **紧列**（`cTcTccTcPT` 这类） | 角卡里**没有碎晶** |
| 半边卡 | `Mode=FromTightColumns` | 卡内有 **1 个碎晶**步 |
| 爆破柱 | 在 Q3/Q4（对角） | 每处间隙一根，不合并 |
| 交换卡 | `verified=true` | 无废料 |

## 五、一句话

> 第 1–7 条是 v3 的**主力覆盖**；第 8 条看**兜底长什么样**；第 9 条看**失败怎么显示**（红色"未验证"而不是假工序）。
