using ShapeEditor.Core.Config;
using ShapeEditor.Core.Search;

namespace ShapeEditor.Cli.Infrastructure;

/// <summary>
/// 多个命令共用的参数校验。所有错误都抛 <see cref="CommandLineException"/>，
/// 由 CommandRegistry 统一按“参数 / 校验失败”处理。
/// </summary>
internal static class CommandArguments
{
    /// <summary>
    /// 解析数据集名（大小写不敏感）。
    /// </summary>
    public static SearchDataset ParseDataset(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return SearchDataset.Grouped;

        return text.Trim().ToLowerInvariant() switch
        {
            "grouped" => SearchDataset.Grouped,
            "simplified" => SearchDataset.Simplified,
            _ => throw new CommandLineException(
                $"未知数据集“{text}”；可用值：grouped、simplified。"),
        };
    }

    /// <summary>
    /// 校验输入文件存在，返回原路径（便于日志里保留用户写法）。
    /// </summary>
    public static string RequireExistingFile(string path, string optionName)
    {
        if (!File.Exists(path))
        {
            throw new CommandLineException(
                $"文件不存在（--{optionName}）：{path}");
        }

        return path;
    }

    /// <summary>
    /// 校验输入目录存在，返回原路径。
    /// </summary>
    public static string RequireExistingDirectory(string path, string optionName)
    {
        if (!Directory.Exists(path))
        {
            throw new CommandLineException(
                $"目录不存在（--{optionName}）：{path}");
        }

        return path;
    }

    /// <summary>
    /// 图形配置的显示名。
    ///
    /// 约定：象限数在前、层数在后，例如 Part=4 / Layer=5 写作 4q5l；
    /// 不能直接用 "{layer}q{part}l"（会写成 5q4l）。
    /// </summary>
    public static string FormatConfig(int layer, int part)
        => $"{part}q{layer}l（{layer} 层 × {part} 象限）";

    /// <summary>
    /// 构造 ShapeConfig，并把 Core 的尺寸异常翻译成参数错误。
    /// </summary>
    public static ShapeConfig CreateConfig(int layer, int part)
    {
        try
        {
            return new ShapeConfig(layer, part);
        }
        catch (ArgumentException exception)
        {
            throw new CommandLineException(
                $"无效的图形尺寸 {layer}q{part}l：{exception.Message}");
        }
    }

    /// <summary>
    /// 解析正数选项；&lt;= 0 时报错。
    /// </summary>
    public static long RequirePositive(OptionSet options, string name, long fallback)
    {
        long value = options.GetLong(name, fallback);

        if (value <= 0)
            throw new CommandLineException($"参数 --{name} 必须大于 0。");

        return value;
    }
}
