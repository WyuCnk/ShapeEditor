using System.Numerics;
using System.Threading;

namespace ShapeEditor.Core.Collections;

/// <summary>
/// 分层稀疏位集：把 ulong 键空间按「每层若干 bit」切成前缀 trie。
///
/// 设计目标（与 docs/search-optimization-plan.md 对应）：
/// - 每个值只占 1 bit（<see cref="TryAdd"/> 形态），4q5l 的 2.5 亿值远小于哈希表；
/// - 只对真正用到的前缀分配节点：4q5l 的 40 bit 键空间在大部分前缀上很稀疏，
///   固定大小的整块位图会浪费几十 GB；
/// - 插入用 CAS / Interlocked.Or，天然支持多写者；查询是纯读，可多读者并行；
/// - 层数与每层 bit 数可配置，键空间由调用方按规格决定：
///   4q4l = 32 bit、4q5l = 40 bit、4q6l = 48 bit、4q8l = 64 bit。
///
/// 节点结构：
/// - 内部节点：<c>Node?[2^bits]</c> 指针数组，只创建有值的分支；
/// - 叶子节点：<c>ulong[]</c> 位图，覆盖最后 <c>bits</c> 位（一个 bit 对应一个值）。
///
/// 2 bit/值模式（<c>stateBits = 2</c>）：
/// - bit0 = present，bit1 = queued；
/// - 供搜索器替换 <see cref="ULongHashSet"/> 的「存在 + 已入队」状态，
///   语义与原来的 <c>AddQueued / TryClearQueued / Remove</c> 完全一致；
/// - present/queued 的转换用 CAS 循环，保证并发下只有一个写者成功。
///
/// 注意：
/// - 值高于 <see cref="KeyBits"/> 的位会被掩掉（与参考实现的同一约定）；
/// - <see cref="EnumerateValues"/> 要求此时没有并发写；
/// - 不支持删除节点回收（搜索是一次性结构，结束后整体丢弃）。
/// </summary>
public sealed class HierarchicalBitset
{
    /// <summary>节点对象 / 数组头的粗略额外开销（字节），只用于内存估算。</summary>
    private const int NodeOverheadBytes = 48;

    private readonly int _keyBits;
    private readonly int _stateBits;
    private readonly ulong _mask;
    private readonly ulong _leafMask;
    private readonly int[] _bitsPerLevel;
    private readonly int[] _shifts;

    private readonly Node _root;

    /// <summary>
    /// 每层已发布节点数，用于报告「稀疏分配」是否真的稀疏。
    /// 下标 0 是根节点所在层。
    /// </summary>
    private readonly int[] _nodeCounts;

    private long _count;
    private long _queuedCount;
    private long _allocatedBytes;
    private int _nodeCount;

    /// <summary>
    /// 创建分层位集。
    /// </summary>
    /// <param name="keyBits">键空间位数（1..64）。</param>
    /// <param name="bitsPerLevel">
    /// 每层消费的 bit 数，从最高位到最低位；总和必须等于 <paramref name="keyBits"/>。
    /// 为空时按「每层最多 8 bit」均匀切分。
    /// </param>
    /// <param name="stateBits">每个值占用的 bit 数：1（集合）或 2（present + queued）。</param>
    public HierarchicalBitset(
        int keyBits,
        IReadOnlyList<int>? bitsPerLevel = null,
        int stateBits = 1)
    {
        if (keyBits <= 0 || keyBits > 64)
            throw new ArgumentOutOfRangeException(nameof(keyBits), "keyBits 必须在 1..64 之间。");

        if (stateBits is not (1 or 2))
            throw new ArgumentOutOfRangeException(nameof(stateBits), "stateBits 只能是 1 或 2。");

        _keyBits = keyBits;
        _stateBits = stateBits;
        _mask = keyBits == 64 ? ulong.MaxValue : (1UL << keyBits) - 1;

        _bitsPerLevel = bitsPerLevel is null
            ? BuildDefaultLevels(keyBits)
            : bitsPerLevel.ToArray();

        if (_bitsPerLevel.Length == 0)
            throw new ArgumentException("bitsPerLevel 不能为空。", nameof(bitsPerLevel));

        int sum = 0;

        foreach (int bits in _bitsPerLevel)
        {
            if (bits <= 0 || bits > 16)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(bitsPerLevel),
                    "每层 bit 数必须在 1..16 之间（fanout 最多 65536）。");
            }

