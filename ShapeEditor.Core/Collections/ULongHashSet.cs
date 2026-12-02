using System.Collections;

namespace ShapeEditor.Core.Collections;

/// <summary>
/// 面向 ulong 的专用 HashSet。
/// 
/// 用途：
/// - 搜索阶段保存大规模 shape / quarter / temp 集合
/// - 替代 HashSet&lt;ulong&gt;，降低内存开销
/// 
/// 实现：
/// - 开放寻址
/// - 线性探测
/// - 槽位状态：Empty / Occupied / Deleted，Occupied 上还可叠加 Queued 标记
/// - 删除时留下 tombstone，后续 resize 会清理
/// 
/// 关于 Queued 标记：
/// - 搜索器原来用独立的 ULongHashSet 记录「已入队」集合；
/// - 现在把该标记并入 _states 字节（第 3 位），省掉一整套 key/state 数组；
/// - 标记不影响探测、扩容与枚举顺序，只影响 QueuedCount / TryClearQueued。
/// 
/// 注意：
/// - 不线程安全
/// - 枚举期间不要修改集合
/// </summary>
public sealed class ULongHashSet : IEnumerable<ulong>
{
    private const byte Empty = 0;
    private const byte Occupied = 1;
    private const byte Deleted = 2;

    /// <summary>
    /// 低 2 位是槽位状态，第 3 位是 Queued 标记。
    /// </summary>
    private const byte StateMask = 0b0000_0011;
    private const byte QueuedFlag = 0b0000_0100;

    private const double MaxLoadFactor = 0.72;

    private ulong[] _keys;
    private byte[] _states;

    /// <summary>
    /// 当前有效元素数。
    /// </summary>
    private int _count;

    /// <summary>
    /// 带 Queued 标记的元素数。
    /// </summary>
    private int _queuedCount;

    /// <summary>
    /// 已使用槽位数，包括 Occupied + Deleted。
    /// 达到阈值时需要 resize，以清理 Deleted 槽位。
    /// </summary>
    private int _used;

    private int _resizeThreshold;

    /*
     * 快速取模：避免每次探测都做 32 位整数除法。
     *
     * len 固定时预计算 Lemire fastmod 参数：
     *   M = floor((2^64 - 1) / len) + 1
     *   (uint)( ((M * hash) 的低 64 位 * len) >> 64 ) == hash mod len   (hash 为无符号 32 位)
     *
     * Hash 的 int 结果按二进制位当作无符号数 u 时，u = h + 2^32（h < 0）；
     * 因此再减去 (2^32 mod len) 并归一到 [0, len) 即可得到与有符号 % 完全相同的结果。
     */
    private ulong _modMultiplier;
    private int _modAdjust;

    public int Count => _count;

    /// <summary>
    /// 带 Queued 标记的元素数（搜索器用它替代原来的 _queueSet.Count）。
    /// </summary>
    public int QueuedCount => _queuedCount;

    public int Capacity => _keys.Length;

    public ULongHashSet(int capacity = 16)
    {
        if (capacity < 4)
            capacity = 4;

        int size = PrimeHelper.GetPrime(capacity);

        _keys = new ulong[size];
        _states = new byte[size];
        _resizeThreshold = (int)(size * MaxLoadFactor);

        UpdateModuloState(size);
    }

    public bool Add(ulong value)
    {
        return Insert(value, queued: false) >= 0;
    }

    /// <summary>
    /// 插入并把槽位标记为 Queued。
    /// 已存在时返回 false，且不改动原有标记。
    /// </summary>
    public bool AddQueued(ulong value)
    {
        return Insert(value, queued: true) >= 0;
    }

    public bool Contains(ulong value)
    {
        return FindSlot(value) >= 0;
    }

    /// <summary>
    /// 若 value 存在且带 Queued 标记，则清除标记并返回 true。
    /// 不删除元素、不产生 tombstone。
    /// </summary>
    public bool TryClearQueued(ulong value)
    {
        int index = FindSlot(value);

        if (index < 0)
            return false;

        if ((_states[index] & QueuedFlag) == 0)
            return false;

        _states[index] = (byte)(_states[index] & ~QueuedFlag);
        _queuedCount--;

        return true;
    }

    /// <summary>
    /// 元素是否存在 Queued 标记。
    /// </summary>
    public bool IsQueued(ulong value)
    {
        int index = FindSlot(value);

        return index >= 0 && (_states[index] & QueuedFlag) != 0;
    }

    public bool Remove(ulong value)
    {
        int index = FindSlot(value);

        if (index < 0)
            return false;

        if ((_states[index] & QueuedFlag) != 0)
            _queuedCount--;

        _states[index] = Deleted;
        _count--;

        return true;
    }

    public void Clear()
    {
        Array.Clear(_keys);
        Array.Clear(_states);

        _count = 0;
        _queuedCount = 0;
        _used = 0;
    }

    /// <summary>
    /// 返回已使用槽位数量，包括 deleted tombstone。
    /// 主要用于调试哈希表状态。
    /// </summary>
    public int UsedCount()
    {
        return _used;
    }

