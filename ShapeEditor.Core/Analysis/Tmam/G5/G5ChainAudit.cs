using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>
/// 规则链评估审计（仅设 G5_CHAIN_AUDIT=1 时启用）：统计每层求值过的组数，
/// 并找出「同层两个都不带 continue 的组同时命中」的图形。
/// </summary>
public static class G5ChainAudit
{
    public static bool Enabled { get; } =
        Environment.GetEnvironmentVariable("G5_CHAIN_AUDIT") == "1";

    private static readonly long[,] Before = new long[8, 64];
    private static readonly long[,] After = new long[8, 64];
    private static readonly long[] Records = new long[8];

    private static readonly HashSet<ulong> ConflictShapes = new();
    private static readonly object ConflictLock = new();
    private static long _conflictLayerHits;
    private static ShapeDocument? _firstConflictShape;
    private static int _firstConflictLayer;
    private static string _firstConflictGroups = string.Empty;

    public static void Reset()
    {
        Array.Clear(Before);
        Array.Clear(After);
        Array.Clear(Records);
        _conflictLayerHits = 0;
        ConflictShapes.Clear();
        _firstConflictShape = null;
        _firstConflictLayer = -1;
        _firstConflictGroups = string.Empty;
    }

    public static void Record(
        int layer,
        int totalGroups,
        int visitedGroups,
        int nonContinueHits,
        IReadOnlyList<string> groups,
        ShapeDocument shape)
    {
        if (!Enabled || layer < 0 || layer >= 8)
        {
            return;
        }

        Interlocked.Increment(ref Records[layer]);
        Interlocked.Increment(ref Before[layer, Math.Min(totalGroups, 63)]);
        Interlocked.Increment(ref After[layer, Math.Min(visitedGroups, 63)]);

        if (nonContinueHits >= 2)
        {
            ulong key = 0;

            for (int row = 0; row < shape.LayerCount; row++)
            {
                for (int column = 0; column < shape.PartCount; column++)
                {
                    key |= (ulong)((int)shape[row, column].Type & 3) <<
                        ((row * shape.PartCount + column) * 2);
                }
            }

            lock (ConflictLock)
            {
                _conflictLayerHits++;
                ConflictShapes.Add(key);

                if (_firstConflictShape is null)
                {
                    _firstConflictShape = shape.Clone();
                    _firstConflictLayer = layer;
                    _firstConflictGroups = string.Join(" / ", groups);
                }
            }
        }
    }

    public static string Describe()
    {
        if (!Enabled)
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder();

        builder.AppendLine("== 规则链审计 ==");

        for (int layer = 0; layer < 8; layer++)
        {
            if (Records[layer] == 0)
            {
                continue;
            }

            builder.Append($"L{layer}：{Records[layer]} 次；旧(全部组) ");
            AppendHistogram(builder, Before, layer);
            builder.Append("；新(首命中即停) ");
            AppendHistogram(builder, After, layer);
            builder.AppendLine();
        }

        builder.AppendLine(
            $"两个非 continue 组同时命中：{_conflictLayerHits} 层次，去重图形 {ConflictShapes.Count} 条");

        if (_firstConflictShape is not null)
        {
            builder.AppendLine($"首例层 L{_firstConflictLayer}：{_firstConflictGroups}");
        }

        return builder.ToString();
    }

    private static void AppendHistogram(System.Text.StringBuilder builder, long[,] table, int layer)
    {
        for (int count = 0; count < 64; count++)
        {
            if (table[layer, count] > 0)
            {
                builder.Append($"{count}组={table[layer, count]} ");
            }
        }
    }

    public static ShapeDocument? FirstConflictShape => _firstConflictShape;
    public static int FirstConflictLayer => _firstConflictLayer;
    public static string FirstConflictGroups => _firstConflictGroups;
}
