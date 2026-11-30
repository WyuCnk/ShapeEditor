using ShapeEditor.Core.Config;

namespace ShapeEditor.Core.Storage;

/// <summary>
/// ShapeSet 排序工具。
/// 
/// 第一版采用内存排序：
/// - 读取 raw ulong
/// - Sort
/// - 去重
/// - 写正式 ShapeSet bin
/// 
/// 搜索阶段和排序阶段分离，
/// 所以这里的内存峰值不会和搜索阶段叠加。
/// </summary>
public static class ShapeSetSorter
{
    public static void SortRawToBin(
        string rawPath,
        string outputPath,
        ShapeConfig config,
        ShapeSetFlags flags)
    {
        List<ulong> values;

        using (var reader = new RawShapeSetReader(rawPath))
        {
            values = reader.ReadAll().ToList();
        }

        values.Sort();

        using var writer = new ShapeSetBinWriter(outputPath, config, flags);

        ulong? last = null;

        foreach (ulong value in values)
        {
            if (last.HasValue && last.Value == value)
                continue;

            writer.Write(value);
            last = value;
        }
    }
}