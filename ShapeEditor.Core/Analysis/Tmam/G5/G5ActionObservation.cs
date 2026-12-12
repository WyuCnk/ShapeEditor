using System;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>
/// 一次求解里<b>实际执行</b>的动作（<c>--action-digest</c> 用）：
/// I2 每层真正从图形里拆掉的掩码、I4 真正执行的抬升动作。
///
/// <para>只记结果侧的客观事实，不记规则号以外的文本，保证同一图形 + 同一条件表
/// 两次运行得到完全相同的观测值（摘要的确定性由此而来）。</para>
///
/// <para><b>线程</b>：不是线程安全的；批量探针给每个工作线程复用一个实例，
/// 每条图形开始前 <see cref="Reset"/>。</para>
/// </summary>
public sealed class G5ActionObservation
{
    /// <summary>参与摘要的层数（5 层 × 4 象限）。</summary>
    public const int MaxLayers = 5;

    private const ulong FnvOffset = 14695981039346656037UL;

    private const ulong FnvPrime = 1099511628211UL;

    private readonly int[] _stripMasks = new int[MaxLayers];

    private int _liftOrder;

    private int _liftOutcome;

    private int _liftMoveCount;

    private ulong _liftMoveDigest = FnvOffset;

    /// <summary>I2 在某一层实际拆掉的象限掩码（bit q = 象限 q）；没拆/没查表 = 0。</summary>
    public int StripMask(int layer)
    {
        return layer >= 0 && layer < MaxLayers ? _stripMasks[layer] : 0;
    }

    /// <summary>I4 抬升命中的规则 order；0 = 没走 I4 / 没有规则命中。</summary>
    public int LiftOrder => _liftOrder;

    /// <summary>
    /// 抬升执行结果：0 = 没执行抬升；1 = 抬升动作真的移动了块；
    /// 2 = 规则命中但抬升失败（源块缺失 / 越界 / 动作里没有块）。
    /// </summary>
    public int LiftOutcome => _liftOutcome;

    /// <summary>抬升动作里点名的块数。</summary>
    public int LiftMoveCount => _liftMoveCount;

    /// <summary>抬升动作的确定性滚动摘要（part / 源层 / 目标层按顺序参与）。</summary>
    public ulong LiftMoveDigest => _liftMoveDigest;

    /// <summary>清空到「什么都没执行」的初态。</summary>
    public void Reset()
    {
        Array.Clear(_stripMasks);
        _liftOrder = 0;
        _liftOutcome = 0;
        _liftMoveCount = 0;
        _liftMoveDigest = FnvOffset;
    }

    /// <summary>记下 I2 某一层实际拆掉的象限掩码（多次调用按位或）。</summary>
    public void RecordStrip(int layer, int mask)
    {
        if (layer < 0 || layer >= MaxLayers)
        {
            return;
        }

        _stripMasks[layer] |= mask & 0xF;
    }

    /// <summary>记下一次抬升尝试（成功 / 命中但失败 / 没命中都记下来）。</summary>
    public void RecordLift(G5LiftResult? result)
    {
        if (result is null || !result.Matched || result.Rule is null)
        {
            return;
        }

        _liftOrder = result.Rule.Order;
        _liftOutcome = result.Stage.Length == 0 ? 1 : 2;

        foreach (G5LiftMove move in result.Rule.Action.Moves)
        {
            _liftMoveCount++;

            // part 2 bit + 源层 8 bit + 目标层 8 bit，按动作里的顺序滚动。
            ulong code = (uint)(move.Part & 0x3) |
                         ((uint)(move.From & 0xFF) << 2) |
                         ((uint)(move.To & 0xFF) << 10);

            _liftMoveDigest ^= code;
            _liftMoveDigest *= FnvPrime;
        }
    }
}
