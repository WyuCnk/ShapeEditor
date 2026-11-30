using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;

namespace ShapeEditor.Core.Engine;

/// <summary>
/// 新版核心图形引擎。
/// 
/// 后续会逐步吸收旧项目中的：
/// - ShapeOperationService
/// - SimplifiedCollapseStrategy
/// - GroupedCollapseStrategy
/// - BitSupportSolver
/// - ShapeGroupingService
/// 
/// 外部只需要创建一个 ShapeEngine，就能获得图形操作、坍塌、支撑、分组等能力。
/// </summary>
public sealed partial class ShapeEngine
{
    public ShapeConfig Config { get; }

    public ShapeMasks Masks { get; }

    public CollapseMode CollapseMode { get; }

    public ShapeEngine(ShapeConfig config, CollapseMode collapseMode)
    {
        Config = config;
        Masks = new ShapeMasks(config);
        CollapseMode = collapseMode;
    }

    public static ShapeEngine Grouped(ShapeConfig config)
    {
        return new ShapeEngine(config, CollapseMode.Grouped);
    }

    public static ShapeEngine Simplified(ShapeConfig config)
    {
        return new ShapeEngine(config, CollapseMode.Simplified);
    }
}