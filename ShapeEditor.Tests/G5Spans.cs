using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using ShapeEditor.Core.Analysis.Tmam.G5;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Tests;

/// <summary>
/// TMAM-G5 阶段 C：全量遍历 + 按 (列, 层, 类型) 分类落盘（<c>--g5 spans</c>）。
///
/// <para>按 <c>docs/tmam-g5-traversal-plan.md</c> 修订版：<b>只存图形本身</b>，
/// 邻列 / 对角 / 支撑标记留到训练时现取。</para>
///
/// <para>镜像压缩：</para>
/// <list type="bullet">
///   <item>q2 只记原图，并顺带校验「原图 q2 决策 == 镜像 q2 决策」，不等写进 mirror-check.tsv。</item>
///   <item>q1 取「拆了 q1 的那一份」（原图优先，否则镜像；都不拆取 ulong 较小的那个），
///         等价于把 q1/q3 合并成一列。</item>
/// </list>
///
/// <para>每个 (列, 层, 类型, 标签) 一个 TSV：<c>shape&lt;TAB&gt;label&lt;TAB&gt;type</c>，
/// shape 16 位十六进制，label 1 = 要拆 / 0 = 不拆，type 1 普通 / 2 针 / 3 晶体。</para>
/// </summary>
internal static class G5Spans
{
    private const int Q1Layers = 5;
    private const int Q2Layers = 4;
    private const int HitsPerRecord = Q1Layers + Q2Layers;

    /// <summary>一条待落盘记录。</summary>
    private struct SpanHit
    {
        public byte Col;
        public byte Layer;
        public byte Type;
        public byte Label;
        public byte Valid;
        public ulong Shape;
    }

    public static bool TryRun(string[] args, int start, out int exitCode)
    {
        exitCode = 0;

        string file = string.Empty;
        string conditions = "tables/conditions-columns-folded.json";
        string layerTable = string.Empty;
        string outDir = "artifacts/g5/spans";
        int threads = 0;
        long limit = 0;
        long skip = 0;
        bool q2Check = true;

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

        Console.WriteLine($"阶段 C 遍历：{file}");
        Console.WriteLine($"  数据 {config.Layer}x{config.Part}，{total:N0} 条");
        Console.WriteLine($"  列条件表 {conditions}");
        Console.WriteLine($"  层表（denyRules / default） {resolvedLayerTable}");
        Console.WriteLine($"  线程 {degree}；产物目录 {outDir}");

        var writers = new GroupWriters(outDir);
        var mirrorExamples = new ConcurrentQueue<string>();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        long processed = 0;
        long emptyCells = 0;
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

                        ShapeDocument document = ShapeBridge.ToDocument(value, config);

                        // 判定全程在 canonical（最高晶体旋到 q0）上做，落盘也必须存 canonical 值，
                        // 否则训练时按位取的特征与 I2 的决策对不上。
                        ShapeDocument canonical = G5Normalize.ToCanonical(document, out _);
                        ShapeDocument mirrored = G5Normalize.Mirror(canonical);
                        ulong canonicalValue = ShapeBridge.ToValue(canonical, config);
                        ulong mirrorValue = ShapeBridge.ToValue(mirrored, config);

                        int originalMasks = CollectMasks(canonical, set, columnTable);
                        int mirrorMasks = CollectMasks(mirrored, set, columnTable);

                        byte mismatch = 0;

                        for (int layer = 0; layer < Q2Layers; layer++)
                        {
                            bool left = Stripped(originalMasks, layer, 0b0100);
                            bool right = Stripped(mirrorMasks, layer, 0b0100);

                            if (left != right)
                            {
                                mismatch |= (byte)(1 << layer);
                            }
                        }

                        mismatchFlags[offset] = mismatch;

                        int cursor = slot;

                        for (int layer = 0; layer < Q1Layers; layer++)
                        {
                            CellType type = canonical[layer, 1].Type;

                            if (type == CellType.Empty)
                            {
                                continue;
                            }

                            bool strippedOriginal = Stripped(originalMasks, layer, 0b0010);
                            bool strippedMirror = Stripped(mirrorMasks, layer, 0b0010);

                            ulong shape;
                            byte label;

                            if (strippedOriginal)
                            {
                                shape = canonicalValue;
                                label = 1;
                            }
                            else if (strippedMirror)
                            {
                                shape = mirrorValue;
                                label = 1;
                            }
                            else
                            {
                                shape = Math.Min(canonicalValue, mirrorValue);
                                label = 0;
                            }

                            hits[cursor++] = new SpanHit
                            {
                                Col = 1,
                                Layer = (byte)layer,
                                Type = TypeCode(type),
                                Label = label,
                                Valid = 1,
                                Shape = shape,
                            };
                        }

                        for (int layer = 0; layer < Q2Layers; layer++)
                        {
                            CellType type = canonical[layer, 2].Type;

                            if (type == CellType.Empty)
                            {
                                continue;
                            }

                            hits[cursor++] = new SpanHit
                            {
                                Col = 2,
                                Layer = (byte)layer,
                                Type = TypeCode(type),
                                Label = (byte)(Stripped(originalMasks, layer, 0b0100) ? 1 : 0),
                                Valid = 1,
                                Shape = canonicalValue,
                            };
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
                            emptyCells++;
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
        Console.WriteLine($"  空格子跳过 {emptyCells:N0} 个");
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
            "[--layer-table <层json>] [--out <dir>] [--threads N] [--limit N] [--skip N] [--no-q2-check]");
    }

