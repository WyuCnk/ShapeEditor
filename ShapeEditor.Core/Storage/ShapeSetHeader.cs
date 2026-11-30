namespace ShapeEditor.Core.Storage;

/// <summary>
/// ShapeSet 正式 bin 文件头。
/// 
/// 文件格式：
/// 
/// Magic      8 bytes   "SZ2SET01"
/// Version    int32
/// Layer      int32
/// Part       int32
/// Count      int64
/// Flags      int32
/// Reserved   int32
/// Data       Count * UInt64
/// </summary>
public sealed record ShapeSetHeader(
    int Version,
    int Layer,
    int Part,
    long Count,
    ShapeSetFlags Flags)
{
    public const string Magic = "SZ2SET01";
}