using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Tests;

/// <summary>
/// Solver4 校验探针（不是测试项）。
///
/// <code>
/// ShapeEditor.Tests --solver4 witnesses
/// ShapeEditor.Tests --solver4 bin       --file &lt;bin&gt; [--limit N] [--mode full|failfast]
/// ShapeEditor.Tests --solver4 codes     --file &lt;短代码清单.txt&gt;
/// ShapeEditor.Tests --solver4 find      --file &lt;bin&gt; --hex 0x...
/// ShapeEditor.Tests --solver4 sample    --layers 5 --count N [--seed S]
/// ShapeEditor.Tests --solver4 enumerate --layers 2 [--bfs]
/// </code>
///
/// 公共选项：
/// <code>
/// --threads N        默认 Environment.ProcessorCount，上限 32；1 时与串行完全一致
/// --mode full|failfast
/// --format csv|jsonl
/// --out 路径
/// --max-failures N   默认 100000
/// --include-gaps     把「半形模板缺失」也记成失败行
/// --strict           半形必须有具体构造证据（S 四件套 / 模板四）
/// --self-verify      打开 Solver4 内部自检（默认关闭：每条 Solved 配方由外层
///                    Replay.Verify 真实回放一次，内部不再重复回放）
/// --no-self-verify   历史参数，等价于默认行为（保留只为兼容旧命令行）
/// --no-half-cache    关掉半形配方缓存（对照实验用；判定与配方必须逐条不变）
/// --fast             只判定模式：半形的可制造性按论文定理判据「每列规则 A + 整半稳定」
///                    判定（理论 II §2.1；4q5l 由 §3 的「四类模板覆盖全体」保证），
///                    **不构造半边子配方、不调用 ExchangeChain**，配方里两个半形记 Atom；
///                    交换节点保留，外层真实 Cut / Exchange 回放照跑
/// --stride N         bin 模式跨整个文件均匀取样：只把文件行号 % N == 0 的记录送检；
///                    --limit 统计的是**实际送检条数**，所以 N=50 时读的是整份文件的 1/50
/// --skip N           bin 模式跳过文件前 N 条记录（固定 8 字节记录，直接定位，不逐条读）；
///                    与 --limit 组合处理 [N, N+limit)，与 --stride 组合按文件行号过滤
///                    （先 skip 再 stride）。用于断点续跑。
/// --halves &lt;path&gt;     半边白名单（数据集 halves.bin）：半边在表里 ⇒ 可造，不在 ⇒ 不可造；
///                    命中时不再跑规则 A / 整半稳定。显式指定时文件必须存在。
///                    不传时 bin 模式自动取 --file 同目录的 halves.bin（4q4l / 4q5l 找不到就报错）。
/// --no-halves        显式关掉半边白名单，走原来的「规则 A + 整半稳定」判据。
/// </code>
///
/// 输出目录：artifacts/solver4/。
/// </summary>
internal static class Solver4Probe
{
    private static readonly string ArtifactDir =
        Path.GetFullPath(
            Path.Combine(
                AppContext.BaseDirectory,
                "..", "..", "..", "..",
                "artifacts", "solver4"));

    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;

        if (args.Length == 0 || args[0] != "--solver4")
        {
            return false;
        }

        Directory.CreateDirectory(ArtifactDir);

        string command = args.Length > 1 ? args[1] : "help";

        var options = RunOptions.Parse(args, 2);

        // --profile：打开 Solver4 内部的分阶段计时（线程静态，每线程各记各的）。
        Solver4Profiler.Enabled = options.Profile;

        /*
         * 半形配方缓存是进程级的只读记忆化：每次探针运行前清空，
         * 这样报告里的命中率与占用都是「本次运行」的数字。
         * --no-half-cache 只关读写，不改任何判定逻辑。
         */
        HalfRecipeCache.Enabled = !options.NoHalfCache;
        HalfRecipeCache.Clear();

        var log = new StringBuilder();

        /*
         * 日志逐行落盘（AutoFlush）：进程被外部杀掉 / 睡眠 / 会话中断时，
         * 已经出现的进度与失败信息仍在 --log 文件里，不会「静默丢输出」。
         * 以前是跑完才 File.WriteAllText，进程非正常结束时日志整个是空的。
         */
        StreamWriter? logWriter = null;

        if (!string.IsNullOrEmpty(options.LogPath))
        {
            string? logDirectory = Path.GetDirectoryName(
                Path.GetFullPath(options.LogPath));

            if (!string.IsNullOrEmpty(logDirectory))
            {
                Directory.CreateDirectory(logDirectory);
            }

            logWriter = new StreamWriter(
                options.LogPath,
                append: false,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            };
        }

        /*
         * 控制台输出走独立线程 + 有界队列。
         *
         * 根因（2026-12-02 全量静默退出）：以前进度行是在 stats.ProgressLock 里
         * 直接 Console.WriteLine 的。stdout 一旦是「读得慢 / 不再读」的管道
         * （后台任务没人收、终端被挂起、会话断开），这一行就会一直阻塞，
         * 而它握着锁 ⇒ 四个 worker 全部堵在锁上，CPU 归零、没有新输出、也没有失败清单，
         * 看上去就是「跑着跑着静默退出」。现在：日志先写盘（磁盘不会因为控制台卡住而丢），
         * 控制台只做非阻塞入队，队列满就丢进度行 —— 进度行不是结果，不能拖死校验。
         */
        using var consoleSink = new ConsoleSink();

        void Verbose(string message)
        {
            log.AppendLine(message);
            logWriter?.WriteLine(message);

            consoleSink.Write(message);
        }

        try
        {
            switch (command)
            {
                case "witnesses":
                    exitCode = Witnesses(Verbose);
                    break;

                case "bin":
                    exitCode = RunBin(options, Verbose);
                    break;

                case "sample":
                    exitCode = RunSample(options, Verbose);
                    break;

                case "enumerate":
                    exitCode = Solver4GroundTruth.RunEnumeration(options, Verbose);
                    break;

                case "single":
                    exitCode = RunSingle(options, Verbose);
                    break;

                case "compare":
                    exitCode = RunCompare(options, Verbose);
                    break;

                case "codes":
                    exitCode = RunCodes(options, Verbose);
                    break;

                case "find":
                    exitCode = RunFind(options, Verbose);
                    break;

                case "help":
                default:
                    Verbose("用法见 Solver4Probe 注释：witnesses / bin / sample / enumerate / single");
                    exitCode = command == "help" ? 0 : 1;
                    break;
            }
        }
        catch (Exception exception)
        {
            log.AppendLine(exception.ToString());
            logWriter?.WriteLine(exception.ToString());

            consoleSink.Write("Solver4 探针失败：");
            consoleSink.Write(exception.ToString());

            exitCode = 3;
        }
        finally
        {
            /*
             * 结束标记：进程正常跑完 / 被 FailFast 提前取消都会打印，
             * 一眼能看出「报告确实写完了」还是「中途没了」。
             */
            Verbose($"[solver4] {command} 结束，退出码 {exitCode}");

            logWriter?.Dispose();
            logWriter = null;
        }

