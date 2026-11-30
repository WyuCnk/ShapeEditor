using ShapeEditor.Core.Bitwise;

namespace ShapeEditor.Core.Research.Verify.Rules;

/// <summary>
/// 值域规则：ulong 的高位必须为 0。
///
/// 4q4l 只有 32 个有效 bit；超出 config 的位会让集合比较、导出和归一化全部失真。
/// </summary>
public sealed class InRangeRule : IShapeSetRule
{
    public string Id => "in-range";

    public string Description => "值的所有位都落在 ShapeConfig 的有效位域内。";

    public bool IsSatisfied(ulong value, ShapeRuleContext context)
        => (value & ~context.Masks.TotalMask) == 0;
}

/// <summary>
/// 等价归一化规则：value 必须已经是它自己的最小旋转变体。
///
/// 直接复用 ShapeValueOps.EquivalentShapeValue，
/// 与旧项目搜索/排序写入 unswappable-shapes 的归一化口径一致。
/// </summary>
public sealed class EquivalentNormalizedRule : IShapeSetRule
{
    public string Id => "equivalent-normalized";

    public string Description => "图形已经是旋转/镜像等价类中的最小 ulong。";

    public bool IsSatisfied(ulong value, ShapeRuleContext context)
    {
        if ((value & ~context.Masks.TotalMask) != 0)
            return false;

        return ShapeValueOps.EquivalentShapeValue(
            value,
            context.Config,
            context.Masks) == value;
    }
}

/// <summary>
/// 坍落稳定规则：图形按当前数据集对应的引擎坍落后不变。
///
/// 这是“能否被 solver 处理”的最基本前提之一；
/// 具体 solver 可用性由 P2 之后的规则实现，不在这里硬编码。
/// </summary>
public sealed class CollapseStableRule : IShapeSetRule
{
    public string Id => "collapse-stable";

    public string Description => "图形在当前数据集坍落模型下是稳定态（坍落后不变）。";

    public bool IsSatisfied(ulong value, ShapeRuleContext context)
    {
        if ((value & ~context.Masks.TotalMask) != 0)
            return false;

        return context.Engine.CollapseValue(value) == value;
    }
}

/// <summary>
/// 无晶体规则：图形中没有任何 Crystal 格。
/// </summary>
public sealed class NoCrystalRule : IShapeSetRule
{
    public string Id => "no-crystal";

    public string Description => "图形不包含任何晶体格。";

    public bool IsSatisfied(ulong value, ShapeRuleContext context)
    {
        if ((value & ~context.Masks.TotalMask) != 0)
            return false;

        return BitShapeOps.GetMaskFast(
            value,
            context.Config,
            context.Masks).Crystal == 0;
    }
}
