using ShapeEditor.Core.Models;

namespace ShapeEditor.Presentation.Styling;

/// <summary>
/// 粘连组：按真实物理（<c>ShapeEngine.GroupBy</c>）的连通规则给每个单元格归组。
///
/// <para><b>连通规则（必须与物理一致）</b></para>
/// <list type="bullet">
/// <item>普通形状：同层左右相邻（含 q3 ↔ q0 环绕）；</item>
/// <item>晶体：同层左右 + 上下相邻都连；</item>
/// <item>形状与晶体之间：只按同层左右连；</item>
/// <item>顶针：独立，永远不参与连线（标号为 0）。</item>
/// </list>
///
/// <para>
/// 组号按（最低层, 最小列）排序后归一为 1..N，保证同一图形每次计算的颜色稳定。
/// 空格与顶针的标号恒为 0（不参与描边）。
/// </para>
/// </summary>
public static class AdhesionGroups
{
    /// <summary>
    /// 10 色调色板（0xAARRGGBB）：蓝 / 橙 / 绿 / 紫 / 红 / 青 / 棕 / 粉 / 黄 / 灰。
    /// 组号取模后使用。
    /// </summary>
    public static IReadOnlyList<uint> Palette { get; } = new uint[]
    {
        0xFF2F6FE0, // 蓝
        0xFFF08A24, // 橙
        0xFF2E9E5B, // 绿
        0xFF8E44D0, // 紫
        0xFFD8423B, // 红
        0xFF17A2B8, // 青
        0xFF8B5A2B, // 棕
        0xFFE0569B, // 粉
        0xFFD4A017, // 黄
        0xFF6B7280  // 灰
    };

    /// <summary>
    /// 给文档的每个单元格打组号：0 = 空 / 顶针（不参与），1..N = 粘连组。
    /// </summary>
    public static int[,] Label(
        ShapeDocument document,
        out int groupCount)
    {
        ArgumentNullException.ThrowIfNull(document);

        int layers = document.LayerCount;
        int parts = document.PartCount;

        var labels = new int[layers, parts];

        var members = new List<(int Layer, int Part)>[layers * parts];

        int tempCount = 0;

        var queue = new Queue<(int Layer, int Part)>();

        for (int layer = 0; layer < layers; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                ShapeCell cell = document[layer, part];

                if (!IsMember(cell) || labels[layer, part] != 0)
                {
                    continue;
                }

                int temp = ++tempCount;

                var list = new List<(int, int)>();

                queue.Clear();

                queue.Enqueue((layer, part));

                labels[layer, part] = temp;

                while (queue.Count > 0)
                {
                    (int currentLayer, int currentPart) = queue.Dequeue();

                    list.Add((currentLayer, currentPart));

                    EnqueueNeighbours(
                        document,
                        labels,
                        temp,
                        currentLayer,
                        currentPart,
                        queue);
                }

                members[temp - 1] = list;
            }
        }

        if (tempCount == 0)
        {
            groupCount = 0;

            return labels;
        }

        /*
         * 组号归一：按（最低层, 最小列）排序。
         * 这样同一图形无论遍历顺序如何，颜色都稳定。
         */
        var signatures = new (int MinLayer, int MinPart, int Temp)[tempCount];

        for (int index = 0; index < tempCount; index++)
        {
            List<(int Layer, int Part)> list = members[index];

            int minLayer = int.MaxValue;
            int minPart = int.MaxValue;

            foreach ((int layer, int part) in list)
            {
                if (layer < minLayer ||
                    (layer == minLayer && part < minPart))
                {
                    minLayer = layer;
                    minPart = part;
                }
            }

            signatures[index] = (minLayer, minPart, index + 1);
        }

        Array.Sort(
            signatures,
            (left, right) =>
            {
                int byLayer = left.MinLayer.CompareTo(right.MinLayer);

                return byLayer != 0
                    ? byLayer
                    : left.MinPart.CompareTo(right.MinPart);
            });

        var renumber = new int[tempCount + 1];

        for (int index = 0; index < signatures.Length; index++)
        {
            renumber[signatures[index].Temp] = index + 1;
        }

        for (int layer = 0; layer < layers; layer++)
        {
            for (int part = 0; part < parts; part++)
            {
                int temp = labels[layer, part];

                if (temp != 0)
                {
                    labels[layer, part] = renumber[temp];
                }
            }
        }

        groupCount = tempCount;

        return labels;
    }

    /// <summary>
    /// 组号对应的 ARGB 颜色（组号从 1 开始；0 返回 0）。
    /// </summary>
    public static uint ColorOf(
        int group)
    {
        if (group <= 0)
        {
            return 0;
        }

        return Palette[(group - 1) % Palette.Count];
    }

    /// <summary>组号对应的 <c>#RRGGBB</c>（Web canvas 用）。</summary>
    public static string HexOf(
        int group)
    {
        return ShapePalette.ToHex(ColorOf(group));
    }

    /// <summary>图例文字：「粘连组：N」。</summary>
    public static string LegendText(
        int groupCount)
    {
        return $"粘连组：{groupCount}";
    }

    private static bool IsMember(
        ShapeCell cell)
    {
        return cell.Type is CellType.Shape or CellType.Crystal;
    }

    /// <summary>
    /// 把当前位置连通的邻居入队。
    /// 队列里只放「尚未标号」的邻居，避免重复入队。
    /// </summary>
    private static void EnqueueNeighbours(
        ShapeDocument document,
        int[,] labels,
        int label,
        int layer,
        int part,
        Queue<(int Layer, int Part)> queue)
    {
        int parts = document.PartCount;

        ShapeCell current = document[layer, part];

        // 同层左右（含 q3 ↔ q0 环绕）。
        int left = part == 0 ? parts - 1 : part - 1;
        int right = part == parts - 1 ? 0 : part + 1;

        TryEnqueue(layer, left);

        TryEnqueue(layer, right);

        // 晶体才允许上下连。
        if (current.Type == CellType.Crystal)
        {
            TryEnqueue(layer + 1, part);

            TryEnqueue(layer - 1, part);
        }

        void TryEnqueue(
            int neighbourLayer,
            int neighbourPart)
        {
            if (neighbourLayer < 0 ||
                neighbourLayer >= document.LayerCount)
            {
                return;
            }

            if (labels[neighbourLayer, neighbourPart] != 0)
            {
                return;
            }

            ShapeCell neighbour = document[neighbourLayer, neighbourPart];

            if (!IsMember(neighbour))
            {
                return;
            }

            /*
             * 形状与晶体之间只按左右连；上下方向必须两边都是晶体。
             * 同层左右对两类都成立，因此只有跨层要额外判断。
             */
            if (neighbourLayer != layer &&
                (current.Type != CellType.Crystal ||
                 neighbour.Type != CellType.Crystal))
            {
                return;
            }

            labels[neighbourLayer, neighbourPart] = label;

            queue.Enqueue((neighbourLayer, neighbourPart));
        }
    }
}