        return true;
    }

    /// <summary>
    /// 控制台输出通道：独立后台线程 + 有界队列。
    ///
    /// <para>
    /// 为什么需要：全量校验跑在「stdout 没人收」的环境里（后台任务、被挂起的终端、
    /// 会话断开的重定向管道）时，<c>Console.WriteLine</c> 会一直阻塞。
    /// 以前进度行是在 <c>stats.ProgressLock</c> 里直接写的，于是四个 worker
    /// 全部堵在锁上：CPU 归零、没有新输出、失败清单也不会落盘 —— 看起来像静默退出。
    /// </para>
    ///
    /// <para>
    /// 现在控制台只做非阻塞入队；队列满了就丢（进度行不是结果，不能拖死校验）。
    /// 真正的结果（失败记录 / 指纹 / 报告）仍然逐行写进 <c>--log</c> 文件，
    /// 磁盘写不会因为控制台卡住而丢失。
    /// </para>
    /// </summary>
    private sealed class ConsoleSink : IDisposable
    {
        private const int QueueCapacity = 4096;

        private readonly BlockingCollection<string> _queue =
            new(new ConcurrentQueue<string>(), QueueCapacity);

        private readonly Thread _thread;

        public ConsoleSink()
        {
            _thread = new Thread(Pump)
            {
                IsBackground = true,
                Name = "solver4-console"
            };

            _thread.Start();
        }

        /// <summary>非阻塞写入：队列满（控制台卡住）就丢弃这一行。</summary>
        public void Write(string message)
        {
            try
            {
                _queue.TryAdd(message);
            }
            catch (ObjectDisposedException)
            {
                // 收尾阶段还来写：直接忽略。
            }
        }

        private void Pump()
        {
            try
            {
                foreach (string message in _queue.GetConsumingEnumerable())
                {
                    try
                    {
                        Console.WriteLine(message);
                        Console.Out.Flush();
                    }
                    catch (IOException)
                    {
                        // 管道没了：后续消息照样消费，别再抛。
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                // 正常收尾。
            }
        }

        /// <summary>收尾：等后台线程把已入队的行写完（最多 3 秒，控制台卡死也不拖住进程）。</summary>
        public void Dispose()
        {
            try
            {
                _queue.CompleteAdding();
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            _thread.Join(TimeSpan.FromSeconds(3));

            _queue.Dispose();
        }
    }

    #region witnesses
    /// <summary>理论 II 的两个见证（按 PDF 抽取文本逐格复刻）。</summary>
    private static int Witnesses(Action<string> trace)
    {
        var config = new ShapeConfig(4, 4);

        // 见证一：4q4l 跨半针撑门拱（图例顶层在前）。
        var gate = FromTopDown(
            config,
            "NNNN",
            "NcN.",
            "cN.N",
            "PPPP");

        var gateStart = FromTopDown(
            config,
            "....",
            "NNNN",
            "NcN.",
            "cN.N");

        trace("== 见证一：4q4l 跨半针撑门拱 ==");
        trace("目标（顶层在前）：" + Solver4Text.DescribeTopDown(gate));
        trace("理论的 1 次尾针前置起点：" + Solver4Text.DescribeTopDown(gateStart));

        Report(trace, gate, "目标");
        Report(trace, gateStart, "前置起点");

        // 见证二：4q5l z4 保留晶（三针思路）。抽取文本的右图（两针）逐格复刻。
        var five = new ShapeConfig(5, 4);

        var threePin = FromTopDown(
            five,
            "c...",
            "NNNN",
            ".c..",
            "NNNN",
            "PPPP");

        var twoPin = FromTopDown(
            five,
            "N...",
            ".c..",
            "NNNN",
            "PPPP",
            "NN..");

        trace(string.Empty);
        trace("== 见证二：4q5l z4 保留晶 ==");
        trace("三针思路（顶层在前）：" + Solver4Text.DescribeTopDown(threePin));
        trace("两针以内起点（顶层在前）：" + Solver4Text.DescribeTopDown(twoPin));

        Report(trace, threePin, "三针思路");
        Report(trace, twoPin, "两针以内");

        // 见证三（真·紧确界）：参考实现 docs/4q5l.md §3 的「必用两次尾针的目标」。
        var requiredTwoPin = FromTopDown(
            five,
            "c..T",
            "Tc..",
            ".TT.",
            ".PP.",
            ".PP.");

        trace(string.Empty);
        trace("== 见证三：4q5l「必用两次尾针」 ==");
        trace(
            "参考实现短代码 --P-P---:--P-P---:--CuCu--:Cucr----:cr----Cu（顶层在前）：" +
            Solver4Text.DescribeTopDown(requiredTwoPin));

        Report(trace, requiredTwoPin, "必用两次尾针");

        return 0;
    }

    private static void Report(
        Action<string> trace,
        ShapeDocument shape,
        string label)
    {
        Solver4Verdict verdict = Solver4.Solve(
            shape,
            new Solver4Options
            {
                SelfVerify = true,
                DebugNotes = true
            });

        trace(
            $"  [{label}] 结论 {verdict.Outcome}，阶段 {verdict.FailStage}，" +
            $"rank {verdict.Rank}；{verdict.Reason}");

        foreach (string note in verdict.Notes)
        {
            trace("      · " + note);
        }

        if (verdict.Recipe is null)
        {
            return;
        }

        bool ok = Replay.Verify(verdict.Recipe, shape, out IReadOnlyList<string> errors);

        trace("      真实物理回放：" + (ok ? "通过" : "失败 → " + string.Join("；", errors)));

        // 逐列文本便于人工核对
        trace("      逐列（底→顶）：");
        for (int part = 0; part < shape.PartCount; part++)
        {
            var column = new StringBuilder();
            for (int layer = 0; layer < shape.LayerCount; layer++)
            {
                column.Append(Solver4Text.Cell(shape, layer, part));
            }

            trace($"        q{part}: {column}");
        }
    }

    private static ShapeDocument FromTopDown(
        ShapeConfig config,
        params string[] layers)
    {
        var document = new ShapeDocument(config.Layer, config.Part);

        for (int index = 0; index < layers.Length; index++)
        {
            int layer = config.Layer - 1 - index;

            for (int part = 0; part < config.Part; part++)
            {
                document[layer, part] = layers[index][part] switch
                {
                    '.' => ShapeCell.Empty(),
                    'P' => ShapeCell.Pin(),
                    'c' => ShapeCell.Crystal('r'),
                    _ => ShapeCell.Shape('C', 'u')
                };
            }
        }

        return document;
    }

    #endregion

    #region compare（与现有 ProductionPipeline 对照）

    /// <summary>
    /// 与现有 <see cref="ProductionPipeline.Solve"/> 的结论对照：
    /// 三类分歧各自计数并给样本。
    /// </summary>
    private static int RunCompare(RunOptions options, Action<string> trace)
    {
        if (string.IsNullOrEmpty(options.File))
        {
            trace("compare 需要 --file <bin>");
            return 1;
        }

        int limit = options.Limit > 0 ? options.Limit : 2000;

        using ShapeSetBatchStream stream = ShapeSetStore.OpenBatches(options.File);

        ShapeConfig config = stream.Config;

        var values = new List<ulong>();

        foreach (ulong[] batch in stream.Batches)
        {
            foreach (ulong value in batch)
            {
                values.Add(value);

                if (values.Count >= limit)
                {
                    break;
                }
            }

            if (values.Count >= limit)
            {
                break;
            }
        }

        trace($"对照 {values.Count:N0} 条；配置 {config.Layer}x{config.Part}");

        long bothProducible = 0;
        long solverOnly = 0;
        long pipelineOnly = 0;
        long bothNot = 0;
        long pipelineUncovered = 0;
        long pipelineThrew = 0;
        long pipelineReplayBad = 0;

        var solverOnlySamples = new List<string>();
        var pipelineOnlySamples = new List<string>();
        var reasonSamples = new List<string>();

        foreach (ulong value in values)
        {
            ShapeDocument document = ShapeBridge.ToDocument(value, config);

            string shortCode = ShapeBridge.ToShortCode(value, config);

            Solver4Verdict solver = Solver4.Solve(document);

            PipelineResult pipeline;

            try
            {
                pipeline = ProductionPipeline.Solve(document, config.Layer);
            }
            catch (Exception exception)
            {
                pipelineThrew++;

                if (reasonSamples.Count < 12)
                {
                    reasonSamples.Add($"{shortCode}  管线异常：{exception.GetType().Name} {exception.Message}");
                }

                continue;
            }

            if (pipeline.Recipe is not null &&
                !Replay.Verify(pipeline.Recipe, document, out _))
            {
                pipelineReplayBad++;
            }

            bool solverYes = solver.IsSolved;
            bool pipelineYes = pipeline.Outcome == PipelineOutcome.Producible;

            if (solverYes && pipelineYes)
            {
                bothProducible++;
            }
            else if (solverYes)
            {
                solverOnly++;

                if (solverOnlySamples.Count < 15)
                {
                    solverOnlySamples.Add(
                        $"{shortCode}  {Solver4Text.DescribeTopDown(document)}  " +
                        $"[管线：{pipeline.Outcome}]");
                }
            }
            else if (pipelineYes)
            {
                pipelineOnly++;

                if (pipelineOnlySamples.Count < 15)
                {
                    pipelineOnlySamples.Add(
                        $"{shortCode}  {Solver4Text.DescribeTopDown(document)}  " +
                        $"[Solver4：{solver.Outcome}/{solver.FailStage}]");
                }
            }
            else
            {
                bothNot++;

                if (pipeline.Outcome == PipelineOutcome.Uncovered)
                {
                    pipelineUncovered++;
                }

                if (reasonSamples.Count < 12 &&
                    (solver.FailStage != Solver4Stage.Start || 
                     pipeline.Outcome != PipelineOutcome.NotProducible))
                {
                    reasonSamples.Add(
                        $"{shortCode}  Solver4={solver.Outcome}/{solver.FailStage}，" +
                        $"管线={pipeline.Outcome}");
                }
            }
        }

        trace(string.Empty);
        trace("== Solver4 × ProductionPipeline 列联表 ==");
        trace($"  都判可做                {bothProducible:N0}");
        trace($"  Solver4 可做 / 管线不可做 {solverOnly:N0}");
        trace($"  管线可做 / Solver4 不可做 {pipelineOnly:N0}");
        trace($"  都判不可做              {bothNot:N0}（其中管线 Uncovered {pipelineUncovered:N0}）");
        trace($"  管线抛异常              {pipelineThrew:N0}");
        trace($"  管线配方回放失败        {pipelineReplayBad:N0}");

        if (solverOnlySamples.Count > 0)
        {
            trace("  —— Solver4 可做、管线不给配方（前 15 例）——");
            solverOnlySamples.ForEach(trace);
        }

        if (pipelineOnlySamples.Count > 0)
        {
            trace("  —— 管线可做、Solver4 判不可做（前 15 例）——");
            pipelineOnlySamples.ForEach(trace);
        }

        if (reasonSamples.Count > 0)
        {
            trace("  —— 都不可做但原因不同的样本 ——");
            reasonSamples.ForEach(trace);
        }

        return (solverOnly + pipelineOnly + pipelineReplayBad) > 0 ? 1 : 0;
    }

    #endregion

    #region codes（短代码回归清单）

    /// <summary>
    /// 短代码回归清单：逐条判定 + 独立真实物理回放，并统计失败阶段。
    ///
    /// <para>
    /// 清单每行一条短代码（空行与 <c>#</c> 开头的行跳过）。层数 = 冒号分隔的层组数
    /// （短代码省略顶部连续空层），象限固定为 4。
    /// 用于 <c>artifacts/solver4/codes-120.txt</c> 这类「已知可制作、旧实现误判」的回归。
    /// </para>
    /// </summary>
    private static int RunCodes(RunOptions options, Action<string> trace)
    {
        if (string.IsNullOrEmpty(options.File))
        {
            trace("codes 需要 --file <短代码清单>");
            return 1;
        }

        if (!File.Exists(options.File))
        {
            trace($"找不到短代码清单：{options.File}");
            return 1;
        }

        var codes = new List<string>();

        foreach (string line in File.ReadAllLines(options.File))
        {
            string trimmed = line.Trim();

            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            codes.Add(trimmed);
        }

        trace($"读取 {options.File}；清单 {codes.Count} 条短代码。");

        if (!TryResolveHalves(
                options,
                config: null,
                autoFromFile: false,
                trace,
                out HalfWhitelist? halves))
        {
            return 3;
        }

        bool mismatchNoted = false;

        Solver4Options solverOptions = BuildSolverOptions(options, halves);


        var failures = new List<FailureRecord>();
        var stageCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);

        int solved = 0;
        int replayBad = 0;

        for (int index = 0; index < codes.Count; index++)
        {
            string code = codes[index];

            int layers = Math.Max(1, code.Split(':').Length);

            var config = new ShapeConfig(layers, 4);

            ulong value = ShapeBridge.FromShortCode(code, config);

            ShapeDocument document = ShapeBridge.ToDocument(value, config);

            /*
             * 短代码清单可以混着不同层高（例如 120 条里有 4 层也有 3 层）。
             * 白名单只对规格完全一致的条生效，其余条走原来的规则 A + 整半稳定判据。
             */
            Solver4Options codeOptions = solverOptions;

            if (halves is not null && halves.Config.Layer != layers)
            {
                if (!mismatchNoted)
                {
                    mismatchNoted = true;
                    trace(
                        $"  注意：白名单规格 {halves.Config.Layer}x{halves.Config.Part} " +
                        $"与部分短代码层高不一致，这些条改走规则 A + 整半稳定。");
                }

                codeOptions = BuildSolverOptions(options, halves: null);
            }

            Solver4Verdict verdict = Solver4.Solve(document, codeOptions);

            bool ok = verdict.IsSolved && verdict.Recipe is not null;

            var errors = new List<string>();

            if (ok)
            {
                ok = Replay.Verify(verdict.Recipe!, document, out IReadOnlyList<string> replayErrors);

                errors.AddRange(replayErrors);

                if (!ok)
                {
                    replayBad++;
                }
            }

            if (ok)
            {
                solved++;
                trace($"  [{index + 1,3}/{codes.Count}] Solved  {code}");
                continue;
            }

            string stage = StageText(verdict);

            stageCounts.TryGetValue(stage, out int stageCount);
            stageCounts[stage] = stageCount + 1;

            string reason = errors.Count > 0
                ? "回放失败：" + string.Join("；", errors) + "；" + verdict.Reason
                : verdict.Reason;

            failures.Add(new FailureRecord(
                index + 1,
                value.ToString("X16", CultureInfo.InvariantCulture),
                code,
                Solver4Text.DescribeTopDown(document),
                stage,
                reason,
                Solver4Text.DescribeTopDown(document),
                string.Empty));

            trace($"  [{index + 1,3}/{codes.Count}] {verdict.Outcome}/{stage}  {code}");
            trace($"        {reason}");
        }

        trace(string.Empty);
        trace("== 短代码回归 ==");
        trace($"  清单条数            {codes.Count:N0}");
        trace($"  可制作（回放通过）  {solved:N0}");
        trace($"  其余                {codes.Count - solved:N0}（其中回放失败 {replayBad:N0}）");
        trace($"  线程 {Math.Clamp(options.Threads, 1, 32)}（清单模式串行）");

        foreach ((string stage, int count) in stageCounts)
        {
            trace($"  失败阶段 {stage,-16} {count:N0}");
        }

        if (!string.IsNullOrEmpty(options.OutPath))
        {
            WriteFailureFile(failures, options);
        }

        return solved == codes.Count ? 0 : 1;
    }

    #endregion

    #region find（在数据集里查一条记录）

    /// <summary>
    /// 在数据集里按 hex 查一条：<c>--solver4 find --file &lt;bin&gt; --hex 0x...</c>。
    /// 用来确认某条短代码到底是不是「数据即正例」里的样本。
    /// </summary>
    private static int RunFind(RunOptions options, Action<string> trace)
    {
        if (string.IsNullOrEmpty(options.File))
        {
            trace("find 需要 --file <bin>");
            return 1;
        }

        ulong target = ulong.Parse(
            options.Hex.Replace("0x", string.Empty, StringComparison.OrdinalIgnoreCase),
            NumberStyles.HexNumber,
            CultureInfo.InvariantCulture);

        using ShapeSetBatchStream stream = ShapeSetStore.OpenBatches(options.File);

        ShapeConfig config = stream.Config;

        long index = 0;

        foreach (ulong[] batch in stream.Batches)
        {
            foreach (ulong value in batch)
            {
                if (value == target)
                {
                    trace(
                        $"找到：index {index:N0}，hex {value:X16}，" +
                        $"短代码 {ShapeBridge.ToShortCode(value, config)}");
                    return 0;
                }

                index++;
            }
        }

        trace($"未找到：hex {target:X16}（共扫描 {index:N0} 条）");
        return 1;
    }

    #endregion

    #region bin / sample

    /// <summary>单条判定：<c>--hex 0xCAA55 --layers 5</c>。</summary>
    private static int RunSingle(RunOptions options, Action<string> trace)
    {
        int layers = options.Layers > 0 ? options.Layers : 4;

        var config = new ShapeConfig(layers, 4);

        ulong value = ulong.Parse(
            options.Hex.Replace("0x", string.Empty, StringComparison.OrdinalIgnoreCase),
            NumberStyles.HexNumber,
            CultureInfo.InvariantCulture);

        ShapeDocument document = ShapeBridge.ToDocument(value, config);

        if (!TryResolveHalves(
                options,
                config,
                autoFromFile: false,
                trace,
                out HalfWhitelist? halves))
        {
            return 3;
        }

        trace($"hex {value:X}；短代码 {ShapeBridge.ToShortCode(value, config)}");
        trace($"逐格（顶层在前）{Solver4Text.DescribeTopDown(document)}");

        Solver4Verdict verdict = Solver4.Solve(
            document,
            new Solver4Options
            {
                RequireHalfEvidence = options.Strict,
                BuildHalfRecipes = !options.Fast,
                Halves = halves,
                SelfVerify = options.SelfVerify,
                DebugNotes = true
            });

        trace($"结论 {verdict.Outcome}；阶段 {verdict.FailStage}；rank {verdict.Rank}；{verdict.Reason}");

        foreach (string note in verdict.Notes)
        {
            trace("  · " + note);
        }

        if (verdict.Recipe is not null)
        {
            trace("配方步骤（真实物理回放顺序）：");

            foreach (RecipeStep step in Replay.Flatten(verdict.Recipe))
            {
                trace($"  · {step.Title} → {Solver4Text.DescribeTopDown(step.Shape)}");
            }

            bool ok = Replay.Verify(
                verdict.Recipe,
                document,
                out IReadOnlyList<string> errors);

            trace("真实物理回放：" + (ok ? "通过" : "失败 → " + string.Join("；", errors)));
        }

        return verdict.Outcome == Solver4Outcome.Solved ? 0 : 1;
    }


    private static int RunBin(RunOptions options, Action<string> trace)
    {
        if (string.IsNullOrEmpty(options.File))
        {
            trace("bin 需要 --file <unswappable-shapes.bin>");
            return 1;
        }

        int stride = Math.Max(1, options.Stride);

        // --skip：断点续跑。reader 直接定位到 HeaderSize + skip*8，不逐条读。
        long skip = options.Skip;

        using ShapeSetBatchStream stream = ShapeSetStore.OpenBatches(
            options.File,
            skipRecords: skip);

        ShapeConfig config = stream.Config;

        if (!TryResolveHalves(
                options,
                config,
                autoFromFile: true,
                trace,
                out HalfWhitelist? halves))
        {
            return 3;
        }

        long declared = stream.Header.Count;

        // 实际跳过多少条（skip 超过文件长度时截到文件长度）。
        skip = stream.SkippedRecords;

        long remaining = stream.RemainingCount;

        // 跨整个文件均匀取样：送检的是行号 0、stride、2·stride、…，
        // 所以 --limit 统计的是**实际送检条数**（文件只需读到第 (limit−1)·stride 行）。
        // 有 --skip 时先跳到第 skip 行，再按全局行号 % stride == 0 过滤。
        long available = (remaining + stride - 1) / stride;

        long total = options.Limit > 0
            ? Math.Min(options.Limit, available)
            : available;

        trace($"读取 {options.File}");
        trace($"配置 {config.Layer}x{config.Part}；文件头条数 {declared:N0}");

        if (skip > 0)
        {
            trace(remaining > 0
                ? $"跳过前 {skip:N0} 条，从第 {skip + 1:N0} 条开始" +
                  $"（0 起第 {skip:N0} 条；文件共 {declared:N0} 条，剩余 {remaining:N0} 条）"
                : $"跳过前 {skip:N0} 条（文件共 {declared:N0} 条，已经到文件末尾，本次没有可处理的记录）");
        }

        if (stride > 1)
        {
            trace(
                $"步长 {stride}（跨整个文件均匀取样：只送检行号 % {stride} == 0 的记录，" +
                $"可送检 {available:N0} 条 ⇒ 本次覆盖前 {total * stride:N0} 行）");
        }

        trace(
            $"本次处理 {total:N0} 条；模式 {options.Mode}；线程 {options.Threads}；" +
            $"进度间隔 {options.ProgressStep:N0}；流式读取（峰值内存与文件大小无关）");

        // 流式：逐批读、逐批按连续块并行，不把整个文件读进内存。
        return ProcessStream(
            StridedBatches(stream.Batches, stride, skip),
            total,
            config,
            options,
            trace,
            skip,
            halves);
    }

    /// <summary>
    /// 跨整个文件均匀取样：按<b>文件行号</b>过滤（<c>行号 % stride == 0</c>），
    /// 每批只把选中的记录交出去。行号是全局的，所以分段读也不会漂移；
    /// <c>--limit</c> 统计的是<b>实际送检条数</b>（不是文件行数）。
    ///
    /// <para><paramref name="startRow"/> 是这一批第一个记录的文件行号
    /// （<c>--skip</c> 断点续跑时等于跳过的条数），保证过滤仍按全局行号做。</para>
    /// </summary>
    internal static IEnumerable<ulong[]> StridedBatches(
        IEnumerable<ulong[]> batches,
        int stride,
        long startRow = 0)
    {
        if (stride <= 1)
        {
            foreach (ulong[] batch in batches)
            {
                yield return batch;
            }

            yield break;
        }

        long row = startRow;

        foreach (ulong[] batch in batches)
        {
            int count = 0;

            for (int index = 0; index < batch.Length; index++)
            {
                if ((row + index) % stride == 0)
                {
                    count++;
                }
            }

            if (count == 0)
            {
                row += batch.Length;
                continue;
            }

            var selected = new ulong[count];
            int cursor = 0;

            for (int index = 0; index < batch.Length; index++)
            {
                if ((row + index) % stride == 0)
                {
                    selected[cursor++] = batch[index];
                }
            }

            row += batch.Length;

            yield return selected;
        }
    }

    private static int RunSample(RunOptions options, Action<string> trace)
    {
        int layers = options.Layers > 0 ? options.Layers : 5;

        var config = new ShapeConfig(layers, 4);

        if (layers * 4 > 32)
        {
            trace($"采样需要 layer*part ≤ 32，当前 {layers}x4");
            return 1;
        }

        long count = options.Count > 0 ? options.Count : 100_000;

        ulong[] values = Sample(
            count,
            config,
            options.Seed,
            out double acceptRate);

        trace(
            $"4q{layers}l 抽样 {count:N0} 条（种子 {options.Seed}）；" +
            $"规则 A 约束生成，列接受率 {acceptRate:P1}");

        if (!TryResolveHalves(
                options,
                config,
                autoFromFile: false,
                trace,
                out HalfWhitelist? halves))
        {
            return 3;
        }

        return Process(
            count,
            index => values[index],
            config,
            options,
            trace,
            halves);
    }

    /// <summary>
    /// 规则 A 约束的随机生成：逐列拒绝采样，直到该列通过四条列内铁律。
    /// </summary>
    internal static ulong[] Sample(
        long count,
        ShapeConfig config,
        int seed,
        out double acceptRate)
    {
        var values = new ulong[count];

        ulong state = (ulong)(uint)seed * 6364136223846793005UL + 1442695040888963407UL;

        long attempts = 0;
        long accepted = 0;

        for (long index = 0; index < count; index++)
        {
            ulong value = 0;

            for (int part = 0; part < config.Part; part++)
            {
                for (int retry = 0; retry < 64; retry++)
                {
                    attempts++;

                    var text = new char[config.Layer];
                    ulong columnBits = 0;

                    for (int layer = 0; layer < config.Layer; layer++)
                    {
                        int roll = (int)(Next(ref state) % 100);

                        char code = roll switch
                        {
                            < 15 => '.',
                            < 30 => 'P',
                            < 55 => 'c',
                            _ => 'T'
                        };

                        text[layer] = code;

                        ulong bits = code switch
                        {
                            '.' => 0,
                            'P' => 1,
                            'c' => 3,
                            _ => 2
                        };

                        columnBits |= bits << (2 * layer);
                    }

                    if (!ShapeSignature.CheckColumn(new string(text)).IsLegal)
                    {
                        continue;
                    }

                    for (int layer = 0; layer < config.Layer; layer++)
                    {
                        value |= ((columnBits >> (2 * layer)) & 3UL) << (2 * (layer * config.Part + part));
                    }

                    accepted++;
                    break;
                }
            }

            values[index] = value;
        }

        acceptRate = attempts == 0 ? 0 : (double)accepted / attempts;

        return values;
    }

    private static ulong Next(ref ulong state)
    {
        state ^= state << 13;
        state ^= state >> 7;
        state ^= state << 17;

        return state;
    }

    #endregion

    #region 处理与统计

    private static int Process(
        long total,
        Func<long, ulong> get,
        ShapeConfig config,
        RunOptions options,
        Action<string> trace,
        HalfWhitelist? halves = null)
    {
        int code = ProcessShapes(total, get, config, options, trace, out _, halves);

        return code;
    }

    /// <summary>
    /// 连续分块：<c>chunk = ceil(total / threads)</c>，
    /// 线程 k 处理 <c>[k·chunk, min((k+1)·chunk, total))</c>。
    ///
    /// <para>
    /// 保证：各块互不重叠、并集恰好覆盖 <c>[0, total)</c>；
    /// <c>total</c> 不能被 <c>threads</c> 整除时余数全部落到最后一块；
    /// <c>total &lt; threads</c> 时返回的块数等于 <c>total</c>（不产生空块）。
    /// </para>
    /// </summary>
    internal static (long Start, long End)[] ComputeChunks(
        long total,
        int threads)
    {
        int count = Math.Clamp(threads, 1, 32);

        if (total <= 0)
        {
            return Array.Empty<(long, long)>();
        }

        long chunk = (total + count - 1) / count;

        var result = new List<(long, long)>();

        for (int worker = 0; worker < count; worker++)
        {
            long start = worker * chunk;

            if (start >= total)
            {
                break;
            }

            long end = Math.Min(start + chunk, total);

            result.Add((start, end));
        }

        return result.ToArray();
    }

    /// <summary>逐条跑 Solver4 + 独立回放（整段一次性读入的入口：抽样 / 枚举）。</summary>
    internal static int ProcessShapes(
        long total,
        Func<long, ulong> get,
        ShapeConfig config,
        RunOptions options,
        Action<string> trace,
        out byte[] verdicts,
        HalfWhitelist? halves = null)
    {
        /*
         * 判定字节按全局下标落盘（枚举要拿它跟暴力 BFS 逐条对照）。
         * 超过 int.MaxValue 的规模不走这条入口。
         */
        byte[] collected = total is > 0 and <= int.MaxValue
            ? new byte[total]
            : Array.Empty<byte>();

        var stats = new RunStats
        {
            Total = total,
            ReportStep = options.ProgressStep,
            NextReport = options.ProgressStep,
            Verdicts = collected.Length > 0 ? collected : null,
            Halves = halves
        };

        RunCore(total, 0, get, config, options, BuildSolverOptions(options, halves), stats, trace);

        stats.Watch.Stop();

        verdicts = collected;

        return Report(stats, options, trace);
    }

    /// <summary>
    /// 流式入口：按批次读（每批 ≤ 65,536 条），每批再按连续块并行。
    /// 峰值内存与文件大小无关（4q5l 的 1.9 GB 文件也只占几十 MB）。
    /// </summary>
    internal static int ProcessStream(
        IEnumerable<ulong[]> batches,
        long total,
        ShapeConfig config,
        RunOptions options,
        Action<string> trace,
        long startIndex = 0,
        HalfWhitelist? halves = null)
    {
        var solverOptions = BuildSolverOptions(options, halves);

        var stats = new RunStats
        {
            Total = total,
            ReportStep = options.ProgressStep,
            NextReport = options.ProgressStep,
            Halves = halves
        };

        // 断点续跑：指纹里的序号用**文件行号**，所以跳过 N 条就从 N 开始计。
        // 注意 offset 是文件行号，total 是「本次要处理多少条」，两者不能直接比。
        long offset = startIndex;
        long endIndex = startIndex + total;

        foreach (ulong[] batch in batches)
        {
            if (stats.Cancellation.IsCancellationRequested || offset >= endIndex)
            {
                break;
            }

            long count = batch.Length;

            if (offset + count > endIndex)
            {
                count = endIndex - offset;
            }

            ulong[] slice = batch;

            RunCore(
                count,
                offset,
                index => slice[index],
                config,
                options,
                solverOptions,
                stats,
                trace);

            offset += count;
        }

        stats.Watch.Stop();

        return Report(stats, options, trace);
    }

    /// <summary>汇总输出 + 失败文档。</summary>
    private static int Report(
        RunStats stats,
        RunOptions options,
        Action<string> trace)
    {
        long failureCount;

        if (options.Mode == "failfast")
        {
            failureCount = stats.FirstFailure is null ? 0 : 1;
        }
        else if (options.ExpectProducible)
        {
            failureCount = stats.Unsolvable + stats.HalfUnproven +
                           stats.Unsupported + stats.ReplayFailed + stats.ReplayBad;
        }
        else
        {
            failureCount = stats.ReplayBad + stats.ReplayFailed +
                           (options.IncludeGaps ? stats.HalfUnproven : 0);
        }

        // 内部异常一律算失败（它已经写成 stage=internal-error 的失败记录）。
        failureCount = Math.Max(failureCount, stats.InternalErrors);

        double seconds = Math.Max(stats.Watch.Elapsed.TotalSeconds, 0.001);

        trace(string.Empty);
        trace("== 判定分布 ==");
        trace($"  可制作（回放通过）    {stats.Solved:N0}");
        trace($"  不可制作（穷尽否定）  {stats.Unsolvable:N0}");
        trace($"  半形未证明            {stats.HalfUnproven:N0}");
        trace($"  可制作但回放失败      {stats.ReplayFailed:N0}");
        trace($"  超出范围              {stats.Unsupported:N0}");
        trace($"  内部异常              {stats.InternalErrors:N0}");
        trace(
            "  合计                  " +
            $"{stats.Solved + stats.Unsolvable + stats.HalfUnproven + stats.ReplayFailed + stats.Unsupported + stats.InternalErrors:N0}" +
            $" / {stats.Total:N0}");
        trace(string.Empty);
        trace("== 尾部顶针次数（rank）==");
        trace($"  rank 0（无需尾针）    {stats.Rank0:N0}");
        trace($"  rank 1                {stats.Rank1:N0}");
        trace($"  rank ≥ 2              {stats.Rank2Plus:N0}");
        trace(string.Empty);
        trace("== 失败阶段分布（非 Solved）==");
        trace($"  ruleA                 {stats.Stages[(int)Solver4Stage.RuleA]:N0}");
        trace($"  support               {stats.Stages[(int)Solver4Stage.Support]:N0}");
        trace($"  start                 {stats.Stages[(int)Solver4Stage.Start]:N0}");
        trace($"  tail                  {stats.Stages[(int)Solver4Stage.Tail]:N0}");
        trace($"  replay                {stats.Stages[(int)Solver4Stage.Replay]:N0}");
        trace($"  template-missing      {stats.Stages[(int)Solver4Stage.TemplateMissing]:N0}");
        trace(string.Empty);
        trace("== 半形证据（按交换起点计）==");
        trace($"  交换起点节点          {stats.Swaps:N0}");
        trace($"  S 四件套（PillarPieces）{stats.AtomPillar:N0}");
        trace($"  模板四（TemplateFour） {stats.AtomTemplate:N0}");
        trace($"  理论断言（TheoryDirect）{stats.AtomTheory:N0}");
        trace(string.Empty);
        trace("== 真实物理回放 ==");
        trace($"  回放check次 {stats.ReplayChecked:N0}；失败 {stats.ReplayBad + stats.ReplayFailed:N0}");
        trace(
            $"  线程 {Math.Clamp(options.Threads, 1, 32)}；" +
            $"用时 {stats.Watch.Elapsed.TotalSeconds:F1}s；" +
            $"吞吐 {stats.Processed / seconds:N0} 条/秒" +
            (options.Stride > 1
                ? $"；步长 {options.Stride}（跨整个文件均匀取样，送检 {stats.Total:N0} 条）"
                : string.Empty));
        trace($"  判断方式：内层自检 {(options.SelfVerify ? "开（内部再回放一次）" : "关（每条 Solved 配方由外层 Replay.Verify 真实回放一次）")}");
        trace(
            "  半形判据：" +
            (stats.Halves is not null
                ? "半边白名单（halves.bin；在表 ⇒ 可造，不在表 ⇒ 不可造，不跑规则 A / 稳定性）"
                : options.Fast
                    ? "定理（每列规则 A + 整半稳定；--fast 只判定，不构造子配方）"
                    : "构造（S 四件套 / 模板四，附真实交换链子配方）"));

        trace(string.Empty);
        trace("== 半边白名单 ==");

        if (stats.Halves is null)
        {
            trace("  未启用（判据：每列规则 A + 整半稳定）");
        }
        else
        {
            trace(
                $"  文件 {stats.Halves.Path}；规格 {stats.Halves.Config.Layer}x{stats.Halves.Config.Part}；" +
                $"{stats.Halves.Count:N0} 条");
            trace($"  {stats.Halves.DescribeLookups()}");
        }

        WriteProfile(stats, options, trace);

        HalfRecipeCacheStats cache = HalfRecipeCache.Snapshot();

        trace(string.Empty);
        trace("== 半形配方缓存 ==");
        trace($"  开关 {(cache.Enabled ? "开" : "关（--no-half-cache）")}；{cache.Describe()}");
        trace(
            "  key = 半边逐格编码（类型 2 位 + 形状码 5 位 + 颜色码 4 位，" +
            $"{HalfRecipeCache.MaxCells} 格以内）+ 层数 + 象限数");
        trace(
            $"  容量：{cache.MaxEntries:N0} 条 / 估算 {cache.MaxBytes / 1048576.0:F0} MB 上限；" +
            $"清理次数 {cache.Evictions:N0}；工作集 {Environment.WorkingSet / 1048576.0:F0} MB");

        trace($"  判定指纹（记录级 累加-异或）{stats.DigestText}");
        trace($"  内容指纹（含记录值 累加-异或）{stats.ContentText}");

        if (options.ExpectProducible)
        {
            trace(
                "  口径：数据集即正例 ⇒ 判不可做 / 半形未证明 / 超范围 都算失败" +
                $"（判不可做 {stats.Unsolvable:N0} 条）");
        }

        WriteFailures(stats, options, trace);

        trace($"  失败记录 {failureCount:N0}（上限 {options.MaxFailures:N0}）");

        if (stats.TruncatedFailures > 0)
        {
            trace($"  已截断：还有至少 {stats.TruncatedFailures:N0} 条失败未写入文档");
        }

        bool failFastHit =
            options.Mode == "failfast" && stats.FirstFailure is not null;

        return failFastHit || failureCount > 0
            ? 1
            : 0;
    }

    /// <summary>
    /// <c>--profile</c> 分阶段表：① 读取 + ToDocument、② check_target、③ start、
    /// ④ tail（不含 ③）、⑤ 外层 Replay.Verify、⑥ 其它（Verdict/Notes 构造、统计、
    /// 指纹、GC 等残差）。所有数字都是 tick 累加，与线程数无关。
    /// </summary>
    private static void WriteProfile(
        RunStats stats,
        RunOptions options,
        Action<string> trace)
    {
        if (!options.Profile)
        {
            return;
        }

        long total = stats.ProfileLoopTicks;

        if (total <= 0)
        {
            return;
        }

        long read = stats.ProfileReadTicks;
        long check = stats.ProfileCheckTicks;
        long start = stats.ProfileStartTicks;
        long tail = Math.Max(0, stats.ProfileTailTicks - start);
        long replay = stats.ProfileReplayTicks;
        long other = Math.Max(0, total - read - check - start - tail - replay);

        long records = Math.Max(1, stats.Processed);

        trace(string.Empty);
        trace("== 分阶段耗时（--profile，tick 累加）==");
        trace("  阶段                             耗时(s)     占比    单条(µs)");

        void Row(string name, long ticks)
        {
            double seconds = Solver4Profiler.ToMilliseconds(ticks) / 1000.0;
            double percent = (double)ticks / total;
            double average = Solver4Profiler.ToMilliseconds(ticks) * 1000.0 / records;

            trace($"  {name,-26} {seconds,10:F2}  {percent,7:P2}  {average,9:F2}");
        }

        Row("① 读取 + ToDocument", read);
        Row("② check_target", check);
        Row("③ start（交换起点）", start);
        Row("④ tail（不含 ③）", tail);
        Row("⑤ 外层 Replay.Verify", replay);
        Row("⑥ 其它（统计/指纹/GC）", other);
        Row("合计", total);

        trace(
            $"  单条平均 {Solver4Profiler.ToMilliseconds(total) * 1000.0 / records:F2} µs；" +
            $"记录 {stats.Processed:N0} 条");
        trace(
            $"  交换起点：direct 尝试 {stats.ProfileDirectTries:N0} 次 / 命中 {stats.ProfileDirectHits:N0}；" +
            $"minimal 尝试 {stats.ProfileMinimalTries:N0} 次 / 命中 {stats.ProfileMinimalHits:N0}");
    }
    /// <summary>一次校验任务的累计统计（各线程只写自己的局部量，最后汇总到这里）。</summary>
    internal sealed class RunStats
    {
        public long Total;

        public long Processed;

        public long Solved;

        public long Unsolvable;

        public long HalfUnproven;

        public long ReplayFailed;

        public long Unsupported;

        public long Rank0;

        public long Rank1;

        public long Rank2Plus;

        public long Swaps;

        public long AtomPillar;

        public long AtomTheory;

        public long AtomTemplate;

        public long ReplayChecked;

        public long ReplayBad;

        /// <summary>分块里抛出的内部异常次数（正常应为 0；非 0 会记成 stage=internal-error 的失败）。</summary>
        public long InternalErrors;

        /// <summary>失败阶段直方图（下标 = <see cref="Solver4Stage"/>；只有非 Solved 计入）。</summary>
        public readonly long[] Stages = new long[8];

        public long TruncatedFailures;

        public readonly List<FailureRecord> Failures = new();

        public readonly object FailureLock = new();

        public FailureRecord? FirstFailure;

        public CancellationTokenSource Cancellation { get; } = new();

        /// <summary>
        /// 判定指纹：每条记录一个独立的 64 位混合值，用「累加 + 异或」聚合。
        /// 与线程数、分块边界都无关（每条独立贡献），所以两次跑同一份数据必须完全相同。
        /// <para>注意：它只混合「记录序号 + 判定码」，所以两次抽样即使内容不同，
        /// 只要判定码序列相同（例如全是 Solved），指纹也会相同。
        /// 需要区分「抽样内容」时看 <see cref="ContentText"/>。</para>
        /// </summary>
        public ulong DigestSum;

        public ulong DigestXor;

        public string DigestText => $"{DigestSum:X16}-{DigestXor:X16}";

        /// <summary>
        /// 内容指纹：把<b>记录本身的 64 位值</b>也混进同一个聚合里。
        /// 同一条记录（同序号、同值、同判定）必须给出相同贡献，因此它同样与线程数无关，
        /// 但能区分「判定码序列相同、抽样内容不同」的两次运行（<c>--stride</c> 自测就靠它）。
        /// </summary>
        public ulong ContentSum;

        public ulong ContentXor;

        public string ContentText => $"{ContentSum:X16}-{ContentXor:X16}";

        public Stopwatch Watch { get; } = Stopwatch.StartNew();

        public long NextReport;

        public long ReportStep = 200_000;

        /// <summary>可选的判定字节落盘数组（下标 = 全局条号；只有整段读入的入口会分配）。</summary>
        public byte[]? Verdicts;

        /// <summary>本次运行使用的半边白名单（null = 走规则 A + 整半稳定）。</summary>
        public HalfWhitelist? Halves;

        // --profile 分阶段计时（tick；只有 --profile 时非零）。
        public long ProfileLoopTicks;   // 整个 worker 循环（含读批、指纹、统计）
        public long ProfileReadTicks;   // ① 读取 + ShapeBridge.ToDocument
        public long ProfileCheckTicks;  // ② check_target
        public long ProfileStartTicks;  // ③ start
        public long ProfileTailTicks;   // ④ tail（含 ③）
        public long ProfileReplayTicks; // ⑤ 外层 Replay.Verify
        public long ProfileSolveTicks;  // Solve 总耗时（用于把残差归到 ⑥）

        public long ProfileDirectTries;
        public long ProfileDirectHits;
        public long ProfileMinimalTries;
        public long ProfileMinimalHits;

        public readonly object ProgressLock = new();
    }

    /// <summary>线程局部计数（不共享，线程结束时一次性汇总）。</summary>
    private sealed class LocalCounters
    {
        public long Solved;

        public long Unsolvable;

        public long HalfUnproven;

        public long ReplayFailed;

        public long Unsupported;

        public long Rank0;

        public long Rank1;

        public long Rank2Plus;

        public long ReplayChecked;

        public long ReplayBad;

        // --profile：本线程这一段区间的累计 tick。
        public long LoopTicks;

        public long ReadTicks;

        public long SolveTicks;

        public long ReplayTicks;

        public long CheckTargetTicks;

        public long StartTicks;

        public long TailTicks;

        public long DirectTries;

        public long DirectHits;

        public long MinimalTries;

        public long MinimalHits;

        public readonly EvidenceCounts Evidence = new();

        /// <summary>按 <see cref="Solver4Stage"/> 的失败阶段直方图（只看非 Solved）。</summary>
        public readonly long[] Stages = new long[8];

        public void MergeInto(RunStats stats)
        {
            Interlocked.Add(ref stats.Solved, Solved);
            Interlocked.Add(ref stats.Unsolvable, Unsolvable);
            Interlocked.Add(ref stats.HalfUnproven, HalfUnproven);
            Interlocked.Add(ref stats.ReplayFailed, ReplayFailed);
            Interlocked.Add(ref stats.Unsupported, Unsupported);
            Interlocked.Add(ref stats.Rank0, Rank0);
            Interlocked.Add(ref stats.Rank1, Rank1);
            Interlocked.Add(ref stats.Rank2Plus, Rank2Plus);
            Interlocked.Add(ref stats.ReplayChecked, ReplayChecked);
            Interlocked.Add(ref stats.ReplayBad, ReplayBad);
            Interlocked.Add(ref stats.Swaps, Evidence.Swaps);
            Interlocked.Add(ref stats.AtomPillar, Evidence.Pillar);
            Interlocked.Add(ref stats.AtomTheory, Evidence.Theory);
            Interlocked.Add(ref stats.AtomTemplate, Evidence.Template);

            Interlocked.Add(ref stats.ProfileLoopTicks, LoopTicks);
            Interlocked.Add(ref stats.ProfileReadTicks, ReadTicks);
            Interlocked.Add(ref stats.ProfileSolveTicks, SolveTicks);
            Interlocked.Add(ref stats.ProfileReplayTicks, ReplayTicks);
            Interlocked.Add(ref stats.ProfileCheckTicks, CheckTargetTicks);
            Interlocked.Add(ref stats.ProfileStartTicks, StartTicks);
            Interlocked.Add(ref stats.ProfileTailTicks, TailTicks);
            Interlocked.Add(ref stats.ProfileDirectTries, DirectTries);
            Interlocked.Add(ref stats.ProfileDirectHits, DirectHits);
            Interlocked.Add(ref stats.ProfileMinimalTries, MinimalTries);
            Interlocked.Add(ref stats.ProfileMinimalHits, MinimalHits);

            for (int index = 0; index < Stages.Length; index++)
            {
                Interlocked.Add(ref stats.Stages[index], Stages[index]);
            }
        }
    }

    private static Solver4Options BuildSolverOptions(
        RunOptions options,
        HalfWhitelist? halves = null)
    {
        return new Solver4Options
        {
            RequireHalfEvidence = options.Strict,

            // --fast = 只判定：半形按定理判据（规则 A + 整半稳定）判定，不构造子配方。
            BuildHalfRecipes = !options.Fast,

            // 半边白名单：非 null 时半形判定改为查表（在表 ⇒ 可造，不在 ⇒ 不可造）。
            Halves = halves,

            // 默认不在内部自检：每条 Solved 配方仍由本探针外层 Replay.Verify 真实回放一次。
            SelfVerify = options.SelfVerify
        };
    }

    /// <summary>
    /// 解析半边白名单。
    ///
    /// <para>优先级：<c>--no-halves</c>（显式走旧判据）＞ <c>--halves &lt;path&gt;</c>
    /// （显式指定，文件必须存在）＞ bin 模式自动取 <c>--file</c> 同目录的
    /// <c>halves.bin</c>。</para>
    ///
    /// <para><b>不会静默退回规则 A</b>：显式给了 <c>--halves</c> 却找不到文件一律报错；
    /// bin 模式下自动路径缺失时，四象限（4q4l / 4q5l）同样报错，只有 Solver4
    /// 不覆盖的规格（例如 4q2l，本来就没有半边表）才继续走旧判据。
    /// 报告里始终打印本次到底用没用白名单。</para>
    /// </summary>
    /// <returns>false 表示配置错误，调用方应以非零码退出。</returns>
    private static bool TryResolveHalves(
        RunOptions options,
        ShapeConfig? config,
        bool autoFromFile,
        Action<string> trace,
        out HalfWhitelist? halves)
    {
        halves = null;

        if (options.NoHalves)
        {
            trace("半边白名单：已用 --no-halves 关闭（判据：每列规则 A + 整半稳定）。");
            return true;
        }

        string path = options.HalvesPath;

        if (!string.IsNullOrEmpty(path))
        {
            if (!File.Exists(path))
            {
                trace($"半边白名单不存在：{path}（--halves 显式指定，不会退回规则 A）。");
                return false;
            }
        }
        else if (autoFromFile)
        {
            if (string.IsNullOrEmpty(options.File))
            {
                trace("半边白名单：bin 模式需要 --file 才能自动定位 halves.bin。");
                return false;
            }

            string directory = Path.GetDirectoryName(Path.GetFullPath(options.File)) ?? ".";

            path = Path.Combine(directory, "halves.bin");

            if (!File.Exists(path))
            {
                bool covered = config is { Part: 4 } &&
                               config.Layer is 4 or 5;

                if (covered)
                {
                    trace($"半边白名单不存在：{path}");
                    trace("（4q4l / 4q5l 需要 halves.bin。要显式走旧判据请加 --no-halves。）");
                    return false;
                }

                trace($"半边白名单：{path} 不存在；当前规格 {config} 没有半边表，继续走规则 A + 整半稳定。");
                return true;
            }
        }
        else
        {
            trace("半边白名单：未指定 --halves，本次走规则 A + 整半稳定判据。");
            return true;
        }

        try
        {
            halves = HalfWhitelist.Load(path);
        }
        catch (Exception exception)
        {
            trace($"半边白名单加载失败：{path}；{exception.Message}");
            return false;
        }

        trace(
            $"半边白名单：{path}；规格 {halves.Config.Layer}x{halves.Config.Part}，" +
            $"{halves.Count:N0} 条（在表 ⇒ 可造，不在表 ⇒ 不可造）。");

        if (config is not null &&
            (halves.Config.Layer != config.Layer ||
             halves.Config.Part != config.Part))
        {
            trace(
                $"半边白名单规格 {halves.Config.Layer}x{halves.Config.Part} " +
                $"与数据 {config.Layer}x{config.Part} 不一致，拒绝使用。");

            halves = null;
            return false;
        }

        return true;
    }

    /// <summary>
    /// 跑一段连续区间 <c>[baseIndex, baseIndex + total)</c>。
    ///
    /// <para>
    /// 分块：<c>chunk = ceil(total / threads)</c>，线程 k 处理
    /// <c>[k·chunk, min((k+1)·chunk, total))</c>（见 <see cref="ComputeChunks"/>）。
    /// 每线程只写自己的局部计数与本次调用内的一段判定字节；
    /// FailFast 用 <see cref="Interlocked.CompareExchange"/> 抢首个失败后取消所有线程。
    /// </para>
    /// </summary>
    internal static void RunCore(
        long total,
        long baseIndex,
        Func<long, ulong> get,
        ShapeConfig config,
        RunOptions options,
        Solver4Options solverOptions,
        RunStats stats,
        Action<string>? progress = null)
    {
        int threads = Math.Clamp(options.Threads, 1, 32);

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = threads
        };

        (long Start, long End)[] chunks = ComputeChunks(total, threads);

        var chunkSums = new ulong[chunks.Length];
        var chunkXors = new ulong[chunks.Length];
        var chunkContentSums = new ulong[chunks.Length];
        var chunkContentXors = new ulong[chunks.Length];

        try
        {
            Parallel.For(
                0,
                chunks.Length,
                parallelOptions,
                worker =>
                {
                    (long chunkStart, long chunkEnd) = chunks[worker];

                    try
                    {
                        ProcessChunk(
                            chunkStart,
                            chunkEnd,
                            baseIndex,
                            get,
                            config,
                            options,
                            solverOptions,
                            stats,
                            progress,
                            chunkSums,
                            chunkXors,
                            chunkContentSums,
                            chunkContentXors,
                            worker);
                    }
                    catch (Exception exception)
                    {
                        /*
                         * 兜底：分块里抛出的异常（理论上不该发生）绝不能静默结束进程。
                         * 记一条 stage=internal-error 的失败并取消所有线程，
                         * Report 一定会打印失败记录、进程以 1 退出，
                         * --out 的失败清单里也能看到异常本身。
                         */
                        Interlocked.Increment(ref stats.InternalErrors);

                        RecordFailure(
                            stats,
                            options,
                            new FailureRecord(
                                baseIndex + chunkStart,
                                string.Empty,
                                string.Empty,
                                string.Empty,
                                "internal-error",
                                "校验内部异常：" + exception.GetType().Name +
                                "：" + exception.Message,
                                string.Empty,
                                string.Empty));

                        stats.Cancellation.Cancel();
                    }
                });
        }
        catch (OperationCanceledException)
        {
            // FailFast：正常路径。
        }

        for (int chunk = 0; chunk < chunks.Length; chunk++)
        {
            stats.DigestSum += chunkSums[chunk];
            stats.DigestXor ^= chunkXors[chunk];
            stats.ContentSum += chunkContentSums[chunk];
            stats.ContentXor ^= chunkContentXors[chunk];
        }
    }

    /// <summary>
    /// 跑一个连续分块 <c>[chunkStart, chunkEnd)</c>（文件行号 = <c>baseIndex + localIndex</c>）。
    ///
    /// <para>每线程只写自己的局部计数与本 chunk 的指纹分量；进度行走
    /// <paramref name="progress"/>（控制台 + 逐行落盘的 --log）。</para>
    /// </summary>
    private static void ProcessChunk(
        long chunkStart,
        long chunkEnd,
        long baseIndex,
        Func<long, ulong> get,
        ShapeConfig config,
        RunOptions options,
        Solver4Options solverOptions,
        RunStats stats,
        Action<string>? progress,
        ulong[] chunkSums,
        ulong[] chunkXors,
        ulong[] chunkContentSums,
        ulong[] chunkContentXors,
        int worker)
    {
        var local = new LocalCounters();

        /*
         * --profile：Solver4 内部计时是线程静态的，同一个线程可能先后跑多个
         * chunk，所以这里记「本 chunk 开始时的值」，结束时取差值。
         */
        Solver4Profiler? profiler =
            options.Profile ? Solver4Profiler.Current : null;

        long checkBase = profiler?.CheckTargetTicks ?? 0;
        long startBase = profiler?.StartTicks ?? 0;
        long tailBase = profiler?.TailTicks ?? 0;
        long directTryBase = profiler?.DirectTries ?? 0;
        long directHitBase = profiler?.DirectHits ?? 0;
        long minimalTryBase = profiler?.MinimalTries ?? 0;
        long minimalHitBase = profiler?.MinimalHits ?? 0;

        bool profile = options.Profile;

        ulong chunkSum = 0;
        ulong chunkXor = 0;
        ulong chunkContentSum = 0;
        ulong chunkContentXor = 0;

        for (long localIndex = chunkStart;
             localIndex < chunkEnd;
             localIndex++)
        {
            if (stats.Cancellation.IsCancellationRequested)
            {
                break;
            }

            // ⑥ 的基数：整轮（读批取记录 + 判定 + 回放 + 指纹 + 统计）。
            long loopFrom = profile ? Stopwatch.GetTimestamp() : 0;

            long index = baseIndex + localIndex;

            ulong value = get(localIndex);

            byte code = Handle(
                index,
                value,
                config,
                solverOptions,
                options,
                stats,
                local);

            byte[]? verdicts = stats.Verdicts;

            if (verdicts is not null)
            {
                verdicts[index] = code;
            }

            ulong fingerprint = Mix(index, code);

            chunkSum += fingerprint;
            chunkXor ^= fingerprint;

            ulong content = MixContent(index, code, value);

            chunkContentSum += content;
            chunkContentXor ^= content;

            long processed = Interlocked.Increment(ref stats.Processed);

            /*
             * 进度行：只让「刚好跨过阈值」的那一次打印，且不拿任何锁做 I/O。
             * 以前是在 stats.ProgressLock 里 Console.WriteLine：stdout 一卡，
             * 四个 worker 全堵在锁上（详见 TryRun 里 ConsoleSink 的注释）。
             */
            long nextReport = Interlocked.Read(ref stats.NextReport);

            if (processed >= nextReport &&
                Interlocked.CompareExchange(
                    ref stats.NextReport,
                    nextReport + stats.ReportStep,
                    nextReport) == nextReport)
            {
                double elapsed = Math.Max(
                    stats.Watch.Elapsed.TotalSeconds,
                    0.001);

                string message =
                    $"  … 已处理 {processed:N0} / {stats.Total:N0}" +
                    $"（{elapsed:F1}s，" +
                    $"{processed / elapsed:N0} 条/秒，" +
                    $"工作集 {Environment.WorkingSet / 1048576.0:F0} MB）";

                if (progress is not null)
                {
                    progress(message);
                }
                else
                {
                    Console.WriteLine(message);
                }
            }

            if (profile)
            {
                local.LoopTicks += Stopwatch.GetTimestamp() - loopFrom;
            }
        }

        if (profiler is not null)
        {
            local.CheckTargetTicks = profiler.CheckTargetTicks - checkBase;
            local.StartTicks = profiler.StartTicks - startBase;
            local.TailTicks = profiler.TailTicks - tailBase;
            local.DirectTries = profiler.DirectTries - directTryBase;
            local.DirectHits = profiler.DirectHits - directHitBase;
            local.MinimalTries = profiler.MinimalTries - minimalTryBase;
            local.MinimalHits = profiler.MinimalHits - minimalHitBase;
        }

        local.MergeInto(stats);

        chunkSums[worker] = chunkSum;
        chunkXors[worker] = chunkXor;
        chunkContentSums[worker] = chunkContentSum;
        chunkContentXors[worker] = chunkContentXor;
    }

    /// <summary>
    /// 记录级内容指纹：混合 (index, 判定码, 记录值)。与分块/线程无关
    /// （每条独立贡献），但抽样内容一变就会变 —— 用来验证 <c>--stride</c> 真的换了样本。
    /// </summary>
    private static ulong MixContent(long index, byte code, ulong value)
    {
        ulong z = value ^
                  ((ulong)index * 0x9E3779B97F4A7C15UL) ^
                  ((code + 0x9E37UL) * 0xBF58476D1CE4E5B9UL);

        z ^= z >> 30;
        z *= 0xBF58476D1CE4E5B9UL;
        z ^= z >> 27;
        z *= 0x94D049BB133111EBUL;
        z ^= z >> 31;

        return z;
    }

    /// <summary>记录级 64 位指纹：只依赖 (index, 判定码)，与分块/线程无关。</summary>
    private static ulong Mix(long index, byte code)
    {
        ulong z = (ulong)index * 0x9E3779B97F4A7C15UL +
                  (code + 0x9E37UL) * 0xBF58476D1CE4E5B9UL;

        z ^= z >> 30;
        z *= 0xBF58476D1CE4E5B9UL;
        z ^= z >> 27;
        z *= 0x94D049BB133111EBUL;
        z ^= z >> 31;

        return z;
    }

    /// <summary>处理一条：判定 + 独立回放 + 计数 + 失败记录，返回判定字节。</summary>
    private static byte Handle(
        long index,
        ulong value,
        ShapeConfig config,
        Solver4Options solverOptions,
        RunOptions options,
        RunStats stats,
        LocalCounters local)
    {
        /*
         * --profile 分阶段计时：只加 Stopwatch 读点，不改任何判定。
         * ① 读取 + ToDocument、②③④ 由 Solver4Profiler 在 Solve 内部记、
         * ⑤ 外层 Replay.Verify；⑥ 由 RunCore 用「整轮耗时 − 以上各项」得出。
         */
        bool profile = options.Profile;

        long profileFrom = profile ? Stopwatch.GetTimestamp() : 0;

        ShapeDocument document = ShapeBridge.ToDocument(value, config);

        long readTo = profile ? Stopwatch.GetTimestamp() : 0;

        long startedAt = Stopwatch.GetTimestamp();

        Solver4Verdict verdict = Solver4.Solve(document, solverOptions);

        long solveTo = profile ? Stopwatch.GetTimestamp() : 0;

        double elapsedMs =
            (Stopwatch.GetTimestamp() - startedAt) * 1000.0 /
            Stopwatch.Frequency;

        /*
         * 诊断文本只在真正要写失败记录时才构造：0 失败的全量校验里
         * 每条的 5×4 逐格字符串 + 短代码 + hex 纯属浪费（--profile 里约占 2%）。
         */
        string CellsText() => Solver4Text.DescribeTopDown(document);

        string HexText() => value.ToString("X16", CultureInfo.InvariantCulture);

        string ShortCodeText() => ShapeBridge.ToShortCode(value, config);

        /*
         * 「数据集即正例」口径：Unsolved 之外的任何结论都算漏判。
         * 这时候不再区分「可做但回放失败」和「判不可做」，一律记失败。
         */
        if (options.ExpectProducible && verdict.Outcome != Solver4Outcome.Solved)
        {
            RecordFailure(
                stats,
                options,
                new FailureRecord(
                    index,
                    HexText(),
                    ShortCodeText(),
                    CellsText(),
                    StageText(verdict),
                    $"rank {verdict.Rank}；{verdict.Reason}" +
                    $"（求解 {elapsedMs:F2} ms；H = {document.LayerCount}）" +
                    (verdict.Notes.Count > 0
                        ? "；notes: " + string.Join(" / ", verdict.Notes.Take(3))
                        : string.Empty),
                    CellsText(),
                    string.Empty));
        }

        switch (verdict.Outcome)
        {
            case Solver4Outcome.Solved:
                local.Solved++;

                if (verdict.Rank <= 0)
                {
                    local.Rank0++;
                }
                else if (verdict.Rank == 1)
                {
                    local.Rank1++;
                }
                else
                {
                    local.Rank2Plus++;
                }

                CountRecipe(verdict.Recipe!, local.Evidence);

                local.ReplayChecked++;

                long replayFrom = profile ? Stopwatch.GetTimestamp() : 0;

                bool replayOk = Replay.Verify(
                    verdict.Recipe!,
                    document,
                    out IReadOnlyList<string> errors);

                if (profile)
                {
                    local.ReplayTicks += Stopwatch.GetTimestamp() - replayFrom;
                }

                if (!replayOk)
                {
                    local.ReplayBad++;

                    RecordFailure(
                        stats,
                        options,
                        new FailureRecord(
                            index,
                            HexText(),
                            ShortCodeText(),
                            CellsText(),
                            "replay",
                            $"{string.Join("；", errors)}（求解 {elapsedMs:F2} ms）",
                            CellsText(),
                            string.Empty));
                }

                break;

            case Solver4Outcome.HalfUnproven:
                local.HalfUnproven++;

                if (options.IncludeGaps && !options.ExpectProducible)
                {
                    RecordFailure(
                        stats,
                        options,
                        new FailureRecord(
                            index,
                            HexText(),
                            ShortCodeText(),
                            CellsText(),
                            "template-missing",
                            verdict.Reason,
                            CellsText(),
                            string.Empty));
                }

                break;

            case Solver4Outcome.ReplayFailed:
                local.ReplayFailed++;

                if (!options.ExpectProducible)
                {
                    RecordFailure(
                        stats,
                        options,
                        new FailureRecord(
                            index,
                            HexText(),
                            ShortCodeText(),
                            CellsText(),
                            "replay",
                            verdict.Reason,
                            CellsText(),
                            string.Empty));
                }

                break;

            case Solver4Outcome.Unsupported:
                local.Unsupported++;
                break;

            default:
                local.Unsolvable++;
                break;
        }

        if (verdict.Outcome != Solver4Outcome.Solved)
        {
            local.Stages[(int)verdict.FailStage]++;
        }

        if (profile)
        {
            local.ReadTicks += readTo - profileFrom;
            local.SolveTicks += solveTo - startedAt;
        }

        return Pack(verdict.Outcome, verdict.FailStage);
    }

    /// <summary>把 Solver4 的失败阶段映射成失败文档里的 <c>stage</c> 文本。</summary>
    private static string StageText(Solver4Verdict verdict)
    {
        return verdict.Outcome switch
        {
            Solver4Outcome.HalfUnproven => "template-missing",
            Solver4Outcome.Unsupported => "unsupported",
            Solver4Outcome.ReplayFailed => "replay",
            Solver4Outcome.Solved => "replay",
            _ => verdict.FailStage switch
            {
                Solver4Stage.RuleA => "ruleA",
                Solver4Stage.Support => "support",
                Solver4Stage.Start => "start",
                Solver4Stage.Tail => "tail",
                Solver4Stage.Replay => "replay",
                Solver4Stage.TemplateMissing => "template-missing",
                _ => "unknown"
            }
        };
    }

    /// <summary>
    /// 记录一次失败：FailFast 抢到首个失败就取消所有线程；
    /// Full 模式加锁收集，受 <see cref="RunOptions.MaxFailures"/> 限制。
    /// </summary>
    private static void RecordFailure(
        RunStats stats,
        RunOptions options,
        FailureRecord record)
    {
        if (options.Mode == "failfast")
        {
            if (Interlocked.CompareExchange(
                    ref stats.FirstFailure,
                    record,
                    null) is null)
            {
                stats.Cancellation.Cancel();
            }

            return;
        }

        lock (stats.FailureLock)
        {
            if (stats.Failures.Count >= options.MaxFailures)
            {
                stats.TruncatedFailures++;
                return;
            }

            stats.Failures.Add(record);
        }
    }

    /// <summary>统计配方里交换起点与半形证据等级的计数器。</summary>
    internal sealed class EvidenceCounts
    {
        public long Swaps;

        public long Pillar;

        public long Theory;

        public long Template;
    }

    private static void CountRecipe(
        Recipe recipe,
        EvidenceCounts counts)
    {
        if (recipe.Kind == RecipeKind.Solver4Swap && recipe.Solver4Swap is not null)
        {
            counts.Swaps++;
            Count(recipe.Solver4Swap.LeftKind);
            Count(recipe.Solver4Swap.RightKind);
        }

        foreach (Recipe input in recipe.Inputs)
        {
            CountRecipe(input, counts);
        }

        if (recipe.BlockRecipe is not null)
        {
            CountRecipe(recipe.BlockRecipe, counts);
        }

        return;

        void Count(Solver4HalfKind kind)
        {
            switch (kind)
            {
                case Solver4HalfKind.PillarPieces:
                    counts.Pillar++;
                    break;

                case Solver4HalfKind.TemplateFour:
                    counts.Template++;
                    break;

                default:
                    counts.Theory++;
                    break;
            }
        }
    }

    private static byte Pack(Solver4Outcome outcome, Solver4Stage stage)
    {
        return (byte)((int)outcome * 8 + (int)stage);
    }

    private static ulong Digest(byte[] values)
    {
        ulong hash = 14695981039346656037UL;

        foreach (byte value in values)
        {
            hash ^= value;
            hash *= 1099511628211UL;
        }

        return hash;
    }

    private static void WriteFailures(
        RunStats stats,
        RunOptions options,
        Action<string> trace)
    {
        List<FailureRecord> failures = stats.Failures;

        FailureRecord? firstFailure = stats.FirstFailure;

        if (options.Mode == "failfast")
        {
            if (firstFailure is null)
            {
                trace("  FailFast：没有失败。");

                // 即使 0 失败也要落盘（只有表头），证明「失败清单 → 文件」链路可用。
                if (!string.IsNullOrEmpty(options.OutPath))
                {
                    WriteFailureFile(failures, options);
                }

                return;
            }

            trace(string.Empty);
            trace("== FailFast：首个失败 ==");
            trace($"  index      {firstFailure.Index:N0}");
            trace($"  hex        {firstFailure.Hex}");
            trace($"  shortCode  {firstFailure.ShortCode}");
            trace($"  cells      {firstFailure.Cells}");
            trace($"  stage      {firstFailure.Stage}");
            trace($"  reason     {firstFailure.Reason}");
            trace($"  expected   {firstFailure.Expected}");
            trace($"  actual     {firstFailure.Actual}");

            failures.Add(firstFailure);
        }

        if (!string.IsNullOrEmpty(options.OutPath))
        {
            WriteFailureFile(failures, options);
        }
    }

    private static void WriteFailureFile(
        List<FailureRecord> failures,
        RunOptions options)
    {
        string? directory = Path.GetDirectoryName(options.OutPath);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (options.Format == "jsonl")
        {
            using var writer = new StreamWriter(
                options.OutPath,
                append: false,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            foreach (FailureRecord record in failures)
            {
                writer.WriteLine(
                    "{\"index\":" + record.Index.ToString(CultureInfo.InvariantCulture) +
                    ",\"hex\":\"" + record.Hex +
                    "\",\"shortCode\":\"" + Escape(record.ShortCode) +
                    "\",\"cells\":\"" + Escape(record.Cells) +
                    "\",\"stage\":\"" + record.Stage +
                    "\",\"reason\":\"" + Escape(record.Reason) +
                    "\",\"expected\":\"" + Escape(record.Expected) +
                    "\",\"actual\":\"" + Escape(record.Actual) + "\"}");
            }

            return;
        }

        // CSV：UTF-8 带 BOM，Excel 可直接打开
        using var csv = new StreamWriter(
            options.OutPath,
            append: false,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        csv.WriteLine("index,hex,shortCode,cells,stage,reason,expected,actual");

        foreach (FailureRecord record in failures)
        {
            csv.WriteLine(string.Join(
                ",",
                record.Index.ToString(CultureInfo.InvariantCulture),
                record.Hex,
                Quote(record.ShortCode),
                Quote(record.Cells),
                record.Stage,
                Quote(record.Reason),
                Quote(record.Expected),
                Quote(record.Actual)));
        }
    }

    private static string Escape(string text)
    {
        return text
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\r", "\\r")
            .Replace("\n", "\\n");
    }

    private static string Quote(string text)
    {
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    #endregion

    /// <summary>一条失败记录（-&gt; CSV / JSONL 一行）。</summary>
    internal sealed record FailureRecord(
        long Index,
        string Hex,
        string ShortCode,
        string Cells,
        string Stage,
        string Reason,
        string Expected,
        string Actual);

    /// <summary>命令行选项。</summary>
    internal sealed class RunOptions
    {
        public string Mode { get; private set; } = "failfast";

        public int Threads { get; private set; } =
            Math.Clamp(Environment.ProcessorCount, 1, 32);

        public int MaxFailures { get; private set; } = 100_000;

        /// <summary>进度打印间隔（条）。大文件默认 20 万，4q5l 全量用 --progress 5000000。</summary>
        public long ProgressStep { get; private set; } = 200_000;

        public bool IncludeGaps { get; private set; }

        /// <summary>
        /// 数据集即正例：把 Unsolvable / HalfUnproven / Unsupported 也算失败。
        /// `unswappable-shapes.bin` 里的图形都是「能做出来」的（只是不能靠简单交换做出来），
        /// 所以按这套口径，算法判不可做就是漏判。
        /// </summary>
        public bool ExpectProducible { get; private set; }

        public bool Strict { get; private set; }

        public bool Fast { get; private set; }

        /// <summary>打开 Solver4 内部自检（默认关闭：外层 Replay.Verify 兜底）。</summary>
        public bool SelfVerify { get; private set; }

        /// <summary>历史参数 --no-self-verify：默认行为就是关闭，保留只为兼容旧命令行。</summary>
        public bool NoSelfVerify { get; private set; }

        /// <summary>关掉半形配方缓存（对照实验用）。</summary>
        public bool NoHalfCache { get; private set; }

        public string OutPath { get; private set; } = string.Empty;

        public string LogPath { get; private set; } = string.Empty;

        public string Format { get; private set; } = "csv";

        public string File { get; private set; } = string.Empty;

        public string Hex { get; private set; } = "0";

        public int Limit { get; private set; }

        public int Layers { get; private set; }

        public long Count { get; private set; }

        public int Seed { get; private set; } = 20261201;

        public bool Bfs { get; private set; }

        public bool BfsAtoms { get; private set; }

        public int Stride { get; private set; } = 1;

        /// <summary>跳过文件前 N 条记录（断点续跑；只对 bin 生效）。</summary>
        public long Skip { get; private set; }

        /// <summary>
        /// 半边白名单文件（数据集 <c>halves.bin</c>）。
        /// 空字符串 = 未显式指定；bin 模式会自动取 <c>--file</c> 同目录的
        /// <c>halves.bin</c>（见 <see cref="ResolveHalves"/>）。
        /// </summary>
        public string HalvesPath { get; private set; } = string.Empty;

        /// <summary>显式关掉半边白名单（走原来的「规则 A + 整半稳定」判据）。</summary>
        public bool NoHalves { get; private set; }

        /// <summary>
        /// 分阶段计时（<c>--profile</c>）：① 读取 + ToDocument、② check_target、
        /// ③ start、④ tail、⑤ 外层 Replay.Verify、⑥ 其它。
        /// 只多打印一张表，不改变判定与指纹。
        /// </summary>
        public bool Profile { get; private set; }

        public static RunOptions Parse(string[] args, int start)
        {
            var options = new RunOptions();

            for (int index = start; index < args.Length; index++)
            {
                string current = args[index];

                string Next()
                {
                    if (index + 1 >= args.Length)
                    {
                        throw new ArgumentException($"选项 {current} 缺少取值。");
                    }

                    return args[++index];
                }

                switch (current)
                {
                    case "--file":
                        options.File = Next();
                        break;

                    case "--hex":
                        options.Hex = Next();
                        break;

                    case "--mode":
                        options.Mode = Next().ToLowerInvariant();
                        break;

                    case "--full":
                        options.Mode = "full";
                        break;

                    case "--fail-fast":
                        options.Mode = "failfast";
                        break;

                    case "--threads":
                        options.Threads = int.Parse(Next(), CultureInfo.InvariantCulture);
                        break;

                    case "--max-failures":
                        options.MaxFailures = int.Parse(Next(), CultureInfo.InvariantCulture);
                        break;

                    case "--progress":
                        options.ProgressStep = Math.Max(
                            1,
                            long.Parse(Next(), CultureInfo.InvariantCulture));
                        break;

                    case "--include-gaps":
                        options.IncludeGaps = true;
                        break;

                    case "--expect-producible":
                    case "--all-producible":
                        options.ExpectProducible = true;
                        break;

                    case "--strict":
                        options.Strict = true;
                        break;

                    case "--fast":
                        options.Fast = true;
                        break;

                    case "--self-verify":
                        options.SelfVerify = true;
                        break;

                    case "--no-self-verify":
                        options.SelfVerify = false;
                        options.NoSelfVerify = true;
                        break;

                    case "--no-half-cache":
                        options.NoHalfCache = true;
                        break;

                    case "--out":
                        options.OutPath = Next();
                        break;

                    case "--log":
                        options.LogPath = Next();
                        break;

                    case "--format":
                        options.Format = Next().ToLowerInvariant();
                        break;

                    case "--limit":
                        options.Limit = int.Parse(Next(), CultureInfo.InvariantCulture);
                        break;

                    case "--layers":
                        options.Layers = int.Parse(Next(), CultureInfo.InvariantCulture);
                        break;

                    case "--count":
                        options.Count = long.Parse(Next(), CultureInfo.InvariantCulture);
                        break;

                    case "--seed":
                        options.Seed = int.Parse(Next(), CultureInfo.InvariantCulture);
                        break;

                    case "--bfs":
                        options.Bfs = true;
                        break;

                    case "--bfs-atoms":
                        options.Bfs = true;
                        options.BfsAtoms = true;
                        break;

                    case "--stride":
                        options.Stride = int.Parse(Next(), CultureInfo.InvariantCulture);
                        break;

                    case "--skip":
                        options.Skip = long.Parse(Next(), CultureInfo.InvariantCulture);

                        if (options.Skip < 0)
                        {
                            throw new ArgumentException("--skip 不能为负。");
                        }

                        break;

                    case "--halves":
                        options.HalvesPath = Next();
                        break;

                    case "--no-halves":
                        options.NoHalves = true;
                        break;

                    case "--profile":
                        options.Profile = true;
                        break;

                    default:
                        throw new ArgumentException($"未知选项：{current}");
                }
            }

            return options;
        }
    }
}
