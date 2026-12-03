using System.Collections;

namespace ShapeEditor.Core.Collections;

/// <summary>
/// 面向 ulong -> long 的专用字典。
/// 
/// 用途：
/// - 搜索阶段保存 halfValue -> halfIndex
/// - 替代 Dictionary&lt;ulong, long&gt;
/// 
/// 实现和 ULongHashSet 基本一致：
/// - 开放寻址
/// - 线性探测
/// - Empty / Occupied / Deleted 三态
/// 
/// 注意：
/// - 不线程安全
/// - 枚举期间不要修改集合
/// </summary>
public sealed class ULongLongMap : IEnumerable<KeyValuePair<ulong, long>>
{
    private const byte Empty = 0;
    private const byte Occupied = 1;
    private const byte Deleted = 2;

    private const double MaxLoadFactor = 0.72;

    private ulong[] _keys;
    private long[] _values;
    private byte[] _states;

    private int _count;
    private int _used;
    private int _resizeThreshold;

    /*
     * 快速取模参数，含义与 ULongHashSet 相同（Lemire fastmod）。
     */
    private ulong _modMultiplier;
    private int _modAdjust;

    public int Count => _count;

    public int Capacity => _keys.Length;

    public ULongLongMap(int capacity = 16)
    {
        if (capacity < 4)
            capacity = 4;

        int size = PrimeHelper.GetPrime(capacity);

        _keys = new ulong[size];
        _values = new long[size];
        _states = new byte[size];

        _resizeThreshold = (int)(size * MaxLoadFactor);

        UpdateModuloState(size);
    }

    public void Add(ulong key, long value)
    {
        if (_used >= _resizeThreshold)
        {
            Resize(PrimeHelper.GetPrime(_keys.Length * 2));
        }

        int index = FindSlotForAdd(key, out bool exists);

        if (exists)
            throw new InvalidOperationException("An element with the same key already exists.");

        if (_states[index] == Empty)
            _used++;

        _states[index] = Occupied;
        _keys[index] = key;
        _values[index] = value;
        _count++;
    }

    public bool TryAdd(ulong key, long value)
    {
        if (_used >= _resizeThreshold)
        {
            Resize(PrimeHelper.GetPrime(_keys.Length * 2));
        }

        int index = FindSlotForAdd(key, out bool exists);

        if (exists)
            return false;

        if (_states[index] == Empty)
            _used++;

        _states[index] = Occupied;
        _keys[index] = key;
        _values[index] = value;
        _count++;

        return true;
    }

    /// <summary>
    /// 设置 key 对应值。
    /// key 存在则覆盖，不存在则新增。
    /// </summary>
    public void Set(ulong key, long value)
    {
        if (_used >= _resizeThreshold)
        {
            Resize(PrimeHelper.GetPrime(_keys.Length * 2));
        }

        int index = FindSlotForAdd(key, out bool exists);

        if (exists)
        {
            _values[index] = value;
            return;
        }

        if (_states[index] == Empty)
            _used++;

        _states[index] = Occupied;
        _keys[index] = key;
        _values[index] = value;
        _count++;
    }

    public bool ContainsKey(ulong key)
    {
        return FindSlot(key) >= 0;
    }

    public bool TryGetValue(ulong key, out long value)
    {
        int index = FindSlot(key);

        if (index >= 0)
        {
            value = _values[index];
            return true;
        }

        value = default;
        return false;
    }

    public bool Remove(ulong key)
    {
        int index = FindSlot(key);

        if (index < 0)
            return false;

        _states[index] = Deleted;
        _count--;

        return true;
    }

    public void Clear()
    {
        Array.Clear(_keys);
        Array.Clear(_values);
        Array.Clear(_states);

        _count = 0;
        _used = 0;
    }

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
             + (long)_values.Length * sizeof(long)
             + (long)_states.Length * sizeof(byte);
    }

    private void Resize(int newSize)
    {
        ulong[] oldKeys = _keys;
        long[] oldValues = _values;
        byte[] oldStates = _states;

        _keys = new ulong[newSize];
        _values = new long[newSize];
        _states = new byte[newSize];

        _count = 0;
        _used = 0;
        _resizeThreshold = (int)(newSize * MaxLoadFactor);

        UpdateModuloState(newSize);

        for (int i = 0; i < oldKeys.Length; i++)
        {
            if (oldStates[i] == Occupied)
            {
                Add(oldKeys[i], oldValues[i]);
            }
        }
    }

    private int FindSlot(ulong key)
    {
        int len = _keys.Length;
        int index = IndexOf(Hash(key));

        while (true)
        {
            // Volatile 读保证在混合读写场景下也能看到完整发布（与位集并行路径配合）。
            byte state = Volatile.Read(ref _states[index]);

            if (state == Empty)
                return -1;

            if (state == Occupied && Volatile.Read(ref _keys[index]) == key)
                return index;

            index++;
            if (index == len)
                index = 0;
        }
    }

    private int FindSlotForAdd(ulong key, out bool exists)
    {
        int len = _keys.Length;
        int index = IndexOf(Hash(key));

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
            else if (_keys[index] == key)
            {
                exists = true;
                return index;
            }

            index++;
            if (index == len)
                index = 0;
        }
    }

    private void UpdateModuloState(int size)
    {
        uint divisor = (uint)size;

        _modMultiplier = ulong.MaxValue / divisor + 1;
        _modAdjust = (int)((1UL << 32) % divisor);
    }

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

    IEnumerator<KeyValuePair<ulong, long>> IEnumerable<KeyValuePair<ulong, long>>.GetEnumerator()
        => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator()
        => GetEnumerator();

    public struct Enumerator : IEnumerator<KeyValuePair<ulong, long>>
    {
        private readonly ULongLongMap _map;
        private int _index;
        private KeyValuePair<ulong, long> _current;

        internal Enumerator(ULongLongMap map)
        {
            _map = map;
            _index = -1;
            _current = default;
        }

        public KeyValuePair<ulong, long> Current => _current;

        object IEnumerator.Current => _current;

        public bool MoveNext()
        {
            while (++_index < _map._keys.Length)
            {
                if (_map._states[_index] == Occupied)
                {
                    _current = new KeyValuePair<ulong, long>(
                        _map._keys[_index],
                        _map._values[_index]);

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