using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Analysis.Tmam.G5;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Tests;

/// <summary>
/// 推理方 OPT_TAIL-v2 网表（fused_v2 / M8_SingleMux）的逐门移植：
/// - 解析 tables/opt_tail_v2.json（2,051 门）；
/// - 单图形（非位并行）求值，并复刻他们 Batch.classify 的管线；
/// - 输出每个方向/朝向的选支（plain / M8 / I3 / I4 / I5），
///   以及网表自身的校验 can_swap_build.valid（对 final core 候选）。
///
/// 用法：
///   --g5 optv2 --file <bin> --netlist tables/opt_tail_v2.json --out out/optv2
///              [--limit N] [--threads N] [--signature out.sig]
/// 输出 out/summary.json；--signature 时按记录×8 朝向写 1 字节/朝向（位图：1 plain 2 M8 4 I3 8 I4 16 I5）。
/// </summary>
internal static class G5OptV2
{
    private const int Cells = 20;

    private struct Mat
    {
        public bool O;
        public bool P;
        public bool C;
    }

    private static readonly Mat Empty = default;
    private static readonly Mat Pin = new() { O = true, P = true };
    private static readonly Mat Shape = new() { O = true };
    private static readonly Mat Crystal = new() { O = true, C = true };

    private sealed class Netlist
    {
        public int NodeCount = 0;
        public byte[] Op = Array.Empty<byte>();
        public int[] A = Array.Empty<int>();
        public int[] B = Array.Empty<int>();

        public int[] Peel2 = new int[Cells];
        public int[] Peel5 = new int[Cells];
        public int[] Ff = new int[Cells];
        public int FfTrigger;
        public int Rank1 = -1;
        public int[] Hook = new int[Cells];
        public int[] Keep = new int[Cells];
        public int[] Delta = new int[Cells];
        public int[] MoveSrc = Array.Empty<int>();
        public int[] MoveDst = Array.Empty<int>();
        public int[] MoveOut = Array.Empty<int>();
        public int[] HasMove = Array.Empty<int>();
        public int M8, E5, G3, CanSwap, RouteI3, RouteI4;
    }

    private sealed class Worker
    {
        private readonly Netlist _n;
        private readonly bool[] _v;
        private readonly bool[] _inp = new bool[63];
        private readonly bool[] _seen = new bool[63];
        private readonly Mat[] _aligned = new Mat[Cells];
        private readonly Mat[] _g2 = new Mat[Cells];
        private readonly Mat[] _kept = new Mat[Cells];
        private readonly Mat[] _filled = new Mat[Cells];
        private readonly Mat[] _moved = new Mat[Cells];
        private readonly Mat[] _lifted = new Mat[Cells];
        private readonly Mat[] _special = new Mat[Cells];
        private readonly Mat[] _core = new Mat[Cells];
        private readonly bool[] _strip = new bool[5];
        private readonly bool[] _peel5 = new bool[Cells];
        private readonly bool[] _peel2 = new bool[Cells];
        private readonly bool[] _ff = new bool[Cells];
        private readonly bool[] _hook = new bool[Cells];
        private readonly bool[] _move = new bool[32];
        private readonly Mat[] _rawBuf = new Mat[Cells];
        private readonly Mat[] _rotBuf = new Mat[Cells];
        private bool _trigger;
        private bool _rank1;

        public Worker(Netlist n)
        {
            _n = n;
            _v = new bool[n.NodeCount];
        }

        public static int Slot(string name)
        {
            if (name == "cut")
            {
                return 60;
            }

            if (name == "E5_saved")
            {
                return 61;
            }

            if (name == "G3_saved")
            {
                return 62;
            }

            // L{z}q{q}.{occupied|pin|crystal}
            int l = name[1] - '0';
            int q = name[3] - '0';
            int mat = name.EndsWith(".occupied", StringComparison.Ordinal) ? 0
                : name.EndsWith(".pin", StringComparison.Ordinal) ? 1 : 2;
            return (l * 4 + q) * 3 + mat;
        }

        private static Mat Decode(int code) => code switch
        {
            0 => Empty,
            1 => Pin,
            2 => Shape,
            _ => Crystal,
        };

        // 与 Batch.evaluate 一致：按输入名取布尔。
        private void SetInputs(Mat[] g, bool cut, bool e5, bool g3)
        {
            Array.Clear(_seen);
            for (int i = 0; i < Cells; i++)
            {
                Mat c = g[i];
                int b = i * 3;
                _seen[b] = c.O;
                _seen[b + 1] = c.P;
                _seen[b + 2] = c.C;
            }

            _seen[60] = cut;
            _seen[61] = e5;
            _seen[62] = g3;
        }

