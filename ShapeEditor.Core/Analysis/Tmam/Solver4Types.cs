using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam;

/// <summary>
/// Solver4 的结论类别（理论 II §4）。
///
/// <para>
/// 与 <see cref="PipelineOutcome"/> 的三分类平行，但显式区分
/// 「穷尽后否定」与「我们的半形模板没实现」——后者不能算作不可制作。
/// </para>
/// </summary>
public enum Solver4Outcome
{
    /// <summary>找到配方，并且真实物理回放逐格通过。</summary>
    Solved,

    /// <summary>穷尽尾部与起点后证明不可制作。</summary>
    Unsolvable,

    /// <summary>
    /// 半形的可构造性未证明：既不能报可做，也不能报不可做。
    /// H ≥ 6 走 §4 的真实通用构造（<see cref="Solver4.TryBuildHalf"/>）；
    /// 构造不覆盖时记这一档（「未知」），而不是 <see cref="Unsolvable"/>。
    /// H ≤ 5 则对应理论 II §3 的四类模板没有覆盖到该半形。
    /// </summary>
    HalfUnproven,

    /// <summary>该目标不在 Solver4 的覆盖范围（非四象限）。</summary>
    Unsupported,

    /// <summary>找到了配方，但真实物理回放不通过（内部缺陷，绝不谎报可做）。</summary>
    ReplayFailed
}

/// <summary>失败 / 未证明发生在哪一步。与导出 CSV 的 <c>stage</c> 列一致。</summary>
public enum Solver4Stage
{
    None,

    /// <summary>规则 A（四条列内铁律）。</summary>
    RuleA,

    /// <summary>含针稳态类 K。</summary>
    Support,

    /// <summary>交换起点（两列半形 / 单次交换）。</summary>
    Start,

    /// <summary>尾部（顶针 / 堆叠逆推）。</summary>
    Tail,

    /// <summary>真实物理回放。</summary>
    Replay,

    /// <summary>半形构造缺失：H ≤ 5 是理论 II §3 的四类模板没覆盖；
    /// H ≥ 6 是 §4 的通用半边构造（ExchangeChain）未覆盖。</summary>
    TemplateMissing
}

/// <summary>一条两列半形的可构造性证据等级。</summary>
public enum Solver4HalfKind
{
    /// <summary>
    /// 内容列满足 n = 4 的带柱列判据 S（论文定理 3）：
    /// 该半形可以由「内容列 + 满柱」的四件套经真实交换链拼出（子配方可回放）。
    /// H ≥ 6 时也记这一档：它表示「ExchangeChain 真实构造成功」，
    /// 正是 §4 通用半边构造的来源。
    /// </summary>
    PillarPieces,

    /// <summary>理论 II §3 的第四类模板「顶部安全封盖追加」：由更低的同形前驱经真实 Pin / Stack 得到。</summary>
    TemplateFour,

    /// <summary>
    /// 只有两列规则 A + 整半稳定（理论 II §2.1 的 4q4l 充要判据，
    /// §3 声称四类模板覆盖全体 4q5l 半形）。这是**理论断言级**证据：
    /// 没有随配方给出逐格构造步序。
    ///
    /// <para><b>只用于 H ≤ 5</b>。H ≥ 6 不允许记这一档：半边层必须走 §4 的
    /// 真实通用构造，构造不覆盖时报 <see cref="Solver4Outcome.HalfUnproven"/>。</para>
    /// </summary>
    TheoryDirect
}

/// <summary>一条两列半形（或基础上料）的构造计划。</summary>
/// <param name="Half">半形本体：内容只落在 <paramref name="Start"/> 起的两个象限。</param>
/// <param name="Start">该半形第一列的象限号。</param>
/// <param name="Kind">证据等级。</param>
/// <param name="Note">判定说明（写进报告）。</param>
/// <param name="Recipe">真实子配方；<see cref="Solver4HalfKind.TheoryDirect"/> 为 null。</param>
public sealed record Solver4HalfPlan(
    ShapeDocument Half,
    int Start,
    Solver4HalfKind Kind,
    string Note,
    Recipe? Recipe)
{
    /// <summary>
    /// 该半形直接来自 <c>halves.bin</c> 白名单：可造性与整半稳定性都由表保证。
    /// 交换脚手架（半形 + 满柱）的合法性 / 稳定性因此不再重复检查 ——
    /// 满柱列本身合法且接地，给稳定半形加接地满柱不会让任何格失去支撑。
    /// </summary>
    public bool Whitelisted { get; init; }
}

