namespace ShapeEditor.Core.Search;

/// <summary>
/// 搜索输出文件路径。
/// 
/// 注意：
/// Core 搜索器本身不写文件。
/// 这个模型留给 App / Tools 在落盘后组织路径信息。
/// </summary>
public sealed class SearchOutputs
{
    public required string CornersPath { get; init; }

    public required string HalvesPath { get; init; }

    public required string UnswappableShapePath { get; init; }
}