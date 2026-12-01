using ShapeEditor.Core.Search;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Cli;

/// <summary>
/// 磁盘布局与文件命名。
///
/// 设计文档 §4 要求「路径只在 CLI 层」：Core 的服务只认识 ShapeSet，
/// 旧项目的 data/p4_l4/grouped/... 约定集中在这里，避免散落在命令里。
///
/// 命名与格式必须与旧项目一致（P0 的 ShapeSetStore / RawShapeSetWriter 已保证）：
///   corners-raw.bin / halves-raw.bin / shapes-raw.bin
///   corners.bin / halves.bin / unswappable-shapes.bin
/// </summary>
public static class DataLayout
{
    public const string CornersRawFileName = "corners-raw.bin";

    public const string HalvesRawFileName = "halves-raw.bin";

    public const string ShapesRawFileName = "shapes-raw.bin";

    public const string CornersBinFileName = "corners.bin";

    public const string HalvesBinFileName = "halves.bin";

    public const string UnswappableShapesBinFileName = "unswappable-shapes.bin";

    /// <summary>
    /// 搜索写出的 6 个文件（顺序固定，便于日志与验收）。
    /// </summary>
    public static readonly string[] SearchFileNames =
    [
        CornersRawFileName,
        HalvesRawFileName,
        ShapesRawFileName,
        CornersBinFileName,
        HalvesBinFileName,
        UnswappableShapesBinFileName,
    ];

    /// <summary>
    /// 数据集子目录名，与旧项目 AppPaths 一致。
    /// </summary>
    public static string DatasetDirectoryName(SearchDataset dataset) => dataset switch
    {
        SearchDataset.Grouped => "grouped",
        SearchDataset.Simplified => "simplified",
        _ => throw new ArgumentOutOfRangeException(nameof(dataset), dataset, "未知的数据集。"),
    };

    /// <summary>
    /// 搜索输出目录：--out 给的是根目录，实际写到 &lt;out&gt;/&lt;dataset&gt;/。
    /// </summary>
    public static string SearchOutputDirectory(string outputRoot, SearchDataset dataset)
    {
        if (string.IsNullOrWhiteSpace(outputRoot))
            throw new ArgumentException("输出目录不能为空。", nameof(outputRoot));

        return Path.Combine(outputRoot, DatasetDirectoryName(dataset));
    }

    /// <summary>
    /// 正式 bin 的 flags。
    ///
    /// 旧项目 grouped-sort 的元信息约定：
    /// - corners.bin / halves.bin：Sorted | Unique；
    /// - unswappable-shapes.bin：再带 EquivalentNormalized | OnlyCrystal。
    ///
    /// 注意：OnlyCrystal 在旧项目里只是元信息，并不做过滤；
    /// 这里也不过滤，只负责把 header 写对（否则无法与旧文件逐字节相同）。
    /// </summary>
    public static ShapeSetFlags SortedFlagsForOutput(string outputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        ShapeSetFlags flags = ShapeSetFlags.Sorted | ShapeSetFlags.Unique;

        if (string.Equals(
                Path.GetFileName(outputPath),
                UnswappableShapesBinFileName,
                StringComparison.OrdinalIgnoreCase))
        {
            flags |= ShapeSetFlags.EquivalentNormalized | ShapeSetFlags.OnlyCrystal;
        }

        return flags;
    }
}
