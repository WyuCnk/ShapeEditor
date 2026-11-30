namespace ShapeEditor.Core.Storage;

/// <summary>
/// 原始无序图形集读取器。
/// 
/// 读取由 RawShapeSetWriter 写出的纯 ulong 流。
/// </summary>
public sealed class RawShapeSetReader : IDisposable
{
    private readonly FileStream _stream;
    private readonly BinaryReader _reader;
    private bool _disposed;

    public RawShapeSetReader(string path)
    {
        _stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.SequentialScan);

        _reader = new BinaryReader(_stream);
    }

    public IEnumerable<ulong> ReadAll()
    {
        while (_stream.Position < _stream.Length)
        {
            yield return _reader.ReadUInt64();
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