namespace ShapeEditor.Core.Storage;

/// <summary>
/// 原始无序图形集写入器。
/// 
/// Raw 文件特点：
/// - 不写 header
/// - 仅顺序写 ulong
/// - 不保证排序
/// - 不保证唯一
/// 
/// 用途：
/// - 搜索阶段快速落盘
/// - 后续由 ShapeSetSorter 排序、去重、转正式 bin
/// </summary>
public sealed class RawShapeSetWriter : IDisposable
{
    private readonly FileStream _stream;
    private readonly BinaryWriter _writer;
    private bool _disposed;

    public RawShapeSetWriter(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");

        _stream = new FileStream(
            path,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920);

        _writer = new BinaryWriter(_stream);
    }

    public void Write(ulong value)
    {
        _writer.Write(value);
    }

    public void WriteRange(IEnumerable<ulong> values)
    {
        foreach (ulong value in values)
        {
            _writer.Write(value);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _writer.Dispose();
        _stream.Dispose();

        _disposed = true;
    }
}