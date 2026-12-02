using ShapeEditor.Core.Bitwise;

namespace ShapeEditor.Core.Engine;

public sealed partial class ShapeEngine
{
    /*
     * 分组实现说明：
     *
     * 搜索热路径（Cut / Pin / Collapse）每次都会分组，原实现每次都 new List / Queue /
     * int[] / bool[,]，4q4l 累计分配约 47 GB。
     * 这里增加 Span 版本：分组结果写进调用方给的栈缓冲区；
     * 公开 API（List / Queue）保留，行为与顺序完全不变，只是内部改为调用 Span 版本。
     */

    /// <summary>
    /// 按旧 grouped 逻辑拆分连通块。
    /// 
    /// 连通规则：
    /// - Pin 单独成组
    /// - Shape / Crystal 在同层左右相连
    /// - Crystal 还允许竖向相连
    /// 
    /// 这是原 ShapeGroupingService.GroupBy 的合并版。
    /// </summary>
    public List<ulong> GroupBy(ulong value)
    {
        Span<ulong> buffer = stackalloc ulong[Config.CellCount];
        int count = GroupByCore(value, buffer);

        var result = new List<ulong>(count);

        for (int i = 0; i < count; i++)
            result.Add(buffer[i]);

        return result;
    }

    /// <summary>
    /// GroupBy 的无分配版本：结果写入 groups（长度至少为 Config.CellCount），返回组数。
    /// 组顺序与原 List 版本逐项一致。
    /// </summary>
    internal int GroupByCore(ulong value, Span<ulong> groups)
    {
        var mask = BitShapeOps.GetMaskFast(value, Config, Masks);

        ulong maskC = mask.Crystal;
        ulong maskSC = mask.Shape | mask.Crystal;
        ulong maskP = mask.Pin;
        ulong maskPSC = maskP | maskSC;

        // 尚未分组的非空块。
        ulong remaining = maskPSC;

        int count = 0;

        while (remaining > 0)
        {
            // 取最低位 1，再扩展成该格完整 2 bit。
            ulong lowest = remaining & (~remaining + 1);
            lowest |= lowest << 1;

            if ((maskP & lowest) > 0)
            {
                // Pin 单独成组。
                groups[count++] = lowest;
                remaining &= ~lowest;
            }
            else
            {
                ulong connected = lowest;

                while (true)
                {
                    ulong last = connected;

                    // Shape / Crystal 同层左右连接。
                    ulong connectedLeftRight =
                        BitShapeOps.GetLeftRight(connected & maskSC, Config, Masks);

                    // Crystal 允许竖向连接。
                    ulong connectedVertical =
                        ((connected & maskC) << (2 * Config.Part))
                        | ((connected & maskC) >> (2 * Config.Part));

                    connected |= (maskSC & connectedLeftRight)
                              | (maskC & connectedVertical);

                    if (connected == last)
                        break;
                }

                groups[count++] = connected;
                remaining &= ~connected;
            }
        }

        return count;
    }

    /// <summary>
    /// 对“可下落部分”按支撑依赖顺序分组。
    /// 
    /// 返回顺序保证：
    /// - 先处理没有被其它组支撑的组
    /// 
    /// 这是原 ShapeGroupingService.GroupCanFall 的合并版。
    /// </summary>
    public Queue<ulong> GroupCanFall(ulong value)
    {
        /*
         * 拓扑序最多输出 Config.CellCount 个组（组之间互不相交）。
         */
        Span<ulong> buffer = stackalloc ulong[Config.CellCount];
        int count = GroupCanFallCore(value, buffer);

        var result = new Queue<ulong>(count);

        for (int i = 0; i < count; i++)
            result.Enqueue(buffer[i]);

        return result;
    }

    /// <summary>
    /// GroupCanFall 的无分配版本：结果按拓扑序写入 ordered，
    /// 返回写入数量。顺序与原 Queue 版本逐项一致。
    /// </summary>
    internal int GroupCanFallCore(ulong value, Span<ulong> ordered)
    {
        Span<ulong> groups = stackalloc ulong[Config.CellCount];
        int groupCount = GroupByCore(value, groups);

        if (groupCount == 0)
            return 0;

        Span<int> supported = stackalloc int[Config.CellCount];
        Span<ulong> adjacency = stackalloc ulong[Config.CellCount];
        Span<int> queue = stackalloc int[Config.CellCount];

        supported = supported[..groupCount];
        adjacency = adjacency[..groupCount];

        /*
         * 建图：
         * 若 group[i] 下移一层后与 group[j] 相交，则 i 被 j 支撑。
         *
         * adjacency[j] 的第 i 位表示 graph[j, i] = true。
         */
        int shift = 2 * Config.Part;

        for (int i = 0; i < groupCount - 1; i++)
        {
            ulong fall1 = groups[i] >> shift;
            ulong bitI = 1UL << i;

            for (int j = i + 1; j < groupCount; j++)
            {
                ulong fall2 = groups[j] >> shift;

                if ((fall1 & groups[j]) != 0)
                {
                    supported[i]++;
                    adjacency[i] |= 1UL << j;
                }

                if ((fall2 & groups[i]) != 0)
                {
                    supported[j]++;
                    adjacency[j] |= bitI;
                }
            }
        }

        // 拓扑排序：入度为 0 表示不被其它组支撑，可以先处理。
        int head = 0;
        int tail = 0;

        for (int i = 0; i < groupCount; i++)
        {
            if (supported[i] == 0)
                queue[tail++] = i;
        }

        int written = 0;

        while (head < tail)
        {
            int node = queue[head++];
            ordered[written++] = groups[node];

            for (int j = 0; j < groupCount; j++)
            {
                if ((adjacency[j] & (1UL << node)) == 0)
                    continue;

                supported[j]--;

                if (supported[j] == 0)
                    queue[tail++] = j;
            }
        }

        return written;
    }
}
