using ShapeEditor.Core.Config;
using System.Text;

namespace ShapeEditor.Core.Storage;

/// <summary>
/// 正式 ShapeSet bin 写入器。
/// 
/// 与 Raw 文件不同，正式 bin 带 header，包含：
/// - Magic
/// - Version
/// - Layer
/// - Part
/// - Count
/// - Flags
/// </summary>
public sealed class ShapeSetBinWriter : IDisposable
{
    private readonly FileStream _stream;
    private readonly BinaryWriter _writer;
    private readonly ShapeConfig _config;
    private readonly ShapeSetFlags _flags;

    private long _count;
    private bool _disposed;

    public ShapeSetBinWriter(
        string path,
        ShapeConfig config,
        ShapeSetFlags flags)
    {
        _config = config;
        _flags = flags;

        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");

        _stream = new FileStream(
            path,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920);

        _writer = new BinaryWriter(_stream);

        WriteHeaderPlaceholder();
    }

    private void WriteHeaderPlaceholder()
    {
        _writer.Write(Encoding.ASCII.GetBytes(ShapeSetHeader.Magic)); // 8 bytes
        _writer.Write(1);                                             // version
        _writer.Write(_config.Layer);
        _writer.Write(_config.Part);
        _writer.Write(0L);                                            // count placeholder
        _writer.Write((int)_flags);
        _writer.Write(0);                                             // reserved
    }

    public void Write(ulong value)
    {
        _writer.Write(value);
        _count++;
    }

    public void WriteRange(IEnumerable<ulong> values)
    {
        foreach (ulong value in values)
        {
            _writer.Write(value);
            _count++;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _writer.Flush();

        // 回填 count。
        // Magic(8) + Version(4) + Layer(4) + Part(4) = 20
        _stream.Seek(8 + 4 + 4 + 4, SeekOrigin.Begin);
        _writer.Write(_count);

        _writer.Flush();
        _writer.Dispose();
        _stream.Dispose();

        _disposed = true;
    }
}