using System.Collections;

namespace ShapeEditor.Core.Collections;

/// <summary>
/// 面向 ulong 的专用 HashSet。
/// 
/// 用途：
/// - 搜索阶段保存大规模 shape / queueSet / quarter / temp 集合
/// - 替代 HashSet&lt;ulong&gt;，降低内存开销
/// 
/// 实现：
/// - 开放寻址
/// - 线性探测
/// - 三态槽位：Empty / Occupied / Deleted
/// - 删除时留下 tombstone，后续 resize 会清理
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

    private const double MaxLoadFactor = 0.72;

    private ulong[] _keys;
    private byte[] _states;

    /// <summary>
    /// 当前有效元素数。
    /// </summary>
    private int _count;

    /// <summary>
    /// 已使用槽位数，包括 Occupied + Deleted。
    /// 达到阈值时需要 resize，以清理 Deleted 槽位。
    /// </summary>
    private int _used;

    private int _resizeThreshold;

    public int Count => _count;

    public int Capacity => _keys.Length;

    public ULongHashSet(int capacity = 16)
    {
        if (capacity < 4)
            capacity = 4;

        int size = PrimeHelper.GetPrime(capacity);

        _keys = new ulong[size];
        _states = new byte[size];
        _resizeThreshold = (int)(size * MaxLoadFactor);
    }

    public bool Add(ulong value)
    {
        if (_used >= _resizeThreshold)
        {
            Resize(PrimeHelper.GetPrime(_keys.Length * 2));
        }

        int index = FindSlotForAdd(value, out bool exists);

        if (exists)
            return false;

        if (_states[index] == Empty)
            _used++;

        _states[index] = Occupied;
        _keys[index] = value;
        _count++;

        return true;
    }

    public bool Contains(ulong value)
    {
        return FindSlot(value) >= 0;
    }

    public bool Remove(ulong value)
    {
        int index = FindSlot(value);

        if (index < 0)
            return false;

        _states[index] = Deleted;
        _count--;

        return true;
    }

    public void Clear()
    {
        Array.Clear(_keys);
        Array.Clear(_states);

        _count = 0;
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
        _used = 0;
        _resizeThreshold = (int)(newSize * MaxLoadFactor);

        for (int i = 0; i < oldKeys.Length; i++)
        {
            if (oldStates[i] == Occupied)
            {
                Add(oldKeys[i]);
            }
        }
    }

    private int FindSlot(ulong value)
    {
        int len = _keys.Length;
        int index = PositiveModulo(Hash(value), len);

        while (true)
        {
            byte state = _states[index];

            if (state == Empty)
                return -1;

            if (state == Occupied && _keys[index] == value)
                return index;

            index++;
            if (index == len)
                index = 0;
        }
    }

    private int FindSlotForAdd(ulong value, out bool exists)
    {
        int len = _keys.Length;
        int index = PositiveModulo(Hash(value), len);

        int firstDeleted = -1;

        while (true)
        {
            byte state = _states[index];

            if (state == Empty)
            {
                exists = false;
                return firstDeleted >= 0 ? firstDeleted : index;
            }

            if (state == Deleted)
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

    private static int PositiveModulo(int value, int mod)
    {
        int result = value % mod;
        return result < 0 ? result + mod : result;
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
                if (_set._states[_index] == Occupied)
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