        private void Eval(Netlist n)
        {
            byte[] op = n.Op;
            int[] a = n.A;
            int[] b = n.B;
            bool[] v = _v;
            for (int i = 0; i < n.NodeCount; i++)
            {
                switch (op[i])
                {
                    case 0:
                        v[i] = _seen[a[i]];
                        break;
                    case 1:
                        v[i] = a[i] != 0;
                        break;
                    case 2:
                        v[i] = !v[a[i]];
                        break;
                    case 3:
                        v[i] = v[a[i]] & v[b[i]];
                        break;
                    default:
                        v[i] = v[a[i]] | v[b[i]];
                        break;
                }
            }
        }

        private void Fill(Mat[] kept)
        {
            for (int i = 0; i < Cells; i++)
            {
                int z = i >> 2;
                int q = i & 3;
                Mat raw = z < 4 ? kept[((z + 1) << 2) + q] : Empty;
                bool has;
                bool bit;
                int fz = z + 1;
                if (fz >= 1 && fz <= 4)
                {
                    has = true;
                    bit = _ff[(fz << 2) + q];
                }
                else if (fz == 5 && q == 2)
                {
                    has = true;
                    bit = _trigger;
                }
                else
                {
                    has = false;
                    bit = false;
                }

                _core[i] = has && bit ? Crystal : raw;
            }
        }

        private void FillInto(Mat[] kept, Mat[] output)
        {
            Fill(kept);
            Array.Copy(_core, output, Cells);
        }

        private void Special(Mat[] kept)
        {
            for (int i = 0; i < Cells; i++)
            {
                int z = i >> 2;
                int q = i & 3;
                Mat first = z < 4 ? kept[((z + 1) << 2) + q] : Empty;
                Mat second = z < 3 ? kept[((z + 2) << 2) + q] : Empty;
                Mat cell = _rank1 ? first : second;
                if (q == 2 && z >= 2)
                {
                    cell = Crystal;
                }

                if ((q == 1 || q == 3) && z >= 3)
                {
                    cell = _hook[i] ? (z == 4 ? Shape : Pin) : cell;
                }

                _special[i] = cell;
            }
        }

        // 与 _orientation 单车道一致：按 z 降序、q 升序找第一个晶体，转 c 位。
        private bool Orient(Mat[] raw)
        {
            bool prior = false;
            int c = 0;
            for (int z = 4; z >= 0; z--)
            {
                for (int q = 0; q < 4; q++)
                {
                    if (raw[(z << 2) + q].C)
                    {
                        if (!prior)
                        {
                            c = q;
                            prior = true;
                        }
                    }
                }
            }

            for (int z = 0; z < 5; z++)
            {
                for (int q = 0; q < 4; q++)
                {
                    _aligned[(z << 2) + q] = c == 0
                        ? raw[(z << 2) + q]
                        : raw[(z << 2) + ((q + c) & 3)];
                }
            }

            return prior;
        }

        private void Decode(ulong value, Mat[] g)
        {
            for (int i = 0; i < Cells; i++)
            {
                g[i] = ((int)((value >> (i * 2)) & 3)) switch
                {
                    0 => Empty,
                    1 => Pin,
                    2 => Shape,
                    _ => Crystal,
                };
            }
        }

        private void Rotate(ulong value, int turn, int direction, Mat[] g)
        {
            for (int z = 0; z < 5; z++)
            {
                for (int q = 0; q < 4; q++)
                {
                    int src = ((turn + direction * q) % 4 + 4) % 4;
                    g[(z << 2) + q] = ((int)((value >> ((z * 4 + src) * 2)) & 3)) switch
                    {
                        0 => Empty,
                        1 => Pin,
                        2 => Shape,
                        _ => Crystal,
                    };
                }
            }
        }

        /// <summary>对一条记录跑 8 个朝向并累计计数（与他们的 scan 循环顺序一致）。</summary>
        public void RunAll(ulong value, Counts c)
        {
            Decode(value, _rawBuf);
            bool any = false;
            for (int i = 0; i < Cells; i++)
            {
                if (_rawBuf[i].C)
                {
                    any = true;
                    break;
                }
            }

            if (!any)
            {
                c.Records++;
                c.Orientations += 8;
                c.Plain += 8;
                c.ClassSum += 8;
                return;
            }

            for (int d = 1; d >= -1; d -= 2)
            {
                for (int turn = 0; turn < 4; turn++)
                {
                    byte rr;
                    if (d == 1 && turn == 0)
                    {
                        rr = Classify(_rawBuf);
                    }
                    else
                    {
                        Rotate(value, turn, d, _rotBuf);
                        rr = Classify(_rotBuf);
                    }

                    c.ClassSum += rr != 0 ? 1 : 0;
                    if (rr == 0)
                    {
                        c.Rejected++;
                        c.Miss++;
                    }

                    if ((rr & 1) != 0) c.Plain++;
                    if ((rr & 2) != 0) c.M8++;
                    if ((rr & 4) != 0) c.I3++;
                    if ((rr & 8) != 0) c.I4++;
                    if ((rr & 16) != 0) c.I5++;
                    c.Orientations++;
                }
            }

            c.Records++;
        }

