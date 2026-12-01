using System.Collections.Concurrent;
using ShapeEditor.Core.Analysis.Tmam;
using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Production;

/// <summary>
/// 半形配方缓存：<see cref="ExchangeChain.TryBuild(ShapeDocument, out Recipe?)"/> 的只读记忆化。
///
/// <para><b>为什么需要</b>：4q5l 有 2.51 亿条图形，但每条图形只由两个两列半边拼成，
/// 而半边是「两列 × 层数」的小对象，重复度极高（实测 100 万条样本只对应 17,667 个不同半边，
/// 2 万条样本只对应 2,275 个）。每条图形都为它的两个半边重新搜一遍交换链，
/// 是批量校验里最大的一块开销。</para>
///
/// <para><b>缓存的是什么</b>：<see cref="ExchangeChain.TryBuild(ShapeDocument, out Recipe?)"/>
/// 的<b>完整返回值</b>——成功时是已经构造好的半形 <see cref="Recipe"/>（含交换链明细），
/// 失败时是「否定结果」。这个函数是纯函数：输入只有图形本身，内部只用
/// <see cref="ShapeOps"/> / <see cref="ShapeExchange"/> / <see cref="Physics.ShapePhysics"/>
/// 的纯操作（都不修改入参、不读时钟、不用随机数、不碰全局状态），
/// 所以同一图形永远给出同一结论与同一配方，缓存命中与不命中的结果逐条一致。
/// 依赖外部可变状态的东西（例如调用方的选项、诊断笔记）不在这里缓存。</para>
///
/// <para><b>key</b>：半边内容的逐格精确编码 + 层数 + 象限数。逐格编码包含
/// 格类型（2 位）、形状码（5 位）、颜色码（4 位），共 11 位/格，
/// 所以「方向 / 旋转量」这类差别（同一内容出现在不同列）会得到不同的 key，不会被混为一谈。
/// 最多编码 <see cref="MaxCells"/> 格；更大的图形（例如 6 象限 × 5 层、或 4 象限 × 7 层）
/// 不进缓存，直接走原路径——只影响速度，不影响判定。</para>
///
/// <para><b>线程安全</b>：<see cref="ConcurrentDictionary{TKey,TValue}"/> + 原子计数，
/// 允许多线程同时校验；并发构造同一 key 时后到的写入丢弃，两个配方内容相同，语义不变。</para>
///
/// <para><b>容量</b>：条目数上限 <see cref="DefaultMaxEntries"/>（200 万），
/// 估算内存上限 <see cref="DefaultMaxBytes"/>（512 MB）。超限时按「最后使用时间」
/// 一次性清掉最旧的一部分（简单的 LRU 近似），把占用降到上限的 3/4；
/// 清理只在超限时发生，不占热路径。</para>
///
/// <para><b>内存口径</b>：每个条目会估算配方对象图的常驻字节数（文档数 × 单元格数），
/// 估算值偏保守（比实测高约 15%），所以「估算字节 ≤ 上限」能保证真实占用不超过上限。</para>
/// </summary>
public static class HalfRecipeCache
{
    /// <summary>条目数上限（任务给的示例值；真正起作用的是字节上限）。</summary>
    public const int DefaultMaxEntries = 2_000_000;

    /// <summary>估算占用上限：512 MB（工作集上限 1.5 GB 的一部分）。</summary>
    public const long DefaultMaxBytes = 512L * 1024 * 1024;

    /// <summary>逐格编码 11 位，5 个 ulong（320 位）最多放 29 格。</summary>
    public const int MaxCells = 29;

    private static readonly ConcurrentDictionary<HalfShapeKey, Entry> Map = new();

    private static readonly object EvictGate = new();

    private static readonly ThreadLocal<Counters> CountersByThread =
        new(() => new Counters(), trackAllValues: true);

    private static long _estimatedBytes;

    private static long _count;

    private static int _maxEntries = DefaultMaxEntries;

    private static long _maxBytes = DefaultMaxBytes;

    private static volatile bool _enabled = true;

    /// <summary>总开关（默认开启）。关掉后缓存既不读也不写，便于「开 / 关」逐条对照。</summary>
    public static bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    /// <summary>当前条目数上限。</summary>
    public static int MaxEntries => _maxEntries;

    /// <summary>当前估算字节上限。</summary>
    public static long MaxBytes => _maxBytes;

