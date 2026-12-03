# 给主智能体的提示词：轴 1 解锁（方案 B，Recipe.Rotation）

> 背景见 `tmam-verification-01-first-case.md` §11。
> 目标：把 120 条已知误判的回归从 **77/120** 提到 **120/120**。

---

## 0. 现状

```
· minimal_start 已完整移植（Core/Analysis/Tmam/Solver4MinimalStart.cs）
  —— 输出与推理方 Python 参考实现逐格一致
· _finish 已按参考实现 recipe.append_noncrystal 重写
· 第一例 Cu--crCu:CuCu--Cu:crCuCu--:P------- 已 Solved
· 120 条误判回归：77 Solved / 43 Unsolvable
```

**43 条的根因（已确认）**：

```
ShapePhysics.Cut 只能切 West=(q0,q1) / East=(q2,q3)
轴 1 的两半是 (q1,q2) 与 (q3,q0) —— 切不出来
⇒ TryBuildSwap 必须先旋转，让半形落到 q0q1 / q2q3
⇒ 但 _finish 在旋转坐标系里追加，产物是旋转过的 operand，不是 target
```

**关键前提已确认存在**：

```csharp
// Solver4Replay.cs:83 —— 回放器【已经】会按 Axis 旋转交换产物
if (!ShapeOps.Same(ShapeOps.Rotate(product, details.Axis), expected))
```

---

## 1. 改动一：`Recipe` 加 `Rotation`

```csharp
// ShapeEditor.Core/Analysis/Production/Recipe.cs
public int Rotation { get; private init; }        // 产物需要旋转多少象限才等于 Shape
```

- 默认 0；其余构造点不用改（用 `init` 默认值）。
- 只给 Solver4 的链路上赋值。

---

## 2. 改动二：`_finish` 在旋转坐标系工作

位置：`Solver4.TryStartMinimal` / `FinishWithStacks`。

```
· source = Solver4MinimalStart.Build(operand, 0)，operand = Rotate(target, -axis)
· 两半、交换都在旋转坐标系
· _finish 从 source 追加到 operand（不是 target）
· 返回的配方 Rotation = axis
```

`FinishWithStacks` 的收尾检查从

```csharp
return ShapeOps.Same(current, to) && ShapeOps.Same(to, finalTarget) ? recipe : null;
```

改成

```csharp
return ShapeOps.Same(current, to) ? WithRotation(recipe, axis) : null;
```

---

## 3. 改动三：回放器按 `Rotation` 解释产物

```csharp
// Solver4Replay 入口
expected = ShapeOps.Rotate(expected, recipe.Rotation);   // 或者把产物反向旋转
```

**要点**：只在**顶层**用一次，内部节点（Stack/Pin 的输入）保持在旋转坐标系里，
否则逐层校验会错位。

---

## 4. 改动四：判据改用旋转后的形状

`Solver4.Solve` 里凡是 `ShapeOps.Same(recipe.Shape, target)` 的地方，
改成 `ShapeOps.Same(ShapeOps.Rotate(recipe.Shape, recipe.Rotation), target)`。

---

## 5. 验收（**必须逐条报**）

```
① 第一例仍 Solved：Cu--crCu:CuCu--Cu:crCuCu--:P-------
② 120 条回归：120 / 120 Solved（当前 77）
③ 既有样例无回归：CuCuCuCu:CuCuCuCu:CuCuCuCu:-------- 仍 Solved
④ 4q1l / 4q2l 枚举仍逐条与暴力 BFS 一致（这是强证据，不许退化）
⑤ 4q4l 全量重跑：失败数必须比 288,315 显著下降，报新数字
```

跑 4q4l 全量的命令：

```
ShapeEditor.Tests.exe --solver4 bin `
  --file E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l4\grouped\unswappable-shapes.bin `
  --threads 8 --mode failfast --expect-producible
```

> ⚠️ **不要跑 4q5l**（11 GB 会爆）。

---

## 6. 两个坑，提前避开

```
① Rotation 只在顶层生效
   内部节点若也旋转，逐层回放会全部错位。

② 不要用"直接拼装"替代 Cut/Exchange（方案 C）
   实测过：回放器要求真实 Cut + Exchange，绕过后 120 条里
   36 条直接变 ReplayFailed、Solved 归零。
   这也说明回放器是我们的安全网 —— 别为了性能拆掉它。
```

---

## 7. 报告格式

```
1) 120 条回归：改前 77 → 改后 ?（要 120）
2) 4q4l 全量失败数：288,315 → ?
3) 4q1l/4q2l 枚举是否仍一致
4) Rotation 改了哪几处（文件:行）
5) 有没有发现"内部节点也需要旋转"的反例
```
