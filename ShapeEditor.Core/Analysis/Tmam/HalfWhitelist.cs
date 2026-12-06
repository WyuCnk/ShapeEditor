using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Core.Analysis.Tmam;

/// <summary>
/// 半边白名单：直接拿数据集自带的 <c>halves.bin</c> 当「可造半边」的穷尽列表。
///
/// <para><b>判定</b>：半边在表里 ⇒ 可造；不在表里 ⇒ 不可造。查表命中时
/// 不再跑规则 A 与整半稳定性 —— 数据集里的表就是这两条判据的穷尽结果
/// （4q4l 8,148 条 / 4q5l 67,674 条，与「每列规则 A + 整半稳定」的逐条枚举集合相等）。</para>
///
/// <para><b>key 归一化与旧项目搜索完全一致</b>（<c>Shapez2.Core.Search.UnswappableShapeSearcher</c>
/// 里 <c>_halvesIdx</c> 的 key 生成）：</para>
/// <code>
/// half = _engine.CollapseValue(halfValue);            // 半边按 4qHl 网格编码
/// half = ShapeValueOps.EquivalentHalveValue(half, ...); // 原值与左右翻转值取最小
/// </code>
/// <para>旧搜索写入表里的半边都经过一次 <c>CollapseValue</c>。本类只对「本身已经稳定」
/// 的半边查表（不稳定的一律先判不可造），稳定 ⇒ 一次坍塌是恒等，所以不需要再抄一遍
/// 坍塌逻辑；<see cref="KeyOf"/> 因此只有「编码 + 翻转取最小」两步。</para>
///
/// <para><b>朝向</b>：<c>halves.bin</c> 里的半边统一占 q0/q1（每层前两个象限）。
/// Solver4 的半边可能来自 q0/q1（<c>start = 0</c>）也可能来自 q2/q3（<c>start = 2</c>），
/// 所以编码后先按 <c>start</c> 旋转回 q0/q1 再做归一化。</para>
/// </summary>
public sealed class HalfWhitelist
{
    private readonly HashSet<ulong> _values;
    private readonly ShapeMasks _masks;
    private readonly ulong _q01Mask;

    private long _hits;
    private long _misses;

    private HalfWhitelist(
        string path,
        ShapeConfig config,
        HashSet<ulong> values)
    {
        Path = path;
        Config = config;
        _values = values;
        _masks = new ShapeMasks(config);

        // 每层前两个象限（q0/q1）的 mask：表里的 key 必须落在这里。
        ulong mask = 0;

        for (int layer = 0; layer < config.Layer; layer++)
        {
            for (int part = 0; part < 2; part++)
            {
                mask |= 3UL << (2 * (layer * config.Part + part));
            }
        }

        _q01Mask = mask;
    }

    /// <summary>白名单文件路径（报告用）。</summary>
    public string Path { get; }

    /// <summary>白名单自身的图形规格（层数 × 象限数），由 bin 文件头读出。</summary>
    public ShapeConfig Config { get; }

    /// <summary>白名单条数。</summary>
    public int Count => _values.Count;

    /// <summary>查表命中次数（进程内累计，用于报告命中率）。</summary>
    public long Hits => Interlocked.Read(ref _hits);

    /// <summary>查表未命中次数。</summary>
    public long Misses => Interlocked.Read(ref _misses);

    /// <summary>清零命中 / 未命中计数。</summary>
    public void ResetCounters()
    {
        Interlocked.Exchange(ref _hits, 0);
        Interlocked.Exchange(ref _misses, 0);
    }

