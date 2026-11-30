using ShapeEditor.Core.Research.Sets;

namespace ShapeEditor.Core.Research.Compare;

/// <summary>
/// 两个 ShapeSet / 两条有序流的纯内存比较服务。
///
/// 与旧项目 Tools/Compare 的区别：
/// - 不接收文件路径，不读写 bin；
/// - 集合版输入输出全是 ShapeSet；
/// - 有序流版只做双指针归并，不建 ShapeSet。
///
/// 落盘（OnlyA / OnlyB bin）由调用方用 Storage 完成。
/// </summary>
public static class ShapeSetComparer
{
    /// <summary>
    /// 集合版比较，返回 OnlyA / OnlyB 计数与差集。
    ///
    /// 空间 O(|OnlyA| + |OnlyB|)。
    /// </summary>
    public static ComparisonResult Compare(ShapeSet a, ShapeSet b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        if (ReferenceEquals(a, b))
        {
            return new ComparisonResult
            {
                OnlyA = ShapeSet.Empty,
                OnlyB = ShapeSet.Empty,
                OnlyACount = 0,
                OnlyBCount = 0,
                BothCount = a.Count,
            };
        }

        var onlyA = new List<ulong>();
        var onlyB = new List<ulong>();

        long both = 0;

        foreach (ulong value in a.StreamItems())
        {
            if (b.Contains(value))
                both++;
            else
                onlyA.Add(value);
        }

        foreach (ulong value in b.StreamItems())
        {
            if (!a.Contains(value))
                onlyB.Add(value);
        }

        return new ComparisonResult
        {
            OnlyA = new ShapeSet(onlyA),
            OnlyB = new ShapeSet(onlyB),
            OnlyACount = onlyA.Count,
            OnlyBCount = onlyB.Count,
            BothCount = both,
        };
    }

    /// <summary>
    /// 有序双流归并比较。
    ///
    /// 输入要求（文档契约）：
    /// - 两路都按 ulong 升序；
    /// - 可以分多个批次，但整个序列必须有序。
    ///
    /// 实现：
    /// - 双指针归并，只用两个批次游标；
    /// - 不建 ShapeSet，空间 O(1)（不含输入流自身的批次缓冲）；
    /// - 流内重复值按集合语义去重（防御性处理，正常 sorted bin 已唯一）。
    ///
    /// 若输入乱序，抛 InvalidOperationException。
    /// </summary>
    public static ComparisonResult MergeJoin(
        IEnumerable<ulong[]> a,
        IEnumerable<ulong[]> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        using var left = new BatchCursor(a, "a");
        using var right = new BatchCursor(b, "b");

        long onlyLeft = 0;
        long onlyRight = 0;
        long both = 0;

        bool hasLeft = left.MoveNext(out ulong leftValue);
        bool hasRight = right.MoveNext(out ulong rightValue);

        while (hasLeft && hasRight)
        {
            if (leftValue == rightValue)
            {
                both++;

                hasLeft = left.MoveNext(out leftValue);
                hasRight = right.MoveNext(out rightValue);
            }
            else if (leftValue < rightValue)
            {
                onlyLeft++;
                hasLeft = left.MoveNext(out leftValue);
            }
            else
            {
                onlyRight++;
                hasRight = right.MoveNext(out rightValue);
            }
        }

        while (hasLeft)
        {
            onlyLeft++;
            hasLeft = left.MoveNext(out leftValue);
        }

        while (hasRight)
        {
            onlyRight++;
            hasRight = right.MoveNext(out rightValue);
        }

        return new ComparisonResult
        {
            OnlyA = null,
            OnlyB = null,
            OnlyACount = onlyLeft,
            OnlyBCount = onlyRight,
            BothCount = both,
        };
    }

    /// <summary>
    /// 批次游标：把 IEnumerable&lt;ulong[]&gt; 压成一个逐值 MoveNext，
    /// 并对整个序列做升序/去重校验。
    /// </summary>
    private sealed class BatchCursor : IDisposable
    {
        private readonly IEnumerator<ulong[]> _enumerator;
        private readonly string _name;

        private ulong[] _batch = [];
        private int _index;
        private bool _hasBatch;
        private bool _hasLast;
        private ulong _last;
        private bool _finished;

        public BatchCursor(IEnumerable<ulong[]> batches, string name)
        {
            _enumerator = batches.GetEnumerator();
            _name = name;
        }

        public bool MoveNext(out ulong value)
        {
            while (true)
            {
                if (_hasBatch && _index < _batch.Length)
                {
                    ulong current = _batch[_index++];

                    if (_hasLast)
                    {
                        if (current < _last)
                        {
                            throw new InvalidOperationException(
                                $"MergeJoin 要求 {_name} 路升序：" +
                                $"{current:X16} 出现在 {_last:X16} 之后。");
                        }

                        if (current == _last)
                            continue;
                    }

                    _hasLast = true;
                    _last = current;
                    value = current;
                    return true;
                }

                if (_finished)
                {
                    value = 0;
                    return false;
                }

                if (!_enumerator.MoveNext())
                {
                    _finished = true;
                    value = 0;
                    return false;
                }

                _batch = _enumerator.Current
                    ?? throw new InvalidOperationException("批次流包含 null 批次。");
                _index = 0;
                _hasBatch = true;
            }
        }

        public void Dispose() => _enumerator.Dispose();
    }
}
