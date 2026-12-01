using ShapeEditor.Cli.Commands;
using ShapeEditor.Cli.Infrastructure;

namespace ShapeEditor.Cli;

/// <summary>
/// 命令注册表：name → ICommand。
///
/// 入口只负责四件事：
/// - 找到命令并交给它执行；
/// - --help 总帮助 / 命令帮助；
/// - Ctrl+C 取消（把 CancellationToken 传进命令）；
/// - 把异常翻译成退出码（1 = 参数/校验失败，2 = 内部异常）。
///
/// 不在这里写任何研究业务逻辑。
/// </summary>
public static class CommandRegistry
{
    private static readonly ICommand[] CommandArray =
    [
        new SearchCommand(),
        new SortCommand(),
        new CompareCommand(),
        new VerifyCommand(),
        new ExportCommand(),
    ];

    private static readonly Dictionary<string, ICommand> ByName =
        CommandArray.ToDictionary(
            command => command.Name,
            StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 控制台入口：安装 Ctrl+C 处理器后执行。
    /// </summary>
    public static int Run(string[] args)
    {
        using var cancellation = new CancellationTokenSource();

        ConsoleCancelEventHandler handler = (_, eventArgs) =>
        {
            if (cancellation.IsCancellationRequested)
            {
                // 第二次 Ctrl+C：不再拦截，直接强制终止。
                eventArgs.Cancel = false;
                return;
            }

            // 第一次 Ctrl+C：不立即杀进程，让 Core 在下一个检查点优雅退出，
            // 命令能打印已处理数量。
            eventArgs.Cancel = true;

            Console.Error.WriteLine();
            Console.Error.WriteLine(
                "已请求取消：在当前批次结束后退出（再按一次 Ctrl+C 可强制终止）。");

            cancellation.Cancel();
        };

        Console.CancelKeyPress += handler;

        try
        {
            return RunCore(args, Console.Out, Console.Error, cancellation.Token);
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }

    /// <summary>
    /// 可注入输出与取消令牌的入口，供命令级测试使用。
    /// </summary>
    public static int Run(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        return RunCore(args, output, error, cancellationToken);
    }

    private static int RunCore(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        ICommand? currentCommand = null;

        try
        {
            if (args is null || args.Length == 0)
            {
                WriteGeneralHelp(output);
                error.WriteLine("缺少命令。");
                return ExitCodes.Failure;
            }

            string commandName = args[0];

            if (IsHelpToken(commandName))
            {
                WriteGeneralHelp(output);
                return ExitCodes.Success;
            }

            if (!ByName.TryGetValue(commandName, out ICommand? command))
            {
                error.WriteLine($"未知命令：{commandName}");
                WriteGeneralHelp(error);
                return ExitCodes.Failure;
            }

            currentCommand = command;

            string[] rest = args.Length == 1 ? [] : args[1..];

            OptionSet options = OptionParser.Parse(rest, command.Options);

            if (options.HelpRequested)
            {
                WriteCommandHelp(command, output);
                return ExitCodes.Success;
            }

            return command.Execute(
                new CommandContext
                {
                    Options = options,
                    Output = output,
                    CancellationToken = cancellationToken,
                });
        }
        catch (CommandLineException exception)
        {
            error.WriteLine($"参数错误：{exception.Message}");

            if (currentCommand is not null)
                WriteCommandHelp(currentCommand, error);
            else
                WriteGeneralHelp(error);

            return ExitCodes.Failure;
        }
        catch (OperationCanceledException)
        {
            // 命令通常已经打印过“已处理多少条”；这里只兜底。
            error.WriteLine("已取消。");
            return ExitCodes.Failure;
        }
        catch (Exception exception)
        {
            error.WriteLine("内部异常：");
            error.WriteLine(exception.ToString());
            return ExitCodes.Internal;
        }
    }

    private static bool IsHelpToken(string token)
        => token is "--help" or "-h" or "help";

    private static void WriteGeneralHelp(TextWriter output)
    {
        output.WriteLine("ShapeEditor.Cli：Shapez2.Next 迁移后的研究命令行");
        output.WriteLine();
        output.WriteLine("用法:");
        output.WriteLine("  ShapeEditor.Cli <命令> [选项]");
        output.WriteLine("  ShapeEditor.Cli <命令> --help");
        output.WriteLine("  ShapeEditor.Cli --help");
        output.WriteLine();
        output.WriteLine("命令:");

        foreach (ICommand command in CommandArray)
        {
            output.WriteLine($"  {command.Name,-9} {command.Summary}");
        }

        output.WriteLine();
        output.WriteLine("全局选项:");
        output.WriteLine("  --help, -h   显示总帮助或某个命令的帮助");
        output.WriteLine();
        output.WriteLine("退出码: 0 成功；1 参数 / 校验失败（含用户取消）；2 内部异常");
    }

    private static void WriteCommandHelp(ICommand command, TextWriter output)
    {
        output.WriteLine($"用法: ShapeEditor.Cli {command.Usage}");
        output.WriteLine();
        output.WriteLine(command.Summary);

        if (!string.IsNullOrWhiteSpace(command.Notes))
        {
            output.WriteLine();
            output.WriteLine("说明:");
            output.WriteLine(command.Notes);
        }

        output.WriteLine();
        output.WriteLine("选项:");

        foreach (OptionDefinition option in command.Options)
        {
            output.WriteLine($"  {option.Display,-28} {option.Description}");
        }

        output.WriteLine($"  {"--help, -h",-28} 显示本命令帮助");
        output.WriteLine();
        output.WriteLine("退出码: 0 成功；1 参数 / 校验失败（含用户取消）；2 内部异常");
    }
}
