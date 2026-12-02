using System.Security.Cryptography;
using ShapeEditor.Cli.Infrastructure;
using ShapeEditor.Core.Research.Compare;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Cli;

/// <summary>
/// 目录级结果校验（search --verify-against / compare --verify-against）。
///
/// 对 6 个固定输出文件逐一：
/// - 比较大小并计算 SHA256（流式，不读入内存）；
/// - 相同则标记「相同」；
/// - 哈希不同时，正式 bin（corners.bin / halves.bin / unswappable-shapes.bin）
///   用 ShapeSetComparer.MergeJoin 做集合级归并（O(1) 内存），给出 OnlyA / OnlyB / Both；
///   集合相同仅顺序/文件头不同时记为「集合等价」，不算失败；
/// - raw 文件没有 Sorted 标记，只比较 SHA256（避免为了比较而排序 2 GB 文件）。
///
/// 返回值：true 表示全部文件逐字节相同或集合等价；存在不同/缺失时为 false。
/// </summary>
public static class SearchOutputVerifier
{
    /// <summary>
    /// 6 个搜索输出文件；顺序固定，核对日志稳定。
    /// </summary>
    private static readonly string[] FileNames = DataLayout.SearchFileNames;

    /// <summary>
    /// 带 Sorted 标记、可以做集合级比较的正式 bin。
    /// </summary>
    private static readonly HashSet<string> SortedBinNames = new(StringComparer.OrdinalIgnoreCase)
    {
        DataLayout.CornersBinFileName,
        DataLayout.HalvesBinFileName,
        DataLayout.UnswappableShapesBinFileName,
    };

    /// <summary>
    /// 校验 sourceDirectory 中的 6 个文件与 targetDirectory 的同名文件。
    /// </summary>
    /// <param name="sourceDirectory">本轮输出目录（A 侧）。</param>
    /// <param name="targetDirectory">旧结果目录（B 侧）。</param>
    /// <param name="output">输出目标（命令测试里可捕获）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public static bool Run(
        string sourceDirectory,
        string targetDirectory,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);

        if (!Directory.Exists(sourceDirectory))
            throw new CommandLineException($"源目录不存在：{sourceDirectory}");

        if (!Directory.Exists(targetDirectory))
            throw new CommandLineException($"目标目录不存在：{targetDirectory}");

        string sourceRoot = Path.GetFullPath(sourceDirectory);
        string targetRoot = Path.GetFullPath(targetDirectory);

        output.WriteLine("输出校验（--verify-against）：");
        output.WriteLine($"  源目录：{sourceRoot}");
        output.WriteLine($"  目标目录：{targetRoot}");

        int same = 0;
        int equivalent = 0;
        int different = 0;
        int missing = 0;

        foreach (string fileName in FileNames)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string sourcePath = Path.Combine(sourceRoot, fileName);
            string targetPath = Path.Combine(targetRoot, fileName);

            if (!File.Exists(sourcePath))
            {
                missing++;
                output.WriteLine($"  [缺失] {fileName}：源目录没有这个文件");
                continue;
            }

            if (!File.Exists(targetPath))
            {
                missing++;
                output.WriteLine($"  [缺失] {fileName}：目标目录没有这个文件");
                continue;
            }

            long sourceSize = new FileInfo(sourcePath).Length;
            long targetSize = new FileInfo(targetPath).Length;

            string sourceHash = ComputeSha256(sourcePath, cancellationToken);
            string targetHash = ComputeSha256(targetPath, cancellationToken);

            if (sourceSize == targetSize
                && string.Equals(sourceHash, targetHash, StringComparison.OrdinalIgnoreCase))
            {
                same++;
                output.WriteLine(
                    $"  [相同] {fileName}  大小 {sourceSize:N0} 字节  SHA256={sourceHash}");
                continue;
            }

            output.WriteLine(
                $"  [不同] {fileName}  大小 源={sourceSize:N0} / 目标={targetSize:N0} 字节");
            output.WriteLine($"         源   SHA256={sourceHash}");
            output.WriteLine($"         目标 SHA256={targetHash}");

            if (!SortedBinNames.Contains(fileName))
            {
                different++;
                output.WriteLine(
                    "         raw 文件没有 Sorted 标记，未做集合级比较；" +
                    "如需集合计数，请先 sort 再用 compare。");
                continue;
            }

            if (!TryCompareSets(sourcePath, targetPath, out ComparisonResult? comparison, out string error))
            {
                different++;
                output.WriteLine($"         集合级比较未执行：{error}");
                continue;
            }

            if (comparison!.AreEqual)
            {
                equivalent++;
                output.WriteLine(
                    $"         compare：OnlyA={comparison.OnlyACount:N0} " +
                    $"OnlyB={comparison.OnlyBCount:N0} Both={comparison.BothCount:N0} " +
                    "→ 集合相同（顺序或文件头不同）");
            }
            else
            {
                different++;
                output.WriteLine(
                    $"         compare：OnlyA={comparison.OnlyACount:N0} " +
                    $"OnlyB={comparison.OnlyBCount:N0} Both={comparison.BothCount:N0} " +
                    "→ 集合不同");
            }
        }

        int total = FileNames.Length;
        bool passed = different == 0 && missing == 0;

        if (passed)
        {
            output.WriteLine(
                $"  结论：全部一致（逐字节相同 {same}/{total}，集合等价 {equivalent}/{total}）");
        }
        else
        {
            output.WriteLine(
                $"  结论：存在差异（逐字节相同 {same}/{total}，集合等价 {equivalent}/{total}，" +
                $"不同 {different}/{total}，缺失 {missing}/{total}）");
        }

        return passed;
    }

    /// <summary>
    /// 两个正式 bin 的集合级比较；要求两边都有 Sorted 标记。
    /// MergeJoin 只做双指针归并，空间 O(1)，不会把 2 GB 文件读进集合。
    /// </summary>
    private static bool TryCompareSets(
        string sourcePath,
        string targetPath,
        out ComparisonResult? comparison,
        out string error)
    {
        comparison = null;

        try
        {
            using ShapeSetBatchStream source = ShapeSetStore.OpenBatches(sourcePath);
            using ShapeSetBatchStream target = ShapeSetStore.OpenBatches(targetPath);

            if ((source.Header.Flags & ShapeSetFlags.Sorted) == 0)
            {
                error = "源文件没有 Sorted 标记";
                return false;
            }

            if ((target.Header.Flags & ShapeSetFlags.Sorted) == 0)
            {
                error = "目标文件没有 Sorted 标记";
                return false;
            }

            comparison = ShapeSetComparer.MergeJoin(source.Batches, target.Batches);
            error = string.Empty;
            return true;
        }
        catch (InvalidDataException exception)
        {
            error = $"不是有效的 ShapeSet bin（{exception.Message}）";
            return false;
        }
        catch (InvalidOperationException exception)
        {
            error = exception.Message;
            return false;
        }
        catch (IOException exception)
        {
            error = exception.Message;
            return false;
        }
    }

    /// <summary>
    /// 分块计算 SHA256：2 GB 文件也不会一次性读入内存，并支持取消。
    /// </summary>
    private static string ComputeSha256(string path, CancellationToken cancellationToken)
    {
        using FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 1 << 20);

        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        byte[] buffer = new byte[1 << 20];
        int read;

        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
