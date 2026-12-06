using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Collections.Concurrent;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Analysis.Tmam.G5;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Services;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Tests;

/// <summary>
/// TMAM-G5 实验框架的命令行入口（<b>不是测试项</b>，与 <c>--solver4</c> 同一层的探针）。
///
/// <code>
/// ShapeEditor.Tests --g5 run --file &lt;bin&gt; [--conditions &lt;json&gt;] [--mode failfast|full]
///                         [--limit N] [--threads 1] [--max-failures N] [--out artifacts/g5/R1]
/// ShapeEditor.Tests --g5 help
/// </code>
///
/// <para>每轮产物目录（默认 <c>artifacts/g5/R&lt;n&gt;/</c>）：</para>
/// <list type="bullet">
/// <item><c>conditions.json</c>：本轮条件表（从 <c>--conditions</c> 复制，或缺失时写出内置 R1 基线）；</item>
/// <item><c>run.log</c>：判定分布 / iteration 命中分布 / 失败阶段 / 尝试次数 / 命中位置分布 / 首例失败；</item>
/// <item><c>failures.csv</c>：失败图形（FailFast 1 行，Full 全部，受 <c>--max-failures</c> 限制）；</item>
/// <item><c>summary.md</c>：与上轮差异 / 表规模 / 下一步建议。</item>
/// </list>
///
/// <para>FailFast 串行处理（命中即停，不浪费算力）；Full 可以按 <c>--threads</c> 在批内并行，
/// 合并顺序仍按记录下标，所以结果与线程数无关。</para>
/// </summary>
internal static class G5Probe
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

        if (args.Length == 0 || args[0] != "--g5")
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
            Console.WriteLine($"未知的 G5 子命令：{command}");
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
            Console.WriteLine("G5 探针失败：" + exception);
            exitCode = 3;
        }

        return true;
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            "用法：ShapeEditor.Tests --g5 run --file <bin> [--conditions <json>] " +
            "[--mode failfast|full] [--limit N] [--threads N] [--max-failures N] " +
            "[--out artifacts/g5/R1]");
    }

    private static HalfWhitelist? _halves;

    private static G5FillMode _fillMode = G5FillMode.Old;

    private static int Run(Options options)
    {
        _fillMode = options.FillMode;

        if (!string.IsNullOrEmpty(options.Shape))
        {
            return RunSingle(options);
        }

        if (string.IsNullOrEmpty(options.File))
        {
            Console.WriteLine("run 需要 --file <bin>。");
            return 1;
        }

        string file = ResolvePath(options.File);

        if (!File.Exists(file))
        {
            Console.WriteLine($"找不到数据文件：{file}");
            return 1;
        }

        string outDir = ResolvePath(
            string.IsNullOrEmpty(options.Out) ? "artifacts/g5/R1" : options.Out);

        Directory.CreateDirectory(outDir);

        string conditionsPath = ResolveConditions(options, outDir);

        G5ConditionSet set = G5ConditionSet.Load(conditionsPath);

        // 半边白名单：数据目录里的 halves.bin（有就用，没有就 I3/I4 判不了）。
        HalfWhitelist? halves = LoadHalves(options.File);

        _halves = halves;

        // 产物目录里的 conditions.json 始终是本轮实际使用的条件表。
        string artifactConditions = Path.Combine(outDir, "conditions.json");

        if (!SamePath(conditionsPath, artifactConditions))
        {
            File.Copy(conditionsPath, artifactConditions, overwrite: true);
        }


        IReadOnlyList<string> warnings = G5PredicateEvaluator.Validate(set);

        var stats = new Stats();

        var failures = new List<FailureRow>();

        FailureRow? firstFailure = null;

        long allocatedBefore = GC.GetTotalAllocatedBytes(precise: false);

        int gen0Before = GC.CollectionCount(0);
        int gen1Before = GC.CollectionCount(1);
        int gen2Before = GC.CollectionCount(2);

        var watch = System.Diagnostics.Stopwatch.StartNew();

        string mode = options.Mode;

        // 默认吃满 CPU：failfast 也按批并行（停止语义 = 含失败的第一个批次）。
        int threads = Math.Clamp(
            options.Threads > 0 ? options.Threads : Environment.ProcessorCount,
            1,
            32);

        using ShapeSetBatchStream stream = ShapeSetStore.OpenBatches(file);

        ShapeConfig config = stream.Config;

        if (config.Part != 4)
        {
            Console.WriteLine(
                $"G5 是 4 象限特化框架，数据是 {config.Layer}x{config.Part}，拒绝处理。");
            return 1;
        }

        long fileCount = stream.Header.Count;

        long limit = options.Limit > 0 ? options.Limit : long.MaxValue;

        long index = 0;

        long lastProgressIndex = 0;

        TimeSpan lastProgressAt = TimeSpan.Zero;

        foreach (ulong[] batch in stream.Batches)
        {
            if (index >= limit || (mode == "failfast" && firstFailure is not null))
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

            var rows = new Row[count];

            // failfast：任一线程发现"条件表没给出结论"就 Cancel，所有线程尽快退出；
            // full：正常算完整批。
            using var batchCancel = new CancellationTokenSource();

            var batchOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = threads,
                CancellationToken = batchCancel.Token,
            };

            try
            {
                // 块分区（每块 4096 条，块内顺序）：减少 Parallel.For 每项一次委托 +
                // 调度开销，也避免 65,536 个 Row 同时存活把 ShapeDocument 拖进 gen1/gen2。
                // 取消只在块边界检查；块内发现 failfast 失败就 Cancel 并退出本块。
                Parallel.ForEach(
                    Partitioner.Create(0, count, 4096),
                    batchOptions,
                    range =>
                    {
                        batchCancel.Token.ThrowIfCancellationRequested();

                        for (int offset = range.Item1; offset < range.Item2; offset++)
                        {
                            Row row = Evaluate(batch[offset], config, set);

                            rows[offset] = row;

                            if (mode == "failfast" && IsConditionFailure(row.Verdict))
                            {
                                // 记下这一条（含索引），然后让所有块尽快退出。
                                batchCancel.Cancel();
                                return;
                            }
                        }
                    });
            }
            catch (OperationCanceledException)
            {
                // 预期：failfast 命中失败后取消剩余块。
            }

            for (int offset = 0; offset < count; offset++)
            {
                if (rows[offset] is not null)
                {
                    Merge(rows[offset], index + offset, stats, failures, options, ref firstFailure);
                }
            }

            index += count;

            // 进度行：每 100 万条或每 30 秒往 progress.log 追加一行（后台跑的时候能盯）。
            if (index - lastProgressIndex >= 1_000_000 ||
                watch.Elapsed - lastProgressAt >= TimeSpan.FromSeconds(30))
            {
                lastProgressIndex = index;
                lastProgressAt = watch.Elapsed;

                string line =
                    $"已处理 {stats.Processed:N0} 条；" +
                    $"I2 {stats.HitIterations.GetValueOrDefault(G5Iteration.I2):N0}；" +
                    $"I3 {stats.HitIterations.GetValueOrDefault(G5Iteration.I3):N0}；" +
                    $"I4 {stats.HitIterations.GetValueOrDefault(G5Iteration.I4):N0}；" +
                    $"I5 {stats.HitIterations.GetValueOrDefault(G5Iteration.I5):N0}；" +
                    $"simple {stats.Simple:N0}；失败 {failures.Count:N0}；" +
                    $"用时 {watch.Elapsed.TotalSeconds:F0}s；" +
                    $"首例 {(firstFailure is null ? "-" : firstFailure.Index.ToString("N0"))}";

                Console.WriteLine(line);

                try
                {
                    File.AppendAllText(
                        Path.Combine(outDir, "progress.log"),
                        line + Environment.NewLine);
                }
                catch (IOException)
                {
                    // 进度写不进去不影响主流程。
                }
            }

            // FailFast：这一批里出现「条件表没给出结论」的记录就停；
            // 批内并行不影响语义，停的位置是「含失败的第一个批次」。
            if (mode == "failfast" && firstFailure is not null)
            {
                break;
            }
        }

        watch.Stop();

        double seconds = Math.Max(watch.Elapsed.TotalSeconds, 0.001);

        long allocatedBytes = GC.GetTotalAllocatedBytes(precise: false) - allocatedBefore;

        RunReport report = new()
        {
            Set = set,
            ConditionsPath = conditionsPath,
            ArtifactConditionsPath = artifactConditions,
            File = file,
            Config = config,
            FileCount = fileCount,
            Mode = mode,
            Threads = threads,
            Limit = options.Limit,
            OutDir = outDir,
            Warnings = warnings,
            Stats = stats,
            Failures = failures,
            FirstFailure = firstFailure,
            Seconds = seconds,
            AllocatedBytes = allocatedBytes,
            Gen0 = GC.CollectionCount(0) - gen0Before,
            Gen1 = GC.CollectionCount(1) - gen1Before,
            Gen2 = GC.CollectionCount(2) - gen2Before
        };

        WriteRunLog(report);
        WriteFailures(report);
        WriteFailureMarkdown(report);
        WriteSummary(report);

        PrintConsoleSummary(report);

        return stats.Failed + stats.Unsupported > 0 ? 1 : 0;
    }

    private static string ResolveConditions(Options options, string outDir)
    {
        if (!string.IsNullOrEmpty(options.Conditions))
        {
            return ResolvePath(options.Conditions);
        }

        string path = Path.Combine(outDir, "conditions.json");

        if (File.Exists(path))
        {
            return path;
        }

        File.WriteAllText(path, G5ConditionSet.BaselineJson + Environment.NewLine, Utf8NoBom);

        return path;
    }

    private static string ResolvePath(string path)
    {
        return Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(RepoRoot, path));
    }

    private static bool SamePath(string left, string right)
    {
        return string.Equals(
            Path.GetFullPath(left),
            Path.GetFullPath(right),
            StringComparison.OrdinalIgnoreCase);
    }

    private static Row Evaluate(ulong value, ShapeConfig config, G5ConditionSet set)
    {
        ShapeDocument document = ShapeBridge.ToDocument(value, config);

        // 批量路径不要诊断对象（trace / notes / Pre）：成功时只留结论；
        // 失败很少，命中失败后再用完整诊断重算一次，保证 failures.md 的轨迹不变。
        G5Verdict verdict = G5Evaluator.Shared.Solve(
            document,
            set,
            _halves,
            diagnostics: false,
            fillMode: _fillMode);

        bool failed = verdict.Outcome is G5Outcome.Failed or G5Outcome.Unsupported;

        if (failed)
        {
            verdict = G5Evaluator.Shared.Solve(
                document,
                set,
                _halves,
                diagnostics: true,
                fillMode: _fillMode);
        }

        return new Row(value, failed ? document : null, verdict);
    }

    /// <summary>
    /// 是否算「条件表没给出结论」的失败（FailFast 的停止条件）。
    ///
    /// <para>无晶体的 simple 可做 / 不可做、以及 AC/BC 命中，都是确定结论，不停。</para>
    /// </summary>
    private static bool IsConditionFailure(G5Verdict verdict)
    {
        return verdict.Outcome is G5Outcome.Failed or G5Outcome.Unsupported;
    }

    private static void Merge(
        Row row,
        long index,
        Stats stats,
        List<FailureRow> failures,
        Options options,
        ref FailureRow? firstFailure)
    {
        stats.Processed++;
        stats.AttemptsTotal += row.Verdict.Attempts;
        stats.AttemptsMax = Math.Max(stats.AttemptsMax, row.Verdict.Attempts);
        stats.WidthMax = Math.Max(stats.WidthMax, row.Verdict.Width);

        switch (row.Verdict.Outcome)
        {
            case G5Outcome.Unsupported:
                stats.Unsupported++;
                break;

            case G5Outcome.SimpleSolved:
                stats.Simple++;
                break;

            case G5Outcome.Unsolvable:
                stats.Unsolvable++;
                break;

            case G5Outcome.AcHit:
            case G5Outcome.BcHit:
                stats.Ac++;

                if (row.Verdict.Rank <= 0)
                {
                    stats.Rank0++;
                }
                else if (row.Verdict.Rank == 1)
                {
                    stats.Rank1++;
                }
                else
                {
                    stats.Rank2Plus++;
                }

                stats.CountIteration(row.Verdict.HitIteration);
                stats.CountHitPosition(row.Verdict.HitRulePosition);
                stats.HitLayerCounts[row.Verdict.HitLayer] =
                    stats.HitLayerCounts.GetValueOrDefault(row.Verdict.HitLayer) + 1;
                break;

            default:
                stats.Failed++;

                G5FailurePoint? point = row.Verdict.Failure;

                if (point is not null)
                {
                    stats.Stages[point.Stage] = stats.Stages.GetValueOrDefault(point.Stage) + 1;
                    stats.FailLayerCounts[point.LayerKey] =
                        stats.FailLayerCounts.GetValueOrDefault(point.LayerKey) + 1;
                    stats.FailPredicateBits[point.PredicateBits] =
                        stats.FailPredicateBits.GetValueOrDefault(point.PredicateBits) + 1;
                    stats.FailLocalKeys[point.LocalKey] =
                        stats.FailLocalKeys.GetValueOrDefault(point.LocalKey) + 1;
                }

                break;
        }

        // 命中（AC/BC/simple 可做）与「无晶体不可做」都不是条件表的失败，不写 failures.csv。
        if (row.Verdict.IsHit || row.Verdict.Outcome == G5Outcome.Unsolvable)
        {
            return;
        }

        var failure = new FailureRow(index, row, row.Verdict.Failure);

        firstFailure ??= failure;

        if (failures.Count < options.MaxFailures)
        {
            failures.Add(failure);
        }
        else
        {
            stats.TruncatedFailures++;
        }
    }

    #region 产物：run.log

    private static void WriteRunLog(RunReport report)
    {
        var builder = new StringBuilder();

        Stats stats = report.Stats;

        builder.AppendLine("# TMAM-G5 运行日志");
        builder.AppendLine($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine($"条件表：{report.ConditionsPath}");
        builder.AppendLine($"数据：{report.File}");
        builder.AppendLine(
            $"配置：{report.Config.Layer}x{report.Config.Part}；文件头条数 {report.FileCount:N0}");
        builder.AppendLine(
            $"模式：{report.Mode}；线程 {report.Threads}；" +
            $"limit {(report.Limit > 0 ? report.Limit.ToString("N0", CultureInfo.InvariantCulture) : "不限")}");
        builder.AppendLine($"产物目录：{report.OutDir}");
        builder.AppendLine();

        builder.AppendLine("== 表规模 ==");
        builder.AppendLine(report.Set.DescribeScale());
        builder.AppendLine();

        builder.AppendLine("== 谓词表（predicateBits 的位序）==");
        builder.AppendLine(new G5PredicateEvaluator(report.Set).DescribeLibrary());
        builder.AppendLine();

        builder.AppendLine("== 条件表自检 ==");

        if (report.Warnings.Count == 0)
        {
            builder.AppendLine("  无警告");
        }
        else
        {
            foreach (string warning in report.Warnings)
            {
                builder.AppendLine("  警告：" + warning);
            }
        }

        builder.AppendLine();

        builder.AppendLine("== 判定分布 ==");
        builder.AppendLine($"  可做：I1/I2 命中（AC）              {stats.Ac:N0}");
        builder.AppendLine($"  可做：I0 simple（无晶体 + 稳定）    {stats.Simple:N0}");
        builder.AppendLine($"  不可做：I0 simple（无晶体 + 不稳定）{stats.Unsolvable:N0}");
        builder.AppendLine($"  失败：条件表未命中                  {stats.Failed:N0}");
        builder.AppendLine($"  超出范围（非 4 象限）               {stats.Unsupported:N0}");
        builder.AppendLine($"  合计                                {stats.Processed:N0}");
        builder.AppendLine();

        builder.AppendLine("== iteration 命中分布 ==");

        foreach (G5Iteration iteration in G5Iterations.All)
        {
            string label = iteration.IsFixed() ? "命中（固定判据）" : "命中";

            builder.AppendLine(
                $"  {iteration.Name()} {label}   " +
                $"{stats.HitIterations.GetValueOrDefault(iteration):N0}");
        }

        builder.AppendLine($"  I0 判不可做（无晶体）  {stats.Unsolvable:N0}");
        builder.AppendLine($"  未命中（走完 I1–I5）   {stats.Failed + stats.Unsupported:N0}");
        builder.AppendLine();

        builder.AppendLine("== 失败阶段分布 ==");

        if (stats.Stages.Count == 0)
        {
            builder.AppendLine("  （没有失败）");
        }
        else
        {
            foreach (KeyValuePair<string, long> pair in stats.Stages
                         .OrderByDescending(pair => pair.Value))
            {
                builder.AppendLine($"  {pair.Key,-18} {pair.Value:N0}");
            }
        }

        builder.AppendLine();

        builder.AppendLine("== 尝试次数（候选规则数）==");
        builder.AppendLine($"  总尝试次数 {stats.AttemptsTotal:N0}");
        builder.AppendLine(
            $"  平均 {stats.AttemptsTotal / Math.Max(1, stats.Processed):F2} 次/条；" +
            $"单条最大 {stats.AttemptsMax:N0}（attempts_width {stats.WidthMax:N0}）");
        builder.AppendLine();

        builder.AppendLine("== 命中位置分布（命中规则是第几条）==");
        builder.AppendLine($"  第 1 条   {stats.HitPosition1:N0}");
        builder.AppendLine($"  第 2 条   {stats.HitPosition2:N0}");
        builder.AppendLine($"  第 3+ 条  {stats.HitPosition3Plus:N0}");
        builder.AppendLine($"  默认动作  {stats.HitPositionDefault:N0}");
        builder.AppendLine();

        builder.AppendLine("== rank 分布（命中的构造）==");
        builder.AppendLine($"  rank 0（不用顶针）  {stats.Rank0:N0}");
        builder.AppendLine($"  rank 1              {stats.Rank1:N0}");
        builder.AppendLine($"  rank ≥ 2            {stats.Rank2Plus:N0}");
        builder.AppendLine();

        builder.AppendLine("== 失败层分布 ==");

        if (stats.FailLayerCounts.Count == 0)
        {
            builder.AppendLine("  （没有失败）");
        }
        else
        {
            foreach (KeyValuePair<string, int> pair in stats.FailLayerCounts
                         .OrderByDescending(pair => pair.Value))
            {
                builder.AppendLine($"  {pair.Key,-6} {pair.Value:N0}");
            }
        }

        builder.AppendLine();

        builder.AppendLine("== 失败 localKey 频次（前 8）==");

        if (stats.FailLocalKeys.Count == 0)
        {
            builder.AppendLine("  （没有失败）");
        }
        else
        {
            foreach (KeyValuePair<string, int> pair in stats.FailLocalKeys
                         .OrderByDescending(pair => pair.Value)
                         .Take(8))
            {
                builder.AppendLine($"  {pair.Value,8:N0}  {pair.Key}");
            }
        }

        builder.AppendLine();

        builder.AppendLine("== 失败 predicateBits 频次（前 8）==");

        if (stats.FailPredicateBits.Count == 0)
        {
            builder.AppendLine("  （没有失败）");
        }
        else
        {
            foreach (KeyValuePair<string, int> pair in stats.FailPredicateBits
                         .OrderByDescending(pair => pair.Value)
                         .Take(8))
            {
                builder.AppendLine($"  {pair.Value,8:N0}  [{pair.Key}]");
            }
        }

        builder.AppendLine();

        builder.AppendLine("== 首例失败 ==");

        if (report.FirstFailure is null)
        {
            builder.AppendLine("  （没有失败）");
        }
        else
        {
            FailureRow first = report.FirstFailure;

            builder.AppendLine($"  index     {first.Index:N0}");
            builder.AppendLine($"  hex       {first.Hex}");
            builder.AppendLine($"  shortCode {first.ShortCode}");
            builder.AppendLine($"  竖式图（顶层在前）{Solver4Text.DescribeTopDown(first.Document)}");
            builder.AppendLine(
                $"  规范化    最高晶体旋到 q0：rotation={first.Verdict.Rotation}；" +
                "localKey / predicateBits 是 canonical 坐标，hex / shortCode 仍是原图");
            builder.AppendLine($"  rank      {first.Verdict.Rank}（成功构造才 > 0）");

            G5FailurePoint? point = first.Point;

            if (point is null)
            {
                builder.AppendLine("  （没有失败定位）");
            }
            else
            {
                builder.AppendLine($"  iteration {point.Iteration.Name()}；阶段 {point.Stage}");
                builder.AppendLine($"  layer     {point.LayerKey}");
                builder.AppendLine($"  localKey  {point.LocalKey}");
                builder.AppendLine($"  predicateBits [{point.PredicateBits}]");
                builder.AppendLine($"  matchedRule {point.MatchedRule}");
                builder.AppendLine($"  candidateRules {point.CandidateRules}");
                builder.AppendLine($"  说明      {point.Note}");
            }

            builder.AppendLine($"  预计算    {first.Verdict.Pre?.Describe() ?? "(无)"}");

            G5Precompute? pre = first.Verdict.Pre;

            if (pre is null)
            {
                builder.AppendLine("  可交换层上界（未知）");
            }
            else if (pre.SwapOnlyHeight == 0)
            {
                builder.AppendLine("  可交换层上界：swapOnly 为空（非空层全是无晶体层）");
            }
            else
            {
                builder.AppendLine(
                    $"  可交换层上界 L{pre.SwappableLayer}" +
                    "（swapOnly 从顶部逐层去掉，到这一层才可交换）");
            }
        }

        builder.AppendLine();
        builder.AppendLine("== 首例失败的 iteration 轨迹 ==");

        if (report.FirstFailure is null)
        {
            builder.AppendLine("  （没有失败）");
        }
        else
        {
            foreach (G5IterationResult step in report.FirstFailure.Verdict.Iterations)
            {
                builder.AppendLine($"  {step.Iteration.Name()} {DescribeStep(step)}：{step.Note}");

                foreach (G5SlotOutcome slot in step.Slots)
                {
                    builder.AppendLine(
                        $"      槽位 {slot.Slot}（{(slot.Invoked ? "已调用" : "未调用")}）" +
                        $"：{slot.Note}");
                }
            }
        }

        builder.AppendLine();
        builder.AppendLine("== 机器可读指标（summary 与上轮比较用）==");
        builder.AppendLine($"records={stats.Processed}");
        builder.AppendLine($"ac={stats.Ac}");
        builder.AppendLine($"simple={stats.Simple}");
        builder.AppendLine($"unsolvable={stats.Unsolvable}");
        builder.AppendLine($"failed={stats.Failed}");
        builder.AppendLine($"unsupported={stats.Unsupported}");
        builder.AppendLine($"firstFailureIndex={(report.FirstFailure?.Index ?? -1)}");
        builder.AppendLine($"firstFailureHex={report.FirstFailure?.Hex ?? "-"}");
        builder.AppendLine($"seconds={report.Seconds:F3}");
        builder.AppendLine($"allocated_bytes={report.AllocatedBytes}");
        builder.AppendLine($"allocated_per_record={report.AllocatedBytes / Math.Max(1, report.Stats.Processed)}");
        builder.AppendLine($"gc_gen0={report.Gen0}");
        builder.AppendLine($"gc_gen1={report.Gen1}");
        builder.AppendLine($"gc_gen2={report.Gen2}");

        builder.AppendLine();
        builder.AppendLine("失败清单（人读）：failures.md（竖式图 + 支撑标记）");

        File.WriteAllText(
            Path.Combine(report.OutDir, "run.log"),
            builder.ToString(),
            Utf8NoBom);
    }

    #endregion

    #region 产物：failures.csv

    private static void WriteFailures(RunReport report)
    {
        var builder = new StringBuilder();

        builder.AppendLine(
            "index,hex,shortCode,iteration,layer,localKey,predicateBits,matchedRule,candidateRules");

        foreach (FailureRow failure in report.Failures)
        {
            G5FailurePoint? point = failure.Point;

            builder.Append(failure.Index.ToString(CultureInfo.InvariantCulture));
            builder.Append(',');
            builder.Append(failure.Hex);
            builder.Append(',');
            builder.Append(Csv(failure.ShortCode));
            builder.Append(',');
            builder.Append(point?.Iteration.Name() ?? "-");
            builder.Append(',');
            builder.Append(point?.LayerKey ?? "-");
            builder.Append(',');
            builder.Append(Csv(point?.LocalKey ?? "-"));
            builder.Append(',');
            builder.Append(Csv(point?.PredicateBits ?? "-"));
            builder.Append(',');
            builder.Append(Csv(point?.MatchedRule ?? "-"));
            builder.Append(',');
            builder.Append(Csv(point?.CandidateRules ?? "-"));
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

    /// <summary>iteration 轨迹的一行摘要（summary.md 用）：每步的状态短语。</summary>
    private static string CompactTrace(G5Verdict verdict)
    {
        var builder = new StringBuilder();

        builder.Append("轨迹：");

        foreach (G5IterationResult step in verdict.Iterations)
        {
            builder.Append(step.Iteration.Name()).Append(' ').Append(DescribeStep(step)).Append('；');
        }

        return builder.ToString();
    }

    /// <summary>iteration 轨迹里一步的状态短语（未实现 / 不适用 / 停在阶段 / 结论）。</summary>
    private static string DescribeStep(G5IterationResult step)
    {
        if (!step.Implemented)
        {
            return "未实现";
        }

        if (step.Outcome is null)
        {
            return step.Stage.Length > 0 ? "停在 " + step.Stage : "不适用";
        }

        return step.Outcome.Value switch
        {
            G5Outcome.AcHit => "AC 命中",
            G5Outcome.BcHit => "BC 命中",
            G5Outcome.SimpleSolved => "可做（simple）",
            G5Outcome.Unsolvable => "不可做（simple）",
            _ => "失败" + (step.Stage.Length > 0 ? "（" + step.Stage + "）" : string.Empty)
        };
    }

    /// <summary>人读的失败报告：竖式图 + 每层局部键（含支撑标记）。</summary>
    private static void WriteFailureMarkdown(RunReport report)
    {
        var entries = new List<G5FailureMarkdownEntry>();

        foreach (FailureRow failure in report.Failures)
        {
            if (failure.Point is null)
            {
                continue;
            }

            entries.Add(new G5FailureMarkdownEntry(
                failure.Index,
                failure.ShortCode,
                failure.Document,
                failure.Verdict,
                failure.Point));
        }

        Stats stats = report.Stats;

        string summary =
            $"处理 {stats.Processed:N0} 条；I2 命中（AC）{stats.Ac:N0}；" +
            $"I0 simple 可做 {stats.Simple:N0}；失败 {stats.Failed:N0}；" +
            $"首例 index {(report.FirstFailure is null ? "-" : report.FirstFailure.Index.ToString(CultureInfo.InvariantCulture))}";

        File.WriteAllText(
            Path.Combine(report.OutDir, "failures.md"),
            G5FailureMarkdown.Render(summary, entries),
            Utf8NoBom);
    }

    #endregion

    /// <summary>
    /// 半边白名单：优先数据目录里的 <c>halves.bin</c>；
    /// 单图形模式（没有 --file）时用 4q5l 数据集里的那份。
    /// </summary>
    private static HalfWhitelist? LoadHalves(string dataFile)
    {
        string? path = null;

        if (!string.IsNullOrEmpty(dataFile))
        {
            string? directory = Path.GetDirectoryName(dataFile);

            if (!string.IsNullOrEmpty(directory))
            {
                path = Path.Combine(directory, "halves.bin");
            }
        }

        path ??= DefaultHalves;

        return !string.IsNullOrEmpty(path) && File.Exists(path)
            ? HalfWhitelist.Load(path)
            : null;
    }

    /// <summary>4q5l 数据集的半边白名单（单图形模式的默认值）。</summary>
    private const string DefaultHalves =
        @"E:\Shapez2.Next\Shapez2.App\bin\Release\net10.0\data\p4_l5\grouped\halves.bin";

    #region 单图形模式

    /// <summary>
    /// 单图形模式：<c>--g5 run --shape "&lt;shortCode&gt;"</c>。
    /// 只跑这一个图形（规范化 → I0..I5），打印结论 + 完整管线轨迹；
    /// 退出码：可做 0 / 不可做或失败 1。
    /// </summary>
    private static int RunSingle(Options options)
    {
        string code = options.Shape.Trim();

        int layers = code.Split(':').Length;

        ParseResult parsed = new ShortCodeParser().Parse(code, layers, 4);

        if (!parsed.Success || parsed.Document is null)
        {
            Console.WriteLine($"短代码解析失败：{parsed.Error}");
            return 2;
        }

        G5ConditionSet set = string.IsNullOrEmpty(options.Conditions)
            ? G5ConditionSet.Baseline()
            : G5ConditionSet.Load(options.Conditions);

        HalfWhitelist? halves = LoadHalves(
            string.IsNullOrEmpty(options.File) ? string.Empty : options.File);

        if (options.FillTrace)
        {
            ShapeDocument canonical = G5Normalize.ToCanonical(
                parsed.Document,
                out int traceRotation);

            Console.WriteLine(
                $"== FastFill 逐格诊断（canonical，rotation={traceRotation}） ==");
            Console.WriteLine(G5CrystalFill.FastFillTrace(canonical));
            Console.WriteLine();
        }

        G5Verdict verdict = G5Evaluator.Shared.Solve(
            parsed.Document,
            set,
            halves,
            fillMode: options.FillMode);

        string text = DescribeSingle(code, parsed.Document, verdict);

        Console.WriteLine(text);

        if (!string.IsNullOrEmpty(options.Out))
        {
            Directory.CreateDirectory(options.Out);

            File.WriteAllText(
                Path.Combine(options.Out, "single.md"),
                text,
                Utf8NoBom);
        }

        bool solvable = verdict.Outcome is
            G5Outcome.AcHit or G5Outcome.BcHit or G5Outcome.SimpleSolved;

        return solvable ? 0 : 1;
    }

    /// <summary>单图形的结论 + 管线轨迹（每步都有竖式图，复用 Solver4Text）。</summary>
    private static string DescribeSingle(string code, ShapeDocument document, G5Verdict verdict)
    {
        var builder = new StringBuilder();

        builder.AppendLine("# G5 单图形结果");
        builder.AppendLine();
        builder.AppendLine($"shortCode  {code}");
        builder.AppendLine("竖式图（顶层在前）");

        G5Ladder.AppendShape(builder, "  ", document);

        builder.AppendLine($"层 × 象限   {document.LayerCount} × {document.PartCount}");
        builder.AppendLine($"结论        {verdict.Outcome}");
        builder.AppendLine($"原因        {verdict.Reason}");

        if (verdict.HitIteration is not null)
        {
            builder.AppendLine(
                $"命中        {verdict.HitIteration.Value.Name()}（层 {verdict.HitLayer}）");
        }

        builder.AppendLine($"规范化      rotation={verdict.Rotation}");
        builder.AppendLine($"rank        {verdict.Rank}");
        builder.AppendLine();

        ShapeDocument? target = verdict.Pre?.Shape;

        foreach (G5IterationResult iteration in verdict.Iterations)
        {
            if (iteration.Trace.Count == 0)
            {
                continue;
            }

            builder.AppendLine($"== {G5Iterations.Name(iteration.Iteration)} ==");

            ShapeDocument? lastShape = null;

            foreach (G5TraceStep step in iteration.Trace)
            {
                G5Ladder.AppendStep(builder, "  ", step);

                if (step.Shape is not null)
                {
                    lastShape = step.Shape;
                }
            }

            bool compareStage = iteration.Trace.Any(step => step.Title == "compare");

            if (compareStage && lastShape is not null && target is not null)
            {
                string diff = G5ShapeDiff.Describe(target, lastShape);

                if (diff.Length > 0)
                {
                    builder.AppendLine($"  差异 {diff}");
                }
            }

            builder.AppendLine();
        }

        return builder.ToString();
    }

    #endregion

    #region 产物：summary.md

    private static void WriteSummary(RunReport report)
    {
        var builder = new StringBuilder();

        Stats stats = report.Stats;

        builder.AppendLine($"# G5 本轮摘要（{report.Set.Name}）");
        builder.AppendLine();
        builder.AppendLine($"- 时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine($"- 数据：`{report.File}`（{report.Config.Layer}x{report.Config.Part}，{report.FileCount:N0} 条）");
        builder.AppendLine($"- 模式：{report.Mode}；线程 {report.Threads}；产物目录 `{report.OutDir}`");
        builder.AppendLine($"- 用时：{report.Seconds:F1} s；吞吐 {stats.Processed / Math.Max(report.Seconds, 0.001):N0} 条/秒");
        builder.AppendLine(
            $"- 分配：{report.AllocatedBytes / 1024.0 / 1024.0:F1} MiB" +
            $"（{report.AllocatedBytes / Math.Max(1, stats.Processed)} B/条）；" +
            $"GC {report.Gen0}/{report.Gen1}/{report.Gen2}");
        builder.AppendLine();

        builder.AppendLine("## 判定分布");
        builder.AppendLine();
        builder.AppendLine("| 结论 | 条数 |");
        builder.AppendLine("|---|---:|");
        builder.AppendLine($"| 可做：I1/I2 命中（AC） | {stats.Ac:N0} |");
        builder.AppendLine($"| 可做：I0 simple（无晶体 + 稳定） | {stats.Simple:N0} |");
        builder.AppendLine($"| 不可做：I0 simple（无晶体 + 不稳定） | {stats.Unsolvable:N0} |");
        builder.AppendLine($"| 失败：条件表未命中 | {stats.Failed:N0} |");
        builder.AppendLine($"| 超出范围 | {stats.Unsupported:N0} |");
        builder.AppendLine($"| 合计 | {stats.Processed:N0} |");
        builder.AppendLine();

        builder.AppendLine("> I0 是简单图形（无晶体）的固定判据：正向 / 负向两个结论都直接结束，不进 I1–I5。");
        builder.AppendLine();

        builder.AppendLine("## iteration 命中分布");
        builder.AppendLine();
        builder.AppendLine("| iteration | 命中 |");
        builder.AppendLine("|---|---:|");

        foreach (G5Iteration iteration in G5Iterations.All)
        {
            builder.AppendLine(
                $"| {iteration.Name()} | {stats.HitIterations.GetValueOrDefault(iteration):N0} |");
        }

        builder.AppendLine($"| I0 判不可做（无晶体） | {stats.Unsolvable:N0} |");
        builder.AppendLine($"| 未命中（I1–I5） | {stats.Failed + stats.Unsupported:N0} |");
        builder.AppendLine();

        builder.AppendLine("## 表规模");
        builder.AppendLine();
        builder.AppendLine("```");
        builder.AppendLine(report.Set.DescribeScale());
        builder.AppendLine("```");
        builder.AppendLine();

        builder.AppendLine("## 失败阶段");
        builder.AppendLine();

        if (stats.Stages.Count == 0)
        {
            builder.AppendLine("（没有失败）");
        }
        else
        {
            builder.AppendLine("| 阶段 | 条数 |");
            builder.AppendLine("|---|---:|");

            foreach (KeyValuePair<string, long> pair in stats.Stages
                         .OrderByDescending(pair => pair.Value))
            {
                builder.AppendLine($"| {pair.Key} | {pair.Value:N0} |");
            }
        }

        builder.AppendLine();

        builder.AppendLine("## 首例失败");
        builder.AppendLine();

        FailureRow? first = report.FirstFailure;

        if (first is null)
        {
            builder.AppendLine("（没有失败）");
        }
        else
        {
            builder.AppendLine("```");
            builder.AppendLine($"index      {first.Index:N0}");
            builder.AppendLine($"hex        {first.Hex}");
            builder.AppendLine($"shortCode  {first.ShortCode}");
            builder.AppendLine($"竖式图      {Solver4Text.DescribeTopDown(first.Document)}");

            if (first.Point is not null)
            {
                builder.AppendLine($"iteration  {first.Point.Iteration.Name()}");
                builder.AppendLine($"阶段        {first.Point.Stage}");
                builder.AppendLine($"layer       {first.Point.LayerKey}");
                builder.AppendLine($"localKey    {first.Point.LocalKey}");
                builder.AppendLine($"predicateBits [{first.Point.PredicateBits}]");
                builder.AppendLine($"matchedRule {first.Point.MatchedRule}");
                builder.AppendLine($"candidateRules {first.Point.CandidateRules}");
                builder.AppendLine($"说明        {first.Point.Note}");
            }

            builder.AppendLine($"预计算      {first.Verdict.Pre?.Describe() ?? "(无)"}");
            builder.AppendLine(
                $"规范化      rotation={first.Verdict.Rotation}（最高晶体旋到 q0；localKey/predicateBits 为 canonical 坐标）");
            builder.AppendLine($"rank        {first.Verdict.Rank}");
            builder.AppendLine("```");
            builder.AppendLine();
            builder.AppendLine(CompactTrace(first.Verdict));
            builder.AppendLine();
            builder.AppendLine(
                "> 竖式图按「上 = 顶、下 = 底」每层四个象限书写；" +
                "`T` 普通 / `c` 晶体 / `P` 顶针 / `.` 空，z0 在最右。");
        }

        builder.AppendLine();

        builder.AppendLine("## 与上轮差异");
        builder.AppendLine();
        builder.AppendLine(BuildPreviousDiff(report));
        builder.AppendLine();

        builder.AppendLine("## 下一步建议");
        builder.AppendLine();

        foreach (string suggestion in SuggestNextSteps(report))
        {
            builder.AppendLine($"- {suggestion}");
        }

        File.WriteAllText(
            Path.Combine(report.OutDir, "summary.md"),
            builder.ToString(),
            Utf8NoBom);
    }

    /// <summary>
    /// 与上一轮比较：表规模（规则 / 谓词条数）+ 判定分布 + 首例失败。
    /// 上轮信息从 <c>R&lt;n−1&gt;/conditions.json</c> 与 <c>run.log</c> 的机器可读指标段读。
    /// </summary>
    private static string BuildPreviousDiff(RunReport report)
    {
        var builder = new StringBuilder();

        DirectoryInfo directory = new(report.OutDir);

        string name = directory.Name;

        if (!name.StartsWith('R') ||
            !int.TryParse(name[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int round) ||
            round <= 1)
        {
            builder.AppendLine("本轮是基线（R1），没有上轮可比。");
            return builder.ToString();
        }

        string previousDir = Path.Combine(
            directory.Parent?.FullName ?? RepoRoot,
            "R" + (round - 1).ToString(CultureInfo.InvariantCulture));

        if (!Directory.Exists(previousDir))
        {
            builder.AppendLine($"没有找到上轮目录 `{previousDir}`，跳过比较。");
            return builder.ToString();
        }

        builder.AppendLine($"上轮目录：`{previousDir}`");
        builder.AppendLine();

        string previousConditions = Path.Combine(previousDir, "conditions.json");

        if (File.Exists(previousConditions))
        {
            try
            {
                G5ConditionSet previous = G5ConditionSet.Load(previousConditions);

                builder.AppendLine("| 项 | 上轮 | 本轮 | 变化 |");
                builder.AppendLine("|---|---:|---:|---:|");
                builder.AppendLine(
                    $"| 规则条数 | {previous.RuleCount:N0} | {report.Set.RuleCount:N0} | " +
                    $"{report.Set.RuleCount - previous.RuleCount:+#;-#;0} |");
                builder.AppendLine(
                    $"| 键位宽合计 | {previous.KeyBitWidth:N0} | {report.Set.KeyBitWidth:N0} | " +
                    $"{report.Set.KeyBitWidth - previous.KeyBitWidth:+#;-#;0} |");
                builder.AppendLine(
                    $"| 谓词条数 | {previous.PredicateOrder.Count:N0} | " +
                    $"{report.Set.PredicateOrder.Count:N0} | " +
                    $"{report.Set.PredicateOrder.Count - previous.PredicateOrder.Count:+#;-#;0} |");
                builder.AppendLine();
            }
            catch (Exception exception)
            {
                builder.AppendLine($"上轮条件表读不出来：{exception.Message}");
                builder.AppendLine();
            }
        }

        string previousLog = Path.Combine(previousDir, "run.log");

        if (!File.Exists(previousLog))
        {
            builder.AppendLine("上轮没有 run.log，判定分布与首例失败无法比较。");
            return builder.ToString();
        }

        Dictionary<string, string> previousMetrics = ReadMetrics(previousLog);

        string Previous(string key)
        {
            return previousMetrics.TryGetValue(key, out string? value) ? value : "-";
        }

        builder.AppendLine("| 项 | 上轮 | 本轮 |");
        builder.AppendLine("|---|---:|---:|");
        builder.AppendLine($"| 处理条数 | {Previous("records")} | {report.Stats.Processed:N0} |");
        builder.AppendLine($"| AC 命中 | {Previous("ac")} | {report.Stats.Ac:N0} |");
        builder.AppendLine($"| simple 可做（无晶体） | {Previous("simple")} | {report.Stats.Simple:N0} |");
        builder.AppendLine($"| simple 不可做（无晶体） | {Previous("unsolvable")} | {report.Stats.Unsolvable:N0} |");
        builder.AppendLine($"| 失败 | {Previous("failed")} | {report.Stats.Failed:N0} |");
        builder.AppendLine($"| 首例失败 index | {Previous("firstFailureIndex")} | {report.FirstFailure?.Index.ToString(CultureInfo.InvariantCulture) ?? "-"} |");
        builder.AppendLine($"| 首例失败 hex | `{Previous("firstFailureHex")}` | `{report.FirstFailure?.Hex ?? "-"}` |");
        builder.AppendLine();

        string previousFirst = Previous("firstFailureHex");
        string currentFirst = report.FirstFailure?.Hex ?? "-";

        if (previousFirst != currentFirst)
        {
            builder.AppendLine(
                $"**首例失败已经变化**：`{previousFirst}` → `{currentFirst}`。");
        }
        else
        {
            builder.AppendLine("首例失败没有变化（同一批图形仍然是第一批挡路的）。");
        }

        return builder.ToString();
    }

    private static Dictionary<string, string> ReadMetrics(string path)
    {
        var metrics = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (string line in File.ReadLines(path, Encoding.UTF8))
        {
            int equals = line.IndexOf('=');

            if (equals <= 0)
            {
                continue;
            }

            string key = line[..equals].Trim();

            if (key.Length == 0)
            {
                continue;
            }

            metrics[key] = line[(equals + 1)..].Trim();
        }

        return metrics;
    }

    private static IReadOnlyList<string> SuggestNextSteps(RunReport report)
    {
        var suggestions = new List<string>();

        G5FailurePoint? point = report.FirstFailure?.Point;

        if (point is null)
        {
            suggestions.Add("本轮没有失败，可以直接进入下一轮：跑 Full 确认全量，再压缩表规模。");
            return suggestions;
        }

        switch (point.Stage)
        {
            case "no-strip":
                suggestions.Add(
                    $"失败阶段是 no-strip：整轮表一条都没拆。下一步在 {point.LayerKey} 加第一条 strip 规则，" +
                    "键先用本轮的 localKey 作为起点（把不需要的位换成 `*`）。");
                suggestions.Add(
                    $"该图层的局部键：`{point.LocalKey}`；谓词取值（位序见 run.log）：`[{point.PredicateBits}]`。");
                break;

            case "ac-miss":
                if (!point.Facts.Enable.Any(value => value))
                {
                    suggestions.Add(
                        $"失败阶段是 ac-miss，而且 {point.LayerKey} 的 enable 全 0：" +
                        "说明上面那几层没有拆（表是 keep），本层即使想拆也没资格。" +
                        "下一步先给上面那一层加 strip 规则，enable 才能传下来。");
                }
                else
                {
                    suggestions.Add(
                        $"失败阶段是 ac-miss：{point.LayerKey} 拆完仍不可交换。" +
                        "下一步让 enable 继续往下传（下一层的规则也要拆），或者放宽本层条件。");
                }

                suggestions.Add(
                    "反事实提示里的 `Pxx翻转→Rk` 表示「换个谓词取值就能命中第 k 条规则」，" +
                    "可以据此新增谓词或改规则。");
                break;

            case "reject":
                suggestions.Add(
                    $"失败阶段是 reject：{point.LayerKey} 命中的 reject 规则可能过宽，" +
                    "先看该层规则表是否需要收窄键（加类型位 / 谓词守卫）。");
                break;

            case "i0-not-swappable":
                suggestions.Add(
                    "I0 未命中是预期：这批数据本来就是「不可交换」集合，I1 才是主路径。");
                break;

            default:
                suggestions.Add("先看 run.log 的失败阶段与首例失败，再决定改哪一层条件。");
                break;
        }

        suggestions.Add(
            "改条件表后重跑：`--g5 run --file <bin> --mode failfast --out artifacts/g5/R<n+1>`；" +
            "本轮目录里的 conditions.json 就是下一轮的起点。");

        if (report.Stats.TruncatedFailures > 0)
        {
            suggestions.Add(
                $"失败清单已截断（上限 {report.Stats.TruncatedFailures:N0} 条未写出），" +
                "需要全量失败时加 `--max-failures`。");
        }

        return suggestions;
    }

    #endregion

    #region 控制台

    private static void PrintConsoleSummary(RunReport report)
    {
        Stats stats = report.Stats;

        Console.WriteLine();
        Console.WriteLine("== G5 运行结果 ==");
        Console.WriteLine($"  条件表 {report.Set.Name}；数据 {Path.GetFileName(report.File)}；模式 {report.Mode}");
        Console.WriteLine(
            $"  处理 {stats.Processed:N0} 条；AC 命中 {stats.Ac:N0}；" +
            $"simple 可做 {stats.Simple:N0}；simple 不可做 {stats.Unsolvable:N0}；" +
            $"失败 {stats.Failed:N0}；超出范围 {stats.Unsupported:N0}；用时 {report.Seconds:F1}s");
        Console.WriteLine(
            $"  分配 {report.AllocatedBytes / 1024.0 / 1024.0:F1} MiB" +
            $"（{report.AllocatedBytes / Math.Max(1, stats.Processed)} B/条）；" +
            $"GC {report.Gen0}/{report.Gen1}/{report.Gen2}");
        Console.WriteLine($"  产物目录 {report.OutDir}");

        if (report.FirstFailure is { } first)
        {
            Console.WriteLine();
            Console.WriteLine("  首例失败：");
            Console.WriteLine($"    index {first.Index:N0}；hex {first.Hex}；{first.ShortCode}");
            Console.WriteLine($"    竖式图 {Solver4Text.DescribeTopDown(first.Document)}");

            if (first.Point is not null)
            {
                Console.WriteLine(
                    $"    {first.Point.Iteration.Name()}/{first.Point.Stage}；层 {first.Point.LayerKey}；" +
                    $"localKey {first.Point.LocalKey}");
                Console.WriteLine(
                    $"    predicateBits [{first.Point.PredicateBits}]；" +
                    $"matchedRule {first.Point.MatchedRule}；" +
                    $"candidateRules {first.Point.CandidateRules}");
            }
        }
    }

    #endregion

    #region 数据类

    /// <summary>一条数据记录（最近一次判定的结果）。</summary>
    private sealed class Row
    {
        public Row(ulong value, ShapeDocument? document, G5Verdict verdict)
        {
            Value = value;
            Document = document;
            Verdict = verdict;
        }

        public ulong Value { get; }

        /// <summary>成功路径为 null（不把 ShapeDocument 留在 Row 里）；失败时保留给 failures.md。</summary>
        public ShapeDocument? Document { get; }

        public G5Verdict Verdict { get; }
    }

    /// <summary>失败清单的一行。</summary>
    private sealed class FailureRow
    {
        public FailureRow(long index, Row row, G5FailurePoint? point)
        {
            Index = index;
            Document = row.Document!;
            Verdict = row.Verdict;
            Point = point;
            Hex = row.Value.ToString("X16", CultureInfo.InvariantCulture);
            ShortCode = ShapeBridge.ToShortCode(
                row.Value,
                new ShapeConfig(row.Document!.LayerCount, row.Document.PartCount));
        }

        public long Index { get; }

        public string Hex { get; }

        public string ShortCode { get; }

        public ShapeDocument Document { get; }

        public G5Verdict Verdict { get; }

        public G5FailurePoint? Point { get; }
    }

    /// <summary>累计统计。</summary>
    private sealed class Stats
    {
        public long Processed;

        public long Ac;

        public long Simple;

        public long Unsolvable;

        public long Failed;

        public long Unsupported;

        public long AttemptsTotal;

        public long AttemptsMax;

        public long WidthMax;

        public long HitPosition1;

        public long HitPosition2;

        public long HitPosition3Plus;

        public long HitPositionDefault;

        public long Rank0;

        public long Rank1;

        public long Rank2Plus;

        public long TruncatedFailures;

        public readonly Dictionary<G5Iteration, long> HitIterations = new();

        public readonly Dictionary<string, long> Stages = new(StringComparer.Ordinal);

        public readonly Dictionary<string, int> FailLayerCounts = new(StringComparer.Ordinal);

        public readonly Dictionary<string, int> FailLocalKeys = new(StringComparer.Ordinal);

        public readonly Dictionary<string, int> FailPredicateBits = new(StringComparer.Ordinal);

        public readonly Dictionary<int, int> HitLayerCounts = new();

        public void CountIteration(G5Iteration? iteration)
        {
            if (iteration is null)
            {
                return;
            }

            HitIterations[iteration.Value] = HitIterations.GetValueOrDefault(iteration.Value) + 1;
        }

        public void CountHitPosition(int position)
        {
            switch (position)
            {
                case 1:
                    HitPosition1++;
                    break;

                case 2:
                    HitPosition2++;
                    break;

                case > 2:
                    HitPosition3Plus++;
                    break;

                default:
                    HitPositionDefault++;
                    break;
            }
        }
    }

    /// <summary>一次运行的完整现场（写产物用）。</summary>
    private sealed class RunReport
    {
        public required G5ConditionSet Set { get; init; }

        public required string ConditionsPath { get; init; }

        public required string ArtifactConditionsPath { get; init; }

        public required string File { get; init; }

        public required ShapeConfig Config { get; init; }

        public required long FileCount { get; init; }

        public required string Mode { get; init; }

        public required int Threads { get; init; }

        public required int Limit { get; init; }

        public required string OutDir { get; init; }

        public required IReadOnlyList<string> Warnings { get; init; }

        public required Stats Stats { get; init; }

        public required List<FailureRow> Failures { get; init; }

        public required FailureRow? FirstFailure { get; init; }

        public required double Seconds { get; init; }

        public required long AllocatedBytes { get; init; }

        public required int Gen0 { get; init; }

        public required int Gen1 { get; init; }

        public required int Gen2 { get; init; }
    }

    /// <summary>命令行参数。</summary>
    private sealed class Options
    {
        public string File { get; private init; } = string.Empty;

        public string Conditions { get; private init; } = string.Empty;

        public string Mode { get; private init; } = "failfast";

        public int Limit { get; private init; }

        public int Threads { get; private init; }

        public int MaxFailures { get; private init; } = 100_000;

        public string Out { get; private init; } = string.Empty;

        public string Shape { get; private init; } = string.Empty;

        /// <summary>填充实现：默认 old；fast = 4q5l 打表 FastFill。</summary>
        public G5FillMode FillMode { get; private init; } = G5FillMode.Old;

        /// <summary>单图形模式打印 FastFill 逐格诊断。</summary>
        public bool FillTrace { get; private init; }

        public static Options Parse(string[] args, int start)
        {
            var options = new Options();

            string file = string.Empty;
            string conditions = string.Empty;
            string mode = "failfast";
            string outPath = string.Empty;
            string shape = string.Empty;
            string fill = "old";
            bool fillTrace = false;
            int limit = 0;
            int threads = 0;
            int maxFailures = 100_000;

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
                    case "--shape":
                        shape = Next(name);
                        break;

                    case "--file":
                        file = Next(name);
                        break;

                    case "--conditions":
                        conditions = Next(name);
                        break;

                    case "--mode":
                        mode = Next(name).Trim().ToLowerInvariant();
                        break;

                    case "--fill":
                        fill = Next(name).Trim().ToLowerInvariant();
                        break;

                    case "--fill-trace":
                        fillTrace = true;
                        break;

                    case "--out":
                        outPath = Next(name);
                        break;

                    case "--limit":
                        limit = ParseInt(name, Next(name));
                        break;

                    case "--threads":
                        threads = ParseInt(name, Next(name));
                        break;

                    case "--max-failures":
                        maxFailures = ParseInt(name, Next(name));
                        break;

                    default:
                        throw new FormatException($"未知参数 {name}。");
                }
            }

            if (mode is not ("failfast" or "full"))
            {
                throw new FormatException($"--mode 只能是 failfast 或 full（当前 {mode}）。");
            }

            if (fill is not ("old" or "fast"))
            {
                throw new FormatException($"--fill 只能是 old 或 fast（当前 {fill}）。");
            }

            options = new Options
            {
                File = file,
                Conditions = conditions,
                Mode = mode,
                Limit = Math.Max(0, limit),
                Threads = threads,
                MaxFailures = Math.Max(1, maxFailures),
                Out = outPath,
                Shape = shape,
                FillMode = fill == "fast" ? G5FillMode.Fast : G5FillMode.Old,
                FillTrace = fillTrace
            };

            return options;
        }

        private static int ParseInt(string name, string text)
        {
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            {
                throw new FormatException($"{name} 需要整数，收到 \"{text}\"。");
            }

            return value;
        }
    }

    #endregion
}
