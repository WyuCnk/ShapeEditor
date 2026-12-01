namespace ShapeEditor.Cli.Infrastructure;

/// <summary>
/// 进程退出码约定（任务书要求）：
/// 0 = 成功；1 = 参数 / 校验失败（含用户取消）；2 = 内部异常。
/// </summary>
public static class ExitCodes
{
    public const int Success = 0;

    public const int Failure = 1;

    public const int Internal = 2;
}

/// <summary>
/// 一个 CLI 子命令。
///
/// 设计原则：
/// - 命令类只做「解析参数 → 调 Core 服务 → 打印结果」；
/// - 搜索 / 集合 / 比较 / 校验 / 存储的语义全部在 Core，命令里不重写；
/// - 每个命令自带选项声明，CommandRegistry 据此生成 --help。
/// </summary>
public interface ICommand
{
    /// <summary>
    /// 命令名（小写，不带前缀）。
    /// </summary>
    string Name { get; }

    /// <summary>
    /// 一行简介，用于总帮助。
    /// </summary>
    string Summary { get; }

    /// <summary>
    /// 用法示例，例如 "search --layer 4 --part 4 --dataset grouped --out data/p4_l4"。
    /// </summary>
    string Usage { get; }

    /// <summary>
    /// 命令支持的选项（--help 由 CommandRegistry 统一补充）。
    /// </summary>
    IReadOnlyList<OptionDefinition> Options { get; }

    /// <summary>
    /// 额外说明；为 null 时不打印。
    /// </summary>
    string? Notes => null;

    /// <summary>
    /// 执行命令并返回退出码。
    /// </summary>
    int Execute(CommandContext context);
}

/// <summary>
/// 命令执行上下文。
///
/// 输出走 TextWriter 而不是直接 Console，方便命令级测试捕获输出；
/// 取消令牌统一由 CommandRegistry 提供（Ctrl+C 或测试注入）。
/// </summary>
public sealed class CommandContext
{
    public required OptionSet Options { get; init; }

    public required TextWriter Output { get; init; }

    public required CancellationToken CancellationToken { get; init; }
}