        /// <summary>写一条记录的 8 朝向位图（顺序：dir=1 turn=0..3，再 dir=-1 turn=0..3）。</summary>
        public void Signature(ulong value, byte[] buf)
        {
            Decode(value, _rawBuf);
            int p = 0;
            for (int d = 1; d >= -1; d -= 2)
            {
                for (int turn = 0; turn < 4; turn++)
                {
                    byte rr;
                    if (d == 1 && turn == 0)
                    {
                        rr = Classify(_rawBuf);
                    }
                    else
                    {
                        Rotate(value, turn, d, _rotBuf);
                        rr = Classify(_rotBuf);
                    }

                    buf[p++] = rr;
                }
            }
        }

        // ---- 供我们的验收流程使用的外部决策 ----

        private void PreparePeel(Mat[] raw)
        {
            Orient(raw);

            for (int z = 0; z < 5; z++)
            {
                bool any = false;
                for (int t = z; t < 5 && !any; t++)
                {
                    for (int q = 0; q < 4; q++)
                    {
                        if (_aligned[(t << 2) + q].C)
                        {
                            any = true;
                            break;
                        }
                    }
                }

                _strip[z] = !any;
            }

            for (int i = 0; i < Cells; i++)
            {
                _g2[i] = _strip[i >> 2] ? Empty : _aligned[i];
            }

            SetInputs(_g2, false, false, false);
            Eval(_n);
            for (int i = 0; i < Cells; i++)
            {
                _peel2[i] = _n.Peel2[i] >= 0 && _v[_n.Peel2[i]];
            }
        }

        /// <summary>每层 4 位掩码：strip 层整层（0xF），否则用网表的 I2.peel。</summary>
        public int[] StripMasks(Mat[] raw)
        {
            PreparePeel(raw);
            int[] masks = new int[5];
            for (int i = 0; i < Cells; i++)
            {
                int z = i >> 2;
                int q = i & 3;
                if (_strip[z] || _peel2[i])
                {
                    masks[z] |= 1 << q;
                }
            }

            return masks;
        }

        /// <summary>网表对 kept（= 原图 − strip ∪ peel）给出的 I4 抬升动作。</summary>
        public List<G5LiftMove> Moves(Mat[] raw)
        {
            PreparePeel(raw);

            for (int i = 0; i < Cells; i++)
            {
                _kept[i] = (_strip[i >> 2] || _peel2[i]) ? Empty : _aligned[i];
            }

            SetInputs(_kept, false, false, false);
            Eval(_n);

            List<G5LiftMove> moves = new();
            for (int k = 0; k < _n.MoveOut.Length; k++)
            {
                if (_v[_n.MoveOut[k]])
                {
                    int src = _n.MoveSrc[k];
                    moves.Add(new G5LiftMove(src & 3, src >> 2, _n.MoveDst[k] >> 2));
                }
            }

            return moves;
        }

        /// <summary>原图上的 M8 切向 0/1 命中与 keep/delta（掩码按输入坐标）。</summary>
        public bool M8Check(Mat[] raw, out int cut, out bool[] keep, out bool[] delta)
        {
            keep = new bool[Cells];
            delta = new bool[Cells];

            for (int c = 0; c < 2; c++)
            {
                SetInputs(raw, c == 1, false, false);
                Eval(_n);

                if (!_v[_n.M8])
                {
                    continue;
                }

                for (int i = 0; i < Cells; i++)
                {
                    keep[i] = _n.Keep[i] >= 0 && _v[_n.Keep[i]];
                    delta[i] = _n.Delta[i] >= 0 && _v[_n.Delta[i]];
                }

                cut = c;
                return true;
            }

            cut = -1;
            return false;
        }

        /// <summary>网表对 kept 给出的 I4 搬运（按 (源层, 象限, 目标层) 降序 = 他们解释器的顺序）。</summary>
        public List<(int Src, int Q, int Dst)> FlaggedMoves(Mat[] raw)
        {
            PreparePeel(raw);

            for (int i = 0; i < Cells; i++)
            {
                _kept[i] = (_strip[i >> 2] || _peel2[i]) ? Empty : _aligned[i];
            }

            SetInputs(_kept, false, false, false);
            Eval(_n);

            var list = new List<(int Src, int Q, int Dst)>();

            for (int k = 0; k < _n.MoveOut.Length; k++)
            {
                if (_v[_n.MoveOut[k]])
                {
                    int src = _n.MoveSrc[k];
                    list.Add((src >> 2, src & 3, _n.MoveDst[k] >> 2));
                }
            }

            list.Sort();
            list.Reverse();
            return list;
        }