    /// <summary>
    /// 粗略估算内部数组内存。
    /// 不包含对象头、数组头等 CLR 额外开销。
    /// </summary>
    public long EstimatedMemoryBytes()
    {
        return (long)_keys.Length * sizeof(ulong)
             + (long)_states.Length * sizeof(byte);
    }

    private void Resize(int newSize)
    {
        ulong[] oldKeys = _keys;
        byte[] oldStates = _states;

        _keys = new ulong[newSize];
        _states = new byte[newSize];

        _count = 0;
        _queuedCount = 0;
        _used = 0;
        _resizeThreshold = (int)(newSize * MaxLoadFactor);

        UpdateModuloState(newSize);

        /*
         * 按旧槽位顺序重新插入，保证最终槽位布局与原来的 Resize 完全一致；
         * 同时把 Queued 标记带过去（否则 _queueSet 的语义会丢失）。
         */
        for (int i = 0; i < oldKeys.Length; i++)
        {
            byte state = oldStates[i];

            if ((state & StateMask) == Occupied)
            {
                Insert(oldKeys[i], (state & QueuedFlag) != 0);
            }
        }
    }

    /// <summary>
    /// 插入元素；返回落点下标，已存在时返回 -1。
    /// </summary>
    private int Insert(ulong value, bool queued)
    {
        if (_used >= _resizeThreshold)
        {
            Resize(PrimeHelper.GetPrime(_keys.Length * 2));
        }

        int index = FindSlotForAdd(value, out bool exists);

        if (exists)
            return -1;

        if ((_states[index] & StateMask) == Empty)
            _used++;

        _states[index] = queued ? (byte)(Occupied | QueuedFlag) : Occupied;
        _keys[index] = value;
        _count++;

        if (queued)
            _queuedCount++;

        return index;
    }

    private int FindSlot(ulong value)
    {
        int len = _keys.Length;
        int index = IndexOf(Hash(value));

        while (true)
        {
            byte state = _states[index];

            if ((state & StateMask) == Empty)
                return -1;

            if ((state & StateMask) == Occupied && _keys[index] == value)
                return index;

            index++;
            if (index == len)
                index = 0;
        }
    }

    private int FindSlotForAdd(ulong value, out bool exists)
    {
        int len = _keys.Length;
        int index = IndexOf(Hash(value));

        int firstDeleted = -1;

        while (true)
        {
            byte state = _states[index];

            if ((state & StateMask) == Empty)
            {
                exists = false;
                return firstDeleted >= 0 ? firstDeleted : index;
            }

            if ((state & StateMask) == Deleted)
            {
                if (firstDeleted < 0)
                    firstDeleted = index;
            }
            else if (_keys[index] == value)
            {
                exists = true;
                return index;
            }

            index++;
            if (index == len)
                index = 0;
        }
    }

    /// <summary>
    /// 预计算 fastmod 参数。
    /// </summary>
    private void UpdateModuloState(int size)
    {
        uint divisor = (uint)size;

        _modMultiplier = ulong.MaxValue / divisor + 1;
        _modAdjust = (int)((1UL << 32) % divisor);
    }

    /// <summary>
    /// 与 PositiveModulo(Hash(value), len) 完全等价的快速取模。
    ///
    /// hash >= 0 时 (uint)hash == hash，直接取余即可；
    /// hash &lt; 0 时 (uint)hash == hash + 2^32，需要再减去 (2^32 mod len)。
    /// </summary>
    private int IndexOf(int hash)
    {
        uint unsigned = unchecked((uint)hash);

        ulong low = _modMultiplier * unsigned;
        int index = (int)((uint)(((UInt128)low * (uint)_keys.Length) >> 64));

        if (hash < 0)
            index -= _modAdjust;

        if (index < 0)
            index += _keys.Length;

        return index;
    }

    /// <summary>
    /// ulong 混合 hash。
    /// 类似 MurmurHash3 finalizer。
    /// </summary>
    private static int Hash(ulong value)
    {
        value ^= value >> 33;
        value *= 0xff51afd7ed558ccdUL;
        value ^= value >> 33;
        value *= 0xc4ceb9fe1a85ec53UL;
        value ^= value >> 33;

        return unchecked((int)value);
    }

    public Enumerator GetEnumerator() => new(this);

    IEnumerator<ulong> IEnumerable<ulong>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public struct Enumerator : IEnumerator<ulong>
    {
        private readonly ULongHashSet _set;
        private int _index;
        private ulong _current;

        internal Enumerator(ULongHashSet set)
        {
            _set = set;
            _index = -1;
            _current = default;
        }

        public ulong Current => _current;

        object IEnumerator.Current => _current;

        public bool MoveNext()
        {
            while (++_index < _set._keys.Length)
            {
                if ((_set._states[_index] & StateMask) == Occupied)
                {
                    _current = _set._keys[_index];
                    return true;
                }
            }

            return false;
        }

        public void Reset()
        {
            _index = -1;
            _current = default;
        }

        public void Dispose()
        {
        }
    }
}
