using System.Diagnostics;
using System.Globalization;

namespace ShapeEditor.Cli.Infrastructure;

/// <summary>
/// 长任务进度报告器（设计决策 5）。
///
/// 职责：
/// - 每 N 条打印「已处理 / 总数、速率、峰值内存、已用时间」；
/// - 后台低频率采样进程私有内存 / 工作集 / 托管内存，得到真实峰值；
/// - 不负责取消逻辑：取消由调用方把 CancellationToken 传给 Core 服务；
///   本类只记录最后进度，供取消时打印“已处理多少条”。
///
/// 输出走 TextWriter，便于命令级测试捕获。
/// </summary>
public sealed class ProgressReporter : IDisposable
{
    private const int MemorySampleIntervalMilliseconds = 200;

    private readonly TextWriter _output;
    private readonly string _label;
    private readonly long _interval;
    private readonly bool _sampleMemory;
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private readonly Process _process = Process.GetCurrentProcess();
    private readonly CancellationTokenSource _samplerCancellation = new();
    private readonly Thread? _sampler;

    private long _peakPrivateBytes;
    private long _peakWorkingSetBytes;
    private long _peakManagedBytes;
    private long _lastProcessed;
    private long _lastTotal;
    private long _nextReportCount;
    private bool _started;
    private bool _disposed;

    public ProgressReporter(
        TextWriter output,
        string label,
        long interval = 1_000_000,
        bool sampleMemory = true)
    {
        ArgumentNullException.ThrowIfNull(output);

        if (string.IsNullOrWhiteSpace(label))
            throw new ArgumentException("进度标签不能为空。", nameof(label));

        if (interval <= 0)
            throw new ArgumentOutOfRangeException(nameof(interval), "进度间隔必须大于 0。");

        _output = output;
        _label = label;
        _interval = interval;
        _sampleMemory = sampleMemory;
        _nextReportCount = interval;

        if (_sampleMemory)
        {
            _sampler = new Thread(SampleLoop)
            {
                IsBackground = true,
                Name = $"shapeeditor-cli-progress-{label}",
            };

            _sampler.Start();
        }
    }

    /// <summary>
    /// 最后一次上报的处理数量（取消时用来告诉用户做了多少）。
    /// </summary>
    public long LastProcessed => Interlocked.Read(ref _lastProcessed);

    public TimeSpan Elapsed => _stopwatch.Elapsed;

    public long PeakPrivateBytes => Interlocked.Read(ref _peakPrivateBytes);

    public long PeakWorkingSetBytes => Interlocked.Read(ref _peakWorkingSetBytes);

    public long PeakManagedBytes => Interlocked.Read(ref _peakManagedBytes);

    /// <summary>
    /// 立即采样一次内存（命令在关键阶段边界调用，避免短跑时后台采样漏掉峰值）。
    /// </summary>
    public void SampleNow() => Sample();

    /// <summary>
    /// 打印起始行。
    /// </summary>
    public void Start(string? detail = null)
    {
        if (_started || _disposed)
            return;

        _started = true;
        Sample();

        string suffix = string.IsNullOrEmpty(detail) ? string.Empty : $"；{detail}";

        _output.WriteLine(
            $"[{_label}] 开始；峰值内存 {FormatBytes(PeakPrivateBytes)}" +
            $"（工作集 {FormatBytes(PeakWorkingSetBytes)}，托管 {FormatBytes(PeakManagedBytes)}）" +
            $"；已用 {FormatElapsed(Elapsed)}{suffix}");
    }

    /// <summary>
    /// 上报进度。只有跨过 interval 才真正打印，其余调用只更新“最后进度”。
    /// total &lt;= 0 表示总数未知（例如搜索）。
    /// </summary>
    public void Report(long processed, long total = 0, string? detail = null)
    {
        if (_disposed)
            return;

        Interlocked.Exchange(ref _lastProcessed, processed);

        if (total > 0)
            Interlocked.Exchange(ref _lastTotal, total);

        if (!_started)
            Start(detail);

        if (processed <= 0)
            return;

        long next = Interlocked.Read(ref _nextReportCount);

        if (processed < next)
            return;

        /*
         * 按「间隔的整数倍」推进，而不是 processed + interval：
         * 搜索/校验上报的数量常常不是精确的 10,000,000（例如 10,000,005），
         * 用累加会漏掉下一档（20,000,005 → 30,000,007 → 跳过 30,000,00x）。
         */
        long nextBucket = (processed / _interval + 1) * _interval;

        Interlocked.Exchange(ref _nextReportCount, nextBucket);

        WriteProgress(processed, total > 0 ? total : Interlocked.Read(ref _lastTotal), detail, final: false);
    }

