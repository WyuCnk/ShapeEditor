using System.Globalization;
using System.IO;
using System.Text;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Analysis.Tmam.G5;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Tests;

/// <summary>
/// TMAM-G5-S 的固定算法探针（<b>不是测试项</b>）：专门跑那 4,872 个特殊图形。
///
/// <code>
/// ShapeEditor.Tests --g5s run --file &lt;bin&gt; --out artifacts/g5s/R1 [--limit N]
/// ShapeEditor.Tests --g5s help
/// </code>
///
/// <para>产物目录：</para>
/// <list type="bullet">
/// <item><c>run.log</c>：判定 / rank / 失败阶段 / L4q2 命中分布 / 前 10 条失败；</item>
/// <item><c>summary.md</c>：覆盖率、rank 分布、失败阶段、L4q2 命中分布、前 10 条失败；</item>
/// <item><c>failures.csv</c>：<c>index,hex,shortCode,rank,stage</c>；</item>
/// <item><c>failures.md</c>：每条失败的竖式图（目标 / 拆后 / 下移后 / 填充后 / 顶针后 / 堆回后）+ 差异。</item>
/// </list>
///
/// <para>失败阶段 <c>pin</c> / <c>stack</c> / <c>compare</c> 全部来自
/// <see cref="G5SpecialVerdict.StageKey"/>；可做 = 堆回后与 canonical 目标逐格一致。</para>
/// </summary>
internal static class G5SpecialProbe
{
    /// <summary>仓库根目录（探针从 bin/Release/net10.0-windows 往上四级）。</summary>
    private static readonly string RepoRoot = Path.GetFullPath(
        Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", ".."));

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;

        if (args.Length == 0 || args[0] != "--g5s")
        {
            return false;
        }

        string command = args.Length > 1 ? args[1] : "help";

        if (command is "help" or "--help" or "-h")
        {
            PrintUsage();
            return true;
        }

        if (command != "run")
        {
            Console.WriteLine($"未知的 G5-S 子命令：{command}");
            PrintUsage();
            exitCode = 1;
            return true;
        }

        Options options;

        try
        {
            options = Options.Parse(args, 2);
        }
        catch (FormatException exception)
        {
            Console.WriteLine("参数错误：" + exception.Message);
            PrintUsage();
            exitCode = 1;
            return true;
        }

        try
        {
            exitCode = Run(options);
        }
        catch (Exception exception)
        {
            Console.WriteLine("G5-S 探针失败：" + exception);
            exitCode = 3;
        }

        return true;
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            "用法：ShapeEditor.Tests --g5s run --file <bin> --out <dir> [--limit N]");
    }

    private static int Run(Options options)
    {
        if (string.IsNullOrEmpty(options.File))
        {
            Console.WriteLine("run 需要 --file <bin>。");
            return 1;
        }

        if (string.IsNullOrEmpty(options.Out))
        {
            Console.WriteLine("run 需要 --out <dir>。");
            return 1;
        }

        string file = ResolvePath(options.File);

        if (!File.Exists(file))
        {
            Console.WriteLine($"找不到数据文件：{file}");
            return 1;
        }

        string outDir = ResolvePath(options.Out);

        Directory.CreateDirectory(outDir);

        using ShapeSetBatchStream stream = ShapeSetStore.OpenBatches(file);

        ShapeConfig config = stream.Config;

        if (config.Layer != G5Special.LayerCount || config.Part != G5Special.PartCount)
        {
            Console.WriteLine(
                $"G5-S 只处理 {G5Special.LayerCount}x{G5Special.PartCount}；" +
                $"数据是 {config.Layer}x{config.Part}，拒绝处理。");
            return 1;
        }

        long fileCount = stream.Header.Count;

        long limit = options.Limit > 0 ? options.Limit : long.MaxValue;

        var stats = new Stats();

        var failures = new List<FailureRow>();

        var watch = System.Diagnostics.Stopwatch.StartNew();

        long index = 0;

        foreach (ulong[] batch in stream.Batches)
        {
            if (index >= limit)
            {
                break;
            }

            int count = batch.Length;

            if (index + count > limit)
            {
                count = (int)(limit - index);
            }

            if (count <= 0)
            {
                break;
            }

            for (int offset = 0; offset < count; offset++)
            {
                ulong value = batch[offset];

                ShapeDocument document = ShapeBridge.ToDocument(value, config);

                G5SpecialVerdict verdict = G5Special.Solve(document);

                Merge(index + offset, value, config, verdict, stats, failures);
            }

            index += count;
        }

        watch.Stop();

        double seconds = Math.Max(watch.Elapsed.TotalSeconds, 0.001);

        RunReport report = new()
        {
            File = file,
            Config = config,
            FileCount = fileCount,
            Limit = options.Limit,
            OutDir = outDir,
            Stats = stats,
            Failures = failures,
            Seconds = seconds
        };

        WriteRunLog(report);
        WriteSummary(report);
        WriteFailuresCsv(report);
        WriteFailuresMarkdown(report);
        PrintConsoleSummary(report);

        return stats.Unsupported > 0 ? 1 : 0;
    }

    private static void Merge(
        long index,
        ulong value,
        ShapeConfig config,
        G5SpecialVerdict verdict,
        Stats stats,
        List<FailureRow> failures)
    {
        stats.Total++;

        int hitIndex = verdict.L4Q2Hit + 1;

        if (hitIndex >= 0 && hitIndex < stats.L4Q2Hits.Length)
        {
            stats.L4Q2Hits[hitIndex]++;
        }

        if (!verdict.Supported)
        {
            stats.Unsupported++;
            failures.Add(new FailureRow(index, value, config, verdict));
            return;
        }

        if (verdict.Rank == 1)
        {
            stats.Rank1++;
        }
        else
        {
            stats.Rank2++;
        }

        if (verdict.Solvable)
        {
            stats.Solvable++;

            if (verdict.Rank == 1)
            {
                stats.Rank1Ok++;
            }
            else
            {
                stats.Rank2Ok++;
            }

            return;
        }

        stats.Failed++;

        if (verdict.Rank == 1)
        {
            stats.Rank1Fail++;
        }
        else
        {
            stats.Rank2Fail++;
        }

        stats.Stages[verdict.StageKey] = stats.Stages.GetValueOrDefault(verdict.StageKey) + 1;

        failures.Add(new FailureRow(index, value, config, verdict));
    }

    private static string ResolvePath(string path)
    {
        return Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(RepoRoot, path));
    }

    /// <summary>L4q2 命中编号的人读说明。</summary>
    private static string HitText(int hit)
    {
        return hit switch
        {
            -1 => "未命中（L4q2 为空 / 晶体）",
            0 => "第 0 条（L4q2=顶针 ⇒ 拆 L4q2）",
            1 => "第 1 条（L4q1 的标记2=真 ⇒ 拆 L4q1、L4q2）",
            2 => "第 2 条（L4q3 的标记1=真 ⇒ 拆 L4q2、L4q3）",
            3 => "第 3 条（标记4=真 ⇒ 拆 L4q0、L4q2、L4q3）",
            4 => "第 4 条（标记3=真 ⇒ 拆 L4q0、L4q1、L4q2）",
            5 => "第 5 条（标记1=假 且 标记2=假 ⇒ 拆 L4q2）",
            6 => "第 6 条（标记2=真 ⇒ 拆 L4q2、L4q3）",
            7 => "第 7 条（标记1=真 ⇒ 拆 L4q1、L4q2）",
            _ => "（未知）"
        };
    }

    /// <summary>L4q2 规则要拆的格子的短文本。</summary>
    private static string StrippedText(G5SpecialVerdict verdict)
    {
        if (verdict.L4Q2Parts.Count == 0)
        {
            return "（不拆）";
        }

        return string.Join(
            "、",
            verdict.L4Q2Parts.Select(part => "L4q" + part.ToString(CultureInfo.InvariantCulture)));
    }

    #region 产物：run.log

    private static void WriteRunLog(RunReport report)
    {
        var builder = new StringBuilder();

        Stats stats = report.Stats;

        builder.AppendLine("# TMAM-G5-S 运行日志");
        builder.AppendLine($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine($"数据：{report.File}");
        builder.AppendLine(
            $"配置：{report.Config.Layer}x{report.Config.Part}；文件头条数 {report.FileCount:N0}");
        builder.AppendLine(
            "limit：" + (report.Limit > 0
                ? report.Limit.ToString("N0", CultureInfo.InvariantCulture)
                : "不限"));
        builder.AppendLine($"产物目录：{report.OutDir}");
        builder.AppendLine("算法：G5-S 固定链（rank → 拆 hybrid → 下移 → 填充 → 真实顶针 → 真实堆回 → 比对）");
        builder.AppendLine();
        builder.AppendLine("== 覆盖 ==");
        builder.AppendLine($"  总记录      {stats.Total:N0}");
        builder.AppendLine($"  可做        {stats.Solvable:N0}");
        builder.AppendLine($"  失败        {stats.Failed:N0}");
        builder.AppendLine($"  超出范围    {stats.Unsupported:N0}");
        builder.AppendLine();
        builder.AppendLine("== rank 分布 ==");
        builder.AppendLine($"  rank1  总数 {stats.Rank1:N0}；可做 {stats.Rank1Ok:N0}；失败 {stats.Rank1Fail:N0}");
        builder.AppendLine($"  rank2  总数 {stats.Rank2:N0}；可做 {stats.Rank2Ok:N0}；失败 {stats.Rank2Fail:N0}");
        builder.AppendLine();
        builder.AppendLine("== 失败阶段 ==");

        if (stats.Failed == 0)
        {
            builder.AppendLine("  （没有失败）");
        }
        else
        {
            foreach (string stage in new[] { "pin", "stack", "compare" })
            {
                builder.AppendLine($"  {stage,-8} {stats.Stages.GetValueOrDefault(stage):N0}");
            }
        }

        builder.AppendLine();
        builder.AppendLine("== L4q2 命中分布 ==");

        for (int hit = -1; hit <= 7; hit++)
        {
            builder.AppendLine($"  {HitText(hit)}  {stats.L4Q2Hits[hit + 1]:N0}");
        }

        builder.AppendLine();
        builder.AppendLine("== 前 10 条失败 ==");

        if (report.Failures.Count == 0)
        {
            builder.AppendLine("  （没有失败）");
        }
        else
        {
            foreach (FailureRow failure in report.Failures.Take(10))
            {
                builder.AppendLine(
                    $"  index {failure.Index:N0}  {failure.ShortCode}  " +
                    $"rank{failure.Verdict.Rank}  {failure.Verdict.StageKey}  " +
                    $"L4q2={failure.Verdict.L4Q2Hit}");
            }
        }

        builder.AppendLine();
        builder.AppendLine("== 机器可读指标 ==");
        builder.AppendLine($"records={stats.Total}");
        builder.AppendLine($"solvable={stats.Solvable}");
        builder.AppendLine($"failed={stats.Failed}");
        builder.AppendLine($"unsupported={stats.Unsupported}");
        builder.AppendLine($"rank1={stats.Rank1}");
        builder.AppendLine($"rank2={stats.Rank2}");
        builder.AppendLine($"rank1ok={stats.Rank1Ok}");
        builder.AppendLine($"rank2ok={stats.Rank2Ok}");
        builder.AppendLine($"stage_pin={stats.Stages.GetValueOrDefault("pin")}");
        builder.AppendLine($"stage_stack={stats.Stages.GetValueOrDefault("stack")}");
        builder.AppendLine($"stage_compare={stats.Stages.GetValueOrDefault("compare")}");
        builder.AppendLine($"l4q2_none={stats.L4Q2Hits[0]}");
        builder.AppendLine($"l4q2_0={stats.L4Q2Hits[1]}");
        builder.AppendLine($"l4q2_1={stats.L4Q2Hits[2]}");
        builder.AppendLine($"l4q2_2={stats.L4Q2Hits[3]}");
        builder.AppendLine($"l4q2_3={stats.L4Q2Hits[4]}");
        builder.AppendLine($"l4q2_4={stats.L4Q2Hits[5]}");
        builder.AppendLine($"l4q2_5={stats.L4Q2Hits[6]}");
        builder.AppendLine($"l4q2_6={stats.L4Q2Hits[7]}");
        builder.AppendLine($"l4q2_7={stats.L4Q2Hits[8]}");
        builder.AppendLine($"seconds={report.Seconds:F3}");

        File.WriteAllText(
            Path.Combine(report.OutDir, "run.log"),
            builder.ToString(),
            Utf8NoBom);
    }

    #endregion

    #region 产物：summary.md

    private static void WriteSummary(RunReport report)
    {
        var builder = new StringBuilder();

        Stats stats = report.Stats;

        double rate = stats.Total == 0 ? 0 : 100.0 * stats.Solvable / stats.Total;

        builder.AppendLine("# G5-S 覆盖率摘要");
        builder.AppendLine();
        builder.AppendLine($"- 时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine(
            $"- 数据：`{report.File}`（{report.Config.Layer}x{report.Config.Part}，" +
            $"{report.FileCount:N0} 条）");
        builder.AppendLine(
            "- limit：" + (report.Limit > 0
                ? report.Limit.ToString("N0", CultureInfo.InvariantCulture)
                : "不限"));
        builder.AppendLine($"- 产物目录：`{report.OutDir}`");
        builder.AppendLine(
            $"- 用时：{report.Seconds:F1} s；吞吐 " +
            $"{stats.Total / Math.Max(report.Seconds, 0.001):N0} 条/秒");
        builder.AppendLine();
        builder.AppendLine("## 覆盖");
        builder.AppendLine();
        builder.AppendLine("| 项 | 条数 | 占比 |");
        builder.AppendLine("|---|---:|---:|");
        builder.AppendLine($"| 总记录 | {stats.Total:N0} | 100% |");
        builder.AppendLine($"| 可做 | {stats.Solvable:N0} | {rate:F2}% |");
        builder.AppendLine($"| 失败 | {stats.Failed:N0} | {100.0 - rate:F2}% |");
        builder.AppendLine($"| 超出范围 | {stats.Unsupported:N0} | - |");
        builder.AppendLine();
        builder.AppendLine("> 可做 = 拆 hybrid → 下移 → 填充 → 真实顶针 → 真实堆回后，与 canonical 目标逐格一致。");
        builder.AppendLine();
        builder.AppendLine("## rank 分布");
        builder.AppendLine();
        builder.AppendLine("| rank | 可做 | 失败 | 合计 |");
        builder.AppendLine("|---|---:|---:|---:|");
        builder.AppendLine(
            $"| rank1 | {stats.Rank1Ok:N0} | {stats.Rank1Fail:N0} | {stats.Rank1:N0} |");
        builder.AppendLine(
            $"| rank2 | {stats.Rank2Ok:N0} | {stats.Rank2Fail:N0} | {stats.Rank2:N0} |");
        builder.AppendLine();
        builder.AppendLine("## 失败阶段");
        builder.AppendLine();
        builder.AppendLine("| 阶段 | 条数 |");
        builder.AppendLine("|---|---:|");
        builder.AppendLine($"| pin | {stats.Stages.GetValueOrDefault("pin"):N0} |");
        builder.AppendLine($"| stack | {stats.Stages.GetValueOrDefault("stack"):N0} |");
        builder.AppendLine($"| compare | {stats.Stages.GetValueOrDefault("compare"):N0} |");
        builder.AppendLine();
        builder.AppendLine("## L4q2 命中分布");
        builder.AppendLine();
        builder.AppendLine("| 命中 | 说明 | 条数 |");
        builder.AppendLine("|---|---|---:|");

        for (int hit = -1; hit <= 7; hit++)
        {
            builder.AppendLine(
                $"| {hit} | {HitText(hit)} | {stats.L4Q2Hits[hit + 1]:N0} |");
        }

        builder.AppendLine();
        builder.AppendLine("## 前 10 条失败");
        builder.AppendLine();

        if (report.Failures.Count == 0)
        {
            builder.AppendLine("（没有失败）");
        }
        else
        {
            builder.AppendLine("| index | shortCode | rank | 阶段 | L4q2 |");
            builder.AppendLine("|---:|---|---:|---|---:|");

            foreach (FailureRow failure in report.Failures.Take(10))
            {
                builder.AppendLine(
                    $"| {failure.Index:N0} | `{failure.ShortCode}` | " +
                    $"{failure.Verdict.Rank} | {failure.Verdict.StageKey} | " +
                    $"{failure.Verdict.L4Q2Hit} |");
            }
        }

        builder.AppendLine();
        builder.AppendLine("## 说明");
        builder.AppendLine();
        builder.AppendLine("- 失败按卡住的阶段分类：`pin`（真实顶针失败）、`stack`（真实堆回失败 / 料没停回原层）、`compare`（堆回后与目标不一致）。");
        builder.AppendLine("- L4q2 命中编号：−1 = 未命中（L4q2 为空 / 晶体）；0 = 顶针；1–7 = 普通形状的七条。");
        builder.AppendLine("- 完整失败竖式图见同目录 `failures.md`；机器可读清单见 `failures.csv`。");

        File.WriteAllText(
            Path.Combine(report.OutDir, "summary.md"),
            builder.ToString(),
            Utf8NoBom);
    }

    #endregion

    #region 产物：failures.csv

    private static void WriteFailuresCsv(RunReport report)
    {
        var builder = new StringBuilder();

        builder.AppendLine("index,hex,shortCode,rank,stage");

        foreach (FailureRow failure in report.Failures)
        {
            builder.Append(failure.Index.ToString(CultureInfo.InvariantCulture));
            builder.Append(',');
            builder.Append(failure.Hex);
            builder.Append(',');
            builder.Append(Csv(failure.ShortCode));
            builder.Append(',');
            builder.Append(failure.Verdict.Rank.ToString(CultureInfo.InvariantCulture));
            builder.Append(',');
            builder.Append(failure.Verdict.StageKey);
            builder.AppendLine();
        }

        File.WriteAllText(
            Path.Combine(report.OutDir, "failures.csv"),
            builder.ToString(),
            Utf8NoBom);
    }

    private static string Csv(string text)
    {
        return "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    #endregion

    #region 产物：failures.md

    private static void WriteFailuresMarkdown(RunReport report)
    {
        var builder = new StringBuilder();

        Stats stats = report.Stats;

        builder.AppendLine("# G5-S 失败清单（人读）");
        builder.AppendLine();
        builder.AppendLine(
            $"处理 {stats.Total:N0} 条；可做 {stats.Solvable:N0}；失败 {stats.Failed:N0}；" +
            $"pin {stats.Stages.GetValueOrDefault("pin"):N0}；" +
            $"stack {stats.Stages.GetValueOrDefault("stack"):N0}；" +
            $"compare {stats.Stages.GetValueOrDefault("compare"):N0}。");
        builder.AppendLine();
        builder.AppendLine(
            "> 竖式图按「上 = 顶、下 = 底」每层四个象限书写；" +
            "`T` 普通 / `c` 晶体 / `P` 顶针 / `.` 空，q0 在最左、q3 在最右。");
        builder.AppendLine();

        foreach (FailureRow failure in report.Failures)
        {
            G5SpecialVerdict verdict = failure.Verdict;

            builder.AppendLine(
                $"## #{failure.Index:N0}  rank{verdict.Rank}  stage={verdict.StageKey}");
            builder.AppendLine();
            builder.AppendLine($"- shortCode：`{failure.ShortCode}`");
            builder.AppendLine($"- hex：`{failure.Hex}`");
            builder.AppendLine($"- L4q2：{HitText(verdict.L4Q2Hit)}");
            builder.AppendLine($"- 拆掉的 L4 格：{StrippedText(verdict)}");
            builder.AppendLine($"- 说明：{verdict.Note}");

            if (verdict.Diff.Length > 0)
            {
                builder.AppendLine($"- 差异：{verdict.Diff}");
            }

            builder.AppendLine();

            AppendLadder(builder, "目标 T（canonical）", verdict.Target);
            AppendLadder(builder, "拆后 R", verdict.Remainder);
            AppendLadder(builder, "下移后", verdict.Shifted);
            AppendLadder(builder, "填充后", verdict.Filled);
            AppendLadder(builder, "顶针后", verdict.Pinned);
            AppendLadder(builder, "堆回后", verdict.Stacked);

            builder.AppendLine();
        }

        File.WriteAllText(
            Path.Combine(report.OutDir, "failures.md"),
            builder.ToString(),
            Utf8NoBom);
    }

    /// <summary>多行竖式图（顶层在前，带层号与 q0..q3 表头）。</summary>
    private static void AppendLadder(
        StringBuilder builder,
        string label,
        ShapeDocument? shape)
    {
        builder.AppendLine($"{label}（顶层在前）");

        if (shape is null)
        {
            builder.AppendLine("  （这一步没有图形）");
            builder.AppendLine();
            return;
        }

        builder.AppendLine("        q0123");

        for (int layer = shape.LayerCount - 1; layer >= 0; layer--)
        {
            builder.AppendLine($"    L{layer}  {Solver4Text.Layer(shape, layer)}");
        }

        builder.AppendLine();
    }

    #endregion

    #region 控制台

    private static void PrintConsoleSummary(RunReport report)
    {
        Stats stats = report.Stats;

        double rate = stats.Total == 0 ? 0 : 100.0 * stats.Solvable / stats.Total;

        Console.WriteLine();
        Console.WriteLine("== G5-S 运行结果 ==");
        Console.WriteLine($"  数据 {Path.GetFileName(report.File)}；产物 {report.OutDir}");
        Console.WriteLine(
            $"  处理 {stats.Total:N0} 条；可做 {stats.Solvable:N0}（{rate:F2}%）；" +
            $"失败 {stats.Failed:N0}；超出范围 {stats.Unsupported:N0}；用时 {report.Seconds:F1}s");
        Console.WriteLine(
            $"  rank1 {stats.Rank1:N0}（可做 {stats.Rank1Ok:N0} / 失败 {stats.Rank1Fail:N0}）；" +
            $"rank2 {stats.Rank2:N0}（可做 {stats.Rank2Ok:N0} / 失败 {stats.Rank2Fail:N0}）");

        if (stats.Failed > 0)
        {
            Console.WriteLine(
                $"  失败阶段：pin {stats.Stages.GetValueOrDefault("pin"):N0}；" +
                $"stack {stats.Stages.GetValueOrDefault("stack"):N0}；" +
                $"compare {stats.Stages.GetValueOrDefault("compare"):N0}");

            Console.WriteLine();
            Console.WriteLine("  前 10 条失败：");

            foreach (FailureRow failure in report.Failures.Take(10))
            {
                Console.WriteLine(
                    $"    index {failure.Index:N0}；{failure.ShortCode}；" +
                    $"rank{failure.Verdict.Rank}；{failure.Verdict.StageKey}；" +
                    $"L4q2={failure.Verdict.L4Q2Hit}");
            }
        }
    }

    #endregion

    #region 数据类

    /// <summary>一条失败记录。</summary>
    private sealed class FailureRow
    {
        public FailureRow(
            long index,
            ulong value,
            ShapeConfig config,
            G5SpecialVerdict verdict)
        {
            Index = index;
            Verdict = verdict;
            Hex = value.ToString("X16", CultureInfo.InvariantCulture);
            ShortCode = ShapeBridge.ToShortCode(value, config);
        }

        public long Index { get; }

        public string Hex { get; }

        public string ShortCode { get; }

        public G5SpecialVerdict Verdict { get; }
    }

    /// <summary>累计统计。</summary>
    private sealed class Stats
    {
        public long Total;

        public long Solvable;

        public long Failed;

        public long Unsupported;

        public long Rank1;

        public long Rank2;

        public long Rank1Ok;

        public long Rank1Fail;

        public long Rank2Ok;

        public long Rank2Fail;

        /// <summary>下标 = L4q2 命中编号 + 1；下标 0 = 未命中（−1）。</summary>
        public readonly long[] L4Q2Hits = new long[9];

        public readonly Dictionary<string, long> Stages = new(StringComparer.Ordinal);
    }

    /// <summary>一次运行的完整现场（写产物用）。</summary>
    private sealed class RunReport
    {
        public required string File { get; init; }

        public required ShapeConfig Config { get; init; }

        public required long FileCount { get; init; }

        public required int Limit { get; init; }

        public required string OutDir { get; init; }

        public required Stats Stats { get; init; }

        public required List<FailureRow> Failures { get; init; }

        public required double Seconds { get; init; }
    }

    /// <summary>命令行参数。</summary>
    private sealed class Options
    {
        public string File { get; private init; } = string.Empty;

        public string Out { get; private init; } = string.Empty;

        public int Limit { get; private init; }

        public static Options Parse(string[] args, int start)
        {
            string file = string.Empty;
            string outPath = string.Empty;
            int limit = 0;

            for (int index = start; index < args.Length; index++)
            {
                string name = args[index];

                string Next(string option)
                {
                    if (index + 1 >= args.Length)
                    {
                        throw new FormatException($"{option} 缺少参数。");
                    }

                    return args[++index];
                }

                switch (name)
                {
                    case "--file":
                        file = Next(name);
                        break;

                    case "--out":
                        outPath = Next(name);
                        break;

                    case "--limit":
                        if (!int.TryParse(
                                Next(name),
                                NumberStyles.Integer,
                                CultureInfo.InvariantCulture,
                                out limit))
                        {
                            throw new FormatException("--limit 需要整数。");
                        }

                        break;

                    default:
                        throw new FormatException($"未知参数 {name}。");
                }
            }

            return new Options
            {
                File = file,
                Out = outPath,
                Limit = Math.Max(0, limit)
            };
        }
    }

    #endregion
}
