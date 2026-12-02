using ShapeEditor.Core.Config;
using System.Text;

namespace ShapeEditor.Core.Storage;

/// <summary>
/// 正式 ShapeSet bin 读取器。
/// 
/// 读取 header 后，可以：
/// - ReadAll 顺序读完整集合
/// - ReadBatches 按批读取
///
/// <para>
/// 还可以「跳过前 N 条记录」：数据区是固定 8 字节记录，跳过直接用
/// <c>Seek(HeaderSize + N * 8)</c>，不会逐条读。断点续跑（探针 <c>--skip</c>）用它。
/// </para>
/// </summary>
public sealed class ShapeSetBinReader : IDisposable
{
    private readonly FileStream _stream;
    private readonly BinaryReader _reader;
    private bool _disposed;

    public ShapeSetHeader Header { get; }

    public ShapeConfig Config { get; }

    /// <summary>打开并从头读。</summary>
    public ShapeSetBinReader(string path)
        : this(path, 0)
    {
    }

    /// <summary>打开并跳过文件前 <paramref name="skipRecords"/> 条记录。</summary>
    public ShapeSetBinReader(
        string path,
        long skipRecords)
    {
        if (skipRecords < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(skipRecords),
                "跳过的记录数不能为负。");
        }

        _stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.SequentialScan);

        _reader = new BinaryReader(_stream);

        Header = ReadHeader(_reader);
        Config = new ShapeConfig(Header.Layer, Header.Part);

        SkippedRecords = Math.Min(skipRecords, Header.Count);

        if (SkippedRecords > 0)
        {
            _stream.Seek(
                ShapeSetHeader.HeaderSize + SkippedRecords * 8L,
                SeekOrigin.Begin);
        }
    }

    /// <summary>实际跳过的记录数（<c>min(skipRecords, Header.Count)</c>）。</summary>
    public long SkippedRecords { get; }

    /// <summary>跳过后还剩多少条。</summary>
    public long RemainingCount => Header.Count - SkippedRecords;

    private static ShapeSetHeader ReadHeader(BinaryReader reader)
    {
        byte[] magicBytes = reader.ReadBytes(8);
        string magic = Encoding.ASCII.GetString(magicBytes);

        if (magic != ShapeSetHeader.Magic)
            throw new InvalidDataException($"Invalid magic: {magic}");

        int version = reader.ReadInt32();
        int layer = reader.ReadInt32();
        int part = reader.ReadInt32();
        long count = reader.ReadInt64();
        var flags = (ShapeSetFlags)reader.ReadInt32();

        _ = reader.ReadInt32(); // reserved

        return new ShapeSetHeader(
            Version: version,
            Layer: layer,
            Part: part,
            Count: count,
            Flags: flags);
    }

    public IEnumerable<ulong> ReadAll()
    {
        for (long i = 0; i < RemainingCount; i++)
        {
            yield return _reader.ReadUInt64();
        }
    }

    /// <summary>
    /// 按批读取。
    /// 
    /// 注意：
    /// 每个 batch 都会分配一个新数组。
    /// 对验证和工具类流程来说，这种写法简单且安全。
    /// </summary>
    public IEnumerable<ulong[]> ReadBatches(int batchSize)
    {
        if (batchSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchSize));

        ulong[] buffer = new ulong[batchSize];
        int current = 0;

        for (long i = 0; i < RemainingCount; i++)
        {
            buffer[current++] = _reader.ReadUInt64();

            if (current == batchSize)
            {
                ulong[] batch = new ulong[current];
                Array.Copy(buffer, batch, current);

                yield return batch;
                current = 0;
            }
        }

        if (current > 0)
        {
            ulong[] batch = new ulong[current];
            Array.Copy(buffer, batch, current);

            yield return batch;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _reader.Dispose();
        _stream.Dispose();

        _disposed = true;
    }
}