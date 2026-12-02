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

    /// <summary>
    /// 文件头固定长度（字节）：Magic 8 + Version 4 + Layer 4 + Part 4 + Count 8 + Flags 4 + Reserved 4。
    ///
    /// <para>数据区从 <c>HeaderSize</c> 开始，每条记录固定 8 字节，
    /// 所以「跳过前 N 条」可以直接 <c>Seek(HeaderSize + N * 8)</c>，不必逐条读。</para>
    /// </summary>
    public const int HeaderSize = 36;
}