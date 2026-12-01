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
/// --no-self-verify   关掉 Solver4 内部自检（只影响速度）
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

        var log = new StringBuilder();

        void Verbose(string message)
        {
            Console.WriteLine(message);
            log.AppendLine(message);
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

                case "help":
                default:
                    Verbose("用法见 Solver4Probe 注释：witnesses / bin / sample / enumerate / single");
                    exitCode = command == "help" ? 0 : 1;
                    break;
            }
        }
        catch (Exception exception)
        {
            Console.WriteLine("Solver4 探针失败：");
            Console.WriteLine(exception);
            log.AppendLine(exception.ToString());
            exitCode = 3;
        }

        if (!string.IsNullOrEmpty(options.LogPath))
        {
            File.WriteAllText(
                options.LogPath,
                log.ToString(),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        return true;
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

        return 0;
    }

    private static void Report(
        Action<string> trace,
        ShapeDocument shape,
        string label)
    {
        Solver4Verdict verdict = Solver4.Solve(shape);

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

        trace($"hex {value:X}；短代码 {ShapeBridge.ToShortCode(value, config)}");
        trace($"逐格（顶层在前）{Solver4Text.DescribeTopDown(document)}");

        Solver4Verdict verdict = Solver4.Solve(
            document,
            new Solver4Options
            {
                RequireHalfEvidence = options.Strict,
                BuildHalfRecipes = !options.Fast,
                SelfVerify = !options.NoSelfVerify,
                DebugNotes = true
            });

        trace($"结论 {verdict.Outcome}；阶段 {verdict.FailStage}；rank {verdict.Rank}；{verdict.Reason}");

        foreach (string note in verdict.Notes)
        {
            trace("  · " + note);
        }

        if (verdict.Recipe is not null)
        {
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

        using ShapeSetBatchStream stream = ShapeSetStore.OpenBatches(options.File);

        ShapeConfig config = stream.Config;

        trace($"读取 {options.File}");
        trace($"配置 {config.Layer}x{config.Part}；文件头条数 {stream.Header.Count:N0}");

        var batches = new List<ulong[]>();

        long total = 0;

        foreach (ulong[] batch in stream.Batches)
        {
            if (options.Limit > 0 && total >= options.Limit)
            {
                break;
            }

            batches.Add(batch);
            total += batch.Length;
        }

        if (options.Limit > 0 && total > options.Limit)
        {
            total = options.Limit;
        }

        trace($"本次处理 {total:N0} 条；模式 {options.Mode}；线程 {options.Threads}");

        return Process(
            total,
            index => ValueAt(batches, index),
            config,
            options,
            trace);
    }

    private static ulong ValueAt(List<ulong[]> batches, long index)
    {
        long offset = index;

        foreach (ulong[] batch in batches)
        {
            if (offset < batch.Length)
            {
                return batch[offset];
            }

            offset -= batch.Length;
        }

        throw new ArgumentOutOfRangeException(nameof(index));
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

        return Process(
            count,
            index => values[index],
            config,
            options,
            trace);
    }

    /// <summary>
    /// 规则 A 约束的随机生成：逐列拒绝采样，直到该列通过四条列内铁律。
    /// </summary>
    private static ulong[] Sample(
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
        Action<string> trace)
    {
        int code = ProcessShapes(total, get, config, options, trace, out _);

        return code;
    }

    /// <summary>逐条跑 Solver4 + 独立回放；返回退出码并带出判定字节数组。</summary>
    internal static int ProcessShapes(
        long total,
        Func<long, ulong> get,
        ShapeConfig config,
        RunOptions options,
        Action<string> trace,
        out byte[] verdicts)
    {
        var solverOptions = new Solver4Options
        {
            RequireHalfEvidence = options.Strict,
            BuildHalfRecipes = !options.Fast,
            SelfVerify = !options.NoSelfVerify
        };

        byte[] verdictBytes = new byte[total];

        Stopwatch stopwatch = Stopwatch.StartNew();

        long solved = 0;
        long unsolvable = 0;
        long halfUnproven = 0;
        long replayFailed = 0;
        long unsupported = 0;

        long rank0 = 0;
        long rank1 = 0;
        long rank2Plus = 0;

        long swaps = 0;
        long atomPillar = 0;
        long atomTheory = 0;
        long atomTemplate = 0;

        long replayChecked = 0;
        long replayBad = 0;

        var failures = new List<FailureRecord>();

        var failureLock = new object();

        FailureRecord? firstFailure = null;

        using var cancellation = new CancellationTokenSource();

        var progressLock = new object();
        long processed = 0;
        long nextReport = 200_000;

        int threads = Math.Clamp(
            options.Threads,
            1,
            32);

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = threads
        };

        try
        {
            Parallel.For(
                0,
                threads,
                parallelOptions,
                worker =>
                {
                    long localSolved = 0;
                    long localUnsolvable = 0;
                    long localUnproven = 0;
                    long localReplayFailed = 0;
                    long localUnsupported = 0;
                    long localRank0 = 0;
                    long localRank1 = 0;
                    long localRank2 = 0;
                    var localEvidence = new EvidenceCounts();
                    long localReplayChecked = 0;
                    long localReplayBad = 0;
                    long localFailures = 0;

                    for (long index = worker; index < total; index += threads)
                    {
                        if (cancellation.IsCancellationRequested)
                        {
                            break;
                        }

                        ulong value = get(index);

                        ShapeDocument document =
                            ShapeBridge.ToDocument(value, config);

                        Solver4Verdict verdict = Solver4.Solve(document, solverOptions);

                        verdictBytes[index] = Pack(verdict.Outcome, verdict.FailStage);

                        switch (verdict.Outcome)
                        {
                            case Solver4Outcome.Solved:
                                localSolved++;

                                if (verdict.Rank <= 0)
                                {
                                    localRank0++;
                                }
                                else if (verdict.Rank == 1)
                                {
                                    localRank1++;
                                }
                                else
                                {
                                    localRank2++;
                                }

                                CountRecipe(verdict.Recipe!, localEvidence);

                                localReplayChecked++;

                                if (!Replay.Verify(
                                        verdict.Recipe!,
                                        document,
                                        out IReadOnlyList<string> errors))
                                {
                                    localReplayBad++;
                                    localFailures++;

                                    Record(new FailureRecord(
                                        index,
                                        value.ToString("X16", CultureInfo.InvariantCulture),
                                        ShapeBridge.ToShortCode(value, config),
                                        Solver4Text.DescribeTopDown(document),
                                        "replay",
                                        string.Join("；", errors),
                                        Solver4Text.DescribeTopDown(document),
                                        string.Empty));
                                }

                                break;

                            case Solver4Outcome.HalfUnproven:
                                localUnproven++;

                                if (options.IncludeGaps)
                                {
                                    localFailures++;

                                    Record(new FailureRecord(
                                        index,
                                        value.ToString("X16", CultureInfo.InvariantCulture),
                                        ShapeBridge.ToShortCode(value, config),
                                        Solver4Text.DescribeTopDown(document),
                                        "template-missing",
                                        verdict.Reason,
                                        Solver4Text.DescribeTopDown(document),
                                        string.Empty));
                                }

                                break;

                            case Solver4Outcome.ReplayFailed:
                                localReplayFailed++;
                                localFailures++;

                                Record(new FailureRecord(
                                    index,
                                    value.ToString("X16", CultureInfo.InvariantCulture),
                                    ShapeBridge.ToShortCode(value, config),
                                    Solver4Text.DescribeTopDown(document),
                                    "replay",
                                    verdict.Reason,
                                    Solver4Text.DescribeTopDown(document),
                                    string.Empty));

                                break;

                            case Solver4Outcome.Unsupported:
                                localUnsupported++;
                                break;

                            default:
                                localUnsolvable++;
                                break;
                        }

                        Interlocked.Increment(ref processed);

                        if (processed >= nextReport)
                        {
                            lock (progressLock)
                            {
                                if (processed >= nextReport)
                                {
                                    nextReport += 200_000;

                                    Console.WriteLine(
                                        $"  … 已处理 {processed:N0} / {total:N0}" +
                                        $"（{stopwatch.Elapsed.TotalSeconds:F1}s）");
                                }
                            }
                        }
                    }

                    Interlocked.Add(ref solved, localSolved);
                    Interlocked.Add(ref unsolvable, localUnsolvable);
                    Interlocked.Add(ref halfUnproven, localUnproven);
                    Interlocked.Add(ref replayFailed, localReplayFailed);
                    Interlocked.Add(ref unsupported, localUnsupported);
                    Interlocked.Add(ref rank0, localRank0);
                    Interlocked.Add(ref rank1, localRank1);
                    Interlocked.Add(ref rank2Plus, localRank2);
                    Interlocked.Add(ref swaps, localEvidence.Swaps);
                    Interlocked.Add(ref atomPillar, localEvidence.Pillar);
                    Interlocked.Add(ref atomTheory, localEvidence.Theory);
                    Interlocked.Add(ref atomTemplate, localEvidence.Template);
                    Interlocked.Add(ref replayChecked, localReplayChecked);
                    Interlocked.Add(ref replayBad, localReplayBad);

                    if (localFailures > 0)
                    {
                        // 失败明细已在 Record 里加锁写入；这里只保证计数。
                        _ = localFailures;
                    }

                    return;

                    void Record(FailureRecord record)
                    {
                        if (options.Mode == "failfast")
                        {
                            if (Interlocked.CompareExchange(
                                    ref firstFailure,
                                    record,
                                    null) is null)
                            {
                                cancellation.Cancel();
                            }

                            return;
                        }

                        lock (failureLock)
                        {
                            if (failures.Count >= options.MaxFailures)
                            {
                                return;
                            }

                            failures.Add(record);
                        }
                    }
                });
        }
        catch (OperationCanceledException)
        {
            // FailFast：正常路径。
        }

        stopwatch.Stop();

        // 记录总失败数（failfast 只可能 1 条）
        long failureCount = options.Mode == "failfast"
            ? (firstFailure is null ? 0 : 1)
            : replayBad + replayFailed +
              (options.IncludeGaps ? halfUnproven : 0);

        trace(string.Empty);
        trace("== 判定分布 ==");
        trace($"  可制作（回放通过）    {solved:N0}");
        trace($"  不可制作（穷尽否定）  {unsolvable:N0}");
        trace($"  半形未证明            {halfUnproven:N0}");
        trace($"  可制作但回放失败      {replayFailed:N0}");
        trace($"  超出范围              {unsupported:N0}");
        trace($"  合计                  {solved + unsolvable + halfUnproven + replayFailed + unsupported:N0} / {total:N0}");
        trace(string.Empty);
        trace("== 尾部顶针次数（rank）==");
        trace($"  rank 0（无需尾针）    {rank0:N0}");
        trace($"  rank 1                {rank1:N0}");
        trace($"  rank ≥ 2              {rank2Plus:N0}");
        trace(string.Empty);
        trace("== 半形证据（按交换起点计）==");
        trace($"  交换起点节点          {swaps:N0}");
        trace($"  S 四件套（PillarPieces）{atomPillar:N0}");
        trace($"  模板四（TemplateFour） {atomTemplate:N0}");
        trace($"  理论断言（TheoryDirect）{atomTheory:N0}");
        trace(string.Empty);
        trace("== 真实物理回放 ==");
        trace($"  回放check次 {replayChecked:N0}；失败 {replayBad + replayFailed:N0}");
        trace($"  线程 {threads}；用时 {stopwatch.Elapsed.TotalSeconds:F1}s；" +
              $"吞吐 {total / Math.Max(stopwatch.Elapsed.TotalSeconds, 0.001):N0} 条/秒");
        trace($"  判定摘要（FNV-1a）{Digest(verdictBytes):X16}");

        WriteFailures(failures, firstFailure, options, trace);

        trace($"  失败记录 {failureCount:N0}（上限 {options.MaxFailures:N0}）");

        verdicts = verdictBytes;

        bool failFastHit = options.Mode == "failfast" && firstFailure is not null;

        return failFastHit || (replayBad + replayFailed) > 0 ? 1 : 0;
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
        List<FailureRecord> failures,
        FailureRecord? firstFailure,
        RunOptions options,
        Action<string> trace)
    {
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

        public bool IncludeGaps { get; private set; }

        public bool Strict { get; private set; }

        public bool Fast { get; private set; }

        public bool NoSelfVerify { get; private set; }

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

                    case "--include-gaps":
                        options.IncludeGaps = true;
                        break;

                    case "--strict":
                        options.Strict = true;
                        break;

                    case "--fast":
                        options.Fast = true;
                        break;

                    case "--no-self-verify":
                        options.NoSelfVerify = true;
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

                    default:
                        throw new ArgumentException($"未知选项：{current}");
                }
            }

            return options;
        }
    }
}
