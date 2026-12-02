using ShapeEditor.Core.Config;

namespace ShapeEditor.Core.Storage;

/// <summary>
/// ShapeSet 存储的便捷入口。
///
/// P0 已有 ShapeSetBinReader/Writer；这里只加“按批流式读”的外观：
/// - OpenBatches：返回 header + 可枚举批次，适合 using；
/// - StreamBatches：out header 的便捷版，内部仍持有 reader，必须把序列枚举完。
///
/// 批次是 ulong[]，每批最多 batchSize 个；最后一批可能更短。
/// 读取顺序与文件中的 ulong 序列完全一致。
/// </summary>
public static class ShapeSetStore
{
    /// <summary>
    /// 打开一个 bin，返回 header 和可枚举批次。
    /// 调用方负责 Dispose；Dispose 前可以只消费部分批次。
    ///
    /// <para><paramref name="skipRecords"/> &gt; 0 时跳过文件前这么多条记录
    /// （直接定位到 <c>HeaderSize + N * 8</c>，不逐条读），用于断点续跑。</para>
    /// </summary>
    public static ShapeSetBatchStream OpenBatches(
        string path,
        int batchSize = 65_536,
        long skipRecords = 0)
    {
        if (batchSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchSize));

        if (skipRecords < 0)
            throw new ArgumentOutOfRangeException(nameof(skipRecords));

        return new ShapeSetBatchStream(path, batchSize, skipRecords);
    }

    /// <summary>
    /// 便捷版：立即读出 header，返回批次序列。
    ///
    /// 注意：
    /// - header 在调用时就已经可用；
    /// - 返回的序列内部持有 reader，必须把序列枚举到结束（或异常退出），
    ///   否则文件句柄要等 GC 才释放。需要提前停止时请用 OpenBatches。
    /// </summary>
    public static IEnumerable<ulong[]> StreamBatches(
        string path,
        int batchSize,
        out ShapeSetHeader header)
    {
        if (batchSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchSize));

        var reader = new ShapeSetBinReader(path);

        header = reader.Header;

        return EnumerateAndDispose(reader, batchSize);
    }

    private static IEnumerable<ulong[]> EnumerateAndDispose(
        ShapeSetBinReader reader,
        int batchSize)
    {
        using (reader)
        {
            foreach (ulong[] batch in reader.ReadBatches(batchSize))
                yield return batch;
        }
    }
}

/// <summary>
/// 已打开的 ShapeSet 批次流。
///
/// Header / Config 在构造时读出；Batches 每次枚举都会从当前文件位置继续，
/// 通常只枚举一次。
/// </summary>
public sealed class ShapeSetBatchStream : IDisposable
{
    private readonly ShapeSetBinReader _reader;
    private readonly int _batchSize;
    private bool _disposed;

    internal ShapeSetBatchStream(string path, int batchSize)
        : this(path, batchSize, 0)
    {
    }

    internal ShapeSetBatchStream(
        string path,
        int batchSize,
        long skipRecords)
    {
        _reader = new ShapeSetBinReader(path, skipRecords);
        _batchSize = batchSize;
    }

    public ShapeSetHeader Header => _reader.Header;

    public ShapeConfig Config => _reader.Config;

    public int BatchSize => _batchSize;

    /// <summary>已跳过的记录数（0 表示从头读）。</summary>
    public long SkippedRecords => _reader.SkippedRecords;

    /// <summary>跳过之后还剩多少条记录。</summary>
    public long RemainingCount => _reader.RemainingCount;

    public IEnumerable<ulong[]> Batches
    {
        get
        {
            ThrowIfDisposed();

            foreach (ulong[] batch in _reader.ReadBatches(_batchSize))
                yield return batch;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _reader.Dispose();
        _disposed = true;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(ShapeSetBatchStream));
    }
}