            sum += bits;
        }

        if (sum != keyBits)
        {
            throw new ArgumentException(
                $"bitsPerLevel 之和必须等于 keyBits（{sum} != {keyBits}）。",
                nameof(bitsPerLevel));
        }

        int depth = _bitsPerLevel.Length;

        _shifts = new int[depth];
        int shift = keyBits;

        for (int level = 0; level < depth; level++)
        {
            shift -= _bitsPerLevel[level];
            _shifts[level] = shift;
        }

        _nodeCounts = new int[depth];

        int leafBits = _bitsPerLevel[depth - 1];
        _leafMask = (1UL << leafBits) - 1;

        _root = depth == 1
            ? new Leaf(_bitsPerLevel[0], stateBits)
            : new Branch(_bitsPerLevel[0]);

        _nodeCounts[0] = 1;
        _nodeCount++;

        _allocatedBytes = NodeBytes(_root);
    }

    /// <summary>键空间位数。</summary>
    public int KeyBits => _keyBits;

    /// <summary>每个值占用的 bit 数（1 或 2）。</summary>
    public int StateBits => _stateBits;

    /// <summary>层数（trie 深度）。</summary>
    public int Depth => _bitsPerLevel.Length;

    /// <summary>每层 bit 数（只读）。</summary>
    public IReadOnlyList<int> BitsPerLevel => _bitsPerLevel;

    /// <summary>已插入的值数量（present 计数）。</summary>
    public long Count => Interlocked.Read(ref _count);

    /// <summary>带 queued 标记的值数量；stateBits == 1 时恒为 0。</summary>
    public long QueuedCount => Interlocked.Read(ref _queuedCount);

    /// <summary>已分配节点总数。</summary>
    public int NodeCount => Volatile.Read(ref _nodeCount);

    /// <summary>每层已分配节点数快照。</summary>
    public int[] NodeCountsSnapshot() => (int[])_nodeCounts.Clone();

    /// <summary>
    /// 内部数组 + 节点头的估算字节数（不含对象头对齐等 CLR 细节）。
    /// 只统计真正发布出去的节点，CAS 失败的临时节点不计入。
    /// </summary>
    public long EstimatedMemoryBytes() => Interlocked.Read(ref _allocatedBytes);

    /// <summary>
    /// 插入一个值；返回 true 表示这个值此前不在集合里。
    /// 多写者安全。高于 <see cref="KeyBits"/> 的位被掩掉。
    /// </summary>
    public bool TryAdd(ulong value)
    {
        Leaf leaf = GetOrCreateLeaf(value);

        return leaf.TrySetPresent(LeafCellOf(value), ref _count);
    }

    /// <summary>
    /// 查询值是否存在。多读者安全；与并发写入竞争时可能看到旧值（false negative）。
    /// </summary>
    public bool Contains(ulong value)
    {
        Leaf? leaf = FindLeaf(value);

        return leaf is not null && leaf.TestPresent(LeafCellOf(value));
    }

    /// <summary>
    /// 搜索器语义：值不存在时插入，并同时打上 queued 标记；已存在返回 false 且不改标记。
    /// 仅 stateBits == 2 可用。
    /// </summary>
    public bool TryAddQueued(ulong value)
    {
        EnsureTwoState(nameof(TryAddQueued));

        Leaf leaf = GetOrCreateLeaf(value);

        return leaf.TrySetPresentAndQueued(LeafCellOf(value), ref _count, ref _queuedCount);
    }

    /// <summary>
    /// 搜索器语义：值存在且带 queued 标记时清除标记并返回 true。
    /// 仅 stateBits == 2 可用。
    /// </summary>
    public bool TryClearQueued(ulong value)
    {
        EnsureTwoState(nameof(TryClearQueued));

        Leaf? leaf = FindLeaf(value);

        return leaf is not null && leaf.TryClearQueued(LeafCellOf(value), ref _queuedCount);
    }

    /// <summary>
    /// 搜索器语义：删除值（同时清 queued）。返回值此前是否存在。
    /// 仅 stateBits == 2 可用。
    /// </summary>
    public bool TryRemove(ulong value)
    {
        EnsureTwoState(nameof(TryRemove));

        Leaf? leaf = FindLeaf(value);

        return leaf is not null && leaf.TryRemove(LeafCellOf(value), ref _count, ref _queuedCount);
    }

    /// <summary>
    /// 值是否带 queued 标记；stateBits == 1 时恒为 false。
    /// </summary>
    public bool IsQueued(ulong value)
    {
        if (_stateBits == 1)
            return false;

        Leaf? leaf = FindLeaf(value);

        return leaf is not null && leaf.TestQueued(LeafCellOf(value));
    }

    /// <summary>
    /// 升序枚举所有 present 值（位集天然有序）。
    /// 调用时不能有并发写。
    /// </summary>
    public IEnumerable<ulong> EnumerateValues()
    {
        // 用显式栈避免深递归；depth 最多 8，但栈更利于逐步产出。
        if (_root is Leaf singleLeaf)
        {
            foreach (ulong value in singleLeaf.Enumerate(prefix: 0, _shifts[0]))
                yield return value;

            yield break;
        }

        var stack = new Stack<(Node Node, int Level, ulong Prefix)>();
        stack.Push((_root, 0, 0UL));

        while (stack.Count > 0)
        {
            (Node node, int level, ulong prefix) = stack.Pop();

            if (node is Leaf leaf)
            {
                foreach (ulong value in leaf.Enumerate(prefix, _shifts[level]))
                    yield return value;

                continue;
            }

            var branch = (Branch)node;
            int shift = _shifts[level];

            for (int index = branch.Children.Length - 1; index >= 0; index--)
            {
                Node? child = Volatile.Read(ref branch.Children[index]);

                if (child is not null)
                {
                    stack.Push((child, level + 1, prefix | ((ulong)index << shift)));
                }
            }
        }
    }

    private void EnsureTwoState(string operation)
    {
        if (_stateBits != 2)
        {
            throw new InvalidOperationException(
                $"{operation} 需要 stateBits == 2，当前为 {_stateBits}。");
        }
    }

    /// <summary>
    /// 叶子内部的 cell 下标：只取最低 <c>bitsPerLevel[^1]</c> 位。
    /// 注意不能直接用完整值，否则会越界（叶子只覆盖最后一段 key）。
    /// </summary>
    private ulong LeafCellOf(ulong value)
    {
        return value & _leafMask;
    }

    /// <summary>
    /// 沿 trie 查找叶子；路径不存在返回 null。
    /// </summary>
    private Leaf? FindLeaf(ulong value)
    {
        ulong key = value & _mask;
        Node node = _root;

        for (int level = 0; ; level++)
        {
            if (node is Leaf leaf)
                return leaf;

            int index = (int)((key >> _shifts[level]) & (ulong)(((Branch)node).Children.Length - 1));
            Node? child = Volatile.Read(ref ((Branch)node).Children[index]);

            if (child is null)
                return null;

            node = child;
        }
    }

    /// <summary>
    /// 沿 trie 查找叶子，缺失的内部节点用 CAS 懒创建。
    /// </summary>
    private Leaf GetOrCreateLeaf(ulong value)
    {
        ulong key = value & _mask;
        Node node = _root;

        for (int level = 0; ; level++)
        {
            if (node is Leaf leaf)
                return leaf;

            var branch = (Branch)node;
            int index = (int)((key >> _shifts[level]) & (ulong)(branch.Children.Length - 1));
            Node? child = Volatile.Read(ref branch.Children[index]);

            if (child is null)
            {
                Node created = level + 1 == _bitsPerLevel.Length - 1
                    ? new Leaf(_bitsPerLevel[level + 1], _stateBits)
                    : new Branch(_bitsPerLevel[level + 1]);

                Node? winner = Interlocked.CompareExchange(
                    ref branch.Children[index],
                    created,
                    null);

                if (winner is null)
                {
                    child = created;
                    _nodeCounts[level + 1]++;
                    Interlocked.Increment(ref _nodeCount);
                    Interlocked.Add(ref _allocatedBytes, NodeBytes(created));
                }
                else
                {
                    child = winner;
                }
            }

            node = child;
        }
    }

    private long NodeBytes(Node node)
    {
        return node switch
        {
            Branch branch => (long)branch.Children.Length * IntPtr.Size + NodeOverheadBytes,
            Leaf leaf => (long)leaf.Words.Length * sizeof(ulong) + NodeOverheadBytes,
            _ => NodeOverheadBytes,
        };
    }

    private static int[] BuildDefaultLevels(int keyBits)
    {
        /*
         * 默认层数按参考实现的 <8,8,8,8,...> 思路，但对 40 bit（4q5l）做了实测优化：
         * 4q5l 的 251M 值在 32-bit 前缀上有 534 万个不同值，若第 4 层也用 256 fanout，
         * 光指针数组就要 318 MB；把 24->32 这两层拆成 4+4 bit（fanout 16）后
         * 指针数组降到约 197 MB，整张位集约 0.8 GB（目标 <= 1 GB）。
         *
         * 其它规格保持每层最多 8 bit；不能整除时把余数放在最高层
         * （例如 20 bit -> 4 + 8 + 8）。
         */
        if (keyBits == 40)
            return [8, 8, 8, 4, 4, 8];

        int depth = (keyBits + 7) / 8;
        int first = keyBits - (depth - 1) * 8;

        var levels = new int[depth];
        levels[0] = first;

        for (int i = 1; i < depth; i++)
            levels[i] = 8;

        return levels;
    }

    private abstract class Node
    {
    }

    private sealed class Branch : Node
    {
        public readonly Node?[] Children;

        public Branch(int bits)
        {
            Children = new Node?[1 << bits];
        }
    }

    /// <summary>
    /// 叶子位图。stateBits == 1 时每 64 个值一个字；
    /// stateBits == 2 时每 32 个值一个字（present/queued 交错）。
    /// </summary>
    private sealed class Leaf : Node
    {
        private const int CellsPerWordShift = 5; // 2 bit/值 -> 每字 32 个值

        public readonly ulong[] Words;

        private readonly int _stateBits;

        public Leaf(int bits, int stateBits)
        {
            _stateBits = stateBits;

            int bitsNeeded = (1 << bits) * stateBits;
            Words = new ulong[(bitsNeeded + 63) >> 6];
        }

        private (int Word, int Shift) Locate(ulong cell)
        {
            if (_stateBits == 1)
            {
                ulong index = cell;
                return ((int)(index >> 6), (int)(index & 63));
            }

            ulong index2 = cell;
            return ((int)(index2 >> CellsPerWordShift), (int)((index2 & 31) << 1));
        }

        public bool TrySetPresent(ulong cell, ref long count)
        {
            (int word, int shift) = Locate(cell);
            ulong mask = 1UL << shift;

            ulong old = Interlocked.Or(ref Words[word], mask);

            if ((old & mask) != 0)
                return false;

            Interlocked.Increment(ref count);
            return true;
        }

        public bool TestPresent(ulong cell)
        {
            (int word, int shift) = Locate(cell);

            return (Volatile.Read(ref Words[word]) & (1UL << shift)) != 0;
        }

        public bool TestQueued(ulong cell)
        {
            (int word, int shift) = Locate(cell);

            return (Volatile.Read(ref Words[word]) & (2UL << shift)) != 0;
        }

        public bool TrySetPresentAndQueued(ulong cell, ref long count, ref long queuedCount)
        {
            (int word, int shift) = Locate(cell);
            ulong present = 1UL << shift;
            ulong queued = present << 1;

            ref ulong slot = ref Words[word];

            while (true)
            {
                ulong old = Volatile.Read(ref slot);

                if ((old & present) != 0)
                    return false;

                if (Interlocked.CompareExchange(ref slot, old | present | queued, old) == old)
                {
                    Interlocked.Increment(ref count);
                    Interlocked.Increment(ref queuedCount);
                    return true;
                }
            }
        }

        public bool TryClearQueued(ulong cell, ref long queuedCount)
        {
            (int word, int shift) = Locate(cell);
            ulong present = 1UL << shift;
            ulong queued = present << 1;

            ref ulong slot = ref Words[word];

            while (true)
            {
                ulong old = Volatile.Read(ref slot);

                if ((old & (present | queued)) != (present | queued))
                    return false;

                if (Interlocked.CompareExchange(ref slot, old & ~queued, old) == old)
                {
                    Interlocked.Decrement(ref queuedCount);
                    return true;
                }
            }
        }

        public bool TryRemove(ulong cell, ref long count, ref long queuedCount)
        {
            (int word, int shift) = Locate(cell);
            ulong present = 1UL << shift;
            ulong queued = present << 1;

            ref ulong slot = ref Words[word];

            while (true)
            {
                ulong old = Volatile.Read(ref slot);

                if ((old & present) == 0)
                    return false;

                ulong next = old & ~(present | queued);

                if (Interlocked.CompareExchange(ref slot, next, old) == old)
                {
                    Interlocked.Decrement(ref count);

                    if ((old & queued) != 0)
                        Interlocked.Decrement(ref queuedCount);

                    return true;
                }
            }
        }

        public IEnumerable<ulong> Enumerate(ulong prefix, int shift)
        {
            for (int word = 0; word < Words.Length; word++)
            {
                ulong bits = Volatile.Read(ref Words[word]);

                if (_stateBits == 1)
                {
                    while (bits != 0)
                    {
                        int bit = BitOperations.TrailingZeroCount(bits);
                        yield return prefix | ((ulong)(word * 64 + bit) << shift);
                        bits &= bits - 1;
                    }
                }
                else
                {
                    // present 在偶数位；用掩码只取 present。
                    bits &= 0x5555555555555555UL;

                    while (bits != 0)
                    {
                        int bit = BitOperations.TrailingZeroCount(bits);
                        ulong cell = (ulong)(word * 32 + bit / 2);
                        yield return prefix | (cell << shift);
                        bits &= bits - 1;
                    }
                }
            }
        }
    }
}
