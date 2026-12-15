using System.Collections.Concurrent;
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
/// TMAM-G5 拆 hybrid 的训练数据落盘（<c>--g5 spans</c>）。
///
/// <para>口径（按 2026-12-15 讨论定稿）：</para>
/// <list type="bullet">
///   <item>只采集 hit iteration ∈ {I2, I3, I4} 的图形（I0 simple / I5 特殊集不采）。</item>
///   <item>只落盘「该层真的被评估过」的记录（layerDecision 被调用过的层）。</item>
///   <item>逐列采集（不做 q1/q3 折叠）：q1、q2、q3 各自一组；实测表的 q1/q3 规则并非 role-swap 对称。</item>
///   <item>层范围：q1/q3 L0..L4；q2 L1..L4（q2 的 L0 没有规则）。</item>
///   <item>类型包含空格子（0=empty / 1=shape / 2=pin / 3=crystal）。</item>
///   <item>每行带「该层四个象限的 enable 位」：bit q = 评估该层时该象限上方已拆（引擎语义：AND，且只计被评估层）。</item>
///   <item>每行带「该层决策时引擎实际用的支撑标记 64 位」：在初始 swapOnly 上算，含 L4 后 L3q0 定向重算的覆盖。</item>
/// </list>
///
/// <para>每个 (列, 层, 类型, 标签) 一个 TSV：
/// <c>shape&lt;TAB&gt;label&lt;TAB&gt;type&lt;TAB&gt;enable&lt;TAB&gt;supports</c>；shape 16 位十六进制，
/// label 1 = 要拆 / 0 = 不拆，type = 位的 2bit 编码（0 空 / 1 针 / 2 普通 / 3 晶体），
/// enable 1 位十六进制（bit q = 象限 q 的 enable），supports 16 位十六进制（bit q*16+(layer-1)*4+flag）。</para>
/// </summary>
internal static class G5Spans
{
    private const int Q1Layers = 5;

    /// <summary>q2 只记 L1..L4（q2 的 L0 没有规则）。</summary>
    private const int Q2FirstLayer = 1;

    private const int Q2Layers = 4;

    private const int Q3Layers = 5;

    /// <summary>两侧（原图 + 镜像）×（q1 5 + q2 4 + q3 5）。</summary>
    private const int HitsPerRecord = 2 * (Q1Layers + Q2Layers + Q3Layers);

    /// <summary>一条待落盘记录。</summary>
    private struct SpanHit
    {
        public byte Col;
        public byte Layer;
        public byte Type;
        public byte Label;
        public byte Enable;
        public byte Valid;
        public ulong Shape;
        public ulong Supports;
    }

    public static bool TryRun(string[] args, int start, out int exitCode)
    {
        exitCode = 0;

        string file = string.Empty;
        string conditions = "tables/conditions-columns-pruned.json";
        string layerTable = string.Empty;
        string outDir = "artifacts/g5/spans";
        int threads = 0;
        long limit = 0;
        long skip = 0;
        bool q2Check = true;
        bool allIterations = false;
        bool absorbDeny = false;

        try
        {
            for (int i = start; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--file":
                        file = Next(args, ref i);
                        break;
                    case "--conditions":
                        conditions = Next(args, ref i);
                        break;
                    case "--layer-table":
                        layerTable = Next(args, ref i);
                        break;
                    case "--out":
                        outDir = Next(args, ref i);
                        break;
                    case "--threads":
                        threads = ParseInt(Next(args, ref i));
                        break;
                    case "--limit":
                        limit = ParseInt(Next(args, ref i));
                        break;
                    case "--skip":
                        skip = ParseInt(Next(args, ref i));
                        break;
                    case "--no-q2-check":
                        q2Check = false;
                        break;
                    case "--all-iterations":
                        allIterations = true;
                        break;
                    case "--absorb-deny":
                        absorbDeny = true;
                        break;
                    default:
                        Console.WriteLine("spans 未知参数：" + args[i]);
                        PrintUsage();
                        exitCode = 1;
                        return true;
                }
            }
        }
        catch (FormatException exception)
        {
            Console.WriteLine("参数错误：" + exception.Message);
            PrintUsage();
            exitCode = 1;
            return true;
        }