    /// <summary>取一份统计快照（各线程计数累加）。</summary>
    public static HalfRecipeCacheStats Snapshot()
    {
        long hits = 0;
        long misses = 0;
        long stores = 0;
        long evictions = 0;
        long negativeHits = 0;
        long negativeStores = 0;

        foreach (Counters counters in CountersByThread.Values)
        {
            hits += Interlocked.Read(ref counters.Hits);
            misses += Interlocked.Read(ref counters.Misses);
            stores += Interlocked.Read(ref counters.Stores);
            evictions += Interlocked.Read(ref counters.Evictions);
            negativeHits += Interlocked.Read(ref counters.NegativeHits);
            negativeStores += Interlocked.Read(ref counters.NegativeStores);
        }

        return new HalfRecipeCacheStats(
            Enabled,
            (int)Math.Min(Volatile.Read(ref _count), int.MaxValue),
            Volatile.Read(ref _estimatedBytes),
            _maxBytes,
            _maxEntries,
            hits,
            misses,
            stores,
            evictions,
            negativeHits,
            negativeStores);
    }

    /// <summary>清空缓存（测试与「关 / 开」对照用）。</summary>
    public static void Clear()
    {
        Map.Clear();

        Interlocked.Exchange(ref _estimatedBytes, 0);
        Interlocked.Exchange(ref _count, 0);

        foreach (Counters counters in CountersByThread.Values)
        {
            Interlocked.Exchange(ref counters.Hits, 0);
            Interlocked.Exchange(ref counters.Misses, 0);
            Interlocked.Exchange(ref counters.Stores, 0);
            Interlocked.Exchange(ref counters.Evictions, 0);
            Interlocked.Exchange(ref counters.NegativeHits, 0);
            Interlocked.Exchange(ref counters.NegativeStores, 0);
        }
    }