        /// <summary>返回 0 = 拒绝，否则位图（1 plain / 2 M8 / 4 I3 / 8 I4 / 16 I5）。</summary>
        public byte Classify(Mat[] raw)
        {
            Netlist n = _n;
            bool crystals = false;
            for (int i = 0; i < Cells; i++)
            {
                if (raw[i].C)
                {
                    crystals = true;
                    break;
                }
            }

            if (!crystals)
            {
                return 1;
            }

            SetInputs(raw, false, false, false);
            Eval(n);
            bool first = _v[n.M8];
            SetInputs(raw, true, false, false);
            Eval(n);
            first |= _v[n.M8];
            if (first)
            {
                return 2;
            }

            Orient(raw);

            SetInputs(_aligned, false, false, false);
            Eval(n);
            bool e5 = _v[n.E5];
            _rank1 = n.Rank1 >= 0 && _v[n.Rank1];
            for (int i = 0; i < Cells; i++)
            {
                _peel5[i] = n.Peel5[i] >= 0 && _v[n.Peel5[i]];
                _hook[i] = n.Hook[i] >= 0 && _v[n.Hook[i]];
            }

            for (int z = 0; z < 5; z++)
            {
                bool any = false;
                for (int t = z; t < 5 && !any; t++)
                {
                    for (int q = 0; q < 4; q++)
                    {
                        if (_aligned[(t << 2) + q].C)
                        {
                            any = true;
                            break;
                        }
                    }
                }

                _strip[z] = !any;
            }

            for (int i = 0; i < Cells; i++)
            {
                _g2[i] = _strip[i >> 2] ? Empty : _aligned[i];
            }

            SetInputs(_g2, false, false, false);
            Eval(n);
            for (int i = 0; i < Cells; i++)
            {
                _peel2[i] = n.Peel2[i] >= 0 && _v[n.Peel2[i]];
            }

            for (int i = 0; i < Cells; i++)
            {
                bool mask = (e5 && _peel5[i]) || (!e5 && (_strip[i >> 2] || _peel2[i]));
                _kept[i] = mask ? Empty : _aligned[i];
            }

            SetInputs(_kept, false, false, false);
            Eval(n);
            bool g3 = _v[n.G3];
            for (int i = 0; i < Cells; i++)
            {
                _ff[i] = n.Ff[i] >= 0 && _v[n.Ff[i]];
            }

            _trigger = n.FfTrigger >= 0 && _v[n.FfTrigger];
            int moveCount = n.MoveOut.Length;
            for (int k = 0; k < moveCount; k++)
            {
                _move[k] = _v[n.MoveOut[k]];
            }

            bool hasMove = false;
            for (int k = 0; k < n.HasMove.Length; k++)
            {
                if (_v[n.HasMove[k]])
                {
                    hasMove = true;
                }
            }

            FillInto(_kept, _filled);

            SetInputs(_filled, false, false, g3);
            Eval(n);
            bool routeI3 = _v[n.RouteI3];
            bool routeI4 = _v[n.RouteI4];

            Array.Copy(_kept, _moved, Cells);
            for (int k = moveCount - 1; k >= 0; k--)
            {
                if (!_move[k])
                {
                    continue;
                }

                int src = n.MoveSrc[k];
                int dst = n.MoveDst[k];
                _moved[dst] = _moved[src];
                _moved[src] = Empty;
            }

            SetInputs(_moved, false, false, false);
            Eval(n);
            for (int i = 0; i < Cells; i++)
            {
                _ff[i] = n.Ff[i] >= 0 && _v[n.Ff[i]];
            }

            _trigger = n.FfTrigger >= 0 && _v[n.FfTrigger];
            FillInto(_moved, _lifted);

            // 特殊链：用 early 的 I5.* 标志（Rank1/Hook 已在 early 时捕获）。
            Special(_kept);

            for (int i = 0; i < Cells; i++)
            {
                _core[i] = e5 ? _special[i] : (routeI4 ? _lifted[i] : _filled[i]);
            }

            SetInputs(_core, false, e5, false);
            Eval(n);
            bool valid = _v[n.CanSwap];

            byte r = 0;
            if (valid && !e5 && routeI3)
            {
                r |= 4;
            }

            if (valid && !e5 && routeI4 && hasMove)
            {
                r |= 8;
            }

            if (valid && e5)
            {
                r |= 16;
            }

            return r;
        }
    }