        if (file.Length == 0)
        {
            Console.WriteLine("spans 需要 --file <bin>。");
            PrintUsage();
            exitCode = 1;
            return true;
        }

        file = Resolve(file);
        conditions = Resolve(conditions);
        outDir = Resolve(outDir);

        if (!File.Exists(file))
        {
            Console.WriteLine("找不到数据文件：" + file);
            exitCode = 1;
            return true;
        }

        if (!File.Exists(conditions))
        {
            Console.WriteLine("找不到条件表：" + conditions);
            exitCode = 1;
            return true;
        }

        string conditionsJson = File.ReadAllText(conditions, Encoding.UTF8);

        if (!G5ColumnTableSet.LooksLikeColumnTable(conditionsJson))
        {
            Console.WriteLine("spans 需要列条件表（阶段 C 的分组按列定义）。");
            exitCode = 1;
            return true;
        }

        G5ColumnTableSet columnTable = G5ColumnTableSet.Parse(conditionsJson, G5ColumnEvalMode.Direct);

        string resolvedLayerTable = layerTable.Length > 0
            ? Resolve(layerTable)
            : (columnTable.Source.Length > 0 ? Resolve(columnTable.Source) : string.Empty);

        if (resolvedLayerTable.Length == 0 || !File.Exists(resolvedLayerTable))
        {
            resolvedLayerTable = Resolve("tables/conditions-r184.json");
            Console.WriteLine("警告：没有可用的层表，改用 tables/conditions-r184.json 提供 denyRules / default。");
        }

        G5ConditionSet set = G5ConditionSet.Load(resolvedLayerTable);

        // 半边白名单：数据目录里的 halves.bin（与 G5Probe 的正式运行一致）。
        string halvesPath = Path.Combine(
            Path.GetDirectoryName(file) ?? string.Empty,
            "halves.bin");
        HalfWhitelist? halves = File.Exists(halvesPath) ? HalfWhitelist.Load(halvesPath) : null;

        if (halves is null)
        {
            Console.WriteLine($"警告：找不到半边白名单 {halvesPath}，I3/I4 的 AC 判据会退化为旧判据。");
        }

        Directory.CreateDirectory(outDir);

        int degree = Math.Clamp(
            threads > 0 ? threads : Environment.ProcessorCount,
            1,
            32);

        using ShapeSetBatchStream stream = ShapeSetStore.OpenBatches(file, skipRecords: skip);

        ShapeConfig config = stream.Config;

        if (config.Part != 4)
        {
            Console.WriteLine($"G5 是 4 象限特化框架，数据是 {config.Layer}x{config.Part}，拒绝处理。");
            exitCode = 1;
            return true;
        }

        long total = limit > 0 ? Math.Min(limit, stream.RemainingCount) : stream.RemainingCount;

        string debugShape = Environment.GetEnvironmentVariable("G5SPANS_DEBUG") ?? string.Empty;
        string debugIteration = Environment.GetEnvironmentVariable("G5SPANS_DEBUG_ITER") ?? string.Empty;

