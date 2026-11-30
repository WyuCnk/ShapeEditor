using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Engine;

namespace ShapeEditor.Core.Research.Verify;

/// <summary>
/// 规则执行上下文。
///
/// 把 config / masks / engine 一次构造好传给每条规则，
/// 避免规则内部反复 new ShapeMasks。
/// </summary>
public sealed class ShapeRuleContext
{
    public ShapeRuleContext(ShapeConfig config, ShapeEngine engine)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(engine);

        if (config.Layer != engine.Config.Layer || config.Part != engine.Config.Part)
        {
            throw new ArgumentException(
                "config 与 engine 的尺寸不一致。",
                nameof(config));
        }

        Config = config;
        Engine = engine;
        Masks = engine.Masks;
    }

    public ShapeConfig Config { get; }

    public ShapeMasks Masks { get; }

    public ShapeEngine Engine { get; }
}

/// <summary>
/// 黑箱校验规则：只回答“这个 ulong 是否满足某个判据”。
///
/// 规则不允许读写文件、不允许修改输入；
/// 规则的来源统一是 ExperimentRegistry（设计决策 4），
/// 服务和 CLI 都不得自己 new 规则。
/// </summary>
public interface IShapeSetRule
{
    string Id { get; }

    string Description { get; }

    bool IsSatisfied(ulong value, ShapeRuleContext context);
}
