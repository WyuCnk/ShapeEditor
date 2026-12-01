using System.Globalization;

namespace ShapeEditor.Cli.Infrastructure;

/// <summary>
/// 一个命令行选项的声明。
///
/// 只支持长选项：
/// - 取值：--layer 4 / --out=path
/// - 开关：--allow-huge
/// </summary>
public sealed class OptionDefinition
{
    public OptionDefinition(
        string name,
        bool takesValue,
        string description,
        string? valueName = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("选项名不能为空。", nameof(name));

        if (name.StartsWith('-'))
            throw new ArgumentException("选项名不要带横线前缀。", nameof(name));

        ArgumentNullException.ThrowIfNull(description);

        Name = name;
        TakesValue = takesValue;
        Description = description;
        ValueName = valueName;
    }

    /// <summary>
    /// 不含 "--" 的选项名，例如 layer。
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// 是否需要跟一个值。
    /// </summary>
    public bool TakesValue { get; }

    public string Description { get; }

    /// <summary>
    /// 值的占位名，例如 N / DIR / PATH；仅用于帮助显示。
    /// </summary>
    public string? ValueName { get; }

    /// <summary>
    /// 帮助里的显示形式。
    /// </summary>
    public string Display => TakesValue
        ? $"--{Name} <{ValueName ?? "VALUE"}>"
        : $"--{Name}";
}

/// <summary>
/// 解析后的参数集合。只读视图，命令通过 GetXxx 取值。
/// </summary>
public sealed class OptionSet
{
    private readonly Dictionary<string, string?> _values;

    internal OptionSet(Dictionary<string, string?> values)
    {
        _values = values;
    }

    /// <summary>
    /// 是否出现 --help / -h。
    /// </summary>
    public bool HelpRequested { get; init; }

    /// <summary>
    /// 是否给了某个选项（开关或取值选项）。
    /// </summary>
    public bool Has(string name) => _values.ContainsKey(name);

    /// <summary>
    /// 取原始字符串；没给返回 null。
    /// </summary>
    public string? Get(string name)
        => _values.TryGetValue(name, out string? value) ? value : null;

    /// <summary>
    /// 必填选项；缺失时抛参数错误。
    /// </summary>
    public string GetRequired(string name)
        => Get(name)
           ?? throw new CommandLineException($"缺少必需参数 --{name}。");

    /// <summary>
    /// 整数选项；没给时返回 fallback。
    /// </summary>
    public int GetInt(string name, int fallback)
    {
        string? text = Get(name);

        if (text is null)
            return fallback;

        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            throw new CommandLineException(
                $"参数 --{name} 需要整数，实际是“{text}”。");
        }

        return value;
    }

    /// <summary>
    /// 长整数选项；没给时返回 fallback。
    /// </summary>
    public long GetLong(string name, long fallback)
    {
        string? text = Get(name);

        if (text is null)
            return fallback;

        if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value))
        {
            throw new CommandLineException(
                $"参数 --{name} 需要整数，实际是“{text}”。");
        }

        return value;
    }
}

/// <summary>
/// 参数解析器。
///
/// 支持：
///   --layer 4
///   --out=data/p4_l4
///   --allow-huge
///   --help / -h
///
/// 未知参数、缺少值、重复参数、位置参数都会抛 <see cref="CommandLineException"/>，
/// CommandRegistry 捕获后打印错误与用法并返回退出码 1。
/// </summary>
public static class OptionParser
{
    public static OptionSet Parse(
        IReadOnlyList<string> args,
        IReadOnlyList<OptionDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(definitions);

        var byName = new Dictionary<string, OptionDefinition>(StringComparer.OrdinalIgnoreCase);

        foreach (OptionDefinition definition in definitions)
        {
            if (!byName.TryAdd(definition.Name, definition))
            {
                throw new InvalidOperationException(
                    $"命令声明了重复选项 --{definition.Name}。");
            }
        }

        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < args.Count; i++)
        {
            string argument = args[i];

            if (argument is "--help" or "-h")
            {
                // 帮助优先：不再校验后面的参数，直接返回帮助标记。
                return new OptionSet(values) { HelpRequested = true };
            }

            if (!argument.StartsWith("--", StringComparison.Ordinal))
            {
                throw new CommandLineException(
                    $"无法识别的参数“{argument}”；本 CLI 只接受 --选项（不接受位置参数）。");
            }

            string name;
            string? inlineValue = null;

            int equals = argument.IndexOf('=');

            if (equals >= 0)
            {
                name = argument[2..equals];
                inlineValue = argument[(equals + 1)..];
            }
            else
            {
                name = argument[2..];
            }

            if (name.Length == 0)
                throw new CommandLineException("参数名不能为空。");

            if (!byName.TryGetValue(name, out OptionDefinition? definition))
                throw new CommandLineException($"未知参数 --{name}。");

            if (values.ContainsKey(definition.Name))
                throw new CommandLineException($"参数 --{definition.Name} 重复出现。");

            if (definition.TakesValue)
            {
                string value;

                if (inlineValue is not null)
                {
                    value = inlineValue;
                }
                else
                {
                    if (i + 1 >= args.Count)
                    {
                        throw new CommandLineException(
                            $"参数 --{definition.Name} 缺少值。");
                    }

                    value = args[++i];

                    // 防止把下一个选项误当值：--layer --part 4。
                    if (value.StartsWith("--", StringComparison.Ordinal))
                    {
                        throw new CommandLineException(
                            $"参数 --{definition.Name} 缺少值（后面紧跟 {value}）。");
                    }
                }

                if (value.Length == 0)
                    throw new CommandLineException($"参数 --{definition.Name} 的值不能为空。");

                values[definition.Name] = value;
            }
            else
            {
                if (inlineValue is not null)
                {
                    throw new CommandLineException(
                        $"参数 --{definition.Name} 是开关，不接受值。");
                }

                values[definition.Name] = null;
            }
        }

        return new OptionSet(values);
    }
}

/// <summary>
/// 用户输入错误（参数 / 校验失败）。CommandRegistry 统一转成退出码 1。
/// </summary>
public sealed class CommandLineException : Exception
{
    public CommandLineException(string message)
        : base(message)
    {
    }
}