        if (debugShape.Length > 0)
        {
            ulong debugValue = ulong.Parse(debugShape, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            ShapeDocument debugDocument = ShapeBridge.ToDocument(debugValue, config);
            ShapeDocument debugCanonical = G5Normalize.ToCanonical(debugDocument, out int debugRotation);
            int debugMasks = 0;
            int debugSeen = 0;
            G5Verdict debugVerdict = G5Evaluator.Shared.Solve(
                debugCanonical,
                set,
                halves: halves,
                diagnostics: true,
                G5FillMode.Fast,
                layerDecision: decision =>
                {
                    Console.WriteLine($"    decision L{decision.Layer} mask=0b{Convert.ToString(decision.Mask, 2).PadLeft(4, '0')}");
                    debugSeen |= 1 << decision.Layer;
                    debugMasks |= (decision.Mask & 0xF) << (decision.Layer * 4);
                },
                columnTable: columnTable);

            Console.WriteLine($"DEBUG shape={debugValue:x16} rotation={debugRotation} hitIteration={debugVerdict.HitIteration} outcome={debugVerdict.Outcome}");
            Console.WriteLine($"  seen=0b{Convert.ToString(debugSeen, 2).PadLeft(5, '0')} masks=0b{Convert.ToString(debugMasks, 2).PadLeft(20, '0')}");

            for (int layer = 0; layer < 5; layer++)
            {
                Console.WriteLine($"  L{layer}: q0={debugCanonical[layer,0].Type} q1={debugCanonical[layer,1].Type} q2={debugCanonical[layer,2].Type} q3={debugCanonical[layer,3].Type}");
            }

            Console.WriteLine("  trace:");
            foreach (G5IterationResult iteration in debugVerdict.Iterations)
            {
                foreach (G5TraceStep step in iteration.Trace ?? Array.Empty<G5TraceStep>())
                {
                    Console.WriteLine($"    [{iteration.Iteration}] {step.Title} :: {step.Detail}");
                }
            }
        }

        Console.WriteLine($"拆 hybrid 训练数据落盘：{file}");
        Console.WriteLine($"  数据 {config.Layer}x{config.Part}，{total:N0} 条");
        Console.WriteLine($"  列条件表 {conditions}");
        Console.WriteLine($"  层表（denyRules / default） {resolvedLayerTable}");
        Console.WriteLine($"  迭代过滤 {(allIterations ? "关（全部）" : "I2/I3/I4")}；列 q1/q3 L0..L4、q2 L1..L4（不折叠）；类型含 empty");
        Console.WriteLine($"  线程 {degree}；产物目录 {outDir}");

        var writers = new GroupWriters(outDir);
        var mirrorExamples = new ConcurrentQueue<string>();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        long processed = 0;
        long emptySlots = 0;
        long skippedByIteration = 0;
        long q2Mismatch = 0;
        long nextProgress = 10_000_000;

        byte[] mismatchFlags = Array.Empty<byte>();
        var hits = new SpanHit[65_536 * HitsPerRecord];

        try
        {
            foreach (ulong[] batch in stream.Batches)
            {
                int count = batch.Length;

                if (limit > 0 && processed + count > limit)
                {
                    count = (int)(limit - processed);
                }

                if (count <= 0)
                {
                    break;
                }

                if (hits.Length < count * HitsPerRecord)
                {
                    hits = new SpanHit[count * HitsPerRecord];
                }

                if (mismatchFlags.Length < count)
                {
                    mismatchFlags = new byte[count];
                }

                long batchBase = processed;

                Parallel.For(
                    0,
                    count,
                    new ParallelOptions { MaxDegreeOfParallelism = degree },
                    offset =>
                    {
                        ulong value = batch[offset];
                        int slot = offset * HitsPerRecord;

                        // hits 数组跨批复用：先把本槽位 9 个格子清零，避免残留上一批的记录。
                        for (int k = 0; k < HitsPerRecord; k++)
                        {
                            hits[slot + k] = default;
                        }

                        ShapeDocument document = ShapeBridge.ToDocument(value, config);

                        // 判定全程在 canonical（最高晶体旋到 q0）上做；落盘存 canonical 值。
                        ShapeDocument canonical = G5Normalize.ToCanonical(document, out _);
                        ShapeDocument mirrored = G5Normalize.Mirror(canonical);
                        ulong canonicalValue = ShapeBridge.ToValue(canonical, config);
                        ulong mirrorValue = ShapeBridge.ToValue(mirrored, config);

                        int originalMasks = CollectMasks(
                            canonical, set, halves, columnTable, out int originalSeen, out G5Iteration? originalHit);

                        if (debugIteration.Length > 0 &&
                            originalHit is not null &&
                            string.Equals(originalHit.ToString(), debugIteration, StringComparison.OrdinalIgnoreCase) &&
                            Interlocked.Increment(ref _debugCount) <= 3)
                        {
                            lock (Console.Out)
                            {
                                Console.WriteLine(
                                    $"DEBUG-ITER shape={canonicalValue:x16} hit={originalHit} seen=0b{Convert.ToString(originalSeen, 2).PadLeft(5, '0')} masks=0b{Convert.ToString(originalMasks, 2).PadLeft(20, '0')}");

                                for (int layer = 0; layer < 5; layer++)
                                {
                                    Console.WriteLine(
                                        $"  L{layer}: q0={canonical[layer,0].Type} q1={canonical[layer,1].Type} q2={canonical[layer,2].Type} q3={canonical[layer,3].Type}");
                                }
                            }
                        }

                        // 只采集 hit iteration ∈ {I2, I3, I4} 的图形（I0 simple / I5 特殊集不采）。
                        if (!allIterations && !IsTrainIteration(originalHit))
                        {
                            return;
                        }

                        int originalFinalMasks = absorbDeny
                            ? AbsorbDeny(canonical, originalMasks, originalHit)
                            : originalMasks;
                        int originalEnable = ComputeEnableMasks(originalFinalMasks, originalSeen);

                        // 支撑标记（引擎口径：在 swapOnly 上算，L4 之后对 L3q0 有定向重算）
                        SupportState originalSupport = ComputeSupportState(
                            canonical, originalMasks, originalSeen, config);

                        // 镜像侧：同一图形也按镜像跑一遍、单独落盘（数据集含镜像/镜像不在集内都要覆盖）。
                        int mirrorMasks = CollectMasks(
                            mirrored, set, halves, columnTable, out int mirrorSeen, out G5Iteration? mirrorHit);

                        int mirrorFinalMasks = absorbDeny
                            ? AbsorbDeny(mirrored, mirrorMasks, mirrorHit)
                            : mirrorMasks;
                        int mirrorEnable = ComputeEnableMasks(mirrorFinalMasks, mirrorSeen);
                        SupportState mirrorSupport = ComputeSupportState(
                            mirrored, mirrorMasks, mirrorSeen, config);

                        mismatchFlags[offset] = 0;

                        int cursor = slot;

                        // 两侧 × 逐列逐层落盘：q1/q3 都是 L0..L4；q2 是 L1..L4。
                        // 不做 q1/q3 折叠：实际表里 q1 与 q3 的规则并不互为 role-swap
                        //（折叠训练在 500k 切片上造成 902 条行为不一致）。
                        for (int side = 0; side < 2; side++)
                        {
                            if (side == 1 && !allIterations && !IsTrainIteration(mirrorHit))
                            {
                                continue;
                            }

                            ShapeDocument view = side == 0 ? canonical : mirrored;
                            ulong viewValue = side == 0 ? canonicalValue : mirrorValue;
                            int viewMasks = side == 0 ? originalFinalMasks : mirrorFinalMasks;
                            int viewSeen = side == 0 ? originalSeen : mirrorSeen;
                            int viewEnable = side == 0 ? originalEnable : mirrorEnable;
                            SupportState viewSupport = side == 0 ? originalSupport : mirrorSupport;

                            for (int col = 1; col <= 3; col++)
                            {
                                int firstLayer = col == 2 ? Q2FirstLayer : 0;
                                int layerCount = col == 2 ? Q2Layers : Q1Layers;
                                int bit = 1 << col;

                                for (int layer = firstLayer; layer < firstLayer + layerCount; layer++)
                                {
                                    if ((viewSeen & (1 << layer)) == 0)
                                    {
                                        continue;
                                    }

                                    CellType type = view[layer, col].Type;

                                    hits[cursor++] = new SpanHit
                                    {
                                        Col = (byte)col,
                                        Layer = (byte)layer,
                                        Type = TypeCode(type),
                                        Label = (byte)(((viewMasks >> (layer * 4)) & bit) != 0 ? 1 : 0),
                                        Enable = (byte)((viewEnable >> (layer * 4)) & 0xF),
                                        Valid = 1,
                                        Shape = viewValue,
                                        Supports = viewSupport.For(layer),
                                    };
                                }
                            }
                        }
                    });

                // 串行落盘，组内保持数据集顺序。
                for (int offset = 0; offset < count; offset++)
                {
                    int slot = offset * HitsPerRecord;

                    for (int k = 0; k < HitsPerRecord; k++)
                    {
                        SpanHit hit = hits[slot + k];

                        if (hit.Valid == 0)
                        {
                            emptySlots++;
                            continue;
                        }

                        writers.Write(hit);
                    }

                    if (q2Check && mismatchFlags[offset] != 0)
                    {
                        q2Mismatch++;

                        if (mirrorExamples.Count < 200)
                        {
                            mirrorExamples.Enqueue(string.Create(
                                CultureInfo.InvariantCulture,
                                $"{batchBase + offset}\t{batch[offset]:x16}\t{mismatchFlags[offset]}\t{batch[offset]:x16}\t{batch[offset]:x16}"));
                        }
                    }
                }

                processed += count;

                if (processed >= nextProgress)
                {
                    double rate = processed / watch.Elapsed.TotalSeconds;
                    Console.WriteLine(
                        $"  已处理 {processed:N0} 条；{rate:N0} 条/秒；用时 {watch.Elapsed.TotalMinutes:N1} 分钟");
                    nextProgress += 10_000_000;
                }

                if (limit > 0 && processed >= limit)
                {
                    break;
                }
            }
        }
        finally
        {
            writers.Dispose();
        }

        watch.Stop();

        using (var mirrorWriter = new StreamWriter(
            Path.Combine(outDir, "mirror-check.tsv"),
            append: false,
            new UTF8Encoding(false)))
        {
            mirrorWriter.WriteLine("index\tshape\tmismatch_layers\tq2_original\tq2_mirror");

            foreach (string line in mirrorExamples)
            {
                mirrorWriter.WriteLine(line);
            }
        }

        writers.WriteReport(Path.Combine(outDir, "group-sizes.tsv"));

        Console.WriteLine();
        Console.WriteLine("== 阶段 C 结果 ==");
        Console.WriteLine($"  处理 {processed:N0} 条；用时 {watch.Elapsed.TotalMinutes:N1} 分钟；{processed / watch.Elapsed.TotalSeconds:N0} 条/秒");
        Console.WriteLine($"  空槽位（未评估层 / 过滤掉的图形 / 空格子）{emptySlots:N0} 个");
        Console.WriteLine($"  q2 镜像不一致 {q2Mismatch:N0} 条（明细见 mirror-check.tsv，最多前 200 条）");
        Console.WriteLine($"  产物目录 {outDir}");

        writers.PrintSummary();

        exitCode = 0;
        return true;
    }

