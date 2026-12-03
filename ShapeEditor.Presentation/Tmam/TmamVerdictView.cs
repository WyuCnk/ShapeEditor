using System.Globalization;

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
