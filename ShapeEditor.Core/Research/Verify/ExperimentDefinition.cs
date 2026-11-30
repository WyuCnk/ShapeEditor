using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Engine;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Search;

namespace ShapeEditor.Core.Research.Verify;

/// <summary>
/// 一个可复现的实验定义。
///
/// 实验 = 一批黑箱判据（全部满足才算通过）。
/// 构造函数是 internal：外部只能通过 ExperimentRegistry 取实验，
/// 不能在自己的代码里临时拼规则（设计决策 4）。
/// </summary>
public sealed class ExperimentDefinition
{
    internal ExperimentDefinition(
        string name,
        string description,
        IEnumerable<IShapeSetRule> rules)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("实验名不能为空。", nameof(name));

        ArgumentNullException.ThrowIfNull(rules);

        IShapeSetRule[] array = rules.ToArray();

        if (array.Length == 0)
            throw new ArgumentException("实验至少要有一条规则。", nameof(rules));

        Name = name;
        Description = description;
        Rules = array;
    }

    public string Name { get; }

    public string Description { get; }

    /// <summary>
    /// 实验对象。P1 统一是 ShapeSet；将来接 Tmam solver 时可扩展。
    /// </summary>
    public string Target => "ShapeSet";

    public IReadOnlyList<IShapeSetRule> Rules { get; }

    /// <summary>
    /// 写进报告的条件快照。
    /// </summary>
    public IReadOnlyList<string> GetRuleSnapshot()
    {
        var lines = new List<string>(Rules.Count + 2)
        {
            $"Experiment={Name}",
            $"Target={Target}",
        };

        foreach (IShapeSetRule rule in Rules)
            lines.Add($"Rule[{rule.Id}]={rule.Description}");

        return lines;
    }

    /// <summary>
    /// 把注册表里的规则包装成 Func&lt;ShapeDocument,bool&gt;，
    /// 供 VerifyService 的流式黑箱入口使用。
    ///
    /// 规则仍然来自注册表；调用方（未来 CLI）不需要 new 任何规则。
    /// </summary>
    public Func<ShapeDocument, bool> CreateDocumentCheck(
        ShapeConfig config,
        SearchDataset dataset = SearchDataset.Grouped)
    {
        ArgumentNullException.ThrowIfNull(config);

        ShapeEngine engine = dataset switch
        {
            SearchDataset.Grouped => ShapeEngine.Grouped(config),
            SearchDataset.Simplified => ShapeEngine.Simplified(config),
            _ => throw new ArgumentOutOfRangeException(nameof(dataset), dataset, null),
        };

        var context = new ShapeRuleContext(config, engine);

        return document =>
        {
            ArgumentNullException.ThrowIfNull(document);

            ulong value = ShapeBridge.ToValue(document, config);

            foreach (IShapeSetRule rule in Rules)
            {
                if (!rule.IsSatisfied(value, context))
                    return false;
            }

            return true;
        };
    }
}