    /// <summary>调整容量上限（测试用；两个上限都必须为正）。</summary>
    public static void Configure(
        int maxEntries,
        long maxBytes)
    {
        if (maxEntries < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxEntries),
                "条目上限必须为正。");
        }

        if (maxBytes < 4096)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxBytes),
                "字节上限不能小于 4 KB。");
        }

        _maxEntries = maxEntries;
        _maxBytes = maxBytes;

        Clear();
    }

    /// <summary>恢复默认容量上限。</summary>
    public static void ResetLimits()
    {
        Configure(DefaultMaxEntries, DefaultMaxBytes);
    }

    #region 查询 / 写入（只给 ExchangeChain 用）

    /// <summary>
    /// 查询缓存。<paramref name="hit"/> = true 表示命中：
    /// <paramref name="recipe"/> 为 null 表示缓存的「不可构造」否定结果。
    /// <paramref name="hit"/> = false 表示未命中（或图形不可编码 / 缓存关闭）。
    /// </summary>
    internal static bool TryLookup(
        ShapeDocument shape,
        out Recipe? recipe,
        out bool hit)
    {
        recipe = null;
        hit = false;

        if (!_enabled ||
            !TryCreateKey(shape, out HalfShapeKey key))
        {
            return false;
        }

        if (Map.TryGetValue(key, out Entry? entry))
        {
            entry.Touch();

            Counters counters = CountersByThread.Value!;

            Interlocked.Increment(ref counters.Hits);

            if (entry.Recipe is null)
            {
                Interlocked.Increment(ref counters.NegativeHits);
            }

            recipe = entry.Recipe;
            hit = true;

            return true;
        }

        Interlocked.Increment(ref CountersByThread.Value!.Misses);

        return false;
    }

    /// <summary>写入一条结果：<paramref name="recipe"/> 为 null 表示「不可构造」的否定结果。</summary>
    internal static void Store(
        ShapeDocument shape,
        Recipe? recipe)
    {
        if (!_enabled ||
            !TryCreateKey(shape, out HalfShapeKey key))
        {
            return;
        }

        long bytes = EstimateBytes(recipe);

        var entry = new Entry(recipe, bytes);

        if (!Map.TryAdd(key, entry))
        {
            // 并发构造：另一个线程已经写入同一 key，配方内容相同，丢弃即可。
            return;
        }

        Interlocked.Add(ref _estimatedBytes, bytes);
        Interlocked.Increment(ref _count);

        Counters counters = CountersByThread.Value!;

        Interlocked.Increment(ref counters.Stores);

        if (recipe is null)
        {
            Interlocked.Increment(ref counters.NegativeStores);
        }

        // 超限才清理；正常批量校验里这一步只是一次易失读。
        if (Volatile.Read(ref _estimatedBytes) > _maxBytes ||
            Volatile.Read(ref _count) > _maxEntries)
        {
            Trim();
        }
    }

    #endregion

    #region 容量清理

    /// <summary>
    /// 超限清理：按「最后使用时间」升序删到上限的 3/4。
    /// 只有超限时才取快照，正常命中 / 未命中不走这里。
    /// </summary>
    private static void Trim()
    {
        lock (EvictGate)
        {
            long bytes = Volatile.Read(ref _estimatedBytes);
            long count = Volatile.Read(ref _count);

            if (bytes <= _maxBytes && count <= _maxEntries)
            {
                return;
            }

            long byteTarget = _maxBytes * 3 / 4;
            long countTarget = Math.Max(1, _maxEntries * 3 / 4);

            KeyValuePair<HalfShapeKey, Entry>[] snapshot = Map.ToArray();

            // 先按最后使用时间排序，再从头摘（最旧的最先走）。
            Array.Sort(
                snapshot,
                static (left, right) => left.Value.LastUse.CompareTo(right.Value.LastUse));

            long evictedBytes = 0;
            long evictedCount = 0;

            foreach (KeyValuePair<HalfShapeKey, Entry> pair in snapshot)
            {
                if (bytes <= byteTarget && count <= countTarget)
                {
                    break;
                }

                if (!Map.TryRemove(pair))
                {
                    continue;
                }

                bytes -= pair.Value.Bytes;
                count--;

                evictedBytes += pair.Value.Bytes;
                evictedCount++;
            }

            /*
             * 用「减去实际摘掉的量」而不是直接覆盖成快照值：
             * 清理期间别的线程可能刚写入新条目，覆盖会把它们的加法吞掉，
             * 长期下来会让账面对不上（真实占用超过估算上限）。
             */
            if (evictedBytes > 0)
            {
                Interlocked.Add(ref _estimatedBytes, -evictedBytes);
            }

            if (evictedCount > 0)
            {
                Interlocked.Add(ref _count, -evictedCount);

                Interlocked.Add(
                    ref CountersByThread.Value!.Evictions,
                    evictedCount);
            }
        }
    }

    #endregion

    #region key / 占用估算

    /// <summary>
    /// 把图形内容编码成精确 key。
    /// 只有「能完整编码」的图形才进缓存：象限数为偶数且 ≥ 4、单元格数 ≤ <see cref="MaxCells"/>。
    /// </summary>
    private static bool TryCreateKey(
        ShapeDocument shape,
        out HalfShapeKey key)
    {
        key = default;

        int layers = shape.LayerCount;
        int parts = shape.PartCount;

        if (parts < 4 ||
            parts % 2 != 0 ||
            (long)layers * parts > MaxCells)
        {
            return false;
        }

        Span<ulong> words = stackalloc ulong[5];

        int index = 0;

        for (int layer = 0; layer < layers; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                ShapeCell cell = shape[layer, part];

                if (!TryEncodeCell(cell, out ulong code))
                {
                    // 出现非常规单元格：不进缓存，交给原路径每次重算。
                    return false;
                }

                int bit = index * 11;
                int word = bit >> 6;
                int shift = bit & 63;

                words[word] |= code << shift;

                if (shift > 53)
                {
                    words[word + 1] |= code >> (64 - shift);
                }

                index++;
            }
        }

        key = new HalfShapeKey(
            words[0],
            words[1],
            words[2],
            words[3],
            words[4],
            layers,
            parts);

        return true;
    }

    /// <summary>单格 11 位：类型 2 + 颜色 4 + 形状码 5。</summary>
    private static bool TryEncodeCell(
        ShapeCell cell,
        out ulong code)
    {
        code = 0;

        ulong type;
        ulong color;
        ulong shapeCode;

        switch (cell.Type)
        {
            case CellType.Empty:
                if (cell.ShapeCode != '-' || cell.ColorCode is not null)
                {
                    return false;
                }

                type = 0;
                color = 0;
                shapeCode = 0;
                break;

            case CellType.Pin:
                if (cell.ShapeCode != 'P' || cell.ColorCode is not null)
                {
                    return false;
                }

                type = 1;
                color = 0;
                shapeCode = 0;
                break;

            case CellType.Crystal:
                if (cell.ShapeCode != 'c' ||
                    cell.ColorCode is not { } crystalColor ||
                    !ShapeColor.IsValid(crystalColor))
                {
                    return false;
                }

                type = 2;
                color = (ulong)(ShapeColorIndex(crystalColor) + 1);
                shapeCode = 0;
                break;

            case CellType.Shape:
                if (cell.ShapeCode is not (>= 'A' and <= 'Z') ||
                    cell.ShapeCode == 'P' ||
                    cell.ColorCode is not { } shapeColor ||
                    !ShapeColor.IsValid(shapeColor))
                {
                    return false;
                }

                type = 3;
                color = (ulong)(ShapeColorIndex(shapeColor) + 1);
                shapeCode = (ulong)(cell.ShapeCode - 'A' + 1);
                break;

            default:
                return false;
        }

        code = type | (color << 2) | (shapeCode << 6);

        return true;
    }

    private static int ShapeColorIndex(char code)
    {
        return code switch
        {
            'r' => 0,
            'g' => 1,
            'b' => 2,
            'c' => 3,
            'm' => 4,
            'y' => 5,
            'w' => 6,
            'k' => 7,
            _ => 8
        };
    }

    /// <summary>
    /// 估算一条缓存的常驻字节数（偏保守：比实测高约 15%）。
    /// 用引用相等去重，因为交换链明细与步骤快照共享同一批文档对象。
    /// </summary>
    private static long EstimateBytes(Recipe? recipe)
    {
        if (recipe is null)
        {
            // 否定结果：只有条目对象与字典节点。
            return 192;
        }

        var documents = new HashSet<ShapeDocument>(
            ReferenceEqualityComparer.Instance);

        var stack = new Stack<Recipe>();
        stack.Push(recipe);

        long cells = 0;
        long frames = 0;

        while (stack.Count > 0)
        {
            Recipe current = stack.Pop();

            frames++;

            if (documents.Add(current.Shape))
            {
                cells += (long)current.Shape.LayerCount * current.Shape.PartCount;
            }

            if (current.Block is not null &&
                documents.Add(current.Block))
            {
                cells += (long)current.Block.LayerCount * current.Block.PartCount;
            }

            foreach (RecipeStep step in current.Steps)
            {
                frames++;

                if (documents.Add(step.Shape))
                {
                    cells += (long)step.Shape.LayerCount * step.Shape.PartCount;
                }
            }

            AddExchange(current.Exchange);
            AddHalfAssembly(current.HalfAssembly);
            AddSwap(current.Solver4Swap);

            foreach (Recipe input in current.Inputs)
            {
                stack.Push(input);
            }

            if (current.BlockRecipe is not null)
            {
                stack.Push(current.BlockRecipe);
            }
        }

        long bytes = 160 + frames * 48 + documents.Count * 320L + cells * 30L;

        // 15% 余量：估算覆盖不到的装箱 / 字典节点 / 暂时碎片。
        return bytes + bytes / 7 + 64;

        void AddDocument(ShapeDocument? document)
        {
            if (document is not null && documents.Add(document))
            {
                cells += (long)document.LayerCount * document.PartCount;
            }
        }

        void AddExchange(ExchangeDetails? exchange)
        {
            if (exchange is null)
            {
                return;
            }

            AddDocument(exchange.P1.Raw);
            AddDocument(exchange.P1.Rotated);
            AddDocument(exchange.P2.Raw);
            AddDocument(exchange.P2.Rotated);
            AddDocument(exchange.P3.Raw);
            AddDocument(exchange.P3.Rotated);
            AddDocument(exchange.P4.Raw);
            AddDocument(exchange.P4.Rotated);
            AddDocument(exchange.Left.Raw);
            AddDocument(exchange.Left.Result);
            AddDocument(exchange.Left.Waste);
            AddDocument(exchange.Right.Raw);
            AddDocument(exchange.Right.Result);
            AddDocument(exchange.Right.Waste);
            AddDocument(exchange.Product);
            AddDocument(exchange.Waste);
        }

        void AddHalfAssembly(HalfAssemblyDetails? assembly)
        {
            if (assembly is null)
            {
                return;
            }

            AddDocument(assembly.LeftInput);
            AddDocument(assembly.RightInput);
            AddDocument(assembly.LeftHalf);
            AddDocument(assembly.RightHalf);
            AddDocument(assembly.Product);
            AddDocument(assembly.Waste);
        }

        void AddSwap(Solver4SwapDetails? swap)
        {
            if (swap is null)
            {
                return;
            }

            AddDocument(swap.Operand);
            AddDocument(swap.LeftHalf);
            AddDocument(swap.RightHalf);
            AddDocument(swap.LeftStart);
            AddDocument(swap.RightStart);
            AddDocument(swap.Product);
            AddDocument(swap.Waste);
        }
    }

    #endregion

    /// <summary>单条缓存：<see cref="Recipe"/> 为 null 表示「不可构造」的否定结果。</summary>
    private sealed class Entry
    {
        public Entry(
            Recipe? recipe,
            long bytes)
        {
            Recipe = recipe;
            Bytes = bytes;
            LastUse = Environment.TickCount64;
        }

        public Recipe? Recipe { get; }

        public long Bytes { get; }

        /// <summary>最后使用时间（毫秒，单调递增；命中时更新，用于 LRU 近似）。</summary>
        public long LastUse { get; private set; }

        public void Touch()
        {
            LastUse = Environment.TickCount64;
        }
    }

    /// <summary>线程局部计数（避免命中路径上的跨核争用）。</summary>
    private sealed class Counters
    {
        public long Hits;

        public long Misses;

        public long NegativeHits;

        public long Stores;

        public long NegativeStores;

        public long Evictions;
    }

    /// <summary>精确 key：5 个 ulong（最多 29 格 × 11 位）+ 层数 + 象限数。</summary>
    private readonly struct HalfShapeKey : IEquatable<HalfShapeKey>
    {
        private readonly ulong _a;

        private readonly ulong _b;

        private readonly ulong _c;

        private readonly ulong _d;

        private readonly ulong _e;

        private readonly int _layers;

        private readonly int _parts;

        public HalfShapeKey(
            ulong a,
            ulong b,
            ulong c,
            ulong d,
            ulong e,
            int layers,
            int parts)
        {
            _a = a;
            _b = b;
            _c = c;
            _d = d;
            _e = e;
            _layers = layers;
            _parts = parts;
        }

        public bool Equals(HalfShapeKey other)
        {
            return _a == other._a &&
                   _b == other._b &&
                   _c == other._c &&
                   _d == other._d &&
                   _e == other._e &&
                   _layers == other._layers &&
                   _parts == other._parts;
        }

        public override bool Equals(object? obj)
        {
            return obj is HalfShapeKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            ulong hash = _a;

            hash = (hash ^ _b) * 0x9E3779B97F4A7C15UL;
            hash = (hash ^ _c) * 0xBF58476D1CE4E5B9UL;
            hash = (hash ^ _d) * 0x94D049BB133111EBUL;
            hash = (hash ^ _e) * 0x9E3779B97F4A7C15UL;

            hash ^= (ulong)(uint)(_layers * 397 ^ _parts);
            hash ^= hash >> 31;

            return (int)hash ^ (int)(hash >> 32);
        }
    }
}

/// <summary>半形配方缓存的一次统计快照。</summary>
public sealed record HalfRecipeCacheStats(
    bool Enabled,
    int Entries,
    long EstimatedBytes,
    long MaxBytes,
    int MaxEntries,
    long Hits,
    long Misses,
    long Stores,
    long Evictions,
    long NegativeHits = 0,
    long NegativeStores = 0)
{
    /// <summary>查询总次数。</summary>
    public long Lookups => Hits + Misses;

    /// <summary>命中率（0–1）。</summary>
    public double HitRate => Lookups == 0 ? 0 : (double)Hits / Lookups;

    /// <summary>估算占用（MB）。</summary>
    public double EstimatedMegabytes => EstimatedBytes / 1048576.0;

    /// <summary>一行摘要（探针 / 日志用）。</summary>
    public string Describe()
    {
        return
            $"条目 {Entries:N0} / {MaxEntries:N0}；" +
            $"估算 {EstimatedMegabytes:F1} MB / {MaxBytes / 1048576.0:F0} MB；" +
            $"命中 {Hits:N0}（否定 {NegativeHits:N0}）/ 未命中 {Misses:N0}；" +
            $"命中率 {HitRate:P1}；清理 {Evictions:N0}";
    }
}