    /// <summary>I2 每层实际拆掉的 4 位掩码，按层打包成 int（层 L 占第 4L 位起）。</summary>
    [ThreadStatic]
    private static int _packedMasks;

    /// <summary>静态委托，避免每条图形分配一次闭包。</summary>
    private static readonly Action<G5LayerDecision> RecordMask = decision =>
    {
        int layer = decision.Layer;

        if (layer < 0 || layer >= 5)
        {
            return;
        }

        _packedMasks |= (decision.Mask & 0xF) << (layer * 4);
    };

    /// <summary>跑一遍求解，返回每层拆掉掩码的打包结果。</summary>
    private static int CollectMasks(
        ShapeDocument document,
        G5ConditionSet set,
        G5ColumnTableSet columnTable)
    {
        _packedMasks = 0;

        G5Evaluator.Shared.Solve(
            document,
            set,
            halves: null,
            diagnostics: false,
            G5FillMode.Fast,
            layerDecision: RecordMask,
            columnTable: columnTable);

        return _packedMasks;
    }

    private static bool Stripped(int packed, int layer, int quadrantBit)
    {
        return ((packed >> (layer * 4)) & quadrantBit) != 0;
    }

    private static byte TypeCode(CellType type)
    {
        return type switch
        {
            CellType.Shape => 1,
            CellType.Pin => 2,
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

    /// <summary>54 个组的缓冲写入器（按需打开）+ 三计数。</summary>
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
            writer.Write('\n');

            _counts.TryGetValue(key, out long count);
            _counts[key] = count + 1;
        }

        public void WriteReport(string path)
        {
            using var writer = new StreamWriter(path, append: false, new UTF8Encoding(false));
            writer.WriteLine("column\tlayer\ttype\tpositive\tnegative\tconclusion");

            for (int col = 1; col <= 2; col++)
            {
                int layers = col == 1 ? Q1Layers : Q2Layers;

                for (int layer = 0; layer < layers; layer++)
                {
                    for (int type = 1; type <= 3; type++)
                    {
                        long positive = Count(col, layer, type, 1);
                        long negative = Count(col, layer, type, 0);

                        // 空组也要有文件（文档要求 54 = 9 × 3 × 2），否则下游要处理缺文件。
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
