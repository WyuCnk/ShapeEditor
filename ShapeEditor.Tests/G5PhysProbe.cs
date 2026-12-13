using System.IO;
using System.Text;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;
using ShapeEditor.Core.Services;

namespace ShapeEditor.Tests;

/// <summary>
/// <c>--g5 phys</c>：物理原语调用的调试入口（<b>不是判定</b>）。
///
/// <code>
/// ShapeEditor.Tests --g5 phys --shape "&lt;shortCode&gt;" --ops "pin;stack:&lt;code&gt;;cut" --out &lt;dir&gt;
/// </code>
///
/// <para>按分号分隔的顺序，依次对当前图形调用现有 <see cref="ShapePhysics"/> 原语：
/// <c>pin</c> / <c>stack:&lt;shortCode&gt;</c> / <c>cut</c> / <c>crystallize</c> /
/// <c>limit:N</c> / <c>collapse</c>。不改判定语义，也不重写物理。</para>
///
/// <para>输出 <c>&lt;dir&gt;/phys.txt</c>：每一步之后打印顶层在前的 5×4（层数更多时按实际层数）
/// 中文网格（图 / 晶 / 顶 / .）和一行短代码；<c>cut</c> 打印 east(q0q1) 与 west(q2q3)
/// 两个半边。</para>
/// </summary>
internal static class G5PhysProbe
{
    /// <summary>教程用固定 5 层 × 4 象限（输入层数不足补空）。</summary>
    private const int Layers = 5;

    private const int Parts = 4;

    /// <summary>crystallize 没有颜色参数，调试入口固定用红色晶体（与示例一致）。</summary>
    private const char CrystalColor = 'r';

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>仓库根目录（探针从 bin 目录往上四级）。</summary>
    private static readonly string RepoRoot = Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

    /// <summary>一步物理操作（cut 会有两个 frame）。</summary>
    internal sealed class PhysStep
    {
        public required int Number { get; init; }

        public required string Operation { get; init; }

        public required IReadOnlyList<PhysFrame> Frames { get; init; }
    }

    /// <summary>一个输出图形：标签 + 图形 + 中文网格 + 短代码。</summary>
    internal sealed class PhysFrame
    {
        public required string Label { get; init; }

        public required ShapeDocument Document { get; init; }

        public required string Grid { get; init; }

        public required string ShortCode { get; init; }
    }

    public static bool TryRun(string[] args, int start, out int exitCode)
    {
        exitCode = Run(args, start);
        return true;
    }

