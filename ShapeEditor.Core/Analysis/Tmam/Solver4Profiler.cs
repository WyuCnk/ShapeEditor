using System.Diagnostics;

namespace ShapeEditor.Core.Analysis.Tmam;

/// <summary>
/// Solver4 分阶段计时（探针 <c>--profile</c> 用）。
///
/// <para>线程静态：每个 worker 线程各自累计自己的 ticks，避免 4 个线程争同一缓存行。
/// <see cref="Enabled"/> 关闭时 Solver4 里只剩一次静态 bool 判断，热路径不受影响。</para>
///
/// <para>三个桶：
/// ② <see cref="CheckTargetTicks"/>：入口到进入尾部逆推之前（规则 A / z0 校验 / K 类 / pin_bound）；
/// ③ <see cref="StartTicks"/>：所有 <c>TryStart</c> 调用（minimal_start + 两半判定 + 交换）；
/// ④ <see cref="TailTicks"/>：整个尾部逆推（只在最外层累计，含递归与 ③）。</para>
/// </summary>
public sealed class Solver4Profiler
{
    [ThreadStatic]
    private static Solver4Profiler? _current;

    /// <summary>总开关。默认关闭；只有探针 <c>--profile</c> 会打开。</summary>
    public static bool Enabled;

    /// <summary>当前线程的累计器。</summary>
    public static Solver4Profiler Current => _current ??= new Solver4Profiler();

    /// <summary>当前时间戳（tick）。</summary>
    public static long Now => Stopwatch.GetTimestamp();

    /// <summary>tick → 毫秒。</summary>
    public static double ToMilliseconds(long ticks) =>
        ticks * 1000.0 / Stopwatch.Frequency;

    /// <summary>② 入口 → 尾部逆推之前。</summary>
    public long CheckTargetTicks;

    /// <summary>③ 所有 TryStart 调用。</summary>
    public long StartTicks;

    /// <summary>④ 最外层尾部逆推（含递归与 ③）。</summary>
    public long TailTicks;

    /// <summary>③ 里直接按目标拆两半的尝试 / 命中次数。</summary>
    public long DirectTries;

    public long DirectHits;

    /// <summary>③ 里 minimal_start 的尝试 / 命中次数。</summary>
    public long MinimalTries;

    public long MinimalHits;

    /// <summary>清零（每个进程只在一开始调用一次）。</summary>
    public void Reset()
    {
        CheckTargetTicks = 0;
        StartTicks = 0;
        TailTicks = 0;
        DirectTries = 0;
        DirectHits = 0;
        MinimalTries = 0;
        MinimalHits = 0;
    }
}
