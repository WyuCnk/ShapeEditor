using System.Diagnostics;
using System.Globalization;
using System.Text;
using ShapeEditor.Core.Search;

namespace ShapeEditor.Cli.Infrastructure;

/// <summary>
/// 搜索期内存日志（--memory-log）。
///
/// 需求（4q5l 长跑）：
/// - 每 30 秒追加一行，字段：时间、已遍历、shapes、queue、PrivateBytes、WorkingSet；
/// - 文件每次运行重写（避免多次运行混在一起），UTF-8 无 BOM；
/// - 采样只读进度快照与进程内存，不参与搜索，不改变搜索结果。
///
/// 进度快照由搜索线程通过 <see cref="Update"/> 写入（Interlocked），
/// 后台线程只读；搜索本身仍是单线程。
/// </summary>
public sealed class SearchMemoryLog : IDisposable
{
    /// <summary>采样间隔：30 秒。</summary>
    private const int SampleIntervalMilliseconds = 30_000;

    private readonly TextWriter _writer;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stop = new(initialState: false);
    private readonly object _writeGate = new();
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();

    private long _traversed;
    private long _shapes;
    private long _queue;
    private long _corners;
    private long _halves;
    private bool _disposed;

    /// <summary>
    /// 创建日志文件并启动采样线程。
    /// 目录不存在时自动创建；打开失败由调用方翻译成参数错误。
    /// </summary>
    /// <param name="path">日志路径；相对路径按当前目录解析。</param>
    /// <param name="description">写入文件头的运行描述（配置 / 数据集等）。</param>
    public SearchMemoryLog(string path, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);

        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var stream = new FileStream(
            fullPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read);

        _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true,
        };

        lock (_writeGate)
        {
            _writer.WriteLine($"# ShapeEditor.Cli search 内存日志：{description}");
            _writer.WriteLine(
                "# 时间\t已用\t已遍历\tshapes\tqueue\tcorners\thalves\t" +
                "PrivateBytes\tWorkingSet\t采样");
        }

        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "shapeeditor-cli-memory-log",
        };

        _thread.Start();
    }

    /// <summary>
    /// 更新最近一次进度快照（搜索线程调用）。
    /// </summary>
    public void Update(SearchProgress progress)
    {
        Interlocked.Exchange(ref _traversed, progress.TraversedCount);
        Interlocked.Exchange(ref _shapes, progress.ShapeCount);
        Interlocked.Exchange(ref _queue, progress.QueueCount);
        Interlocked.Exchange(ref _corners, progress.CornerCount);
        Interlocked.Exchange(ref _halves, progress.HalfCount);
    }

    /// <summary>
    /// 停止采样并写最后一行（可重复调用）。
    /// </summary>
    public void Stop()
    {
        if (_disposed)
            return;

        _disposed = true;

        _stop.Set();
        _thread.Join(TimeSpan.FromSeconds(2));

        // 搜索结束时的最后一帧：便于短跑（不足 30 秒）也有记录。
        WriteSnapshot("结束");

        lock (_writeGate)
        {
            _writer.Flush();
            _writer.Dispose();
        }
    }

    private void Loop()
    {
        // Wait 返回 true 表示收到停止信号；否则正好过了一个采样间隔。
        while (!_stop.Wait(SampleIntervalMilliseconds))
            WriteSnapshot("定时");
    }

    private void WriteSnapshot(string kind)
    {
        long privateBytes;
        long workingSet;

        using (Process process = Process.GetCurrentProcess())
        {
            process.Refresh();
            privateBytes = process.PrivateMemorySize64;
            workingSet = process.WorkingSet64;
        }

        string line = string.Create(
            CultureInfo.InvariantCulture,
            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\t" +
            $"{ProgressReporter.FormatElapsed(_stopwatch.Elapsed)}\t" +
            $"{Interlocked.Read(ref _traversed):N0}\t" +
            $"{Interlocked.Read(ref _shapes):N0}\t" +
            $"{Interlocked.Read(ref _queue):N0}\t" +
            $"{Interlocked.Read(ref _corners):N0}\t" +
            $"{Interlocked.Read(ref _halves):N0}\t" +
            $"{privateBytes:N0}\t{workingSet:N0}\t{kind}");

        lock (_writeGate)
        {
            try
            {
                _writer.WriteLine(line);
                _writer.Flush();
            }
            catch (IOException)
            {
                // 长跑中磁盘写满等 IO 错误不应终止搜索；结束后仍有控制台汇总。
            }
            catch (ObjectDisposedException)
            {
                // 与 Stop 竞争：忽略。
            }
        }
    }

    public void Dispose() => Stop();
}