    private static int Run(string[] args, int start)
    {
        string shape = string.Empty;
        string ops = string.Empty;
        string outPath = string.Empty;

        for (int index = start; index < args.Length; index++)
        {
            string name = args[index];

            string Next(string option)
            {
                if (index + 1 >= args.Length)
                {
                    throw new FormatException($"{option} 缺少参数。");
                }

                return args[++index];
            }

            switch (name)
            {
                case "--shape":
                    shape = Next(name);
                    break;

                case "--ops":
                    ops = Next(name);
                    break;

                case "--out":
                    outPath = Next(name);
                    break;

                case "--help" or "-h":
                    PrintUsage();
                    return 0;

                default:
                    Console.WriteLine($"phys 未知参数：{name}");
                    PrintUsage();
                    return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(shape))
        {
            Console.WriteLine("phys 需要 --shape <shortCode>。");
            PrintUsage();
            return 1;
        }

        if (string.IsNullOrWhiteSpace(ops))
        {
            Console.WriteLine("phys 需要 --ops \"pin;stack:<code>;cut\"。");
            PrintUsage();
            return 1;
        }

        try
        {
            ShapeDocument initial = ParseShape(shape, padToTutorialLayers: true);

            IReadOnlyList<PhysStep> steps = RunOps(initial, ops);

            string text = Render(steps);

            string outDir = ResolvePath(
                string.IsNullOrEmpty(outPath) ? "artifacts/g5/phys" : outPath);

            Directory.CreateDirectory(outDir);

            string file = Path.Combine(outDir, "phys.txt");

            File.WriteAllText(file, text, Utf8NoBom);

            Console.Write(text);
            Console.WriteLine($"phys 输出：{file}");

            return 0;
        }
        catch (FormatException exception)
        {
            Console.WriteLine("phys 参数错误：" + exception.Message);
            return 1;
        }
        catch (InvalidOperationException exception)
        {
            Console.WriteLine("phys 失败：" + exception.Message);
            return 1;
        }
    }

    /// <summary>执行一串物理操作（测试也直接用这个入口）。</summary>
    internal static IReadOnlyList<PhysStep> RunOps(ShapeDocument initial, string ops)
    {
        var steps = new List<PhysStep>();
        ShapeDocument current = initial;
        int number = 0;

        foreach (string raw in ops.Split(';'))
        {
            string token = raw.Trim();

            if (token.Length == 0)
            {
                continue;
            }

            number++;

            if (token == "pin")
            {
                current = Require(ShapePhysics.Pin(current), token);
                steps.Add(Single(number, token, current));
            }
            else if (token == "cut")
            {
                CutResult cut = ShapePhysics.Cut(current);

                if (!cut.Success || cut.West is null || cut.East is null)
                {
                    throw new InvalidOperationException(
                        $"cut 失败：{cut.Error ?? "缺少半边结果"}");
                }

                // 框架内部 West = q0q1、East = q2q3；教程叫法相反，
                // 这里按教程语义输出：east(q0q1) / west(q2q3)。
                var frames = new[]
                {
                    Frame("east (q0q1)", cut.West),
                    Frame("west (q2q3)", cut.East)
                };

                steps.Add(new PhysStep
                {
                    Number = number,
                    Operation = token,
                    Frames = frames
                });

                // cut 之后若还有步骤，默认继续对 east(q0q1) 这一半操作。
                current = cut.West;
            }
            else if (token == "crystallize")
            {
                current = Require(ShapePhysics.Crystallize(current, CrystalColor), token);
                steps.Add(Single(number, token, current));
            }
            else if (token == "collapse")
            {
                current = Require(ShapePhysics.Collapse(current), token);
                steps.Add(Single(number, token, current));
            }
            else if (token.StartsWith("stack:", StringComparison.Ordinal))
            {
                string topCode = token["stack:".Length..].Trim();

                if (topCode.Length == 0)
                {
                    throw new FormatException("stack: 后面缺少短代码。");
                }

                ShapeDocument top = ParseShape(topCode, padToTutorialLayers: false);

                current = Require(ShapePhysics.Stack(current, top, Layers), token);
                steps.Add(Single(number, token, current));
            }
            else if (token.StartsWith("limit:", StringComparison.Ordinal))
            {
                string limitText = token["limit:".Length..].Trim();

                if (!int.TryParse(limitText, out int limit) || limit <= 0)
                {
                    throw new FormatException($"limit 需要正整数（收到 \"{limitText}\"）。");
                }

                current = Require(ShapePhysics.Limit(current, limit), token);
                steps.Add(Single(number, token, current));
            }
            else
            {
                throw new FormatException($"不认识的 op \"{token}\"。");
            }
        }

        if (steps.Count == 0)
        {
            throw new FormatException("--ops 里没有有效操作。");
        }

        return steps;
    }

    /// <summary>解析短代码；<paramref name="padToTutorialLayers"/> 时至少补齐到 5 层。</summary>
    internal static ShapeDocument ParseShape(string code, bool padToTutorialLayers)
    {
        string[] rows = code.Split(':');

        int naturalLayers = Math.Max(1, rows.Length);

        int layers = padToTutorialLayers
            ? Math.Max(Layers, naturalLayers)
            : naturalLayers;

        ParseResult parsed = new ShortCodeParser().Parse(code, layers, Parts);

        if (!parsed.Success || parsed.Document is null)
        {
            throw new FormatException($"短代码解析失败：{parsed.Error}");
        }

        return parsed.Document;
    }

    /// <summary>渲染整份 phys.txt 文本。</summary>
    internal static string Render(IReadOnlyList<PhysStep> steps)
    {
        var builder = new StringBuilder();

        foreach (PhysStep step in steps)
        {
            builder.Append("== step ").Append(step.Number).Append(": ")
                .Append(step.Operation).Append(" ==").Append('\n');

            foreach (PhysFrame frame in step.Frames)
            {
                if (step.Frames.Count > 1)
                {
                    builder.Append('[').Append(frame.Label).Append(']').Append('\n');
                }

                builder.Append(frame.Grid);
                builder.Append("short: ").Append(frame.ShortCode).Append('\n');
                builder.Append('\n');
            }
        }

        return builder.ToString();
    }

    private static PhysStep Single(int number, string operation, ShapeDocument document)
    {
        return new PhysStep
        {
            Number = number,
            Operation = operation,
            Frames = new[] { Frame(string.Empty, document) }
        };
    }

    private static PhysFrame Frame(string label, ShapeDocument document)
    {
        return new PhysFrame
        {
            Label = label,
            Document = document,
            Grid = RenderGrid(document),
            ShortCode = ShortCode(document)
        };
    }

    private static ShapeDocument Require(PhysicsResult result, string operation)
    {
        if (!result.Success || result.Document is null)
        {
            throw new InvalidOperationException(
                $"{operation} 失败：{result.Error ?? "没有结果"}");
        }

        return result.Document;
    }

    /// <summary>顶层在前的 5×4 中文网格（层数不足补空；超过 5 层按实际层数）。</summary>
    internal static string RenderGrid(ShapeDocument document)
    {
        int layers = Math.Max(Layers, document.LayerCount);
        var builder = new StringBuilder();

        for (int layer = layers - 1; layer >= 0; layer--)
        {
            for (int part = 0; part < Parts; part++)
            {
                builder.Append(CellChar(
                    layer < document.LayerCount && part < document.PartCount
                        ? document[layer, part].Type
                        : CellType.Empty));
            }

            builder.Append('\n');
        }

        return builder.ToString();
    }

    private static char CellChar(CellType type)
    {
        return type switch
        {
            CellType.Empty => '.',
            CellType.Pin => '顶',
            CellType.Crystal => '晶',
            _ => '图'
        };
    }

    /// <summary>用引擎自己的编码器生成短代码（顶层连续空层会被省略）。</summary>
    internal static string ShortCode(ShapeDocument document)
    {
        var config = new ShapeConfig(document.LayerCount, document.PartCount);

        return ShapeBridge.ToShortCode(
            ShapeBridge.ToValue(document, config),
            config);
    }

    private static string ResolvePath(string path)
    {
        return Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(RepoRoot, path));
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            "用法：ShapeEditor.Tests --g5 phys --shape <shortCode> " +
            "--ops \"pin;stack:<shortCode>;cut;crystallize;limit:5;collapse\" " +
            "[--out artifacts/g5/phys]");
    }
}