    private sealed class Counts
    {
        public long Records;
        public long Orientations;
        public long Plain;
        public long M8;
        public long I3;
        public long I4;
        public long I5;
        public long Rejected;
        public long Miss;
        public long ClassSum;
    }

    public static bool TryRun(string[] args, int start, out int exitCode)
    {
        exitCode = 0;
        string file = string.Empty;
        string netlistPath = "tables/opt_tail_v2.json";
        string outDir = "out/optv2";
        string signature = string.Empty;
        long limit = 0;
        int threads = 0;

        for (int i = start; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException(a + " 缺参数");

            switch (a)
            {
                case "--file": file = Next(); break;
                case "--netlist": netlistPath = Next(); break;
                case "--out": outDir = Next(); break;
                case "--signature": signature = Next(); break;
                case "--limit": limit = long.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--threads": threads = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                default: throw new ArgumentException("未知参数 " + a);
            }
        }

        if (file.Length == 0)
        {
            Console.WriteLine("用法：--g5 optv2 --file <bin> [--netlist tables/opt_tail_v2.json] [--out out/optv2] [--limit N] [--threads N] [--signature path]");
            exitCode = 1;
            return true;
        }

        string netlistFile = Path.GetFullPath(netlistPath);
        string binFile = Path.GetFullPath(file);
        outDir = Path.GetFullPath(outDir);
        Directory.CreateDirectory(outDir);

        Netlist n = LoadNetlist(netlistFile);
        var watch = Stopwatch.StartNew();

        if (signature.Length > 0)
        {
            RunSignature(n, binFile, limit, signature);
            Console.WriteLine("signature 已写出：" + signature);
            exitCode = 0;
            return true;
        }

        int workers = threads > 0 ? threads : Environment.ProcessorCount;
        Counts total = new();

        using ShapeSetBatchStream stream = ShapeSetStore.OpenBatches(binFile);
        long processed = 0;
        long target = limit > 0 ? limit : long.MaxValue;

        foreach (ulong[] batch in stream.Batches)
        {
            if (processed >= target)
            {
                break;
            }

            int count = (int)Math.Min(batch.Length, target - processed);
            if (count <= 0)
            {
                break;
            }

            object gate = new();
            Counts acc = new();

            Parallel.For(
                0,
                count,
                new ParallelOptions { MaxDegreeOfParallelism = workers },
                () => (Worker: new Worker(n), C: new Counts()),
                (i, _, state) =>
                {
                    state.Worker.RunAll(batch[i], state.C);
                    return state;
                },
                state =>
                {
                    lock (gate)
                    {
                        acc.Records += state.C.Records;
                        acc.Orientations += state.C.Orientations;
                        acc.Plain += state.C.Plain;
                        acc.M8 += state.C.M8;
                        acc.I3 += state.C.I3;
                        acc.I4 += state.C.I4;
                        acc.I5 += state.C.I5;
                        acc.Rejected += state.C.Rejected;
                        acc.Miss += state.C.Miss;
                        acc.ClassSum += state.C.ClassSum;
                    }
                });

            total.Records += acc.Records;
            total.Orientations += acc.Orientations;
            total.Plain += acc.Plain;
            total.M8 += acc.M8;
            total.I3 += acc.I3;
            total.I4 += acc.I4;
            total.I5 += acc.I5;
            total.Rejected += acc.Rejected;
            total.Miss += acc.Miss;
            total.ClassSum += acc.ClassSum;
            processed += count;

            if (processed % 5_000_000 < 65_536)
            {
                Console.WriteLine(Line(total, watch.Elapsed.TotalSeconds));
            }
        }

        if (total.Records == 0 && limit <= 0)
        {
            Console.WriteLine("没有处理到任何记录。");
            exitCode = 1;
            return true;
        }

        string summary = SummaryJson(total, watch.Elapsed.TotalSeconds);
        File.WriteAllText(Path.Combine(outDir, "summary.json"), summary, new UTF8Encoding(false));
        Console.WriteLine(Line(total, watch.Elapsed.TotalSeconds));
        exitCode = 0;
        return true;
    }