/// <summary>
/// 交换起点节点（<see cref="RecipeKind.Solver4Swap"/>）的明细。
///
/// <para>
/// 全部形状都写在**切点框架**里：<see cref="Operand"/> = Rotate(目标, −<see cref="Axis"/>)，
/// 于是切缝固定落在第 2 与第 3 象限之间，<see cref="LeftHalf"/> 占象限 0–1、
/// <see cref="RightHalf"/> 占象限 2–3。
/// </para>
///
/// <para>
/// 真实物理语义：<see cref="LeftStart"/> = 左半形 + 东侧满柱（脚手架），
/// <see cref="RightStart"/> = 西侧满柱 + 右半形。两次 <see cref="ShapePhysics.Cut"/>
/// 分别剥掉脚手架，再由一次 <see cref="ShapeExchange.Exchange"/> 交叉拼合，
/// 所需输出必须逐格等于 <see cref="Operand"/>（拼合后不再结算）。
/// </para>
public sealed record Solver4SwapDetails(
    int Axis,
    ShapeDocument Operand,
    ShapeDocument LeftHalf,
    ShapeDocument RightHalf,
    ShapeDocument LeftStart,
    ShapeDocument RightStart,
    ShapeDocument Product,
    ShapeDocument? Waste,
    Solver4HalfKind LeftKind,
    Solver4HalfKind RightKind);

/// <summary>
/// 基础原子节点（<see cref="RecipeKind.Atom"/>）的明细：
/// 半形（两列）或末端堆叠的标准上料（单层 / 双层）。
/// 回放用真实物理判定「规则 A + 一次下落不动」，不复制判定逻辑。
/// </summary>
public sealed record Solver4AtomDetails(
    string Note,
    Solver4HalfKind? Kind = null);

/// <summary>Solver4 的求解选项。</summary>
public sealed record Solver4Options
{
    public static Solver4Options Default { get; } = new();

    /// <summary>
    /// 严格模式：半形必须有具体构造证据（S 四件套或模板四），
    /// 不接受只看「规则 A + 整半稳定」的理论断言。4q5l 复核用。
    /// </summary>
    public bool RequireHalfEvidence { get; init; }

    /// <summary>
    /// 是否为可构造的半形附带真实交换链子配方（<see cref="Solver4HalfKind.PillarPieces"/>）。
    ///
    /// <para>
    /// <b>关掉即「只判定」模式</b>（探针 <c>--fast</c>）：半形的可制造性直接由论文定理
    /// 「每列规则 A + 整半稳定」判定（理论 II §2.1；4q5l 由 §3 的「四类模板覆盖全体」
    /// 保证判据仍是这两条），<b>不构造子配方、不调用
    /// <see cref="Production.ExchangeChain.TryBuild"/></b>，配方里两个半形记
    /// <see cref="RecipeKind.Atom"/>（<see cref="Solver4HalfKind.TheoryDirect"/>）。
    /// </para>
    ///
    /// <para>
    /// 判定结论与打开时逐条相同（子配方只是证据，不参与接受 / 拒绝）；交换节点保留，
    /// 外层 <see cref="Production.Replay.Verify"/> 仍用真实 Cut / 一次真实交换
    /// 验证顶层确实拼得出目标，所以这是「用定理代替构造」，不是「跳过验证」。
    /// 批量校验用 <c>--fast</c> 可省掉全部交换链搜索。
    /// </para>
    ///
    /// <para><b>H ≥ 6 例外</b>：半边层必须走 §4 的真实通用构造，判定本身就依赖
    /// <see cref="Production.ExchangeChain.TryBuild"/>，所以 6 层及以上即使
    /// <c>--fast</c> 也会真实构造并附上子配方。</para>
    /// </summary>
    public bool BuildHalfRecipes { get; init; } = true;

    /// <summary>
    /// 半边白名单（数据集自带的 <c>halves.bin</c>）。
    ///
    /// <para>非 null 时，两列半形的可制造性<b>只查这张表</b>：在表里 ⇒ 可造，
    /// 不在表里 ⇒ 不可造（<see cref="Solver4Outcome.Unsolvable"/>）；
    /// 不再跑规则 A 与整半稳定性。表本身就是「每列规则 A + 整半稳定」的穷尽结果
    /// （4q4l 8,148 条 / 4q5l 67,674 条）。</para>
    ///
    /// <para>为 null 时走原来的判据（理论 II §2.1）。白名单路径下交换节点与
    /// 顶层真实 <c>Cut</c> + <c>Exchange</c> 回放完全保留。</para>
    /// </summary>
    public HalfWhitelist? Halves { get; init; }

    /// <summary>模板四（降格 + 顶针 / 堆叠）的递归深度上限。</summary>
    public int MaxHalfTemplateDepth { get; init; } = 1;