    /// <summary>
    /// 只更新“最后进度”，不打印（用于批次边界的细粒度记录）。
    /// </summary>
    public void Touch(long processed)
    {
        if (!_disposed)
            Interlocked.Exchange(ref _lastProcessed, processed);
    }

    /// <summary>
    /// 打印结束行（无论是否到间隔都打印）。
    /// </summary>
    public void Finish(long total = 0, string? detail = null)
    {
        if (_disposed)
            return;

        if (!_started)
            Start(detail);

        if (total > 0)
            Interlocked.Exchange(ref _lastTotal, total);

        WriteProgress(
            LastProcessed,
            total > 0 ? total : Interlocked.Read(ref _lastTotal),
            detail,
            final: true);
    }

    private void WriteProgress(long processed, long total, string? detail, bool final)
    {
        if (_disposed)
            return;

        Sample();

        double seconds = Elapsed.TotalSeconds;
        double rate = seconds > 0 ? processed / seconds : 0;

        string totalText = total > 0
            ? total.ToString("N0", CultureInfo.InvariantCulture)
            : "未知";

        string memoryText = _sampleMemory
            ? $"峰值内存 {FormatBytes(PeakPrivateBytes)}" +
              $"（工作集 {FormatBytes(PeakWorkingSetBytes)}，托管 {FormatBytes(PeakManagedBytes)}）"
            : "峰值内存 未采样";

        string suffix = string.IsNullOrEmpty(detail) ? string.Empty : $"；{detail}";

        _output.WriteLine(
            $"[{_label}] {(final ? "已完成" : "已处理")} " +
            $"{processed.ToString("N0", CultureInfo.InvariantCulture)}/{totalText}" +
            $"；速率 {rate.ToString("N0", CultureInfo.InvariantCulture)}/s" +
            $"；{memoryText}" +
            $"；已用 {FormatElapsed(Elapsed)}{suffix}");
    }

    private void SampleLoop()
    {
        while (!_samplerCancellation.IsCancellationRequested)
        {
            Sample();

            // 返回 true 表示收到取消信号；直接退出即可。
            if (_samplerCancellation.Token.WaitHandle.WaitOne(MemorySampleIntervalMilliseconds))
                break;
        }
    }

    private void Sample()
    {
        if (_disposed || !_sampleMemory)
            return;

        try
        {
            _process.Refresh();

            UpdateMax(ref _peakPrivateBytes, _process.PrivateMemorySize64);
            UpdateMax(ref _peakWorkingSetBytes, _process.WorkingSet64);
            UpdateMax(ref _peakManagedBytes, GC.GetTotalMemory(forceFullCollection: false));
        }
        catch (ObjectDisposedException)
        {
            // Dispose 与采样线程竞争时可能出现，忽略。
        }
        catch (InvalidOperationException)
        {
            // 进程正在退出时 Refresh 可能失败；内存统计不是关键路径。
        }
    }

    private static void UpdateMax(ref long target, long value)
    {
        while (true)
        {
            long current = Interlocked.Read(ref target);

            if (value <= current)
                return;

            if (Interlocked.CompareExchange(ref target, value, current) == current)
                return;
        }
    }

    public static string FormatBytes(long bytes)
    {
        double value = bytes;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int index = 0;

        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{value:F2}{units[index]}");
    }

    public static string FormatElapsed(TimeSpan elapsed)
    {
        int hours = (int)elapsed.TotalHours;

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{hours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}.{elapsed.Milliseconds / 100}");
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        _samplerCancellation.Cancel();

        if (_sampler is not null)
            _sampler.Join(TimeSpan.FromSeconds(1));

        _samplerCancellation.Dispose();
        _process.Dispose();
    }
}

/// <summary>
/// 同步 IProgress 适配器。
///
/// 不用 System.Progress&lt;T&gt;：它会 post 到同步上下文，可能异步、乱序，
/// 而搜索/校验的进度回调本来就运行在同一个线程上，直接调用最简单。
/// </summary>
public sealed class ActionProgress<T> : IProgress<T>
{
    private readonly Action<T> _action;

    public ActionProgress(Action<T> action)
    {
        _action = action ?? throw new ArgumentNullException(nameof(action));
    }

    public void Report(T value) => _action(value);
}
