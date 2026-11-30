using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Collections;
using ShapeEditor.Core.Config;

namespace ShapeEditor.Core.Research.Sets;

/// <summary>
/// 一等公民的图形集合：只认识 ulong 位编码，不认识文件路径。
///
/// 语义：
/// - <b>不可变</b>。所有集合运算都返回新对象，入参不会被修改。
/// - 元素唯一；构造时自动去重。
/// - 普通集合以 <see cref="ULongHashSet"/> 为底层，枚举顺序不保证。
/// - 搜索/排序结果可以走内部的有序数组后端，用来保持旧项目的 raw 文件顺序；
///   这种后端只由 Core 内部创建，外部无法构造。
/// - <see cref="Stream"/> 是批量流式消费入口（每批 ulong[]），不会复制整个集合；
///   需要逐条时用 <see cref="StreamItems"/>。
///
/// 注意：
/// 本类型没有文件 IO；bin 读写由 ShapeSetStore / Storage 负责。
/// </summary>
public sealed class ShapeSet : IReadOnlyCollection<ulong>
{
    private static readonly ShapeSet EmptyInstance = new([], isSorted: true);

    private readonly ULongHashSet? _hash;
    private readonly ulong[]? _values;
    private readonly bool _isSorted;

    /// <summary>
    /// 空集合（单例）。对空集合做 Union/Difference 时可能直接返回它。
    /// </summary>
    public static ShapeSet Empty => EmptyInstance;

    /// <summary>
    /// 从任意序列构造集合，重复值会被去掉。
    /// 输入数量已知时会预分配哈希容量，避免反复扩容。
    /// </summary>
    public ShapeSet(IEnumerable<ulong> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        int capacity = values is ICollection<ulong> collection
            ? collection.Count
            : 16;

        var set = new ULongHashSet(capacity);

        foreach (ulong value in values)
        {
            set.Add(value);
        }

        _hash = set;
    }

    /// <summary>
    /// 内部构造：接管一个已经填好的哈希集合。
    ///
    /// 调用方必须保证此后不再修改 set（搜索器在 Run 返回后不再写入结果集合）。
    /// </summary>
    internal static ShapeSet FromOwnedHashSet(ULongHashSet set)
    {
        ArgumentNullException.ThrowIfNull(set);

        if (set.Count == 0)
            return EmptyInstance;

        return new ShapeSet(set);
    }

    /// <summary>
    /// 内部构造：保留给定顺序（可能未排序）。
    ///
    /// 旧项目的 halves 结果是一个 List，raw 文件按插入顺序写出。
    /// 这里复制成数组以维持不可变语义，同时保住枚举顺序。
    /// </summary>
    internal static ShapeSet FromOrderedValues(IEnumerable<ulong> values, bool isSorted)
    {
        ArgumentNullException.ThrowIfNull(values);

        ulong[] array = values as ulong[] ?? values.ToArray();

        if (array.Length == 0)
            return EmptyInstance;

        return new ShapeSet(array.ToArray(), isSorted);
    }

