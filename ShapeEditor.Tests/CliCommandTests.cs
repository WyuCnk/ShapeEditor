using System.IO;
using System.Text;
using ShapeEditor.Cli;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Tests;

/// <summary>
/// P2 命令级测试（只覆盖 CLI 外壳，不重复 P0/P1 的服务层测试）：
/// - 4q5l 未加 --allow-huge 时拒绝；
/// - 4q5l 加 --allow-huge 的 --dry-run 放行且不写文件；
/// - compare --verify-against 目录校验；
/// - 未知参数报错并打印用法；
/// - sort 的排序/去重/header flags；
/// - compare 自身比较计数；
/// - export 的 CSV 可读性。
///
/// 全部用临时目录，不依赖旧项目数据，也不跑全量搜索。
/// </summary>
internal static class CliCommandTests
{
    private static readonly ShapeConfig Config = new(4, 4);

    public static void SearchRejects4q5lWithoutAllowHuge()
    {
        string directory = CreateTempDirectory(nameof(SearchRejects4q5lWithoutAllowHuge));

        try
        {
            (int exitCode, string output, string error) = Run(
                "search",
                "--layer", "5",
                "--part", "4",
                "--dataset", "grouped",
                "--out", directory);

            Assert.Equal(1, exitCode);

            string combined = output + error;

            Assert.True(
                combined.Contains("4q5l", StringComparison.Ordinal),
                "拒绝信息应提到 4q5l");

            Assert.True(
                combined.Contains("6 GB", StringComparison.Ordinal),
                "拒绝信息应说明 6 GB 内存");

            Assert.True(
                combined.Contains("--allow-huge", StringComparison.Ordinal),
                "拒绝信息应提示 --allow-huge");

            Assert.False(
                Directory.Exists(Path.Combine(directory, "grouped")),
                "4q5l 被拒绝时不应创建输出目录");
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    public static void Search4q5lDryRunIsAllowedWithoutWriting()
    {
        string directory = CreateTempDirectory(nameof(Search4q5lDryRunIsAllowedWithoutWriting));

        try
        {
            (int exitCode, string output, string error) = Run(
                "search",
                "--layer", "5",
                "--part", "4",
                "--allow-huge",
                "--dry-run");

            Assert.Equal(0, exitCode, output + error);

            Assert.True(
                output.Contains("dry-run", StringComparison.Ordinal),
                output);

            Assert.True(
                output.Contains("4q5l", StringComparison.Ordinal),
                output);

            // 再显式给 --out 跑一次，确认 dry-run 也不会创建输出子目录。
            (int exitCodeWithOut, string outputWithOut, string errorWithOut) = Run(
                "search",
                "--layer", "5",
                "--part", "4",
                "--allow-huge",
                "--dry-run",
                "--out", directory);

            Assert.Equal(0, exitCodeWithOut, outputWithOut + errorWithOut);

            Assert.False(
                Directory.Exists(Path.Combine(directory, "grouped")),
                "dry-run 不应创建输出目录");
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    public static void CompareVerifyAgainstDirectoryReportsAllSame()
    {
        string source = CreateTempDirectory(nameof(CompareVerifyAgainstDirectoryReportsAllSame) + "-src");
        string target = CreateTempDirectory(nameof(CompareVerifyAgainstDirectoryReportsAllSame) + "-dst");

        try
        {
            foreach (string fileName in DataLayout.SearchFileNames)
            {
                byte[] bytes = Encoding.UTF8.GetBytes($"verify-probe:{fileName}");

                File.WriteAllBytes(Path.Combine(source, fileName), bytes);
                File.WriteAllBytes(Path.Combine(target, fileName), bytes);
            }

            (int exitCode, string output, string error) = Run(
                "compare",
                "--a", source,
                "--verify-against", target);

            Assert.Equal(0, exitCode, output + error);

            Assert.True(
                output.Contains("相同 6/6", StringComparison.Ordinal),
                output);

            Assert.True(
                output.Contains("全部一致", StringComparison.Ordinal),
                output);
        }
        finally
        {
            DeleteTempDirectory(source);
            DeleteTempDirectory(target);
        }
    }

    public static void UnknownOptionPrintsUsage()
    {
        (int exitCode, string output, string error) = Run(
            "sort",
            "--raw", "not-exist.bin",
            "--bogus");

        Assert.Equal(1, exitCode);

        string combined = output + error;

        Assert.True(
            combined.Contains("未知参数 --bogus", StringComparison.Ordinal),
            "应指出未知参数");

        Assert.True(
            combined.Contains("用法: ShapeEditor.Cli sort", StringComparison.Ordinal),
            "应打印该命令的用法");
    }

    public static void SortDeduplicatesAndSorts()
    {
        string directory = CreateTempDirectory(nameof(SortDeduplicatesAndSorts));

        try
        {
            string rawPath = Path.Combine(directory, "shapes-raw.bin");
            string binPath = Path.Combine(directory, "sorted.bin");

            using (var writer = new RawShapeSetWriter(rawPath))
            {
                writer.WriteRange([9UL, 3UL, 9UL, 1UL, 3UL]);
            }

            (int exitCode, string output, string error) = Run(
                "sort",
                "--raw", rawPath,
                "--out", binPath,
                "--layer", "4",
                "--part", "4");

            Assert.Equal(0, exitCode, output + error);

            using var reader = new ShapeSetBinReader(binPath);

            Assert.Equal(3L, reader.Header.Count);
            Assert.Equal(
                ShapeSetFlags.Sorted | ShapeSetFlags.Unique,
                reader.Header.Flags);
            Assert.Equal("1,3,9", string.Join(',', reader.ReadAll()));
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    public static void CompareIdenticalBinsReportsZeroDifferences()
    {
        string directory = CreateTempDirectory(nameof(CompareIdenticalBinsReportsZeroDifferences));

        try
        {
            string binPath = Path.Combine(directory, "set.bin");

            WriteBin(binPath, 1UL, 2UL, 3UL);

            (int exitCode, string output, string error) = Run(
                "compare",
                "--a", binPath,
                "--b", binPath);

            Assert.Equal(0, exitCode, output + error);

            Assert.True(output.Contains("OnlyA = 0", StringComparison.Ordinal), output);
            Assert.True(output.Contains("OnlyB = 0", StringComparison.Ordinal), output);
            Assert.True(output.Contains("Both  = 3", StringComparison.Ordinal), output);
            Assert.True(output.Contains("完全相等", StringComparison.Ordinal), output);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    public static void ExportWritesReadableCsv()
    {
        string directory = CreateTempDirectory(nameof(ExportWritesReadableCsv));

        try
        {
            string binPath = Path.Combine(directory, "set.bin");
            string csvPath = Path.Combine(directory, "report.csv");

            ulong value = ShapeBridge.FromShortCode("Cu------", Config);

            WriteBin(binPath, value);

            (int exitCode, string output, string error) = Run(
                "export",
                "--input", binPath,
                "--out", csvPath,
                "--limit", "10");

            Assert.Equal(0, exitCode, output + error);

            string[] lines = File.ReadAllLines(csvPath);

            Assert.Equal(2, lines.Length);
            Assert.True(
                lines[0].StartsWith("index,hex,shortCode", StringComparison.Ordinal),
                lines[0]);

            string shortCode = ShapeBridge.ToShortCode(value, Config);

            Assert.True(
                lines[1].Contains(shortCode, StringComparison.Ordinal),
                lines[1]);

            Assert.True(
                lines[1].EndsWith(",false", StringComparison.Ordinal),
                lines[1]);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    private static (int ExitCode, string Output, string Error) Run(
        params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();

        int exitCode = CommandRegistry.Run(
            args,
            output,
            error,
            CancellationToken.None);

        return (exitCode, output.ToString(), error.ToString());
    }

    private static void WriteBin(string path, params ulong[] values)
    {
        using var writer = new ShapeSetBinWriter(
            path,
            Config,
            ShapeSetFlags.Sorted | ShapeSetFlags.Unique);

        foreach (ulong value in values)
            writer.Write(value);
    }

    private static string CreateTempDirectory(string name)
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            "shapeeditor-cli-tests",
            $"{name}-{Guid.NewGuid():N}");

        Directory.CreateDirectory(path);

        return path;
    }

    private static void DeleteTempDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响测试结论。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }
}
