using System.Globalization;
using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Presentation.Tmam;

/// <summary>
/// 严格版 TMAM（<c>Solver4</c>）判定在页面上的一块视图。
///
/// <para>
/// 这里只做「判定 → 文案」的投影，不改任何判定语义：
/// <see cref="OutcomeText"/> / <see cref="Rank"/> / <see cref="PinBound"/> /
/// <see cref="FailStage"/> / <see cref="Reason"/> 全部来自
/// <c>Solver4.Solve</c> 的 <c>Solver4Verdict</c>，本类型只把它们翻译成中文并挑一个配色档。
/// </para>
///
/// <para>
/// 结论只有四档（严格版 Solver4 的 <c>Solver4Outcome</c>）：
/// 可做 / 不可做 / 未证明 / 不支持；此外 <c>ReplayFailed</c> 单独显示成「回放失败」
/// （有配方但真实物理回放没通过，绝不谎报可做）。
/// </para>
/// </summary>
public sealed record TmamVerdictView(
    string OutcomeText,
    bool IsSolved,
    int Rank,
    int PinBound,
    string? FailStage,
    string Reason,
    IReadOnlyList<string> RecipeSteps,
    double ElapsedMs)
{
    /// <summary>绿色：可做（严格版求解器找到配方，并且真实物理回放通过）。</summary>
    public const string ToneSolved = "ok";

    /// <summary>红色：不可做，或配方回放失败。</summary>
    public const string ToneUnsolvable = "bad";

    /// <summary>橙色：未证明（半形构造没有覆盖，既不能报可做也不能报不可做）。</summary>
    public const string ToneUnproven = "warn";

    /// <summary>灰色：不支持（非 4 象限）/ 其余兜底。</summary>
    public const string ToneMuted = "muted";

    /// <summary>结论配色档：<c>ok</c> / <c>bad</c> / <c>warn</c> / <c>muted</c>（绿 / 红 / 橙 / 灰）。</summary>
    public string Tone { get; init; } = ToneMuted;

    /// <summary>
    /// 是否在 Solver4 的覆盖范围内（只覆盖 4 象限）。
    /// 为 false 时页面不显示 rank / pin_bound（那些字段没有意义）。
    /// </summary>
    public bool IsSupported { get; init; } = true;

    /// <summary>
    /// 配方步骤（带前态 / 产物的可渲染视图）。
    /// 只有 <see cref="IsSolved"/> 且配方非空时才有内容。
    /// </summary>
    public IReadOnlyList<TmamRecipeStepView> Steps { get; init; } = Array.Empty<TmamRecipeStepView>();

    /// <summary>是否有可展开的配方步骤（只有 <see cref="IsSolved"/> 且配方非空时为 true）。</summary>
    public bool HasRecipeSteps => IsSolved && RecipeSteps.Count > 0;

    /// <summary>耗时文本，例如「12.3 ms」；页面直接拼在「耗时」后面。</summary>
    public string ElapsedText =>
        ElapsedMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms";

    /// <summary>折叠状态下的一行摘要。</summary>
    public string Summary =>
        IsSolved
            ? $"可做（rank {Rank}，pin_bound {PinBound}，耗时 {ElapsedText}）。"
            : IsSupported
                ? $"{OutcomeText}（耗时 {ElapsedText}）。"
                : "仅支持 4 象限。";
}

/// <summary>
/// 配方里的一步（页面用）：序号 + 操作名 + 前态 / 产物缩略图 + 工序类型。
///
/// <para>
/// <see cref="Input"/> 只在拿得到前态时非空（交换链的顺序步骤取上一步产物，
/// 顶针 / 堆叠取唯一输入的产物）；<see cref="SeeStep"/> 非空表示这是重复引用的
/// 占位步骤（「见第 n 步」），页面不重复画预览。
/// </para>
/// </summary>
public sealed record TmamRecipeStepView(
    int Index,
    string Title,
    string Kind,
    ShapeDocument? Input,
    ShapeDocument Output,
    bool IsWaste,
    int? SeeStep,
    string? Block)
{
    /// <summary>交换（蓝）。</summary>
    public const string KindExchange = "exchange";

    /// <summary>顶针（橙）。</summary>
    public const string KindPin = "pin";

    /// <summary>堆叠（绿）。</summary>
    public const string KindStack = "stack";

    /// <summary>原子 / 半破 / 半边装配（灰）。</summary>
    public const string KindAtom = "atom";

    /// <summary>废料（灰虚线）。</summary>
    public const string KindWaste = "waste";

    /// <summary>是否有前态缩略图。</summary>
    public bool HasInput => Input is not null;

    /// <summary>是否是重复引用的占位步骤。</summary>
    public bool IsReference => SeeStep is not null;

    /// <summary>把 Core 的工序类型映射成页面配色类名。</summary>
    public static string KindName(
        RecipeStepKind kind,
        bool isWaste)
    {
        if (isWaste)
        {
            return KindWaste;
        }

        return kind switch
        {
            RecipeStepKind.Pin => KindPin,
            RecipeStepKind.Stack => KindStack,
            RecipeStepKind.Exchange => KindExchange,
            RecipeStepKind.Swap => KindExchange,
            _ => KindAtom
        };
    }
}