    /// <summary>
    /// 便捷构造：显式列出一批值。
    /// </summary>
    public static ShapeSet Of(params ulong[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new ShapeSet(values);
    }

    private ShapeSet(ULongHashSet hash)
    {
        _hash = hash;
    }

    private ShapeSet(ulong[] values, bool isSorted)
    {
        _values = values;
        _isSorted = isSorted;
    }

    /// <summary>
    /// 元素个数。
    /// </summary>
    public int Count => _hash?.Count ?? _values!.Length;

    /// <summary>
    /// 是否包含某个值。
    ///
    /// 哈希后端 O(1)；有序数组后端 O(log n)；搜索器保留的未排序 halves 后端 O(n)。
    /// </summary>
    public bool Contains(ulong value)
    {
        if (_hash is not null)
            return _hash.Contains(value);

        ulong[] values = _values!;

        if (_isSorted)
            return Array.BinarySearch(values, value) >= 0;

        foreach (ulong current in values)
        {
            if (current == value)
                return true;
        }

        return false;
    }

    /// <summary>
    /// 并集。不修改任何入参。
    /// </summary>
    public ShapeSet Union(ShapeSet other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (other.Count == 0)
            return this;

        if (Count == 0)
            return other;

        var result = new ULongHashSet(Count + other.Count);

        foreach (ulong value in this)
            result.Add(value);

        foreach (ulong value in other)
            result.Add(value);

        return FromOwnedHashSet(result);
    }

    /// <summary>
    /// 差集：属于当前集合、但不属于 other 的值。
    /// </summary>
    public ShapeSet Difference(ShapeSet other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (other.Count == 0)
            return this;

        if (Count == 0)
            return EmptyInstance;

        var result = new ULongHashSet(Count);

        foreach (ulong value in this)
        {
            if (!other.Contains(value))
                result.Add(value);
        }

        return FromOwnedHashSet(result);
    }

    /// <summary>
    /// 交集。不修改任何入参。
    /// </summary>
    public ShapeSet Intersect(ShapeSet other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (Count == 0 || other.Count == 0)
            return EmptyInstance;

        // 从较小的集合开始遍历，降低哈希查询次数。
        ShapeSet smaller = Count <= other.Count ? this : other;
        ShapeSet larger = ReferenceEquals(smaller, this) ? other : this;

        var result = new ULongHashSet(smaller.Count);

        foreach (ulong value in smaller)
        {
            if (larger.Contains(value))
                result.Add(value);
        }

        return FromOwnedHashSet(result);
    }

    /// <summary>
    /// 等价归一化：把每个图形映射到它在旋转变体中的最小 ulong。
    ///
    /// 与旧项目 ShapeValueOps.EquivalentShapeValue 完全一致：
    /// 旧实现的“旋转”实际是 4 个旋转 × 2 个镜像（水平翻转）里取最小，
    /// 所以同一图形的旋转和镜像都会归到同一个值。
    ///
    /// 先按 config 的 TotalMask 截断高位：ulong 高 32 位不属于 4q4l 图形。
    /// </summary>
    public ShapeSet Normalize(ShapeConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (Count == 0)
            return EmptyInstance;

        var masks = new ShapeMasks(config);
        var result = new ULongHashSet(Count);

        foreach (ulong value in this)
        {
            ulong masked = value & masks.TotalMask;

            result.Add(
                ShapeValueOps.EquivalentShapeValue(
                    masked,
                    config,
                    masks));
        }

        return FromOwnedHashSet(result);
    }

    /// <summary>
    /// 排序并去重，返回升序集合。
    ///
    /// 旧项目 ShapeSetSorter 就是 Sort + 去重后写 bin；
    /// 这里返回新的 ShapeSet，落盘仍由 Storage 负责。
    /// </summary>
    public ShapeSet Sort()
    {
        if (Count == 0)
            return EmptyInstance;

        if (_isSorted && _hash is null)
            return this;

        ulong[] values = ToArray();

        Array.Sort(values);

        int unique = 0;

        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0 && values[i] == values[i - 1])
                continue;

            values[unique++] = values[i];
        }

        if (unique != values.Length)
            Array.Resize(ref values, unique);

        return new ShapeSet(values, isSorted: true);
    }

    /// <summary>
    /// 流式枚举，供 2.5 亿级集合消费。
    ///
    /// 返回的是批次（默认每批 65,536 个 ulong），不是逐条 yield：
    /// 2.5 亿次 MoveNext 的接口开销很可观，批次能把热路径压到数组循环。
    /// 不会复制整个底层集合；最后一批可能小于 batchSize。
    /// 调用方可以随时停止枚举。
    /// </summary>
    public IEnumerable<ulong[]> Stream(int batchSize = 65_536)
    {
        if (batchSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchSize));

        if (_hash is not null)
        {
            ulong[] buffer = new ulong[batchSize];
            int count = 0;

            foreach (ulong value in _hash)
            {
                buffer[count++] = value;

                if (count == batchSize)
                {
                    yield return buffer;

                    buffer = new ulong[batchSize];
                    count = 0;
                }
            }

            if (count > 0)
            {
                Array.Resize(ref buffer, count);
                yield return buffer;
            }

            yield break;
        }

        ulong[] values = _values!;

        for (int offset = 0; offset < values.Length; offset += batchSize)
        {
            int length = Math.Min(batchSize, values.Length - offset);
            var batch = new ulong[length];

            Array.Copy(values, offset, batch, 0, length);

            yield return batch;
        }
    }

    /// <summary>
    /// 逐条枚举。只用于小集合或必须逐项处理的调用方；
    /// 大集合优先用 <see cref="Stream"/> 的批次接口。
    /// </summary>
    public IEnumerable<ulong> StreamItems()
    {
        if (_hash is not null)
        {
            foreach (ulong value in _hash)
                yield return value;

            yield break;
        }

        foreach (ulong value in _values!)
            yield return value;
    }

    /// <summary>
    /// 复制成数组。返回的数组归调用方所有。
    /// </summary>
    public ulong[] ToArray()
    {
        if (_hash is null)
            return _values!.ToArray();

        var result = new ulong[_hash.Count];
        int index = 0;

        foreach (ulong value in _hash)
            result[index++] = value;

        return result;
    }

    public IEnumerator<ulong> GetEnumerator()
    {
        if (_hash is not null)
            return _hash.GetEnumerator();

        return ((IEnumerable<ulong>)_values!).GetEnumerator();
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
        => GetEnumerator();

    public override string ToString() => $"ShapeSet({Count})";
}
