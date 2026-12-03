# 半边工序：抬升块**上方**还有间隙的情形（两方案待判定）

> 2026-11-21。用户测试发现的新情形。**请推理方回答 §4 的两个问题。**

---

## 1. 现象

之前的 v3 假设：半边 = 两个角产物拼起来 → **抬升** → 每处晶下间隙配一根对角爆破柱 → 一刀。

新发现：**抬升的两个图的上方也可能有间隙**，而这种间隙**不能在半边工序里做**
（会在碎晶时破坏原生晶体），必须回到**角工序**里做。

用户的结构性判断（待推理方确认）：

```
两个图上方的间隙，一定是【借助悬挂晶体从侧面提供支撑】
⇒ 一定在那个【循环支撑结构的下方】
⇒ 因此一定是【图下间隙】（不是图上间隙）
```

---

## 2. 两个目标图形（n=4 半边）

### 例 A（12 层）

```
crCu----:CuCu----:--Cu----:CuCu----:--------:crcr----:Cucr----:--cr----:Cucr----:crcr----:crP-----:crCu----
```

### 例 B（18 层）

```
CuP-----:--P-----:crCu----:CuCu----:--Cu----:CuCu----:--------:crcr----:crCu----:cr------:crCu----:crcr----:Cucr----:--cr----:Cucr----:crcr----:crP-----:crCu----
```

---

## 3. 两个划分方案（用户给出的例 B 路线）

> 用户说明：这两条路线里「角工序的切割碎晶」为了省事与交换合并了；
> **实际实现仍按「角工序内切割碎晶」处理，不要省工序。**

### 方案一：按**抬升块**上下划分

```
划分规则：抬升块【上方】的间隙 → 角工序内制作
          抬升块【下方】的间隙 → 半边工序内制作

角产物（两列）：
  P-Cu--Cu:P-Cu--Cu:CuCu--Cu:CuCu--Cu:CuCu--Cu:crCu--Cu:CuCu--Cu:crCu--Cu:CuCu--Cu:crCu--cr:CuCu----:crCu----:crCu----:crCu----:crCu----:crCu----:P-Cu----:CuCu----
  Cu--Cucr:Cu--CuCu:Cu--Cucr:Cu--CuCu:Cu--Cucr:Cu--Cucr:Cu--CuCu:Cu--Cucr:Cu--Cucr:Cu--Cucr:Cu--Cucr:Cu--Cucr:Cu--CuCu:cr--Cucr:----CuCu:----Cucr:----Cucr:----Cucr

拼半边（交换 + 旋到 Q1/Q2）：
  crP-CuCu:CuP-CuCu:crCuCuCu:CuCuCuCu:crCuCuCu:crcrCuCu:CuCuCuCu:crcrCuCu:crCuCuCu:cr--CuCu:crCuCuCu:crcrCuCu:CucrCuCu:--crCuCu:CucrCuCu:crcrCuCu:crP-CuCu:crCuCuCu

再与两象限爆破柱交换：
  ----Cucr:----CuCu:----CuCu:----CuCu:----CuCu:----crcr
  ⇒ crP-Cucr:CuP-CuCu:crCuCuCu:CuCuCuCu:crCuCuCu:crcrcrcr:CuCu----:crcr----:crCu----:cr------:crCu----:crcr----:Cucr----:--cr----:Cucr----:crcr----:crP-----:crCu----
  ⇒ 半破 → 目标 ✔
```

### 方案二：按**抬升块附近**划分

```
划分规则：抬升块【下方相邻的空区域】→ 半边工序内制作
          其他间隙（含抬升块上方的）→ 角工序内制作

角产物（两列）：
  P-Cu--Cu:P-Cu--Cu:CuCu--Cu:CuCu--Cu:CuCu--Cu:crCu--Cu:CuCu--Cu:crCu--Cu:CuCu--Cu:crCu--cr:CuCu----:crCu----:crCu----:crCu----:crCu----:crCu----:P-Cu----:CuCu----
  cr--P-cr:Cu--P-Cu:Cu--Cucr:Cu--CuCu:Cu--Cucr:Cu--Cucr:Cu--CuCu:Cu--Cucr:Cu--Cucr:Cu--Cucr:Cu--Cucr:Cu--Cucr:Cu--CuCu:cr--Cucr:----CuCu:----Cucr:----Cucr:----Cucr

拼半边：
  CuP-CuP-:--P-CuP-:crCuCuCu:CuCuCuCu:crCuCuCu:crcrCuCu:CuCuCuCu:crcrCuCu:crCuCuCu:cr--CuCu:crCuCuCu:crcrCuCu:CucrCuCu:--crCuCu:CucrCuCu:crcrCuCu:crP-CuCu:crCuCuCu

再交换：
  ----CuCu:----CuCu:----CuCu:----CuCu:----CuCu:----crcr
  ⇒ CuP-CuCu:--P-CuCu:crCuCuCu:CuCuCuCu:crCuCuCu:crcrcrcr:CuCu----:crcr----:crCu----:cr------:crCu----:crcr----:Cucr----:--cr----:Cucr----:crcr----:crP-----:crCu----
  ⇒ 半破 → 目标 ✔
```

**两方案的区别只在「抬升块上方的间隙归谁做」**：方案一归角工序，方案二归角工序（但划分边界不同）。

---

## 4. 请推理方回答

### Q1 两个方案是否等价？

```
方案一（按抬升块上下划分）与方案二（按抬升块附近划分）
是否产生同一族可制作集合？若不等价，各给一个只在一边成立的例子。
```

### Q2 两个方案能否覆盖全部 n=4 的半边工序碎晶情形？

```
给定任意 n=4、五项 ✔ 且 S ✘ 的角，
「先按方案一（或方案二）在角工序做出抬升块上方的间隙，再在半边工序做下方间隙」
是否总能成功？
```

**若不覆盖**，请给出反例，并说明缺的是哪一类（例如：两处间隙都在抬升块上方、
或抬升块上方与下方各有两处、或多刀情形）。

---

## 5. 现有推理方算法（§2）是否覆盖本例

**不覆盖。** 理由：

```
§2 的等价条件只描述【一对】水平普通双格 TT 从 r 提到 m−1，
它假设「半边内只有这一处需要处理的落点」。
本例中抬升块【上方】还有额外的晶下间隙，§2 没有为它们指定处理位置
（既没说在角工序做，也没说在半边做）。
```

⇒ 需要 §4 的两个问题来补全「**间隙的归属划分**」这一层。