    /// <summary>
    /// 读 <c>halves.bin</c>（正式 ShapeSet bin，8 字节一条记录）。
    /// 空表直接报错：全空的表会把所有半边判成不可造，不能静默接受。
    /// </summary>
    public static HalfWhitelist Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("半边白名单路径不能为空。", nameof(path));
        }

        using var reader = new ShapeSetBinReader(path);

        var values = new HashSet<ulong>();

        foreach (ulong value in reader.ReadAll())
        {
            values.Add(value);
        }

        if (values.Count == 0)
        {
            throw new InvalidDataException($"半边白名单为空：{path}");
        }

        return new HalfWhitelist(path, reader.Config, values);
    }

    /// <summary>
    /// 半边是否在白名单里。命中 / 未命中都计数。
    /// </summary>
    /// <param name="half">两列半边；内容只落在 <paramref name="start"/> 起的两个象限。</param>
    /// <param name="start">该半边第一列的象限号（Solver4 只用 0 / 2）。</param>
    public bool Contains(ShapeDocument half, int start)
    {
        ulong key = KeyOf(half, start);

        if (_values.Contains(key))
        {
            Interlocked.Increment(ref _hits);
            return true;
        }

        Interlocked.Increment(ref _misses);
        return false;
    }

    /// <summary>
    /// 直接从<b>完整图形</b>取「start 起的两个象限」查白名单，不创建半边文档。
    /// 性能路径：I2 的 AC 校验每次都会查两半，避免每层克隆 4 个 ShapeDocument。
    /// </summary>
    public bool ContainsHalf(ShapeDocument shape, int start)
    {
        ArgumentNullException.ThrowIfNull(shape);

        if (shape.LayerCount != Config.Layer ||
            shape.PartCount != Config.Part)
        {
            throw new InvalidOperationException(
                $"图形尺寸 {shape.LayerCount}x{shape.PartCount} 与白名单 " +
                $"{Config.Layer}x{Config.Part} 不一致，无法查表。");
        }

        ulong value = ShapeBridge.ToValue(shape, Config);

        return ContainsHalfValue(value, start);
    }

    /// <summary>
    /// 直接对完整图形的 2bit 编码查「start 起的两个象限」。
    /// 供批量 AC 快速路径使用（不构造 ShapeDocument）。
    /// </summary>
    public bool ContainsHalfValue(ulong fullValue, int start)
    {
        ulong value = fullValue & HalfPairMask(start);

        int offset = ((start % Config.Part) + Config.Part) % Config.Part;

        if (offset != 0)
        {
            value = ShapeValueOps.RotateValue(value, offset, Config);
        }

        if ((value & ~_q01Mask) != 0)
        {
            throw new InvalidOperationException(
                $"半边内容不在象限 {start} 起的两个象限内，无法按 halves.bin 的朝向查表。");
        }

        ulong key = ShapeValueOps.EquivalentHalveValue(value, Config, _masks);

        // 热路径不更新 _hits/_misses：Interlocked 在 8 线程下是共享缓存行，
        // 每条图形查 2–4 次会变成串行瓶颈。计数只保留在非热路径 Contains 里。
        return _values.Contains(key);
    }

    /// <summary>完整图形里「start 起的两个象限」的 2bit 掩码。</summary>
    private ulong HalfPairMask(int start)
    {
        ulong mask = 0;

        for (int layer = 0; layer < Config.Layer; layer++)
        {
            for (int offset = 0; offset < 2; offset++)
            {
                int part = ((start + offset) % Config.Part + Config.Part) % Config.Part;

                mask |= 3UL << ((layer * Config.Part + part) * 2);
            }
        }

        return mask;
    }

    /// <summary>
    /// 把半边编码成表里的 key：
    /// 4qHl 网格编码 → 按 <paramref name="start"/> 转回 q0/q1 →
    /// <see cref="ShapeValueOps.EquivalentHalveValue"/>（原值与左右翻转值取最小）。
    /// </summary>
    public ulong KeyOf(ShapeDocument half, int start)
    {
        ArgumentNullException.ThrowIfNull(half);

        if (half.LayerCount != Config.Layer ||
            half.PartCount != Config.Part)
        {
            throw new InvalidOperationException(
                $"半边尺寸 {half.LayerCount}x{half.PartCount} 与白名单 " +
                $"{Config.Layer}x{Config.Part} 不一致，无法查表。");
        }

        ulong value = ShapeBridge.ToValue(half, Config);

        // RotateValue(v, n) 把象限号 p 移到 p−n：n = start 正好把 start..start+1 移到 q0/q1。
        int offset = ((start % Config.Part) + Config.Part) % Config.Part;

        if (offset != 0)
        {
            value = ShapeValueOps.RotateValue(value, offset, Config);
        }

        if ((value & ~_q01Mask) != 0)
        {
            throw new InvalidOperationException(
                $"半边内容不在象限 {start} 起的两个象限内，无法按 halves.bin 的朝向查表。");
        }

        return ShapeValueOps.EquivalentHalveValue(value, Config, _masks);
    }

    /// <summary>报告用：命中 / 未命中与命中率。</summary>
    public string DescribeLookups()
    {
        long hits = Hits;
        long misses = Misses;
        long total = hits + misses;

        double rate = total == 0 ? 0 : (double)hits / total;

        return $"查表 {total:N0} 次；命中 {hits:N0} / 未命中 {misses:N0}（命中率 {rate:P2}）";
    }
}
