using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Research.Verify.Rules;
using ShapeEditor.Core.Search;

namespace ShapeEditor.Core.Research.Verify;

/// <summary>
/// 实验注册表（设计决策 4）。
///
/// 规则只在这里登记；VerifyService 只按名字取实验，
/// CLI / 服务层都不允许自己 new 规则。
///
/// P1 先提供四条与 P0 基础设施同源的通用判据：
/// - in-range：值域检查；
/// - equivalent-normalized：旋转/镜像归一化检查；
/// - collapse-stable：坍落稳定检查；
/// - no-crystal：无晶体检查。
///
/// 旧项目的 Tmam IHybridRule / IHybridRuleFamily 规则族不在 P1 范围内：
/// 它们需要整套 Tmam Hybrid/Solver 一起迁移，P2 再按同样的注册表模式接入，
/// 而不是在服务里散落 new。
/// </summary>
public static class ExperimentRegistry
{
    private static readonly ExperimentDefinition[] ExperimentArray =
    [
        new ExperimentDefinition(
            "canonical",
            "检查集合是否为合法值域内的等价归一化图形（搜索/排序输出的标准口径）。",
            [
                new InRangeRule(),
                new EquivalentNormalizedRule(),
            ]),

        new ExperimentDefinition(
            "stable",
            "检查集合中的图形在指定数据集坍落模型下是否为稳定态。",
            [
                new InRangeRule(),
                new CollapseStableRule(),
            ]),

        new ExperimentDefinition(
            "crystal-free",
            "检查集合是否只包含无晶体图形。",
            [
                new InRangeRule(),
                new NoCrystalRule(),
            ]),

        new ExperimentDefinition(
            "in-range",
            "只检查 ulong 是否落在 ShapeConfig 的有效位域内。",
            [
                new InRangeRule(),
            ]),
    ];

    private static readonly Dictionary<string, ExperimentDefinition> ByName =
        ExperimentArray.ToDictionary(
            experiment => experiment.Name,
            StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<ExperimentDefinition> Experiments => ExperimentArray;

    public static IReadOnlyList<string> Names { get; } =
        ExperimentArray.Select(experiment => experiment.Name).ToArray();

    /// <summary>
    /// 按名字取实验（大小写不敏感）。
    /// </summary>
    public static ExperimentDefinition Get(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("实验名不能为空。", nameof(name));

        if (!ByName.TryGetValue(name.Trim(), out ExperimentDefinition? experiment))
        {
            throw new ArgumentException(
                $"未知实验：{name}。可用实验：{string.Join(", ", Names)}",
                nameof(name));
        }

        return experiment;
    }

    /// <summary>
    /// 按实验名生成 Func&lt;ShapeDocument,bool&gt;，供流式 VerifyService 使用。
    /// </summary>
    public static Func<ShapeDocument, bool> CreateDocumentCheck(
        string name,
        ShapeConfig config,
        SearchDataset dataset = SearchDataset.Grouped)
    {
        return Get(name).CreateDocumentCheck(config, dataset);
    }

    public static bool TryGet(string name, out ExperimentDefinition experiment)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            experiment = null!;
            return false;
        }

        if (ByName.TryGetValue(name.Trim(), out ExperimentDefinition? found))
        {
            experiment = found;
            return true;
        }

        experiment = null!;
        return false;
    }
}