    private static void RunSignature(Netlist n, string binFile, long limit, string path)
    {
        Worker w = new(n);
        using FileStream fs = new(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        using ShapeSetBatchStream stream = ShapeSetStore.OpenBatches(binFile);
        long done = 0;
        long target = limit > 0 ? limit : long.MaxValue;
        byte[] buf = new byte[8];

        foreach (ulong[] batch in stream.Batches)
        {
            for (int i = 0; i < batch.Length && done < target; i++, done++)
            {
                w.Signature(batch[i], buf);
                fs.Write(buf, 0, 8);
            }

            if (done >= target)
            {
                break;
            }
        }
    }

    private static readonly object OursGate = new();
    private static bool _oursInit;
    private static Netlist? _oursNetlist;

    [ThreadStatic]
    private static Worker? _oursWorker;

    /// <summary>
    /// 环境变量驱动：G5_OURS=1 时，把本引擎的 I2 剥离 / I4 抬升换成推理方 v2 网表的决策，
    /// 其余（AC 校验、I3/I4 管线、I5 特殊链）仍走我们自己的验收流程。
    /// 网表路径由 G5_NETLIST 指定（默认 tables/opt_tail_v2.json）。
    /// </summary>
    public static void ConfigureFromEnvironment()
    {
        if (_oursInit)
        {
            return;
        }

        lock (OursGate)
        {
            if (_oursInit)
            {
                return;
            }

            _oursInit = true;

            if (Environment.GetEnvironmentVariable("G5_OURS") != "1")
            {
                return;
            }

            string path = Environment.GetEnvironmentVariable("G5_NETLIST") ?? "tables/opt_tail_v2.json";
            _oursNetlist = LoadNetlist(Path.GetFullPath(path));

            G5Evaluator.ExternalStripMasks = document =>
            {
                Worker w = _oursWorker ??= new Worker(_oursNetlist!);
                return w.StripMasks(ToMats(document));
            };

            G5Evaluator.ExternalLiftPlan = document =>
            {
                Worker w = _oursWorker ??= new Worker(_oursNetlist!);
                List<G5LiftMove> moves = w.Moves(ToMats(document));

                if (moves.Count == 0)
                {
                    return G5LiftPlan.Empty;
                }

                return new G5LiftPlan(new[]
                {
                    new G5LiftRule(
                        1,
                        Array.Empty<G5LiftCondition>(),
                        new G5LiftAction(moves),
                        "optv2-netlist"),
                });
            };

            G5Evaluator.ExternalI4PreState = canonical =>
            {
                Worker w = _oursWorker ??= new Worker(_oursNetlist!);
                Mat[] mats = ToMats(canonical);
                int[] masks = w.StripMasks(mats);
                List<(int Src, int Q, int Dst)> moves = w.FlaggedMoves(mats);

                ShapeDocument doc = canonical.Clone();

                for (int z = 0; z < canonical.LayerCount; z++)
                {
                    for (int q = 0; q < canonical.PartCount; q++)
                    {
                        if ((masks[z] & (1 << q)) != 0)
                        {
                            doc[z, q] = ShapeCell.Empty();
                        }
                    }
                }

                foreach ((int srcLayer, int q, int dstLayer) in moves)
                {
                    doc[dstLayer, q] = doc[srcLayer, q].Clone();
                    doc[srcLayer, q] = ShapeCell.Empty();
                }

                return doc;
            };

            HalfWhitelist? halvesForM8 = null;
            string halvesPath = Environment.GetEnvironmentVariable("G5_HALVES") ?? string.Empty;

            if (halvesPath.Length > 0 && File.Exists(halvesPath))
            {
                halvesForM8 = HalfWhitelist.Load(halvesPath);
            }

            G5Evaluator.ExternalM8Check = (_, canonical, rotation) => VerifyM8(canonical, rotation, halvesForM8);
        }
    }

    // ---- 推理方完整 v2 的 M8 分支：用我们的半形查表 + 叠回 + 逐格比对回放验收 ----

    private static G5Verdict? VerifyM8(ShapeDocument target, int rotation, HalfWhitelist? halves)
    {
        bool crystals = false;

        for (int z = 0; z < target.LayerCount && !crystals; z++)
        {
            for (int q = 0; q < target.PartCount; q++)
            {
                if (target[z, q].Type == CellType.Crystal)
                {
                    crystals = true;
                    break;
                }
            }
        }

        if (!crystals)
        {
            return null;
        }

        Worker w = _oursWorker ??= new Worker(_oursNetlist!);

        if (!w.M8Check(ToMats(target), out int cut, out bool[] keep, out bool[] delta))
        {
            return null;
        }

        if (halves is null)
        {
            return null;
        }

        var retained = new ShapeDocument(target.LayerCount, target.PartCount);

        for (int z = 0; z < target.LayerCount; z++)
        {
            for (int q = 0; q < target.PartCount; q++)
            {
                if (keep[z * 4 + q])
                {
                    retained[z, q] = target[z, q].Clone();
                }
            }
        }

        if (!G5Halves.IsAc(retained, halves))
        {
            return M8Verdict(false, rotation, $"M8（cut={cut}）：保留图半边白名单查表不过。");
        }

        ShapeDocument stacked = retained;

        for (int z = 0; z < target.LayerCount; z++)
        {
            bool any = false;

            for (int q = 0; q < target.PartCount; q++)
            {
                if (delta[z * 4 + q])
                {
                    any = true;
                    break;
                }
            }

            if (!any)
            {
                continue;
            }

            var material = new ShapeDocument(1, target.PartCount);

            for (int q = 0; q < target.PartCount; q++)
            {
                if (delta[z * 4 + q])
                {
                    material[0, q] = target[z, q].Clone();
                }
            }

            int contentHeight = HighestNonEmptyLayer(stacked) + 1;

            if (contentHeight <= 0)
            {
                contentHeight = 1;
            }

            ShapeDocument baseDocument = stacked.Resize(contentHeight, target.PartCount);
            PhysicsResult stack = ShapePhysics.Stack(baseDocument, material, target.LayerCount);

            if (!stack.Success || stack.Document is null)
            {
                return M8Verdict(false, rotation, $"M8（cut={cut}）：L{z} 叠回差分失败（{stack.Error}）。");
            }

            stacked = stack.Document;
        }

        ShapeDocument compared = stacked.Resize(target.LayerCount, target.PartCount);
        string diff = DescribeDiff(compared, target);

        if (diff.Length > 0)
        {
            return M8Verdict(false, rotation, $"M8（cut={cut}）：叠回后与目标不一致（{diff}）。");
        }

        return M8Verdict(true, rotation, $"M8（cut={cut}）回放：保留图半边白名单通过 + 叠回差分层后与目标逐格一致。");
    }

    private static int HighestNonEmptyLayer(ShapeDocument shape)
    {
        for (int z = shape.LayerCount - 1; z >= 0; z--)
        {
            for (int q = 0; q < shape.PartCount; q++)
            {
                if (shape[z, q].Type != CellType.Empty)
                {
                    return z;
                }
            }
        }

        return -1;
    }

    private static string DescribeDiff(ShapeDocument actual, ShapeDocument expected)
    {
        for (int z = 0; z < expected.LayerCount; z++)
        {
            for (int q = 0; q < expected.PartCount; q++)
            {
                if (actual[z, q].Type != expected[z, q].Type)
                {
                    return $"L{z}q{q} 期望 {expected[z, q].Type} 实际 {actual[z, q].Type}";
                }
            }
        }

        return string.Empty;
    }

    private static G5Verdict M8Verdict(bool ok, int rotation, string note)
    {
        if (ok)
        {
            var iter = new G5IterationResult(
                G5Iteration.I2, true, G5Outcome.AcHit, string.Empty, 0, 0, 0, -1, note, null);

            return new G5Verdict(
                G5Outcome.AcHit,
                G5Iteration.I2,
                0,
                -1,
                0,
                0,
                note,
                notes: new[] { note },
                iterations: new[] { iter },
                failure: null,
                pre: null,
                rank: 0,
                rotation: rotation);
        }

        var failure = new G5FailurePoint(
            G5Iteration.I2, "m8-replay", -1, "-", "-", "-", "M8", "-", 0, 0, note);

        var failing = new G5IterationResult(
            G5Iteration.I2, true, G5Outcome.Failed, "m8-replay", 0, 0, 0, -1, note, failure);

        return new G5Verdict(
            G5Outcome.Failed,
            null,
            0,
            -1,
            0,
            0,
            note,
            notes: new[] { note },
            iterations: new[] { failing },
            failure: failure,
            pre: null,
            rank: 0,
            rotation: rotation);
    }

    private static Mat[] ToMats(ShapeDocument document)
    {
        Mat[] g = new Mat[Cells];

        for (int z = 0; z < document.LayerCount && z < 5; z++)
        {
            for (int q = 0; q < document.PartCount && q < 4; q++)
            {
                g[(z << 2) + q] = document[z, q].Type switch
                {
                    CellType.Empty => Empty,
                    CellType.Pin => Pin,
                    CellType.Crystal => Crystal,
                    _ => Shape,
                };
            }
        }

        return g;
    }

    private static Netlist LoadNetlist(string path)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;
        JsonElement nodes = root.GetProperty("nodes");
        int count = nodes.GetArrayLength();
        Netlist n = new() { NodeCount = count };
        n.Op = new byte[count];
        n.A = new int[count];
        n.B = new int[count];

        for (int i = 0; i < count; i++)
        {
            JsonElement node = nodes[i];
            string op = node[0].GetString() ?? string.Empty;
            switch (op)
            {
                case "input":
                {
                    n.Op[i] = 0;
                    string name = node[1].GetString() ?? string.Empty;
                    n.A[i] = Worker.Slot(name);
                    break;
                }

                case "constant":
                    n.Op[i] = 1;
                    n.A[i] = node[1].GetInt32() != 0 ? 1 : 0;
                    break;
                case "not":
                    n.Op[i] = 2;
                    n.A[i] = node[1].GetInt32();
                    break;
                case "and":
                    n.Op[i] = 3;
                    n.A[i] = node[1].GetInt32();
                    n.B[i] = node[2].GetInt32();
                    break;
                case "or":
                    n.Op[i] = 4;
                    n.A[i] = node[1].GetInt32();
                    n.B[i] = node[2].GetInt32();
                    break;
                default:
                    throw new FormatException("未知网表操作：" + op);
            }
        }

        Dictionary<string, int> outputs = new(StringComparer.Ordinal);
        foreach (JsonProperty p in root.GetProperty("outputs").EnumerateObject())
        {
            outputs[p.Name] = p.Value.GetInt32();
        }

        int Get(string name) => outputs.TryGetValue(name, out int idx) ? idx : -1;

        n.M8 = Get("M8_single_mux.valid");
        n.E5 = Get("E5.E5");
        n.G3 = Get("G3.G3");
        n.CanSwap = Get("can_swap_build.valid");
        n.RouteI3 = Get("route.I3");
        n.RouteI4 = Get("route.I4");
        n.FfTrigger = Get("FastFill.trigger");
        n.Rank1 = Get("I5.rank_1");

        for (int i = 0; i < Cells; i++)
        {
            int z = i >> 2;
            int q = i & 3;
            n.Peel2[i] = Get("I2.peel_L" + z + "q" + q);
            n.Peel5[i] = Get("I5.peel_L" + z + "q" + q);
            n.Keep[i] = Get("M8_single_mux.keep_L" + z + "q" + q);
            n.Delta[i] = Get("M8_single_mux.delta_L" + z + "q" + q);
            n.Ff[i] = z >= 1 ? Get("FastFill.R" + z + "q" + q) : -1;
            n.Hook[i] = Get("I5.hook_L" + z + "q" + q);
        }

        List<int> moveSrc = new(), moveDst = new(), moveOut = new();
        Regex moveRe = new(@"^I4\.move_L(\d)q(\d)_L(\d)$", RegexOptions.CultureInvariant);
        foreach (JsonProperty p in root.GetProperty("outputs").EnumerateObject())
        {
            Match m = moveRe.Match(p.Name);
            if (m.Success)
            {
                moveSrc.Add(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 4 + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
                moveDst.Add(int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) * 4 + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
                moveOut.Add(p.Value.GetInt32());
            }
        }

        n.MoveSrc = moveSrc.ToArray();
        n.MoveDst = moveDst.ToArray();
        n.MoveOut = moveOut.ToArray();

        List<int> hasMove = new();
        foreach (JsonProperty p in root.GetProperty("outputs").EnumerateObject())
        {
            if (p.Name.StartsWith("I4.first_", StringComparison.Ordinal))
            {
                hasMove.Add(p.Value.GetInt32());
            }
        }

        n.HasMove = hasMove.ToArray();

        if (n.M8 < 0 || n.E5 < 0 || n.G3 < 0 || n.CanSwap < 0 || n.RouteI3 < 0 || n.RouteI4 < 0)
        {
            throw new FormatException("网表缺少必要输出（M8/E5/G3/can_swap_build/route）");
        }

        return n;
    }

    private static string Line(Counts c, double elapsed)
    {
        return JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["records"] = c.Records,
            ["orientations"] = c.Orientations,
            ["plain"] = c.Plain,
            ["M8"] = c.M8,
            ["I3"] = c.I3,
            ["I4"] = c.I4,
            ["I5"] = c.I5,
            ["rejected"] = c.Rejected,
            ["miss"] = c.Miss,
            ["class_sum"] = c.ClassSum,
            ["elapsed"] = Math.Round(elapsed, 1),
        });
    }

    private static string SummaryJson(Counts c, double elapsed)
    {
        StringBuilder sb = new();
        sb.Append("{\n");
        sb.Append("  \"records\": ").Append(c.Records).Append(",\n");
        sb.Append("  \"orientations\": ").Append(c.Orientations).Append(",\n");
        sb.Append("  \"plain\": ").Append(c.Plain).Append(",\n");
        sb.Append("  \"M8\": ").Append(c.M8).Append(",\n");
        sb.Append("  \"I3\": ").Append(c.I3).Append(",\n");
        sb.Append("  \"I4\": ").Append(c.I4).Append(",\n");
        sb.Append("  \"I5\": ").Append(c.I5).Append(",\n");
        sb.Append("  \"rejected\": ").Append(c.Rejected).Append(",\n");
        sb.Append("  \"miss\": ").Append(c.Miss).Append(",\n");
        sb.Append("  \"class_sum\": ").Append(c.ClassSum).Append(",\n");
        sb.Append("  \"elapsed\": ").Append(Math.Round(elapsed, 1)).Append("\n");
        sb.Append("}\n");
        return sb.ToString();
    }
}