    private static string Next(string[] args, ref int i)
    {
        if (i + 1 >= args.Length)
        {
            throw new FormatException(args[i] + " 需要一个值。");
        }

        return args[++i];
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            "用法：ShapeEditor.Tests --g5 spans --file <bin> [--conditions <列json>] " +
            "[--layer-table <层json>] [--out <dir>] [--threads N] [--limit N] [--skip N] " +
            "[--no-q2-check] [--all-iterations] [--absorb-deny]");
    }

    private static bool IsTrainIteration(G5Iteration? hit)
    {
        return hit is G5Iteration.I2 or G5Iteration.I3 or G5Iteration.I4;
    }

    /// <summary>
    /// 实验：把 I2 的 deny（r184 里唯一一条 D1：L3q2 已拆 ∧ (L3q1 晶体 ∨ L3q3 晶体) ⇒ 返还
    /// L3q2 及下方同列 q2）直接折进拆掩码，得到「不依赖 deny 的最终拆法」作为训练标签。
    /// 只在拆层循环跑完（hit iteration 是 I3/I4/I5）时 deny 才会执行；I2 命中是循环内 AC 提前返回，
    /// deny 不跑，保持原样。R184 之后若 deny 规则变了，这里要同步。
    /// </summary>
    private static int AbsorbDeny(ShapeDocument view, int masks, G5Iteration? hit)
    {
        if (hit is not (G5Iteration.I3 or G5Iteration.I4 or G5Iteration.I5))
        {
            return masks;
        }

        bool strippedQ2L3 = ((masks >> (3 * 4)) & (1 << 2)) != 0 &&
                            view[3, 2].Type != CellType.Empty;
        bool neighborCrystal = view[3, 1].Type == CellType.Crystal ||
                               view[3, 3].Type == CellType.Crystal;

        if (!strippedQ2L3 || !neighborCrystal)
        {
            return masks;
        }

        for (int layer = 0; layer <= 3; layer++)
        {
            masks &= ~(1 << (layer * 4 + 2));
        }

        return masks;
    }

    [ThreadStatic]
    private static int _packedMasks;

    private static int _debugCount;

    [ThreadStatic]
    private static int _seenLayers;

    private static readonly Action<G5LayerDecision> RecordMask = decision =>
    {
        int layer = decision.Layer;

        if (layer < 0 || layer >= 5)
        {
            return;
        }

        _seenLayers |= 1 << layer;
        _packedMasks |= (decision.Mask & 0xF) << (layer * 4);
    };

    /// <summary>跑一遍求解，返回每层拆掉掩码的打包结果 + 被评估层掩码 + hit iteration。</summary>
    private static int CollectMasks(
        ShapeDocument document,
        G5ConditionSet set,
        HalfWhitelist? halves,
        G5ColumnTableSet columnTable,
        out int seen,
        out G5Iteration? hitIteration)
    {
        _packedMasks = 0;
        _seenLayers = 0;

        G5Verdict verdict = G5Evaluator.Shared.Solve(
            document,
            set,
            halves: halves,
            diagnostics: false,
            G5FillMode.Fast,
            layerDecision: RecordMask,
            columnTable: columnTable);

        seen = _seenLayers;
        hitIteration = verdict.HitIteration;
        return _packedMasks;
    }

    /// <summary>
    /// 该侧每一层「四个象限的 enable」打包（层 L 占第 4L 位起）。
    /// 与引擎一致：初值 true，只对「被评估过的层」逐层 &= 掩码位（AND）。
    /// </summary>
    private static int ComputeEnableMasks(int packed, int seen)
    {
        int result = 0;

        for (int quadrant = 0; quadrant < 4; quadrant++)
        {
            bool above = true;

            for (int layer = 4; layer >= 0; layer--)
            {
                if (above)
                {
                    result |= 1 << (layer * 4 + quadrant);
                }

                if ((seen & (1 << layer)) != 0)
                {
                    above = above && ((packed >> (layer * 4)) & (1 << quadrant)) != 0;
                }
            }
        }

        return result;
    }

    /// <summary>类型编码，与位的 2-bit 编码一致：00 empty / 01 pin / 10 shape / 11 crystal。</summary>
    /// <summary>一侧的支撑标记状态：基态（初始 swapOnly）与 L4 后定向重算后的覆盖态。</summary>
    private readonly struct SupportState
    {
        public SupportState(ulong baseBits, ulong overrideBits, bool triggered)
        {
            Base = baseBits;
            Overridden = overrideBits;
            Triggered = triggered;
        }

        public ulong Base { get; }

        public ulong Overridden { get; }

        public bool Triggered { get; }

        /// <summary>该层决策时引擎实际用的支撑位：L4 之后的层用覆盖态，L4 本身用基态。</summary>
        public ulong For(int layer)
        {
            return Triggered && layer < 4 ? Overridden : Base;
        }
    }

    /// <summary>
    /// 复刻引擎的支撑标记口径：在初始 swapOnly（层初始化清掉顶部无晶体层）上算一次；
    /// 若 L4 被评估过且满足定向重算条件，则 L3q0 的四个标记换成当前 swapOnly 重算的结果。
    /// 位布局：bit(q*16 + (layer-1)*4 + flag)，q 0..3，layer 1..4，flag 0..3（left/right/diagLeft/diagRight）。
    /// </summary>
    private static SupportState ComputeSupportState(
        ShapeDocument canonical,
        int masks,
        int seen,
        ShapeConfig config)
    {
        int layers = canonical.LayerCount;
        int parts = canonical.PartCount;

        int top = -1;

        for (int layer = layers - 1; layer >= 0; layer--)
        {
            if (!canonical.IsLayerEmpty(layer))
            {
                top = layer;
                break;
            }
        }

        var hybridLayer = new bool[layers];
        bool hasHybrid = false;

        for (int layer = top; layer >= 0; layer--)
        {
            if (canonical.IsLayerEmpty(layer) || LayerHasCrystal(canonical, layer))
            {
                break;
            }

            hybridLayer[layer] = true;
            hasHybrid = true;
        }

        ulong value = ShapeBridge.ToValue(canonical, config);
        ulong swapOnlyValue = value;

        if (hasHybrid)
        {
            for (int layer = 0; layer < layers; layer++)
            {
                if (hybridLayer[layer])
                {
                    swapOnlyValue &= ~(0xFFUL << (layer * 8)); // 4 象限 × 2 bit
                }
            }
        }

        ShapeDocument swapOnly = ShapeBridge.ToDocument(swapOnlyValue, config);
        G5SupportFlags[,] supports = G5Precompute.ComputeSupports(swapOnly);
        ulong baseBits = PackSupports(supports, layers);

        ulong overrideBits = baseBits;
        bool triggered = false;
        int topLayer = layers - 1;

        // 引擎只对「L4 被评估过」的情形做定向重算；且它用 current = 当前 swapOnly 重算后取 [3,0]。
        if (topLayer >= 3 && (seen & (1 << topLayer)) != 0)
        {
            ulong currentValue = swapOnlyValue;

            for (int quadrant = 0; quadrant < parts; quadrant++)
            {
                if (((masks >> (topLayer * 4)) & (1 << quadrant)) == 0)
                {
                    continue;
                }

                if (swapOnly[topLayer, quadrant].Type == CellType.Empty)
                {
                    continue;
                }

                currentValue &= ~(3UL << (topLayer * 8 + quadrant * 2));
            }

            ShapeDocument current = ShapeBridge.ToDocument(currentValue, config);

            if (current[3, 0].Type == CellType.Crystal &&
                current[2, 0].Type == CellType.Empty &&
                !supports[3, 0].Left && !supports[3, 0].Right)
            {
                G5SupportFlags[,] fresh = G5Precompute.ComputeSupports(current);
                overrideBits = ReplaceQuadrant(overrideBits, 0, 3, fresh[3, 0]);
                triggered = true;
            }
        }

        return new SupportState(baseBits, overrideBits, triggered);
    }

    private static bool LayerHasCrystal(ShapeDocument document, int layer)
    {
        for (int part = 0; part < document.PartCount; part++)
        {
            if (document[layer, part].Type == CellType.Crystal)
            {
                return true;
            }
        }

        return false;
    }

    private static ulong PackSupports(G5SupportFlags[,] supports, int layers)
    {
        ulong bits = 0;

        for (int quadrant = 0; quadrant < 4; quadrant++)
        {
            int maxLayer = Math.Min(layers - 1, 4);

            for (int layer = 1; layer <= maxLayer; layer++)
            {
                G5SupportFlags flags = supports[layer, quadrant];
                int baseIndex = quadrant * 16 + (layer - 1) * 4;

                for (int flag = 0; flag < 4; flag++)
                {
                    if (flags[flag])
                    {
                        bits |= 1UL << (baseIndex + flag);
                    }
                }
            }
        }

        return bits;
    }

    private static ulong ReplaceQuadrant(ulong bits, int quadrant, int layer, G5SupportFlags flags)
    {
        int baseIndex = quadrant * 16 + (layer - 1) * 4;
        bits &= ~(0xFUL << baseIndex);

        for (int flag = 0; flag < 4; flag++)
        {
            if (flags[flag])
            {
                bits |= 1UL << (baseIndex + flag);
            }
        }

        return bits;
    }

    private static byte TypeCode(CellType type)
    {
        return type switch
        {
            CellType.Empty => 0,
            CellType.Pin => 1,
            CellType.Shape => 2,
            CellType.Crystal => 3,
            _ => 0,
        };
    }

    private static int ParseInt(string text)
    {
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : 0;
    }

    private static string Resolve(string path)
    {
        return Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(RepoRoot, path));
    }

    /// <summary>找仓库根目录（从 bin 目录往上找 ShapeEditor.Core）。</summary>
    private static string RepoRoot
    {
        get
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);

            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(directory.FullName, "ShapeEditor.Core")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            return Directory.GetCurrentDirectory();
        }
    }

    /// <summary>分组缓冲写入器（按需打开）+ 计数。</summary>
    private sealed class GroupWriters : IDisposable
    {
        private readonly string _directory;
        private readonly Dictionary<int, StreamWriter> _writers = new();
        private readonly Dictionary<int, long> _counts = new();

        public GroupWriters(string directory)
        {
            _directory = directory;
        }

        public static int Key(SpanHit hit)
        {
            return (hit.Col << 16) | (hit.Layer << 8) | (hit.Type << 1) | (hit.Label & 1);
        }

        public void Write(SpanHit hit)
        {
            int key = Key(hit);

            if (!_writers.TryGetValue(key, out StreamWriter? writer))
            {
                writer = new StreamWriter(
                    Path.Combine(_directory, FileName(hit)),
                    append: true,
                    new UTF8Encoding(false));
                _writers[key] = writer;
            }

            writer.Write(hit.Shape.ToString("x16", CultureInfo.InvariantCulture));
            writer.Write('\t');
            writer.Write(hit.Label);
            writer.Write('\t');
            writer.Write(hit.Type);
            writer.Write('\t');
            writer.Write(hit.Enable.ToString("x1", CultureInfo.InvariantCulture));
            writer.Write('\t');
            writer.Write(hit.Supports.ToString("x16", CultureInfo.InvariantCulture));
            writer.Write('\n');

            _counts.TryGetValue(key, out long count);
            _counts[key] = count + 1;
        }

        public void WriteReport(string path)
        {
            using var writer = new StreamWriter(path, append: false, new UTF8Encoding(false));
            writer.WriteLine("column\tlayer\ttype\tpositive\tnegative\tconclusion");

            for (int col = 1; col <= 3; col++)
            {
                int firstLayer = col == 2 ? Q2FirstLayer : 0;
                int layerCount = col == 2 ? Q2Layers : Q1Layers;

                for (int layer = firstLayer; layer < firstLayer + layerCount; layer++)
                {
                    for (int type = 0; type <= 3; type++)
                    {
                        long positive = Count(col, layer, type, 1);
                        long negative = Count(col, layer, type, 0);

                        EnsureFile(col, layer, type, 1);
                        EnsureFile(col, layer, type, 0);

                        string conclusion = positive == 0 && negative == 0
                            ? "空"
                            : positive == 0
                                ? "恒假"
                                : negative == 0
                                    ? "恒真"
                                    : "需区分";

                        writer.WriteLine(string.Create(
                            CultureInfo.InvariantCulture,
                            $"q{col}\tL{layer}\t{type}\t{positive}\t{negative}\t{conclusion}"));
                    }
                }
            }
        }

        private void EnsureFile(int col, int layer, int type, int label)
        {
            int key = (col << 16) | (layer << 8) | (type << 1) | (label & 1);

            if (_writers.ContainsKey(key))
            {
                return;
            }

            string name = string.Create(
                CultureInfo.InvariantCulture,
                $"q{col}_L{layer}_t{type}_{(label == 1 ? "pos" : "neg")}.tsv");
            string full = Path.Combine(_directory, name);

            if (!File.Exists(full))
            {
                File.WriteAllText(full, string.Empty, new UTF8Encoding(false));
            }
        }

        public void PrintSummary()
        {
            long positive = 0;
            long negative = 0;

            foreach (KeyValuePair<int, long> pair in _counts)
            {
                if ((pair.Key & 1) == 1)
                {
                    positive += pair.Value;
                }
                else
                {
                    negative += pair.Value;
                }
            }

            Console.WriteLine($"  记录总数 {positive + negative:N0}（正例 {positive:N0} / 反例 {negative:N0}）");
        }

        private long Count(int col, int layer, int type, int label)
        {
            int key = (col << 16) | (layer << 8) | (type << 1) | label;

            return _counts.TryGetValue(key, out long value) ? value : 0;
        }

        private static string FileName(SpanHit hit)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"q{hit.Col}_L{hit.Layer}_t{hit.Type}_{(hit.Label == 1 ? "pos" : "neg")}.tsv");
        }

        public void Dispose()
        {
            foreach (StreamWriter writer in _writers.Values)
            {
                writer.Dispose();
            }

            _writers.Clear();
        }
    }
}