    /// <summary>
    /// 求解后是否在 Solver4 内部再跑一遍完整回放
    /// （<see cref="Production.Replay.Verify"/>）。
    ///
    /// <para>
    /// <b>默认关闭</b>（2026-12-01 起）。原因：内部自检与批量探针外层的
    /// <see cref="Production.Replay.Verify"/> 是同一件事，配方已经造出来之后
    /// 再在内部回放一次，等于把每条 Solved 配方的物理回放做两遍。
    /// 批量校验的正确做法是<b>外层回放兜底</b>：探针 / 调用方对每条 Solved 配方
    /// 仍然逐条调用 <see cref="Production.Replay.Verify"/>，一条都不少。
    /// </para>
    ///
    /// <para>
    /// 打开后（<c>SelfVerify = true</c>）单个调用方不依赖外层也能拿到
    /// 「回放不通过 ⇒ <see cref="Solver4Outcome.ReplayFailed"/>」的结论，
    /// 适合一次性求解、没有外层回放的场景。
    /// </para>
    /// </summary>
    public bool SelfVerify { get; init; }

    /// <summary>把每个候选的否决原因也写进 Notes（人工诊断用，批量跑时关掉）。</summary>
    public bool DebugNotes { get; init; }
    /// <summary>
    /// 参考实现 <c>Solver4(certificate_first=True)</c>：五层的
    /// <c>pin_families</c> 用「最大静止集合 + 块支撑」精确判据
    /// （<see cref="Solver4Inverse.PinImageMatches"/>）代替每族一次正向 Pin。
    ///
    /// <para>默认关闭：正向 Pin 用真实物理，判定与构造同源；打开后省一次
    /// <see cref="Physics.ShapePhysics.Pin"/>，但输出的族仍须另找制造证书。</para>
    /// </summary>
    public bool CertificateFirst { get; init; }
}

/// <summary>Solver4 的结论。</summary>
public sealed record Solver4Verdict(
    Solver4Outcome Outcome,
    Recipe? Recipe,
    Solver4Stage FailStage,
    string Reason,
    IReadOnlyList<string> Notes)
{
    public bool IsSolved => Outcome == Solver4Outcome.Solved;

    /// <summary>配方里顶针次数（理论 II 的「尾部顶针次数」）。</summary>
    public int Rank => Recipe?.Rank ?? 0;

    public static Solver4Verdict Of(
        Solver4Outcome outcome,
        Recipe? recipe,
        Solver4Stage stage,
        string reason,
        List<string> notes)
    {
        return new Solver4Verdict(outcome, recipe, stage, reason, notes.ToArray());
    }
}

/// <summary>
/// 图形 → 逐格文本（诊断 / 失败文档用）。
/// <c>T</c> 普通角、<c>c</c> 晶体、<c>P</c> 针、<c>.</c> 空；层之间用 <c>|</c> 分隔，z0 在前。
/// </summary>
public static class Solver4Text
{
    /// <summary>单格字符。</summary>
    public static char Cell(
        ShapeDocument shape,
        int layer,
        int part)
    {
        return shape[layer, part].Type switch
        {
            CellType.Empty => '.',
            CellType.Pin => 'P',
            CellType.Crystal => 'c',
            _ => 'T'
        };
    }

    /// <summary>某一层的四（n）个字符。</summary>
    public static string Layer(ShapeDocument shape, int layer)
    {
        var buffer = new char[shape.PartCount];

        for (int part = 0; part < shape.PartCount; part++)
        {
            buffer[part] = Cell(shape, layer, part);
        }

        return new string(buffer);
    }

    /// <summary>整图：<c>z0..zH-1</c> 顺序，层用 <c>|</c> 分隔。</summary>
    public static string Describe(ShapeDocument shape)
    {
        var builder = new System.Text.StringBuilder();

        for (int layer = 0; layer < shape.LayerCount; layer++)
        {
            if (layer > 0)
            {
                builder.Append('|');
            }

            builder.Append(Layer(shape, layer));
        }

        return builder.ToString();
    }

    /// <summary>整图：<c>zH-1..z0</c> 顺序（人看图习惯，顶层在前），层用 <c>|</c> 分隔。</summary>
    public static string DescribeTopDown(ShapeDocument shape)
    {
        var builder = new System.Text.StringBuilder();

        for (int layer = shape.LayerCount - 1; layer >= 0; layer--)
        {
            if (layer < shape.LayerCount - 1)
            {
                builder.Append('|');
            }

            builder.Append(Layer(shape, layer));
        }

        return builder.ToString();
    }
}

