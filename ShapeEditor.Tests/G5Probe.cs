using System.Buffers.Binary;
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
///                         [--table auto|layer|column] [--layer-table &lt;json&gt;]
///                         [--column-eval direct|mirror]
///                         [--rules-hit] [--action-hash] [--behavior-hash]
///                         [--behavior-diff N] [--column-stats]
///                         [--action-digest --action-digest-limit N] [--prefix-redundancy]
/// ShapeEditor.Tests --g5 help
/// </code>
///
/// <para>统计产物（都可选）：<c>rules-hit.tsv</c>（每条规则的三计数）、
/// <c>actions.hash</c>（全部记录的动作流式哈希，推荐）、
/// <c>behavior.hash</c>（<b>只看行为</b>的流式哈希：outcome / iteration / rank /
/// I2 每层实际拆掉的掩码 / I4 抬升动作 / 失败阶段；<b>不含</b>规则位置 / 层号）、
/// <c>behavior-diff.tsv</c>（层表 vs 列表逐条行为对比，最多 <c>--behavior-diff N</c> 行差异）、
/// <c>column-stats.tsv</c>（列规则的三计数 + 每个顶层谓词的 would_change）、
/// <c>actions.bin</c>（逐条摘要，<b>必须</b>给 <c>--action-digest-limit</c> 上限）、
/// <c>prefix-redundancy.tsv</c>（每条非 continue 规则每个顶层谓词的 would_change）。</para>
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

        G5OptV2.ConfigureFromEnvironment();

        string command = args.Length > 1 ? args[1] : "help";

        if (command is "help" or "--help" or "-h")
        {
            PrintUsage();
            return true;
        }

        if (command == "phys")
        {
            return G5PhysProbe.TryRun(args, 2, out exitCode);
        }

        if (command == "spans")
        {
            return G5Spans.TryRun(args, 2, out exitCode);
        }

        if (command == "minrule")
        {
            return G5MinRule.TryRun(args, 2, out exitCode);
        }

        if (command == "optv2")
        {
            return G5OptV2.TryRun(args, 2, out exitCode);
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
            "[--mode failfast|full] [--limit N] [--skip N] [--threads N] [--max-failures N] " +
            "[--failures-bin <path>] [--mirror-check] [--rules-hit] [--action-hash] " +
            "[--behavior-hash] [--behavior-diff N] [--column-stats] " +
            "[--table auto|layer|column] [--layer-table <json>] [--column-eval direct|mirror] " +
            "[--action-digest --action-digest-limit N] [--prefix-redundancy] " +
            "[--out artifacts/g5/R1]");

        Console.WriteLine(
            "物理调试：ShapeEditor.Tests --g5 phys --shape <shortCode> " +
            "--ops \"pin;stack:<code>;cut;crystallize;limit:5;collapse\" [--out <dir>]");
    }

    private static HalfWhitelist? _halves;

    private static G5FillMode _fillMode = G5FillMode.Old;

    /// <summary>本轮是否收集规则三计数（--rules-hit / --prefix-redundancy）。</summary>
    private static bool _collectRuleStats;

    /// <summary>本轮规则统计的代号：线程缓存跨轮复用时要靠它区分新旧。</summary>
    private static int _ruleStatsRun;

    /// <summary>本轮所有工作线程的规则统计实例（单线程合并）。</summary>
    private static ConcurrentBag<G5RuleStats>? _ruleStatsCollectors;

    [ThreadStatic]
    private static G5RuleStats? _threadRuleStats;

    [ThreadStatic]
    private static int _threadRuleStatsRun;

    /// <summary>镜像 Solve 的规则统计（单独一份；主列由两份相加）。</summary>
    private static ConcurrentBag<G5RuleStats>? _mirrorRuleStatsCollectors;

    [ThreadStatic]
    private static G5RuleStats? _threadMirrorRuleStats;

    [ThreadStatic]
    private static int _threadMirrorRuleStatsRun;

    /// <summary>本轮是否收集 prefix-redundancy 的 would_change。</summary>
    private static bool _collectPrefix;

    /// <summary>本轮是否生成动作观测（--action-digest / --action-hash / --behavior-hash 都需要）。</summary>
    private static bool _collectActionObservation;

    /// <summary>列条件表（--conditions 读到列格式时自动装载；null = 层表模式）。</summary>
    private static G5ColumnTableSet? _columnTable;

    /// <summary>本轮是否收集列规则统计（--column-stats）。</summary>
    private static bool _collectColumnStats;

    /// <summary>本轮列统计的代号（线程缓存跨轮复用时要靠它区分新旧）。</summary>
    private static int _columnStatsRun;

    /// <summary>本轮所有工作线程的列统计实例（单线程合并）。</summary>
    private static ConcurrentBag<G5ColumnStats>? _columnStatsCollectors;

    [ThreadStatic]
    private static G5ColumnStats? _threadColumnStats;

    [ThreadStatic]
    private static int _threadColumnStatsRun;

    /// <summary>镜像 Solve 的列统计（单独一份；主列由两份相加）。</summary>
    private static ConcurrentBag<G5ColumnStats>? _mirrorColumnStatsCollectors;

    [ThreadStatic]
    private static G5ColumnStats? _threadMirrorColumnStats;

    [ThreadStatic]
    private static int _threadMirrorColumnStatsRun;

    /// <summary>本轮是否算行为摘要（--behavior-hash / --behavior-diff）。</summary>
    private static bool _collectBehaviorHash;

    /// <summary>双表对比的基准（R184 层表）；null = 不比。</summary>
    private static G5ConditionSet? _baselineSet;

    /// <summary>双表对比最多导出多少条差异（--behavior-diff N）。</summary>
    private static int _behaviorDiffLimit;

    /// <summary>差异行（主线程写文件）。</summary>
    private static List<string>? _behaviorDiffs;

    /// <summary>镜像 Solve 的动作观测（--behavior-hash 要算镜像行为时用）。</summary>
    [ThreadStatic]
    private static G5ActionObservation? _threadMirrorObservation;

    /// <summary>双表对比里基准 Solve 的动作观测。</summary>
    [ThreadStatic]
    private static G5ActionObservation? _threadBaselineObservation;

    [ThreadStatic]
    private static G5ActionObservation? _threadObservation;

    private static int Run(Options options)
    {
        _fillMode = options.FillMode;
        G5ChainAudit.Reset();

        if (!string.IsNullOrEmpty(options.Shape))
        {
            if (options.MirrorCheck)
            {
                Console.WriteLine("--mirror-check 只支持批量模式（--file）。");
                return 1;
            }

            if (options.RulesHit || options.ActionDigest ||
                options.ActionHash || options.PrefixRedundancy ||
                options.BehaviorHash || options.BehaviorDiff > 0 ||
                options.ColumnStats)
            {
                Console.WriteLine(
                    "--rules-hit / --action-digest / --action-hash / --behavior-hash / " +
                    "--behavior-diff / --column-stats / --prefix-redundancy " +
                    "只支持批量模式（--file），--shape 模式不能用。");

                return 1;
            }

            return RunSingle(options);
        }

        _collectRuleStats = options.RulesHit || options.PrefixRedundancy;
        _collectPrefix = options.PrefixRedundancy;
        _collectBehaviorHash = options.BehaviorHash || options.BehaviorDiff > 0;
        _collectActionObservation =
            options.ActionDigest || options.ActionHash || _collectBehaviorHash;
        _behaviorDiffLimit = Math.Max(0, options.BehaviorDiff);
        _behaviorDiffs = _behaviorDiffLimit > 0 ? new List<string>() : null;
        _ruleStatsRun++;
        _ruleStatsCollectors = _collectRuleStats
            ? new ConcurrentBag<G5RuleStats>()
            : null;
        _mirrorRuleStatsCollectors = _collectRuleStats
            ? new ConcurrentBag<G5RuleStats>()
            : null;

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

        ActionDigestWriter? actionWriter = null;

        if (options.ActionDigest)
        {
            actionWriter = new ActionDigestWriter(
                Path.Combine(outDir, "actions.bin"),
                options.ActionDigestLimit);
        }

        string conditionsPath = ResolveConditions(options, outDir);

        string conditionsJson = File.ReadAllText(conditionsPath, System.Text.Encoding.UTF8);

        /*
         * 表类型：--table 显式指定，否则按 JSON 内容自动识别（有 tables / schema 前缀 ⇒ 列表）。
         * 列条件表模式需要一份层表来提供 denyRules / default / S1S2（列表不携带这些）。
         */
        bool columnMode = options.Table switch
        {
            "column" => true,
            "layer" => false,
            _ => G5ColumnTableSet.LooksLikeColumnTable(conditionsJson)
        };

        G5ConditionSet set;
        string layerConditionsPath = string.Empty;

        if (columnMode)
        {
            _columnTable = G5ColumnTableSet.Parse(conditionsJson, options.ColumnEval);
            layerConditionsPath = ResolveLayerTable(options, _columnTable);

            set = layerConditionsPath.Length == 0
                ? G5ConditionSet.Parse("{}")
                : G5ConditionSet.Load(layerConditionsPath);

            Console.WriteLine(
                $"列条件表：{_columnTable.DescribeScale()}（后端 {_columnTable.Mode}）");

            if (layerConditionsPath.Length == 0)
            {
                Console.WriteLine(
                    "警告：没有层表（--layer-table），denyRules / default / S1S2 全部按空处理。");
            }
            else
            {
                Console.WriteLine($"层表（denyRules / default 来源）：{layerConditionsPath}");
            }
        }
        else
        {
            _columnTable = null;
            set = G5ConditionSet.Parse(conditionsJson);

            if (options.ColumnStats)
            {
                Console.WriteLine("--column-stats 只支持列条件表模式（--conditions 给列表 / --table column）。");
                return 1;
            }

            if (options.BehaviorDiff > 0)
            {
                Console.WriteLine("--behavior-diff 需要列条件表（--conditions 给列表 / --table column）。");
                return 1;
            }

            if (options.ColumnEval != G5ColumnEvalMode.Direct)
            {
                Console.WriteLine("--column-eval 只支持列条件表模式（层表模式忽略）。");
            }
        }

        // 双表对比的基准（层表）；只有列条件表模式才有意义。
        _baselineSet = columnMode && options.BehaviorDiff > 0 ? set : null;

        // 半边白名单：数据目录里的 halves.bin（有就用，没有就 I3/I4 判不了）。
        HalfWhitelist? halves = LoadHalves(options.File);

        _halves = halves;

        // 产物目录里的 conditions.json 始终是本轮实际使用的条件表。
        string artifactConditions = Path.Combine(outDir, "conditions.json");

        if (!SamePath(conditionsPath, artifactConditions))
        {
            File.Copy(conditionsPath, artifactConditions, overwrite: true);
        }

        if (columnMode && layerConditionsPath.Length > 0)
        {
            string artifactLayer = Path.Combine(outDir, "layer-conditions.json");

            if (!SamePath(layerConditionsPath, artifactLayer))
            {
                File.Copy(layerConditionsPath, artifactLayer, overwrite: true);
            }
        }

        IReadOnlyList<string> warnings = G5PredicateEvaluator
            .Validate(set)
            .Concat(_columnTable?.Warnings ?? Array.Empty<string>())
            .ToArray();

        _collectColumnStats = options.ColumnStats;
        _columnStatsRun++;
        _columnStatsCollectors = _collectColumnStats
            ? new ConcurrentBag<G5ColumnStats>()
            : null;
        _mirrorColumnStatsCollectors = _collectColumnStats
            ? new ConcurrentBag<G5ColumnStats>()
            : null;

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

        using ShapeSetBatchStream stream = ShapeSetStore.OpenBatches(
            file,
            skipRecords: options.Skip);

        ShapeConfig config = stream.Config;

        if (config.Part != 4)
        {
            Console.WriteLine(
                $"G5 是 4 象限特化框架，数据是 {config.Layer}x{config.Part}，拒绝处理。");
            return 1;
        }

        long fileCount = stream.Header.Count;

        long limit = options.Limit > 0 ? options.Limit : long.MaxValue;

        string failuresBin = string.IsNullOrEmpty(options.FailuresBin)
            ? string.Empty
            : ResolvePath(options.FailuresBin);

        string failuresRaw = failuresBin.Length == 0 ? string.Empty : failuresBin + ".raw";

        int statsStride = options.StatsStride;

        bool collectRuleHits = !string.IsNullOrEmpty(options.StatsPath);

        string statsPath = string.IsNullOrEmpty(options.StatsPath)
            ? string.Empty
            : ResolvePath(options.StatsPath);

        string verdictsPath = string.IsNullOrEmpty(options.VerdictsPath)
            ? string.Empty
            : ResolvePath(options.VerdictsPath);

        string decisionStatsPath = string.IsNullOrEmpty(options.DecisionStatsPath)
            ? string.Empty
            : ResolvePath(options.DecisionStatsPath);

        bool collectDecisions = decisionStatsPath.Length > 0;

        DecisionStats? decisionStats = collectDecisions
            ? new DecisionStats(decisionStatsPath, options.DecisionLayout)
            : null;

        ProbeSampling? sampling = statsPath.Length == 0 &&
                                   verdictsPath.Length == 0 &&
                                   decisionStatsPath.Length == 0
            ? null
            : new ProbeSampling(set, statsStride);

        BinaryWriter? verdictWriter = null;

        if (verdictsPath.Length > 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(verdictsPath) ?? ".");

            verdictWriter = new BinaryWriter(new FileStream(
                verdictsPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920));
        }

        BinaryWriter? failureRaw = null;

        if (failuresRaw.Length > 0 && mode == "full")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(failuresRaw) ?? ".");

            if (File.Exists(failuresRaw))
            {
                File.Delete(failuresRaw);
            }

            failureRaw = new BinaryWriter(new FileStream(
                failuresRaw,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920));
        }

        long index = 0;

        // 动作哈希：按记录顺序流式喂入（16 字节/条），不落盘、不分配。
        ulong actionHash = ActionHashSeed;
        long actionHashCount = 0;

        // 行为哈希（只含行为，不含位置）：主记录 + 跑过镜像时的镜像记录。
        ulong behaviorHash = ActionHashSeed;
        long behaviorHashCount = 0;

        // 双表对比：基准（层表）一侧的行为哈希。
        ulong baselineHash = ActionHashSeed;
        long baselineHashCount = 0;
        long behaviorComparisons = 0;
        long behaviorMismatches = 0;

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
                            Row row = Evaluate(
                                batch[offset],
                                config,
                                set,
                                index + offset,
                                statsStride,
                                collectRuleHits,
                                collectDecisions,
                                options.MirrorCheck);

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
                if (rows[offset] is not { } mergedRow)
                {
                    continue;
                }

                Merge(
                    mergedRow,
                    index + offset,
                    stats,
                    failures,
                    options,
                    ref firstFailure,
                    failureRaw,
                    sampling,
                    decisionStats,
                    verdictWriter,
                    actionWriter);

                if (options.ActionHash)
                {
                    actionHash = FeedActionHash(
                        actionHash, mergedRow.Value, mergedRow.ActionDigest);
                    actionHashCount++;
                }

                if (_collectBehaviorHash)
                {
                    behaviorHash = FeedActionHash(
                        behaviorHash, mergedRow.Value, mergedRow.BehaviorDigest);
                    behaviorHashCount++;

                    if (mergedRow.MirrorBehaviorRan && _baselineSet is null)
                    {
                        // 双表对比模式下只哈希主记录（基准算的是同一条记录），
                        // 这样 count / baseline_count 同口径、可直接比。
                        behaviorHash = FeedActionHash(
                            behaviorHash, mergedRow.Value, mergedRow.MirrorBehaviorDigest);
                        behaviorHashCount++;
                    }
                }

                if (_baselineSet is not null)
                {
                    baselineHash = FeedActionHash(
                        baselineHash, mergedRow.Value, mergedRow.BaselineBehaviorDigest);
                    baselineHashCount++;
                    behaviorComparisons++;

                    if (mergedRow.BehaviorDiff is { Length: > 0 } diff &&
                        _behaviorDiffs is not null &&
                        _behaviorDiffs.Count < _behaviorDiffLimit)
                    {
                        _behaviorDiffs.Add(diff);
                    }

                    if (mergedRow.BehaviorDigest != mergedRow.BaselineBehaviorDigest)
                    {
                        behaviorMismatches++;
                    }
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
                    $"simple {stats.Simple:N0}；失败 {stats.Failed + stats.Unsupported:N0}；" +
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

        long actionCount = actionWriter?.Count ?? 0;
        bool actionTruncated = actionWriter?.Truncated ?? false;

        actionWriter?.Dispose();
        actionWriter = null;

        if (options.ActionHash)
        {
            string actionHashPath = Path.Combine(outDir, "actions.hash");

            string text =
                "count " + actionHashCount.ToString(CultureInfo.InvariantCulture) + "\n" +
                "hash  0x" + actionHash.ToString("X16", CultureInfo.InvariantCulture) + "\n" +
                "seed  0x" + ActionHashSeed.ToString("X16", CultureInfo.InvariantCulture) + "\n";

            File.WriteAllText(actionHashPath, text, Utf8NoBom);

            Console.WriteLine(
                $"动作哈希：{actionHashPath}（count {actionHashCount:N0}；" +
                $"hash 0x{actionHash:X16}）");
        }

        if (_collectBehaviorHash)
        {
            string behaviorHashPath = Path.Combine(outDir, "behavior.hash");

            var builder = new StringBuilder();

            builder.Append("count ")
                .Append(behaviorHashCount.ToString(CultureInfo.InvariantCulture))
                .Append('\n');
            builder.Append("hash  0x")
                .Append(behaviorHash.ToString("X16", CultureInfo.InvariantCulture))
                .Append('\n');
            builder.Append("seed  0x")
                .Append(ActionHashSeed.ToString("X16", CultureInfo.InvariantCulture))
                .Append('\n');

            if (_baselineSet is not null)
            {
                builder.Append("baseline_count ")
                    .Append(baselineHashCount.ToString(CultureInfo.InvariantCulture))
                    .Append('\n');
                builder.Append("baseline_hash  0x")
                    .Append(baselineHash.ToString("X16", CultureInfo.InvariantCulture))
                    .Append('\n');
                builder.Append("comparisons ")
                    .Append(behaviorComparisons.ToString(CultureInfo.InvariantCulture))
                    .Append('\n');
                builder.Append("mismatches ")
                    .Append(behaviorMismatches.ToString(CultureInfo.InvariantCulture))
                    .Append('\n');

                if (_columnTable is not null)
                {
                    builder.Append("column_eval ").Append(_columnTable.Mode).Append('\n');
                    builder.Append("column_table ").Append(_columnTable.Name).Append('\n');
                }
            }

            File.WriteAllText(behaviorHashPath, builder.ToString(), Utf8NoBom);

            Console.WriteLine(
                $"行为哈希：{behaviorHashPath}（count {behaviorHashCount:N0}；" +
                $"hash 0x{behaviorHash:X16}）");

            if (_baselineSet is not null)
            {
                Console.WriteLine(
                    $"基准行为哈希（层表）：count {baselineHashCount:N0}；" +
                    $"hash 0x{baselineHash:X16}；不一致 {behaviorMismatches:N0} / " +
                    $"{behaviorComparisons:N0}");
            }
        }

        if (_behaviorDiffs is not null)
        {
            string diffPath = Path.Combine(outDir, "behavior-diff.tsv");

            var builder = new StringBuilder();

            builder.Append(
                "index\tshort_code\thex\toutcome\titeration\trank\tstage\t" +
                "layer_masks\tcolumn_masks\tlayer_hits\tcolumn_hits\n");

            foreach (string diff in _behaviorDiffs)
            {
                builder.Append(diff).Append('\n');
            }

            File.WriteAllText(diffPath, builder.ToString(), Utf8NoBom);

            Console.WriteLine(
                $"行为差异：{diffPath}（{_behaviorDiffs.Count:N0} 条，上限 " +
                $"{_behaviorDiffLimit:N0}；总不一致 {behaviorMismatches:N0}）");
        }

        double seconds = Math.Max(watch.Elapsed.TotalSeconds, 0.001);

        long allocatedBytes = GC.GetTotalAllocatedBytes(precise: false) - allocatedBefore;

        verdictWriter?.Dispose();
        verdictWriter = null;

        sampling?.Write(statsPath);

        decisionStats?.Write();

        if (decisionStatsPath.Length > 0 && decisionStats is not null)
        {
            Console.WriteLine(
                $"决策统计：{decisionStatsPath}.keys.csv / .summary.md" +
                $"（采样 {decisionStats.Samples:N0} 条）");
        }

        if (statsPath.Length > 0 && sampling is not null)
        {
            Console.WriteLine(
                $"规则统计：{statsPath}（采样 {sampling.Samples:N0} 条 / stride {statsStride:N0}）");
        }

        if (verdictsPath.Length > 0)
        {
            Console.WriteLine($"判定快照：{verdictsPath}（{sampling?.Samples ?? 0:N0} 字节）");
        }

        failureRaw?.Dispose();
        failureRaw = null;

        int failureBinCount = ExportFailuresBin(
            failuresBin,
            failuresRaw,
            failures,
            config,
            mode,
            options.MirrorCheck ? stats.FailEither : stats.Failed + stats.Unsupported);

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
            Skip = options.Skip,
            OutDir = outDir,
            Warnings = warnings,
            Stats = stats,
            Failures = failures,
            FirstFailure = firstFailure,
            Seconds = seconds,
            AllocatedBytes = allocatedBytes,
            FailuresBin = failuresBin,
            FailureBinCount = failureBinCount,
            Gen0 = GC.CollectionCount(0) - gen0Before,
            Gen1 = GC.CollectionCount(1) - gen1Before,
            Gen2 = GC.CollectionCount(2) - gen2Before,
            ColumnScale = _columnTable?.DescribeScale() ?? string.Empty
        };

        WriteRunLog(report);
        WriteFailures(report);
        WriteFailureMarkdown(report);
        WriteSummary(report);

        PrintConsoleSummary(report);

        if (options.RulesHit && _ruleStatsCollectors is not null)
        {
            string rulesHitPath = Path.Combine(outDir, "rules-hit.tsv");

            int ruleRows = WriteRulesHit(
                set,
                rulesHitPath,
                _ruleStatsCollectors,
                _mirrorRuleStatsCollectors is null
                    ? Array.Empty<G5RuleStats>()
                    : _mirrorRuleStatsCollectors);

            Console.WriteLine($"规则三计数：{rulesHitPath}（{ruleRows:N0} 条规则）");
        }

        if (options.PrefixRedundancy && _ruleStatsCollectors is not null)
        {
            string prefixPath = Path.Combine(outDir, "prefix-redundancy.tsv");

            int prefixRows = WritePrefixRedundancy(
                set,
                prefixPath,
                _ruleStatsCollectors,
                _mirrorRuleStatsCollectors is null
                    ? Array.Empty<G5RuleStats>()
                    : _mirrorRuleStatsCollectors);

            Console.WriteLine($"前缀冗余：{prefixPath}（{prefixRows:N0} 行）");
        }

        if (options.ColumnStats && _columnTable is not null && _columnStatsCollectors is not null)
        {
            string columnStatsPath = Path.Combine(outDir, "column-stats.tsv");

            var merged = new G5ColumnStats();

            foreach (G5ColumnStats collector in _columnStatsCollectors)
            {
                merged.MergeFrom(collector);
            }

            if (_mirrorColumnStatsCollectors is not null)
            {
                foreach (G5ColumnStats collector in _mirrorColumnStatsCollectors)
                {
                    merged.MergeFrom(collector);
                }
            }

            int columnRows = WriteColumnStats(_columnTable, columnStatsPath, merged);

            Console.WriteLine($"列级统计：{columnStatsPath}（{columnRows:N0} 行）");
        }

        if (options.ActionDigest)
        {
            Console.WriteLine(
                $"动作摘要：{Path.Combine(outDir, "actions.bin")}（{actionCount:N0} 条" +
                (actionTruncated
                    ? $"，达到 --action-digest-limit {options.ActionDigestLimit:N0}，后续未写"
                    : string.Empty) +
                "）");
        }

        if (G5ChainAudit.Enabled)
        {
            Console.WriteLine();
            Console.WriteLine(G5ChainAudit.Describe());

            if (G5ChainAudit.FirstConflictShape is { } conflict)
            {
                Console.WriteLine(
                    "首例 shortCode：" +
                    ShapeBridge.ToShortCode(
                        ShapeBridge.ToValue(conflict, config),
                        config));
                Console.WriteLine(Solver4Text.DescribeTopDown(conflict));
            }
        }

        return stats.Failed + stats.Unsupported > 0 ? 1 : 0;
    }

    private static int ExportFailuresBin(
        string path,
        string rawPath,
        IReadOnlyList<FailureRow> failures,
        ShapeConfig config,
        string mode,
        long totalFailures)
    {
        _ = failures;

        if (string.IsNullOrEmpty(path))
        {
            return 0;
        }

        if (mode != "full")
        {
            Console.WriteLine("失败 bin：仅 --mode full 导出（failfast 不写）。");
            return 0;
        }

        if (string.IsNullOrEmpty(rawPath) || !File.Exists(rawPath))
        {
            return 0;
        }

        int count = FinishFailuresBin(rawPath, path, config, totalFailures);

        Console.WriteLine(
            $"失败 {totalFailures:N0} 条；失败 bin：{path}（{count:N0} 条去重后）");

        return count;
    }

    /// <summary>把流式 raw 排序去重写成 ShapeSet bin，并删除 raw；返回 bin 条数。</summary>
    internal static int FinishFailuresBin(
        string rawPath,
        string binPath,
        ShapeConfig config,
        long totalFailures)
    {
        _ = totalFailures;

        ShapeSetSorter.SortRawToBin(
            rawPath,
            binPath,
            config,
            ShapeSetFlags.Sorted | ShapeSetFlags.Unique);

        File.Delete(rawPath);

        using var reader = new ShapeSetBinReader(binPath);

        return checked((int)reader.Header.Count);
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

    /// <summary>
    /// 列条件表模式下的「层表」来源：<c>--layer-table</c> 优先，
    /// 否则用列条件表 JSON 的 <c>source</c> 字段（存在才用）。
    /// 层表只提供 denyRules / default / S1S2（列表不携带这些）。
    /// </summary>
    private static string ResolveLayerTable(Options options, G5ColumnTableSet table)
    {
        if (!string.IsNullOrEmpty(options.LayerTable))
        {
            string path = ResolvePath(options.LayerTable);

            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"找不到层表：{path}", path);
            }

            return path;
        }

        if (!string.IsNullOrEmpty(table.Source))
        {
            string candidate = ResolvePath(table.Source);

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return string.Empty;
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

    private static Row Evaluate(
        ulong value,
        ShapeConfig config,
        G5ConditionSet set,
        long recordIndex,
        int stride,
        bool collectRuleHits,
        bool collectDecisions,
        bool mirrorCheck)
    {
        ShapeDocument document = ShapeBridge.ToDocument(value, config);

        G5RuleStats? ruleStats = null;

        if (_collectRuleStats)
        {
            // 每个工作线程一个统计实例（无锁计数），跑完由主线程合并。
            if (_threadRuleStats is null || _threadRuleStatsRun != _ruleStatsRun)
            {
                _threadRuleStats = new G5RuleStats(collectPrefix: _collectPrefix);
                _threadRuleStatsRun = _ruleStatsRun;
                _ruleStatsCollectors?.Add(_threadRuleStats);
            }

            ruleStats = _threadRuleStats;
        }

        G5ActionObservation? observation = null;

        if (_collectActionObservation)
        {
            observation = _threadObservation ??= new G5ActionObservation();
            observation.Reset();
        }

        // 列规则统计：同样的「每线程一个实例、跑完合并」模式。
        G5ColumnStats? columnStats = null;

        if (_collectColumnStats && _columnTable is not null)
        {
            if (_threadColumnStats is null || _threadColumnStatsRun != _columnStatsRun)
            {
                _threadColumnStats = new G5ColumnStats();
                _threadColumnStatsRun = _columnStatsRun;
                _columnStatsCollectors?.Add(_threadColumnStats);
            }

            columnStats = _threadColumnStats;
        }

        bool sampled = recordIndex % stride == 0;

        List<RuleHit>? ruleHits = sampled && collectRuleHits ? new List<RuleHit>() : null;

        Action<int, G5Rule>? onRuleHit = ruleHits is null
            ? null
            : (layer, rule) => ruleHits.Add(new RuleHit(layer, rule.Order, rule.Group ?? string.Empty));

        var decisionMasks = new int[5];
        var decisionSeen = new bool[5];
        var decisionFacts = new G5KeyFacts?[5];
        bool wantDecisions = sampled && collectDecisions && document.PartCount == 4;

        Action<G5LayerDecision>? onDecision = wantDecisions
            ? decision =>
            {
                if (decision.Layer < 0 || decision.Layer >= decisionMasks.Length)
                {
                    return;
                }

                decisionMasks[decision.Layer] = decision.Mask;
                decisionSeen[decision.Layer] = true;
                decisionFacts[decision.Layer] = decision.Facts;
            }
            : null;

        // 批量路径不要诊断对象（trace / notes / Pre）：成功时只留结论；
        // 失败很少，命中失败后再用完整诊断重算一次，保证 failures.md 的轨迹不变。
        G5Verdict verdict = G5Evaluator.Shared.Solve(
            document,
            set,
            _halves,
            diagnostics: false,
            fillMode: _fillMode,
            ruleHit: onRuleHit,
            layerDecision: onDecision,
            ruleStats: ruleStats,
            actionObservation: observation,
            columnTable: _columnTable,
            columnStats: columnStats);

        // 摘要用第一次（诊断关闭）的结论 + 同一次求解的动作观测，保证逐条一致、可复现。
        ulong actionDigest = observation is not null
            ? ComputeActionDigest(verdict, observation)
            : 0UL;

        // 行为摘要：只含 outcome / iteration / rank / 每层拆掉的掩码 / 抬升动作 / 失败阶段。
        ulong behaviorDigest = observation is not null && _collectBehaviorHash
            ? ComputeBehaviorDigest(verdict, observation)
            : 0UL;

        bool failed = verdict.Outcome is G5Outcome.Failed or G5Outcome.Unsupported;

        G5Verdict? mirrorVerdict = null;
        bool mirrorSame = false;
        bool failMirror = failed;
        ulong mirrorBehaviorDigest = 0UL;
        bool mirrorBehaviorRan = false;

        if (mirrorCheck)
        {
            ShapeDocument canonical = G5Normalize.ToCanonical(document, out _);
            ShapeDocument mirror = G5Normalize.Mirror(canonical);
            mirrorSame = G5Normalize.SameStructure(canonical, mirror);

            if (mirrorSame)
            {
                mirrorVerdict = verdict;
                failMirror = failed;
            }
            else
            {
                G5RuleStats? mirrorStats = null;

                if (_collectRuleStats)
                {
                    // 镜像那一次 Solve 单独一份统计：输出里 eval_mirror / hit_mirror 用它，
                    // 主列（evaluated / hit）再把两份加起来。
                    if (_threadMirrorRuleStats is null ||
                        _threadMirrorRuleStatsRun != _ruleStatsRun)
                    {
                        _threadMirrorRuleStats = new G5RuleStats(collectPrefix: _collectPrefix);
                        _threadMirrorRuleStatsRun = _ruleStatsRun;
                        _mirrorRuleStatsCollectors?.Add(_threadMirrorRuleStats);
                    }

                    mirrorStats = _threadMirrorRuleStats;
                }

                G5ColumnStats? mirrorColumnStats = null;

                if (_collectColumnStats && _columnTable is not null)
                {
                    if (_threadMirrorColumnStats is null ||
                        _threadMirrorColumnStatsRun != _columnStatsRun)
                    {
                        _threadMirrorColumnStats = new G5ColumnStats();
                        _threadMirrorColumnStatsRun = _columnStatsRun;
                        _mirrorColumnStatsCollectors?.Add(_threadMirrorColumnStats);
                    }

                    mirrorColumnStats = _threadMirrorColumnStats;
                }

                G5ActionObservation? mirrorObservation = null;

                if (_collectBehaviorHash)
                {
                    mirrorObservation = _threadMirrorObservation ??= new G5ActionObservation();
                    mirrorObservation.Reset();
                }

                G5Verdict evaluated = G5Evaluator.Shared.Solve(
                    mirror,
                    set,
                    _halves,
                    diagnostics: false,
                    fillMode: _fillMode,
                    ruleStats: mirrorStats,
                    actionObservation: mirrorObservation,
                    columnTable: _columnTable,
                    columnStats: mirrorColumnStats);

                if (mirrorObservation is not null)
                {
                    mirrorBehaviorDigest = ComputeBehaviorDigest(evaluated, mirrorObservation);
                    mirrorBehaviorRan = true;
                }

                bool mirrorFailed =
                    evaluated.Outcome is G5Outcome.Failed or G5Outcome.Unsupported;

                if (mirrorFailed)
                {
                    // 诊断重算只补轨迹，不再喂统计（避免镜像计数翻倍）。
                    evaluated = G5Evaluator.Shared.Solve(
                        mirror,
                        set,
                        _halves,
                        diagnostics: true,
                        fillMode: _fillMode);
                }

                mirrorVerdict = evaluated;
                failMirror = mirrorFailed;
            }
        }

        // 双表对比：同一图形用层表跑一遍，行为摘要逐条比对。
        ulong baselineBehaviorDigest = 0UL;
        string behaviorDiff = string.Empty;

        if (_baselineSet is not null)
        {
            G5ActionObservation baselineObservation =
                _threadBaselineObservation ??= new G5ActionObservation();

            baselineObservation.Reset();

            G5Verdict baselineVerdict = G5Evaluator.Shared.Solve(
                document,
                _baselineSet,
                _halves,
                diagnostics: false,
                fillMode: _fillMode,
                actionObservation: baselineObservation);

            baselineBehaviorDigest = ComputeBehaviorDigest(baselineVerdict, baselineObservation);

            if (baselineBehaviorDigest != behaviorDigest && _behaviorDiffLimit > 0)
            {
                behaviorDiff = DescribeBehaviorDiff(
                    recordIndex,
                    value,
                    config,
                    baselineVerdict,
                    baselineObservation,
                    verdict,
                    observation);
            }
        }

        bool failShape = failed;

        if (failed)
        {
            verdict = G5Evaluator.Shared.Solve(
                document,
                set,
                _halves,
                diagnostics: true,
                fillMode: _fillMode);
        }

        bool failEither = failShape || failMirror;
        G5Verdict failureVerdict = failShape ? verdict : mirrorVerdict ?? verdict;

        DecisionSample? decisions = wantDecisions
            ? BuildDecisions(document, decisionMasks, decisionSeen, decisionFacts)
            : null;

        return new Row(
            value,
            failEither ? document : null,
            verdict,
            sampled,
            ruleHits,
            decisions?.Layers,
            decisions?.Columns,
            mirrorCheck,
            mirrorSame,
            failShape,
            failMirror,
            failEither,
            failureVerdict,
            mirrorVerdict,
            mirrorCheck ? ShapeBridge.ToShortCode(value, config) : string.Empty,
            actionDigest,
            behaviorDigest,
            mirrorBehaviorDigest,
            mirrorBehaviorRan,
            baselineBehaviorDigest,
            behaviorDiff);
    }

    private static DecisionSample BuildDecisions(
        ShapeDocument document,
        int[] masks,
        bool[] seen,
        G5KeyFacts?[] facts)
    {
        ShapeDocument canonical = G5Normalize.ToCanonical(document, out _);

        G5Precompute pre = G5Precompute.Compute(canonical);

        var layers = new DecisionKey[canonical.LayerCount];

        for (int layer = 0; layer < canonical.LayerCount; layer++)
        {
            ulong key = PackDecisionKey(
                canonical,
                pre,
                layer,
                facts[layer]?.Enable,
                facts[layer]?.Types);

            int mask = seen[layer] ? masks[layer] : 0;

            layers[layer] = new DecisionKey(key, (byte)(mask & 0xF));
        }

        var columns = new DecisionKey[4];

        for (int column = 0; column < 4; column++)
        {
            columns[column] = PackColumnDecision(
                canonical,
                pre,
                column,
                masks,
                seen,
                facts);
        }

        return new DecisionSample(layers, columns);
    }

    private static DecisionKey PackColumnDecision(
        ShapeDocument document,
        G5Precompute pre,
        int column,
        int[] masks,
        bool[] seen,
        G5KeyFacts?[] facts)
    {
        ulong key = 0;
        int stripMask = 0;
        int left = (column + 3) % 4;
        int right = (column + 1) % 4;

        for (int layer = 0; layer < document.LayerCount && layer < 5; layer++)
        {
            key |= (ulong)MapDecisionType(document[layer, column].Type) << (layer * 2);

            bool enabled = facts[layer] is { } layerFacts &&
                           column < layerFacts.Enable.Count &&
                           layerFacts.Enable[column];

            if (enabled)
            {
                key |= 1UL << (10 + layer);
            }

            key |= (ulong)MapDecisionType(document[layer, left].Type) << (15 + layer * 2);
            key |= (ulong)MapDecisionType(document[layer, right].Type) << (25 + layer * 2);

            G5SupportFlags support = pre.Support(layer, column);

            for (int flag = 0; flag < 4; flag++)
            {
                if (support[flag])
                {
                    key |= 1UL << (35 + layer * 4 + flag);
                }
            }

            if (seen[layer] && (masks[layer] & (1 << column)) != 0)
            {
                stripMask |= 1 << layer;
            }
        }

        key |= (ulong)(column & 0x7) << 55;

        return new DecisionKey(key, (byte)(stripMask & 0x1F));
    }

    private static ulong PackDecisionKey(
        ShapeDocument document,
        G5Precompute pre,
        int layer,
        IReadOnlyList<bool>? enable,
        IReadOnlyList<CellType>? types)
    {
        ulong key = 0;

        for (int part = 0; part < 4; part++)
        {
            CellType type = types is not null && part < types.Count
                ? types[part]
                : document[layer, part].Type;

            key |= (ulong)MapDecisionType(type) << (part * 2);
        }

        if (enable is not null)
        {
            for (int part = 0; part < 4 && part < enable.Count; part++)
            {
                if (enable[part])
                {
                    key |= 1UL << (8 + part);
                }
            }
        }

        if (layer + 1 < document.LayerCount)
        {
            for (int part = 0; part < 4; part++)
            {
                key |= (ulong)MapDecisionType(document[layer + 1, part].Type) << (12 + part * 2);
            }
        }

        if (layer - 1 >= 0)
        {
            for (int part = 0; part < 4; part++)
            {
                key |= (ulong)MapDecisionType(document[layer - 1, part].Type) << (20 + part * 2);
            }
        }

        for (int flag = 0; flag < 4; flag++)
        {
            int mask = 0;

            for (int part = 0; part < 4; part++)
            {
                if (pre.Support(layer, part)[flag])
                {
                    mask |= 1 << part;
                }
            }

            key |= (ulong)(mask & 0xF) << (28 + flag * 4);
        }

        key |= (ulong)(layer & 0x7) << 44;

        return key;
    }

    private static int MapDecisionType(CellType type)
    {
        return type switch
        {
            CellType.Empty => 0,
            CellType.Shape => 1,
            CellType.Pin => 2,
            CellType.Crystal => 3,
            _ => 0
        };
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
        ref FailureRow? firstFailure,
        BinaryWriter? failureRaw,
        ProbeSampling? sampling,
        DecisionStats? decisionStats,
        BinaryWriter? verdictWriter,
        ActionDigestWriter? actionWriter)
    {
        // 动作摘要每条图形一条（失败图形也写：摘要本身就是行为对比用的）。
        actionWriter?.Write(row.Value, row.ActionDigest);

        stats.Processed++;
        stats.AttemptsTotal += row.Verdict.Attempts;
        stats.AttemptsMax = Math.Max(stats.AttemptsMax, row.Verdict.Attempts);
        stats.WidthMax = Math.Max(stats.WidthMax, row.Verdict.Width);

        if (row.MirrorChecked)
        {
            stats.MirrorChecked++;

            if (row.MirrorSame)
            {
                stats.MirrorSame++;
            }

            if (row.FailShape)
            {
                stats.FailShape++;
            }

            if (row.FailMirror)
            {
                stats.FailMirror++;
            }

            if (row.FailEither)
            {
                stats.FailEither++;

                if (stats.MirrorExamples.Count < 5)
                {
                    stats.MirrorExamples.Add(
                        $"{row.ShortCode} | 原 {row.Verdict.Outcome} | " +
                        $"镜像 {row.MirrorVerdict?.Outcome.ToString() ?? "-"}");
                }
            }
        }

        if (row.Sampled)
        {
            sampling?.Add(row);
            verdictWriter?.Write(EncodeVerdict(row.Verdict));

            if (row.Decisions is not null)
            {
                decisionStats?.Add(row.Decisions, row.ColumnDecisions);
            }
        }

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
        if (!row.FailEither)
        {
            return;
        }

        // 流式：失败 ulong 立即落 raw，不保留 FailureRow。
        failureRaw?.Write(row.Value);

        bool keepDetail = options.MaxFailures <= 0 || failures.Count < options.MaxFailures;

        if (!keepDetail && firstFailure is not null)
        {
            stats.TruncatedFailures++;
            return;
        }

        var failure = new FailureRow(index, row, row.FailureVerdict.Failure, row.FailureVerdict);

        firstFailure ??= failure;

        if (keepDetail)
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
            $"limit {(report.Limit > 0 ? report.Limit.ToString("N0", CultureInfo.InvariantCulture) : "不限")}；" +
            $"skip {report.Skip:N0}");
        builder.AppendLine($"产物目录：{report.OutDir}");
        builder.AppendLine();

        builder.AppendLine("== 表规模 ==");
        builder.AppendLine(report.Set.DescribeScale());

        if (report.ColumnScale.Length > 0)
        {
            builder.AppendLine(report.ColumnScale);
        }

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

        if (!string.IsNullOrEmpty(report.FailuresBin))
        {
            builder.AppendLine($"failures_bin={report.FailuresBin}");
            builder.AppendLine($"failures_bin_count={report.FailureBinCount}");
        }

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

        if (report.Stats.TruncatedFailures > 0)
        {
            builder.AppendLine(
                $"# 仅列前 {report.Failures.Count:N0} 条（实际失败 " +
                $"{report.Stats.Failed + report.Stats.Unsupported:N0} 条）");
        }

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
            $"首例 index {(report.FirstFailure is null ? "-" : report.FirstFailure.Index.ToString(CultureInfo.InvariantCulture))}" +
            (stats.TruncatedFailures > 0
                ? $"；失败明细仅列前 {report.Failures.Count:N0} 条" +
                  $"（实际失败 {stats.Failed + stats.Unsupported:N0} 条）"
                : string.Empty);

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

        int naturalLayers = code.Split(':').Length;

        ParseResult parsed = new ShortCodeParser().Parse(
            code,
            options.ShapeLayers,
            options.ShapeParts);

        if (!parsed.Success || parsed.Document is null)
        {
            Console.WriteLine($"短代码解析失败：{parsed.Error}");
            return 2;
        }

        string? padNote = naturalLayers < options.ShapeLayers
            ? $"已按配置补齐：{naturalLayers} 层 → {options.ShapeLayers} 层"
            : null;

        G5ConditionSet set;
        G5ColumnTableSet? columnTable = null;

        if (string.IsNullOrEmpty(options.Conditions))
        {
            set = G5ConditionSet.Baseline();
        }
        else
        {
            string conditionsJson = File.ReadAllText(
                ResolvePath(options.Conditions), System.Text.Encoding.UTF8);

            if (G5ColumnTableSet.LooksLikeColumnTable(conditionsJson))
            {
                columnTable = G5ColumnTableSet.Parse(conditionsJson, options.ColumnEval);

                string layerPath = ResolveLayerTable(options, columnTable);

                set = layerPath.Length == 0
                    ? G5ConditionSet.Parse("{}")
                    : G5ConditionSet.Load(layerPath);
            }
            else
            {
                set = G5ConditionSet.Parse(conditionsJson);
            }
        }

        HalfWhitelist? halves = LoadHalves(
            string.IsNullOrEmpty(options.File) ? string.Empty : options.File);

        G5Verdict verdict = G5Evaluator.Shared.Solve(
            parsed.Document,
            set,
            halves,
            fillMode: options.FillMode,
            fillTrace: options.FillTrace,
            columnTable: columnTable);

        string text = DescribeSingle(code, parsed.Document, verdict, padNote);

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
    private static string DescribeSingle(
        string code,
        ShapeDocument document,
        G5Verdict verdict,
        string? padNote)
    {
        var builder = new StringBuilder();

        builder.AppendLine("# G5 单图形结果");
        builder.AppendLine();
        builder.AppendLine($"shortCode  {code}");
        builder.AppendLine("竖式图（顶层在前）");

        G5Ladder.AppendShape(builder, "  ", document);

        builder.AppendLine($"层 × 象限   {document.LayerCount} × {document.PartCount}");

        if (!string.IsNullOrEmpty(padNote))
        {
            builder.AppendLine($"补齐        {padNote}");
        }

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

        if (stats.MirrorChecked > 0)
        {
            double sameRatio = (double)stats.MirrorSame / stats.MirrorChecked;
            double amplification = (double)stats.FailEither / Math.Max(1, stats.FailShape);

            builder.AppendLine("## 镜像不变性");
            builder.AppendLine();
            builder.AppendLine("| 指标 | 数值 |");
            builder.AppendLine("|---|---:|");
            builder.AppendLine($"| 处理总数 | {stats.MirrorChecked:N0} |");
            builder.AppendLine($"| mirror == 自身 | {sameRatio:P2} |");
            builder.AppendLine($"| failShape | {stats.FailShape:N0} |");
            builder.AppendLine($"| failMirror | {stats.FailMirror:N0} |");
            builder.AppendLine($"| failEither | {stats.FailEither:N0} |");
            builder.AppendLine($"| 放大倍数 | {amplification:F3}× |");
            builder.AppendLine();

            if (stats.MirrorExamples.Count > 0)
            {
                builder.AppendLine("### failEither 例子");
                builder.AppendLine();

                foreach (string example in stats.MirrorExamples)
                {
                    builder.AppendLine($"- `{example}`");
                }

                builder.AppendLine();
            }
        }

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
                $"失败明细已截断（{report.Stats.TruncatedFailures:N0} 条未写 csv/md），" +
                "全量失败请用 `--failures-bin` 流式导出。");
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

        if (stats.MirrorChecked > 0)
        {
            double sameRatio = stats.MirrorChecked == 0
                ? 0
                : (double)stats.MirrorSame / stats.MirrorChecked;
            double amplification = (double)stats.FailEither / Math.Max(1, stats.FailShape);

            Console.WriteLine(
                $"  镜像评测：处理 {stats.MirrorChecked:N0} 条；" +
                $"mirror==自身 {sameRatio:P2}；");
            Console.WriteLine(
                $"    failShape {stats.FailShape:N0}；failMirror {stats.FailMirror:N0}；" +
                $"failEither {stats.FailEither:N0}；放大 {amplification:F3}×");

            foreach (string example in stats.MirrorExamples)
            {
                Console.WriteLine($"    {example}");
            }
        }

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
    /// <summary>采样统计：I2 规则命中 + iteration + 判定分布。</summary>
    private sealed class ProbeSampling
    {
        private readonly G5ConditionSet _set;
        private readonly int _stride;
        private readonly Dictionary<(string Layer, int Order, string Group), long> _hits = new();
        private readonly long[] _iterations = new long[6];
        private long _ac;
        private long _simple;
        private long _failed;
        private long _unsupported;
        private long _unsolvable;

        public ProbeSampling(G5ConditionSet set, int stride)
        {
            _set = set;
            _stride = stride;
        }

        public long Samples { get; private set; }

        public void Add(Row row)
        {
            Samples++;

            if (row.RuleHits is not null)
            {
                foreach (RuleHit hit in row.RuleHits)
                {
                    var key = ("L" + hit.Layer.ToString(CultureInfo.InvariantCulture), hit.Order, hit.Group);
                    _hits[key] = _hits.GetValueOrDefault(key) + 1;
                }
            }

            if (row.Verdict.HitIteration is { } iteration)
            {
                int index = (int)iteration;

                if (index >= 0 && index < _iterations.Length)
                {
                    _iterations[index]++;
                }
            }

            switch (row.Verdict.Outcome)
            {
                case G5Outcome.AcHit:
                case G5Outcome.BcHit:
                    _ac++;
                    break;

                case G5Outcome.SimpleSolved:
                    _simple++;
                    break;

                case G5Outcome.Unsolvable:
                    _unsolvable++;
                    break;

                case G5Outcome.Unsupported:
                    _unsupported++;
                    break;

                default:
                    _failed++;
                    break;
            }
        }

        public void Write(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            List<(string Layer, G5Rule Rule)> catalog = RuleCatalog();

            var csv = new StringBuilder();

            csv.AppendLine("layer,order,group,hits");

            foreach ((string layer, G5Rule rule) in catalog)
            {
                var key = (layer, rule.Order, rule.Group ?? string.Empty);

                csv.Append(layer);
                csv.Append(',');
                csv.Append(rule.Order.ToString(CultureInfo.InvariantCulture));
                csv.Append(',');
                csv.Append(rule.Group ?? string.Empty);
                csv.Append(',');
                csv.Append(_hits.GetValueOrDefault(key).ToString(CultureInfo.InvariantCulture));
                csv.AppendLine();
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");

            File.WriteAllText(path, csv.ToString(), Utf8NoBom);

            var summary = new StringBuilder();

            summary.AppendLine("# G5 采样统计");
            summary.AppendLine();
            summary.AppendLine($"- 采样 {Samples:N0} 条（stride {_stride:N0}）");
            summary.AppendLine($"- I2 规则 {catalog.Count:N0} 条");
            summary.AppendLine();
            summary.AppendLine("## iteration 命中");
            summary.AppendLine();
            summary.AppendLine("| iteration | hits |");
            summary.AppendLine("|---|---:|");

            for (int index = 0; index < _iterations.Length; index++)
            {
                summary.AppendLine($"| I{index} | {_iterations[index]:N0} |");
            }

            summary.AppendLine();
            summary.AppendLine("## 判定结果");
            summary.AppendLine();
            summary.AppendLine("| outcome | count |");
            summary.AppendLine("|---|---:|");
            summary.AppendLine($"| AC/BC | {_ac:N0} |");
            summary.AppendLine($"| simple | {_simple:N0} |");
            summary.AppendLine($"| failed | {_failed:N0} |");
            summary.AppendLine($"| unsupported | {_unsupported:N0} |");
            summary.AppendLine($"| unsolvable | {_unsolvable:N0} |");

            File.WriteAllText(path + ".summary.md", summary.ToString(), Utf8NoBom);
        }

        private List<(string Layer, G5Rule Rule)> RuleCatalog()
        {
            var catalog = new List<(string Layer, G5Rule Rule)>();

            G5IterationPlan? plan = _set.Plan(G5Iteration.I2);

            if (plan is null)
            {
                return catalog;
            }

            foreach (KeyValuePair<string, G5LayerPlan> pair in plan.Layers
                         .OrderByDescending(pair => pair.Key, StringComparer.Ordinal))
            {
                foreach (G5Rule rule in pair.Value.Rules)
                {
                    catalog.Add((pair.Key, rule));
                }
            }

            return catalog;
        }
    }

    /// <summary>局部键 → mask 的采样聚合（按层 / 按列）。</summary>
    private sealed class DecisionStats
    {
        private const int MaxKeys = 20_000_000;

        private readonly string _path;
        private readonly DecisionLayout _layout;
        private readonly Dictionary<ulong, int[]>[] _layers =
        {
            new(), new(), new(), new(), new()
        };

        private readonly Dictionary<ulong, int[]>[] _columns =
        {
            new(), new(), new(), new()
        };

        private long _samples;
        private bool _warned;

        public DecisionStats(string path, DecisionLayout layout)
        {
            _path = path;
            _layout = layout;
        }

        public long Samples => _samples;

        public void Add(DecisionKey[] layers, DecisionKey[]? columns)
        {
            _samples++;

            if (_layout != DecisionLayout.Column)
            {
                for (int layer = 0; layer < layers.Length && layer < _layers.Length; layer++)
                {
                    Count(_layers[layer], layers[layer]);
                }
            }

            if (_layout != DecisionLayout.Layer && columns is not null)
            {
                for (int column = 0; column < columns.Length && column < _columns.Length; column++)
                {
                    Count(_columns[column], columns[column]);
                }
            }
        }

        private void Count(Dictionary<ulong, int[]> table, DecisionKey decision)
        {
            if (!table.TryGetValue(decision.Key, out int[]? buckets))
            {
                if (table.Count >= MaxKeys)
                {
                    if (!_warned)
                    {
                        _warned = true;
                        Console.WriteLine(
                            $"警告：决策统计键数超过 {MaxKeys:N0}，后续新键只计数不保留。");
                    }

                    return;
                }

                buckets = new int[32];
                table[decision.Key] = buckets;
            }

            buckets[decision.Mask & 0x1F]++;
        }

        public void Write()
        {
            if (string.IsNullOrEmpty(_path))
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_path) ?? ".");

            if (_layout != DecisionLayout.Column)
            {
                WriteLayerCsv();
                WriteSummary(
                    _path + ".summary.md",
                    "按层（局部键 → strip mask）",
                    _layers,
                    16,
                    "L");
            }

            if (_layout != DecisionLayout.Layer)
            {
                WriteColumnCsv();
                WriteSummary(
                    _path + ".col.summary.md",
                    "按列（列键 → 5 位 strip mask）",
                    _columns,
                    32,
                    "q");
            }
        }

        private void WriteLayerCsv()
        {
            var csv = new StringBuilder();
            csv.AppendLine("layer,keyhex,mask,count");

            for (int layer = _layers.Length - 1; layer >= 0; layer--)
            {
                WriteCsvRows(csv, "L" + layer, _layers[layer], 16);
            }

            File.WriteAllText(_path + ".keys.csv", csv.ToString(), Utf8NoBom);
        }

        private void WriteColumnCsv()
        {
            var csv = new StringBuilder();
            csv.AppendLine("column,keyhex,mask,count");

            for (int column = _columns.Length - 1; column >= 0; column--)
            {
                WriteCsvRows(csv, "q" + column, _columns[column], 32);
            }

            File.WriteAllText(_path + ".col.keys.csv", csv.ToString(), Utf8NoBom);
        }

        private void WriteCsvRows(
            StringBuilder csv,
            string label,
            Dictionary<ulong, int[]> table,
            int maskCount)
        {
            foreach (KeyValuePair<ulong, int[]> pair in table
                         .OrderByDescending(pair => pair.Value.Sum())
                         .ThenBy(pair => pair.Key))
            {
                int[] buckets = pair.Value;

                for (int mask = 0; mask < maskCount; mask++)
                {
                    if (buckets[mask] <= 0)
                    {
                        continue;
                    }

                    csv.Append(label);
                    csv.Append(',');
                    csv.Append(pair.Key.ToString("X16", CultureInfo.InvariantCulture));
                    csv.Append(',');
                    csv.Append(mask);
                    csv.Append(',');
                    csv.Append(buckets[mask].ToString(CultureInfo.InvariantCulture));
                    csv.AppendLine();
                }
            }
        }

        private void WriteSummary(
            string path,
            string title,
            Dictionary<ulong, int[]>[] tables,
            int maskCount,
            string labelName)
        {
            var summary = new StringBuilder();

            summary.AppendLine("# G5 决策统计（" + title + "）");
            summary.AppendLine();
            summary.AppendLine($"- 采样 {_samples:N0} 条");
            summary.AppendLine();

            for (int index = tables.Length - 1; index >= 0; index--)
            {
                Dictionary<ulong, int[]> table = tables[index];
                long total = table.Values.Sum(buckets => buckets.Sum());
                int distinct = table.Count;
                int conflicts = table.Values.Count(
                    buckets => buckets.Take(maskCount).Count(count => count > 0) >= 2);
                long conflictSamples = table.Values
                    .Where(buckets => buckets.Take(maskCount).Count(count => count > 0) >= 2)
                    .Sum(buckets => buckets.Sum());
                double ratio = total == 0 ? 0 : (double)conflictSamples / total;

                var ordered = table
                    .OrderByDescending(pair => pair.Value.Sum())
                    .ThenBy(pair => pair.Key)
                    .ToList();

                long cumulative = 0;
                int keysFor99 = 0;

                foreach (KeyValuePair<ulong, int[]> pair in ordered)
                {
                    cumulative += pair.Value.Sum();
                    keysFor99++;

                    if (total > 0 && cumulative >= total * 0.99)
                    {
                        break;
                    }
                }

                summary.AppendLine($"## {labelName} {index}");
                summary.AppendLine();
                summary.AppendLine($"- 样本 {total:N0}");
                summary.AppendLine($"- 不同键 {distinct:N0}");
                summary.AppendLine($"- 冲突键 {conflicts:N0}（同一 key ≥2 种 mask）");
                summary.AppendLine($"- 冲突样本 {conflictSamples:N0}（{ratio:P2}）");
                summary.AppendLine($"- 完全记忆式规则数 {distinct:N0}");
                summary.AppendLine($"- 覆盖 99% 样本所需键数 {keysFor99:N0}");
                summary.AppendLine();
                summary.AppendLine("前 20 键：");
                summary.AppendLine();

                foreach (KeyValuePair<ulong, int[]> pair in ordered.Take(20))
                {
                    int[] buckets = pair.Value;
                    string masks = string.Join(
                        " ",
                        Enumerable.Range(0, maskCount)
                            .Where(mask => buckets[mask] > 0)
                            .Select(mask => $"{mask}:{buckets[mask]}"));

                    summary.AppendLine(
                        $"{pair.Key:X16} total={buckets.Sum()} masks {masks}");
                }

                summary.AppendLine();
            }

            File.WriteAllText(path, summary.ToString(), Utf8NoBom);
        }
    }

    /// <summary>把判定压成 1 字节：高 4 位 iteration（无命中 F），低 4 位 outcome。</summary>
    private static byte EncodeVerdict(G5Verdict verdict)
    {
        int iteration = verdict.HitIteration is { } hit ? (int)hit : 0xF;

        int outcome = verdict.Outcome switch
        {
            G5Outcome.Unsolvable => 0,
            G5Outcome.SimpleSolved => 1,
            G5Outcome.AcHit or G5Outcome.BcHit => 2,
            G5Outcome.Failed => 3,
            G5Outcome.Unsupported => 4,
            _ => 3
        };

        return (byte)(((iteration & 0xF) << 4) | (outcome & 0xF));
    }

    #region 动作摘要（--action-digest）

    /// <summary>摘要文件 magic（自描述头：magic + 版本 + 5 层 4 象限 + count + 保留）。</summary>
    private const string ActionDigestMagic = "SZ2ACT01";

    /// <summary>摘要文件头长度：8 + 4 + 4 + 4 + 8 + 4。</summary>
    private const int ActionDigestHeaderSize = 32;

    /// <summary>每条记录：uint64 shapeKey + uint64 digest。</summary>
    private const int ActionDigestRecordSize = 16;

    /// <summary>
    /// 生成一条图形行为摘要（64 位 FNV-1a）。输入固定为：最终判定、命中 iteration、
    /// 命中规则位置 / 层、rank、I2 五层实际拆掉的掩码、I4 抬升动作、失败阶段。
    /// 同一图形 + 同一条件表 ⇒ 同一字节序列 ⇒ 同一摘要。
    /// </summary>
    private static ulong ComputeActionDigest(G5Verdict verdict, G5ActionObservation observation)
    {
        Span<byte> buffer = stackalloc byte[64];
        int offset = 0;

        buffer[offset++] = OutcomeCode(verdict.Outcome);
        buffer[offset++] = verdict.HitIteration is { } hit ? (byte)((int)hit + 1) : (byte)0;
        buffer[offset++] = (byte)Math.Clamp(verdict.Rank, 0, 255);
        buffer[offset++] = (byte)Math.Clamp(observation.LiftOutcome, 0, 255);

        BinaryPrimitives.WriteInt32LittleEndian(buffer[offset..], verdict.HitRulePosition);
        offset += 4;

        BinaryPrimitives.WriteInt32LittleEndian(buffer[offset..], verdict.HitLayer + 1);
        offset += 4;

        for (int layer = 0; layer < G5ActionObservation.MaxLayers; layer++)
        {
            buffer[offset++] = (byte)(observation.StripMask(layer) & 0xF);
        }

        BinaryPrimitives.WriteInt32LittleEndian(buffer[offset..], observation.LiftOrder);
        offset += 4;

        buffer[offset++] = (byte)Math.Clamp(observation.LiftMoveCount, 0, 255);

        BinaryPrimitives.WriteUInt64LittleEndian(buffer[offset..], observation.LiftMoveDigest);
        offset += 8;

        G5FailurePoint? failure = verdict.Failure;

        buffer[offset++] = failure is null ? (byte)0 : (byte)((int)failure.Iteration + 1);

        BinaryPrimitives.WriteUInt64LittleEndian(
            buffer[offset..], failure is null ? 0UL : HashText(failure.Stage));
        offset += 8;

        BinaryPrimitives.WriteUInt64LittleEndian(
            buffer[offset..], failure is null ? 0UL : HashText(failure.LayerKey));
        offset += 8;

        return Fnv1a64(buffer[..offset]);
    }

    /// <summary>
    /// 生成一条图形<b>行为</b>摘要（64 位 FNV-1a）。
    ///
    /// <para>只含行为：outcome、成功 iteration、rank、I2 每层实际拆掉的 4 位掩码（5 层）、
    /// I4 抬升动作（outcome / 块数 / moves 滚动摘要）、失败阶段。
    /// <b>不含</b>规则 order / 层号 / 命中位置 —— 层表与列表的位置编号不同，
    /// 只有这些字段相同才能直接比哈希。</para>
    /// </summary>
    internal static ulong ComputeBehaviorDigest(G5Verdict verdict, G5ActionObservation observation)
    {
        Span<byte> buffer = stackalloc byte[48];
        int offset = 0;

        buffer[offset++] = OutcomeCode(verdict.Outcome);
        buffer[offset++] = verdict.HitIteration is { } hit ? (byte)((int)hit + 1) : (byte)0;
        buffer[offset++] = (byte)Math.Clamp(verdict.Rank, 0, 255);
        buffer[offset++] = (byte)Math.Clamp(observation.LiftOutcome, 0, 255);

        for (int layer = 0; layer < G5ActionObservation.MaxLayers; layer++)
        {
            buffer[offset++] = (byte)(observation.StripMask(layer) & 0xF);
        }

        buffer[offset++] = (byte)Math.Clamp(observation.LiftMoveCount, 0, 255);

        BinaryPrimitives.WriteUInt64LittleEndian(
            buffer[offset..], observation.LiftMoveDigest);
        offset += 8;

        G5FailurePoint? failure = verdict.Failure;

        // 失败阶段：iteration + stage 的文本摘要（层号 / 命中位置不算行为）。
        buffer[offset++] = failure is null ? (byte)0 : (byte)((int)failure.Iteration + 1);

        BinaryPrimitives.WriteUInt64LittleEndian(
            buffer[offset..], failure is null ? 0UL : HashText(failure.Stage));
        offset += 8;

        return Fnv1a64(buffer[..offset]);
    }

    /// <summary>
    /// --behavior-diff 的一行：短代码 + 两种表逐层掩码 + 命中规则（便于定位第一处差异）。
    /// 只在有差异且未达上限时调用（每次会重新建一次短代码）。
    /// </summary>
    private static string DescribeBehaviorDiff(
        long index,
        ulong value,
        ShapeConfig config,
        G5Verdict baseline,
        G5ActionObservation baselineObservation,
        G5Verdict candidate,
        G5ActionObservation? candidateObservation)
    {
        var builder = new StringBuilder();

        builder.Append(index.ToString(CultureInfo.InvariantCulture)).Append('\t')
            .Append(Tsv(ShapeBridge.ToShortCode(value, config))).Append('\t')
            .Append(value.ToString("X16", CultureInfo.InvariantCulture)).Append('\t')
            .Append(baseline.Outcome).Append('→').Append(candidate.Outcome).Append('\t')
            .Append(DescribeIteration(baseline)).Append('→')
            .Append(DescribeIteration(candidate)).Append('\t')
            .Append(baseline.Rank.ToString(CultureInfo.InvariantCulture)).Append('→')
            .Append(candidate.Rank.ToString(CultureInfo.InvariantCulture)).Append('\t')
            .Append(Tsv(DescribeStage(baseline))).Append('→')
            .Append(Tsv(DescribeStage(candidate))).Append('\t')
            .Append(DescribeMasks(baselineObservation)).Append('\t')
            .Append(DescribeMasks(candidateObservation)).Append('\t')
            .Append(Tsv(DescribeLayerHit(baseline))).Append('\t')
            .Append(Tsv(DescribeColumnHit(candidate)));

        return builder.ToString();
    }

    private static string DescribeIteration(G5Verdict verdict)
    {
        return verdict.HitIteration?.Name() ?? "-";
    }

    private static string DescribeStage(G5Verdict verdict)
    {
        return verdict.Failure is { } failure
            ? failure.Iteration.Name() + ":" + failure.Stage
            : "-";
    }

    /// <summary>逐层掩码（L4→L0，四位 0/1）。</summary>
    private static string DescribeMasks(G5ActionObservation? observation)
    {
        if (observation is null)
        {
            return "-";
        }

        var parts = new List<string>(G5ActionObservation.MaxLayers);

        for (int layer = G5ActionObservation.MaxLayers - 1; layer >= 0; layer--)
        {
            int mask = observation.StripMask(layer);

            parts.Add("L" + layer.ToString(CultureInfo.InvariantCulture) + ":" +
                      (mask & 8) / 8 + (mask & 4) / 4 + (mask & 2) / 2 + (mask & 1));
        }

        return string.Join(" ", parts);
    }

    /// <summary>层表一侧命中的规则（层 + order + group）；失败时写失败阶段里的命中规则。</summary>
    private static string DescribeLayerHit(G5Verdict verdict)
    {
        if (verdict.Failure is { } failure)
        {
            return failure.Iteration.Name() + ":" + failure.MatchedRule;
        }

        if (verdict.HitIteration != G5Iteration.I2 || verdict.HitLayer < 0 || _baselineSet is null)
        {
            return verdict.HitIteration?.Name() ?? "-";
        }

        G5LayerPlan plan = _baselineSet.Plan(G5Iteration.I2)
            ?.LayerOrDefault(G5Evaluator.LayerKey(verdict.HitLayer))
            ?? G5LayerPlan.Empty(G5Evaluator.LayerKey(verdict.HitLayer));

        int position = verdict.HitRulePosition;

        if (position <= 0 || position > plan.Rules.Count)
        {
            return "L" + verdict.HitLayer.ToString(CultureInfo.InvariantCulture) + ":default";
        }

        G5Rule rule = plan.Rules[position - 1];

        return "L" + verdict.HitLayer.ToString(CultureInfo.InvariantCulture) +
               "#" + rule.Order.ToString(CultureInfo.InvariantCulture) +
               "(" + (rule.Group ?? "-") + ")";
    }

    /// <summary>列表一侧命中的规则（层 + 折叠规则 id）。</summary>
    private static string DescribeColumnHit(G5Verdict verdict)
    {
        if (verdict.Failure is { } failure)
        {
            return failure.Iteration.Name() + ":" + failure.MatchedRule;
        }

        if (verdict.HitIteration != G5Iteration.I2 || verdict.HitLayer < 0 ||
            _columnTable is null)
        {
            return verdict.HitIteration?.Name() ?? "-";
        }

        G5ColumnLayerPlan? plan = _columnTable.LayerPlan(verdict.HitLayer);

        if (plan is null)
        {
            return "-";
        }

        foreach (G5ColumnGroup group in plan.Groups)
        {
            foreach (G5ColumnRow row in group.Rows)
            {
                if (row.Position == verdict.HitRulePosition)
                {
                    return row.Rule.Id;
                }
            }
        }

        return "L" + verdict.HitLayer.ToString(CultureInfo.InvariantCulture) + ":default";
    }

    /// <summary>判定类别编码（与 EncodeVerdict 不同：AC / BC 分开）。</summary>
    private static byte OutcomeCode(G5Outcome outcome)
        => outcome switch
        {
            G5Outcome.AcHit => 1,
            G5Outcome.BcHit => 2,
            G5Outcome.Failed => 3,
            G5Outcome.Unsupported => 4,
            G5Outcome.SimpleSolved => 5,
            G5Outcome.Unsolvable => 6,
            _ => 0
        };

    private static ulong HashText(string text)
    {
        return Fnv1a64(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>FNV-1a 64：确定性、无外部状态。</summary>
    private static ulong Fnv1a64(ReadOnlySpan<byte> bytes)
    {
        ulong hash = 14695981039346656037UL;

        foreach (byte value in bytes)
        {
            hash ^= value;
            hash *= 1099511628211UL;
        }

        return hash;
    }

    /// <summary>
    /// 动作哈希的固定 seed（FNV-1a 64 的 offset basis）。写进 actions.hash，
    /// 方便以后换 seed 时仍然可复现。
    /// </summary>
    private const ulong ActionHashSeed = 14695981039346656037UL;

    /// <summary>
    /// 把一条动作记录（uint64 shapeKey + uint64 digest，小端 16 字节）喂进滚动哈希。
    /// 只做栈上 16 字节写入，无堆分配。
    /// </summary>
    private static ulong FeedActionHash(ulong hash, ulong shapeKey, ulong digest)
    {
        Span<byte> record = stackalloc byte[16];

        BinaryPrimitives.WriteUInt64LittleEndian(record, shapeKey);
        BinaryPrimitives.WriteUInt64LittleEndian(record[8..], digest);

        foreach (byte value in record)
        {
            hash ^= value;
            hash *= 1099511628211UL;
        }

        return hash;
    }

    /// <summary>流式写 actions.bin：占位 header → 每行 16 字节 → 回填 count。</summary>
    private sealed class ActionDigestWriter : IDisposable
    {
        private readonly FileStream _stream;

        private readonly BinaryWriter _writer;

        private readonly long _limit;

        private bool _disposed;

        public ActionDigestWriter(string path, long limit)
        {
            _limit = limit;

            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");

            _stream = new FileStream(
                path,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920);

            _writer = new BinaryWriter(_stream);

            // 自描述头：magic(8) + 版本(4) + 层(4) + 象限(4) + count(8) + 保留(4 = 记录字节数)。
            _writer.Write(Encoding.ASCII.GetBytes(ActionDigestMagic));
            _writer.Write(1);
            _writer.Write(5);
            _writer.Write(4);
            _writer.Write(0L);
            _writer.Write(ActionDigestRecordSize);
        }

        /// <summary>已写入的记录数（上限之后不再增加）。</summary>
        public long Count { get; private set; }

        /// <summary>是否因为 <c>--action-digest-limit</c> 停止写入。</summary>
        public bool Truncated { get; private set; }

        public void Write(ulong shapeKey, ulong digest)
        {
            if (Count >= _limit)
            {
                Truncated = true;
                return;
            }

            _writer.Write(shapeKey);
            _writer.Write(digest);
            Count++;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _writer.Flush();

            // count 位于 magic(8) + 版本(4) + 层(4) + 象限(4) = 20。
            _stream.Seek(8 + 4 + 4 + 4, SeekOrigin.Begin);
            _writer.Write(Count);

            _writer.Flush();
            _writer.Dispose();
            _stream.Dispose();

            _disposed = true;
        }
    }

    #endregion

    #region 规则统计产物（rules-hit / prefix-redundancy）

    private static readonly string[] RuleTableOrder = { "L4", "L3", "L2", "L1", "L0" };

    /// <summary>
    /// 写 rules-hit.tsv：table / order / group / evaluated / hit / covered /
    /// eval_mirror / hit_mirror。
    ///
    /// <para>前三个数值 = 原图 + 镜像的合计；<c>*_mirror</c> 是镜像那一次 Solve 单独的数。
    /// <c>hit = 0</c> 表示原图与镜像都不命中。</para>
    /// </summary>
    private static int WriteRulesHit(
        G5ConditionSet set,
        string path,
        IEnumerable<G5RuleStats> collectors,
        IEnumerable<G5RuleStats> mirrorCollectors)
    {
        G5RuleStats[] all = collectors.ToArray();
        G5RuleStats[] mirrors = mirrorCollectors.ToArray();
        var builder = new StringBuilder();

        builder.Append(
            "table\torder\tgroup\tevaluated\thit\tcovered\teval_mirror\thit_mirror\n");

        int rows = 0;

        G5IterationPlan? i2 = set.Plan(G5Iteration.I2);

        foreach (string table in RuleTableOrder)
        {
            if (i2 is null || !i2.Layers.TryGetValue(table, out G5LayerPlan? layerPlan))
            {
                continue;
            }

            for (int index = 0; index < layerPlan.Rules.Count; index++)
            {
                G5Rule rule = layerPlan.Rules[index];
                int position = index + 1;

                long evaluated = 0;
                long hit = 0;
                long covered = 0;
                long evalMirror = 0;
                long hitMirror = 0;
                long coveredMirror = 0;

                foreach (G5RuleStats stats in all)
                {
                    evaluated += stats.Evaluated(table, position);
                    hit += stats.Hit(table, position);
                    covered += stats.Covered(table, position);
                }

                foreach (G5RuleStats stats in mirrors)
                {
                    evalMirror += stats.Evaluated(table, position);
                    hitMirror += stats.Hit(table, position);
                    coveredMirror += stats.Covered(table, position);
                }

                AppendRuleRow(
                    builder,
                    table,
                    rule.Order,
                    rule.Group,
                    evaluated + evalMirror,
                    hit + hitMirror,
                    covered + coveredMirror,
                    evalMirror,
                    hitMirror);

                rows++;
            }
        }

        G5IterationPlan? i4 = set.Plan(G5Iteration.I4);

        if (i4 is not null)
        {
            for (int index = 0; index < i4.LiftPlan.Rules.Count; index++)
            {
                G5LiftRule rule = i4.LiftPlan.Rules[index];
                int position = index + 1;

                long evaluated = 0;
                long hit = 0;
                long evalMirror = 0;
                long hitMirror = 0;

                foreach (G5RuleStats stats in all)
                {
                    evaluated += stats.Evaluated(G5RuleStats.I4Table, position);
                    hit += stats.Hit(G5RuleStats.I4Table, position);
                }

                foreach (G5RuleStats stats in mirrors)
                {
                    evalMirror += stats.Evaluated(G5RuleStats.I4Table, position);
                    hitMirror += stats.Hit(G5RuleStats.I4Table, position);
                }

                // 抬升表第一条命中即停，没有掩码并集 ⇒ covered 恒 0。
                AppendRuleRow(
                    builder,
                    G5RuleStats.I4Table,
                    rule.Order,
                    rule.Group,
                    evaluated + evalMirror,
                    hit + hitMirror,
                    0,
                    evalMirror,
                    hitMirror);

                rows++;
            }
        }

        File.WriteAllText(path, builder.ToString(), Utf8NoBom);

        return rows;
    }

    private static void AppendRuleRow(
        StringBuilder builder,
        string table,
        int order,
        string? group,
        long evaluated,
        long hit,
        long covered,
        long evalMirror,
        long hitMirror)
    {
        builder.Append(table).Append('\t')
            .Append(order.ToString(CultureInfo.InvariantCulture)).Append('\t')
            .Append(Tsv(group)).Append('\t')
            .Append(evaluated.ToString(CultureInfo.InvariantCulture)).Append('\t')
            .Append(hit.ToString(CultureInfo.InvariantCulture)).Append('\t')
            .Append(covered.ToString(CultureInfo.InvariantCulture)).Append('\t')
            .Append(evalMirror.ToString(CultureInfo.InvariantCulture)).Append('\t')
            .Append(hitMirror.ToString(CultureInfo.InvariantCulture)).Append('\n');
    }

    /// <summary>
    /// 写 prefix-redundancy.tsv：对每条非 continue 规则的每个顶层谓词，
    /// 给出「删掉它会不会让某些图形改命中本条」的 would_change 计数。
    ///
    /// <para><c>would_change</c> / <c>evaluated</c> = 原图 + 镜像合计；
    /// <c>would_change_mirror</c> / <c>eval_mirror</c> = 镜像那一次 Solve 单独的数。</para>
    /// </summary>
    private static int WritePrefixRedundancy(
        G5ConditionSet set,
        string path,
        IEnumerable<G5RuleStats> collectors,
        IEnumerable<G5RuleStats> mirrorCollectors)
    {
        G5RuleStats[] all = collectors.ToArray();
        G5RuleStats[] mirrors = mirrorCollectors.ToArray();
        var builder = new StringBuilder();

        builder.Append(
            "table\torder\tgroup\tpred_index\tpred_text\twould_change\tevaluated" +
            "\twould_change_mirror\teval_mirror\n");

        int rows = 0;

        G5IterationPlan? i2 = set.Plan(G5Iteration.I2);

        foreach (string table in RuleTableOrder)
        {
            if (i2 is null || !i2.Layers.TryGetValue(table, out G5LayerPlan? layerPlan))
            {
                continue;
            }

            for (int index = 0; index < layerPlan.Rules.Count; index++)
            {
                G5Rule rule = layerPlan.Rules[index];

                // 只统计非 continue 规则：continue 规则没有「前缀失败」的概念。
                if (rule.ContinueAfterHit || rule.Terms.Count == 0)
                {
                    continue;
                }

                int position = index + 1;

                for (int term = 0; term < rule.Terms.Count; term++)
                {
                    long wouldChange = 0;
                    long evaluated = 0;
                    long wouldMirror = 0;
                    long evalMirror = 0;

                    foreach (G5RuleStats stats in all)
                    {
                        wouldChange += stats.PrefixWouldChange(table, position, term);
                        evaluated += stats.Evaluated(table, position);
                    }

                    foreach (G5RuleStats stats in mirrors)
                    {
                        wouldMirror += stats.PrefixWouldChange(table, position, term);
                        evalMirror += stats.Evaluated(table, position);
                    }

                    AppendPrefixRow(
                        builder,
                        table,
                        rule.Order,
                        rule.Group,
                        term,
                        rule.Terms[term].Text,
                        wouldChange + wouldMirror,
                        evaluated + evalMirror,
                        wouldMirror,
                        evalMirror);

                    rows++;
                }
            }
        }

        G5IterationPlan? i4 = set.Plan(G5Iteration.I4);

        if (i4 is not null)
        {
            for (int index = 0; index < i4.LiftPlan.Rules.Count; index++)
            {
                G5LiftRule rule = i4.LiftPlan.Rules[index];

                if (rule.Conditions.Count == 0)
                {
                    continue;
                }

                int position = index + 1;

                for (int term = 0; term < rule.Conditions.Count; term++)
                {
                    long wouldChange = 0;
                    long evaluated = 0;
                    long wouldMirror = 0;
                    long evalMirror = 0;

                    foreach (G5RuleStats stats in all)
                    {
                        wouldChange += stats.PrefixWouldChange(
                            G5RuleStats.I4Table, position, term);
                        evaluated += stats.Evaluated(G5RuleStats.I4Table, position);
                    }

                    foreach (G5RuleStats stats in mirrors)
                    {
                        wouldMirror += stats.PrefixWouldChange(
                            G5RuleStats.I4Table, position, term);
                        evalMirror += stats.Evaluated(G5RuleStats.I4Table, position);
                    }

                    AppendPrefixRow(
                        builder,
                        G5RuleStats.I4Table,
                        rule.Order,
                        rule.Group,
                        term,
                        rule.Conditions[term].Text,
                        wouldChange + wouldMirror,
                        evaluated + evalMirror,
                        wouldMirror,
                        evalMirror);

                    rows++;
                }
            }
        }

        File.WriteAllText(path, builder.ToString(), Utf8NoBom);

        return rows;
    }

    private static void AppendPrefixRow(
        StringBuilder builder,
        string table,
        int order,
        string? group,
        int termIndex,
        string termText,
        long wouldChange,
        long evaluated,
        long wouldChangeMirror,
        long evalMirror)
    {
        builder.Append(table).Append('\t')
            .Append(order.ToString(CultureInfo.InvariantCulture)).Append('\t')
            .Append(Tsv(group)).Append('\t')
            .Append(termIndex.ToString(CultureInfo.InvariantCulture)).Append('\t')
            .Append(Tsv(termText)).Append('\t')
            .Append(wouldChange.ToString(CultureInfo.InvariantCulture)).Append('\t')
            .Append(evaluated.ToString(CultureInfo.InvariantCulture)).Append('\t')
            .Append(wouldChangeMirror.ToString(CultureInfo.InvariantCulture)).Append('\t')
            .Append(evalMirror.ToString(CultureInfo.InvariantCulture)).Append('\n');
    }

    /// <summary>TSV 字段里不能出现制表符 / 换行。</summary>
    private static string Tsv(string? text)
    {
        return (text ?? string.Empty)
            .Replace('\t', ' ')
            .Replace('\r', ' ')
            .Replace('\n', ' ');
    }

    /// <summary>
    /// 写 column-stats.tsv：每条列规则的 evaluated / hit / covered，
    /// 以及该规则每个顶层谓词的 would_change（口径与 <c>--prefix-redundancy</c> 一致）。
    ///
    /// <para>折叠行（<c>columns: ["q1","q3"]</c>）只统计一次，<c>column</c> 列写
    /// <c>q1+q3</c>；<c>source</c> 列带层号（列表里 order 只在层内有意义）。</para>
    /// </summary>
    private static int WriteColumnStats(
        G5ColumnTableSet table,
        string path,
        G5ColumnStats stats)
    {
        var builder = new StringBuilder();

        builder.Append(
            "column\torder\tgroup\tsource\tevaluated\thit\tcovered\t" +
            "pred_index\tpred_text\twould_change\n");

        int rows = 0;

        foreach (G5ColumnRule rule in table.Rules)
        {
            long evaluated = stats.Evaluated(rule.Id);
            long hit = stats.Hit(rule.Id);
            long covered = stats.Covered(rule.Id);

            string head =
                Tsv(rule.ColumnText) + '\t' +
                rule.Order.ToString(CultureInfo.InvariantCulture) + '\t' +
                Tsv(rule.Group) + '\t' +
                Tsv(rule.Source) + '\t' +
                evaluated.ToString(CultureInfo.InvariantCulture) + '\t' +
                hit.ToString(CultureInfo.InvariantCulture) + '\t' +
                covered.ToString(CultureInfo.InvariantCulture) + '\t';

            if (rule.Conditions.Count == 0)
            {
                builder.Append(head)
                    .Append("-1\t-\t")
                    .Append(0.ToString(CultureInfo.InvariantCulture))
                    .Append('\n');

                rows++;
                continue;
            }

            for (int index = 0; index < rule.Conditions.Count; index++)
            {
                builder.Append(head)
                    .Append(index.ToString(CultureInfo.InvariantCulture)).Append('\t')
                    .Append(Tsv(rule.Conditions[index].Text)).Append('\t')
                    .Append(stats.WouldChange(rule.Id, index).ToString(CultureInfo.InvariantCulture))
                    .Append('\n');

                rows++;
            }
        }

        File.WriteAllText(path, builder.ToString(), Utf8NoBom);

        return rows;
    }

    #endregion

    private sealed class Row
    {
        public Row(
            ulong value,
            ShapeDocument? document,
            G5Verdict verdict,
            bool sampled,
            List<RuleHit>? ruleHits,
            DecisionKey[]? decisions,
            DecisionKey[]? columnDecisions,
            bool mirrorChecked,
            bool mirrorSame,
            bool failShape,
            bool failMirror,
            bool failEither,
            G5Verdict failureVerdict,
            G5Verdict? mirrorVerdict,
            string shortCode,
            ulong actionDigest = 0UL,
            ulong behaviorDigest = 0UL,
            ulong mirrorBehaviorDigest = 0UL,
            bool mirrorBehaviorRan = false,
            ulong baselineBehaviorDigest = 0UL,
            string behaviorDiff = "")
        {
            Value = value;
            Document = document;
            Verdict = verdict;
            Sampled = sampled;
            RuleHits = ruleHits;
            Decisions = decisions;
            ColumnDecisions = columnDecisions;
            MirrorChecked = mirrorChecked;
            MirrorSame = mirrorSame;
            FailShape = failShape;
            FailMirror = failMirror;
            FailEither = failEither;
            FailureVerdict = failureVerdict;
            MirrorVerdict = mirrorVerdict;
            ShortCode = shortCode;
            ActionDigest = actionDigest;
            BehaviorDigest = behaviorDigest;
            MirrorBehaviorDigest = mirrorBehaviorDigest;
            MirrorBehaviorRan = mirrorBehaviorRan;
            BaselineBehaviorDigest = baselineBehaviorDigest;
            BehaviorDiff = behaviorDiff;
        }

        public ulong Value { get; }

        /// <summary>成功路径为 null（不把 ShapeDocument 留在 Row 里）；失败时保留给 failures.md。</summary>
        public ShapeDocument? Document { get; }

        public G5Verdict Verdict { get; }

        public bool Sampled { get; }

        /// <summary>采样记录才有：I2 每次 match 的命中列表。</summary>
        public List<RuleHit>? RuleHits { get; }

        /// <summary>采样记录才有：每个层（下标 = 层号）的局部键 + strip mask。</summary>
        public DecisionKey[]? Decisions { get; }

        /// <summary>采样记录才有：q0..q3 的列键 + 5 位列 mask。</summary>
        public DecisionKey[]? ColumnDecisions { get; }

        public bool MirrorChecked { get; }

        public bool MirrorSame { get; }

        public bool FailShape { get; }

        public bool FailMirror { get; }

        public bool FailEither { get; }

        public G5Verdict FailureVerdict { get; }

        public G5Verdict? MirrorVerdict { get; }

        public string ShortCode { get; }

        /// <summary>--action-digest 的 16 字节记录里的摘要本体（64 位）；未开启时为 0。</summary>
        public ulong ActionDigest { get; }

        /// <summary>--behavior-hash 的行为摘要（不含规则位置 / 层号）；未开启时为 0。</summary>
        public ulong BehaviorDigest { get; }

        /// <summary>镜像那一次求解的行为摘要（没跑 / 镜像等于自身时为 0）。</summary>
        public ulong MirrorBehaviorDigest { get; }

        /// <summary>镜像行为摘要是否真的算过（--behavior-hash 时参与滚动哈希）。</summary>
        public bool MirrorBehaviorRan { get; }

        /// <summary>--behavior-diff 里基准（层表）的行为摘要。</summary>
        public ulong BaselineBehaviorDigest { get; }

        /// <summary>--behavior-diff 的差异行（只在有差异且未达上限时填）。</summary>
        public string BehaviorDiff { get; }
    }

    private readonly record struct DecisionKey(ulong Key, byte Mask);

    private readonly record struct DecisionSample(DecisionKey[] Layers, DecisionKey[] Columns);

    private enum DecisionLayout
    {
        Layer,
        Column,
        Both
    }

    /// <summary>一条 I2 规则命中（层 + order + group）。</summary>
    private sealed record RuleHit(int Layer, int Order, string Group);

    /// <summary>失败清单的一行。</summary>
    private sealed class FailureRow
    {
        public FailureRow(long index, Row row, G5FailurePoint? point, G5Verdict? verdict = null)
        {
            Index = index;
            Value = row.Value;
            Document = row.Document!;
            Verdict = verdict ?? row.Verdict;
            Point = point;
            Hex = row.Value.ToString("X16", CultureInfo.InvariantCulture);
            ShortCode = ShapeBridge.ToShortCode(
                row.Value,
                new ShapeConfig(row.Document!.LayerCount, row.Document.PartCount));
        }

        public long Index { get; }

        public ulong Value { get; }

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

        public long MirrorChecked;
        public long MirrorSame;
        public long FailShape;
        public long FailMirror;
        public long FailEither;

        public readonly List<string> MirrorExamples = new();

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

        public required long Skip { get; init; }

        public required string OutDir { get; init; }

        public required IReadOnlyList<string> Warnings { get; init; }

        public required Stats Stats { get; init; }

        public required List<FailureRow> Failures { get; init; }

        public required FailureRow? FirstFailure { get; init; }

        public required string FailuresBin { get; init; }

        public required int FailureBinCount { get; init; }

        public required double Seconds { get; init; }

        public required long AllocatedBytes { get; init; }

        public required int Gen0 { get; init; }

        public required int Gen1 { get; init; }

        public required int Gen2 { get; init; }

        /// <summary>列条件表规模（层表模式为空）。</summary>
        public string ColumnScale { get; init; } = string.Empty;
    }

    /// <summary>命令行参数。</summary>
    private sealed class Options
    {
        public string File { get; private init; } = string.Empty;

        public string Conditions { get; private init; } = string.Empty;

        public string Mode { get; private init; } = "failfast";

        public int Limit { get; private init; }

        public long Skip { get; private init; }

        public int Threads { get; private init; }

        public int MaxFailures { get; private init; } = 2_000;

        public string FailuresBin { get; private init; } = string.Empty;

        public string StatsPath { get; private init; } = string.Empty;

        public string VerdictsPath { get; private init; } = string.Empty;

        public string DecisionStatsPath { get; private init; } = string.Empty;

        public DecisionLayout DecisionLayout { get; private init; } = DecisionLayout.Layer;

        public int StatsStride { get; private init; } = 1_000;

        public string Out { get; private init; } = string.Empty;

        public string Shape { get; private init; } = string.Empty;

        public int ShapeLayers { get; private init; } = 5;

        public int ShapeParts { get; private init; } = 4;

        /// <summary>填充实现：默认 old；fast = 4q5l 打表 FastFill。</summary>
        public G5FillMode FillMode { get; private init; } = G5FillMode.Old;

        /// <summary>单图形模式打印 FastFill 逐格诊断。</summary>
        public bool FillTrace { get; private init; }

        /// <summary>批量镜像评测开关。</summary>
        public bool MirrorCheck { get; private init; }

        /// <summary>批量规则三计数（写 rules-hit.tsv）。</summary>
        public bool RulesHit { get; private init; }

        /// <summary>批量动作摘要（写 actions.bin；必须同时给 --action-digest-limit）。</summary>
        public bool ActionDigest { get; private init; }

        /// <summary>actions.bin 最多写多少条（--action-digest 必填）。</summary>
        public int ActionDigestLimit { get; private init; }

        /// <summary>批量动作流式哈希（写 actions.hash；不落逐条文件）。</summary>
        public bool ActionHash { get; private init; }

        /// <summary>批量前缀冗余（写 prefix-redundancy.tsv）。</summary>
        public bool PrefixRedundancy { get; private init; }

        /// <summary>表类型：auto = 按 JSON 内容识别；layer / column 强制。</summary>
        public string Table { get; private init; } = "auto";

        /// <summary>列条件表模式下提供 denyRules / default 的层表。</summary>
        public string LayerTable { get; private init; } = string.Empty;

        /// <summary>列条件表求值后端：direct / mirror。</summary>
        public G5ColumnEvalMode ColumnEval { get; private init; } = G5ColumnEvalMode.Direct;

        /// <summary>批量行为流式哈希（写 behavior.hash；不含规则位置）。</summary>
        public bool BehaviorHash { get; private init; }

        /// <summary>层表 vs 列表逐条行为对比，最多导出多少条差异（0 = 不比）。</summary>
        public int BehaviorDiff { get; private init; }

        /// <summary>批量列级统计（写 column-stats.tsv）。</summary>
        public bool ColumnStats { get; private init; }

        public static Options Parse(string[] args, int start)
        {
            var options = new Options();

            string file = string.Empty;
            string conditions = string.Empty;
            string mode = "failfast";
            string outPath = string.Empty;
            string shape = string.Empty;
            int shapeLayers = 5;
            int shapeParts = 4;
            string fill = "old";
            bool fillTrace = false;
            bool mirrorCheck = false;
            bool rulesHit = false;
            bool actionDigest = false;
            bool actionHash = false;
            int actionDigestLimit = 0;
            bool prefixRedundancy = false;
            string failuresBin = string.Empty;
            string statsPath = string.Empty;
            string verdictsPath = string.Empty;
            string decisionStatsPath = string.Empty;
            string decisionLayout = "layer";
            int statsStride = 1_000;
            int limit = 0;
            long skip = 0;
            int threads = 0;
            int maxFailures = 2_000;
            string table = "auto";
            string layerTable = string.Empty;
            string columnEval = "direct";
            bool behaviorHash = false;
            int behaviorDiff = 0;
            bool columnStats = false;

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

                    case "--layers":
                        shapeLayers = ParseInt(name, Next(name));
                        break;

                    case "--parts":
                        shapeParts = ParseInt(name, Next(name));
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

                    case "--mirror-check":
                        mirrorCheck = true;
                        break;

                    case "--rules-hit":
                        rulesHit = true;
                        break;

                    case "--action-digest":
                        actionDigest = true;
                        break;

                    case "--action-digest-limit":
                        actionDigestLimit = ParseInt(name, Next(name));
                        break;

                    case "--action-hash":
                        actionHash = true;
                        break;

                    case "--prefix-redundancy":
                        prefixRedundancy = true;
                        break;

                    case "--table":
                        table = Next(name).Trim().ToLowerInvariant();
                        break;

                    case "--layer-table":
                        layerTable = Next(name);
                        break;

                    case "--column-eval":
                        columnEval = Next(name).Trim().ToLowerInvariant();
                        break;

                    case "--behavior-hash":
                        behaviorHash = true;
                        break;

                    case "--behavior-diff":
                        behaviorDiff = ParseInt(name, Next(name));
                        break;

                    case "--column-stats":
                        columnStats = true;
                        break;

                    case "--out":
                        outPath = Next(name);
                        break;

                    case "--limit":
                        limit = ParseInt(name, Next(name));
                        break;

                    case "--skip":
                        skip = ParseLong(name, Next(name));
                        break;

                    case "--threads":
                        threads = ParseInt(name, Next(name));
                        break;

                    case "--max-failures":
                        maxFailures = ParseInt(name, Next(name));
                        break;

                    case "--failures-bin":
                        failuresBin = Next(name);
                        break;

                    case "--stats":
                        statsPath = Next(name);
                        break;

                    case "--verdicts":
                        verdictsPath = Next(name);
                        break;

                    case "--decision-stats":
                        decisionStatsPath = Next(name);
                        break;

                    case "--decision-layout":
                        decisionLayout = Next(name).Trim().ToLowerInvariant();
                        break;

                    case "--stats-stride":
                        statsStride = ParseInt(name, Next(name));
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

            if (statsStride <= 0)
            {
                throw new FormatException($"--stats-stride 必须 > 0（当前 {statsStride}）。");
            }

            if (decisionLayout is not ("layer" or "column" or "both"))
            {
                throw new FormatException(
                    $"--decision-layout 只能是 layer / column / both（当前 {decisionLayout}）。");
            }

            if (shapeLayers <= 0 || shapeParts < 2 || shapeParts % 2 != 0)
            {
                throw new FormatException(
                    $"--layers 必须 > 0，--parts 必须是正偶数（当前 {shapeLayers} × {shapeParts}）。");
            }

            if (actionDigest && actionDigestLimit <= 0)
            {
                throw new FormatException(
                    "--action-digest 必须同时给 --action-digest-limit N（N > 0），" +
                    "避免把逐条摘要写到写满磁盘。少量对比请用 --action-hash。");
            }

            if (!actionDigest && actionDigestLimit > 0)
            {
                throw new FormatException(
                    "--action-digest-limit 只能和 --action-digest 一起用。");
            }

            if (table is not ("auto" or "layer" or "column"))
            {
                throw new FormatException(
                    $"--table 只能是 auto / layer / column（当前 {table}）。");
            }

            G5ColumnEvalMode columnEvalMode = columnEval switch
            {
                "direct" => G5ColumnEvalMode.Direct,
                "mirror" => G5ColumnEvalMode.Mirror,
                _ => throw new FormatException(
                    $"--column-eval 只能是 direct / mirror（当前 {columnEval}）。")
            };

            if (behaviorDiff < 0)
            {
                throw new FormatException($"--behavior-diff 必须 ≥ 0（当前 {behaviorDiff}）。");
            }

            options = new Options
            {
                File = file,
                Conditions = conditions,
                Mode = mode,
                Limit = Math.Max(0, limit),
                Skip = Math.Max(0, skip),
                Threads = threads,
                MaxFailures = Math.Max(0, maxFailures),
                FailuresBin = failuresBin,
                StatsPath = statsPath,
                VerdictsPath = verdictsPath,
                DecisionStatsPath = decisionStatsPath,
                DecisionLayout = decisionLayout switch
                {
                    "column" => DecisionLayout.Column,
                    "both" => DecisionLayout.Both,
                    _ => DecisionLayout.Layer
                },
                StatsStride = statsStride,
                Out = outPath,
                Shape = shape,
                ShapeLayers = shapeLayers,
                ShapeParts = shapeParts,
                FillMode = fill == "fast" ? G5FillMode.Fast : G5FillMode.Old,
                FillTrace = fillTrace,
                MirrorCheck = mirrorCheck,
                RulesHit = rulesHit,
                ActionDigest = actionDigest,
                ActionDigestLimit = Math.Max(0, actionDigestLimit),
                ActionHash = actionHash,
                PrefixRedundancy = prefixRedundancy,
                Table = table,
                LayerTable = layerTable,
                ColumnEval = columnEvalMode,
                BehaviorHash = behaviorHash,
                BehaviorDiff = Math.Max(0, behaviorDiff),
                ColumnStats = columnStats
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

        private static long ParseLong(string name, string text)
        {
            if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value))
            {
                throw new FormatException($"{name} 需要整数，收到 \"{text}\"。");
            }

            return value;
        }
    }

    #endregion
}
