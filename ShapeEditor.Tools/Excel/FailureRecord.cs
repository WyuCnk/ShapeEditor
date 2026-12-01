using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;

namespace ShapeEditor.Tools.Excel;

/// <summary>
/// 一条失败记录（「失败清单」sheet 的一行）。
///
/// 字段与「失败清单」的列顺序一一对应：
/// index、hex、shortCode、cells、stage、reason、expected、actual。
///
/// - index：序号（失败清单里的编号，从 1 开始）；
/// - hex：ulong 位编码，固定 16 位大写十六进制；
/// - shortCode：短代码（旧项目格式，例如 "Cu----:Cu----"）；
/// - cells：非空格子数（形状 + 顶针 + 晶体）；
/// - stage：失败发生在哪个阶段（实验名 / 校验阶段）；
/// - reason：失败原因（规则 id / 描述）；
/// - expected / actual：期望值与实际值（没有可写内容时留空）。
/// </summary>
public sealed class FailureRecord
{
    public required int Index { get; init; }

    public required ulong Value { get; init; }

    public required string ShortCode { get; init; }

    public required int Cells { get; init; }

    public string Stage { get; init; } = string.Empty;

    public string Reason { get; init; } = string.Empty;

    public string Expected { get; init; } = string.Empty;

    public string Actual { get; init; } = string.Empty;

    /// <summary>
    /// 固定 16 位大写十六进制，便于和 CLI 的 CSV 导出对齐。
    /// </summary>
    public string Hex => Value.ToString("X16");

    /// <summary>
    /// 用 ulong 位编码补全 shortCode 与 cells，生成一条失败记录。
    /// </summary>
    public static FailureRecord Describe(
        ulong value,
        ShapeConfig config,
        int index,
        string stage = "",
        string reason = "",
        string expected = "",
        string actual = "")
    {
        ArgumentNullException.ThrowIfNull(config);

        return new FailureRecord
        {
            Index = index,
            Value = value,
            ShortCode = ShapeBridge.ToShortCode(value, config),
            Cells = CountFilled(value, config),
            Stage = stage,
            Reason = reason,
            Expected = expected,
            Actual = actual,
        };
    }

    /// <summary>
    /// 数一个 ulong 位编码里的非空格子数（每格 2 bit）。
    /// </summary>
    public static int CountFilled(ulong value, ShapeConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        int filled = 0;

        for (int index = 0; index < config.CellCount; index++)
        {
            if (((value >> (index * 2)) & 3UL) != 0)
                filled++;
        }

        return filled;
    }
}
