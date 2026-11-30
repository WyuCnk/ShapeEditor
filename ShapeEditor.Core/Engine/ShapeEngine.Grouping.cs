using ShapeEditor.Core.Bitwise;

namespace ShapeEditor.Core.Engine;

public sealed partial class ShapeEngine
{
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
        List<ulong> result = [];

        var mask = BitShapeOps.GetMaskFast(value, Config, Masks);

        ulong maskC = mask.Crystal;
        ulong maskSC = mask.Shape | mask.Crystal;
        ulong maskP = mask.Pin;
        ulong maskPSC = maskP | maskSC;

        // 尚未分组的非空块。
        ulong remaining = maskPSC;

        while (remaining > 0)
        {
            // 取最低位 1，再扩展成该格完整 2 bit。
            ulong lowest = remaining & (~remaining + 1);
            lowest |= lowest << 1;

            if ((maskP & lowest) > 0)
            {
                // Pin 单独成组。
                result.Add(lowest);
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
                        BitShapeOps.GetLeftRight(connected & maskSC, Config);

                    // Crystal 允许竖向连接。
                    ulong connectedVertical =
                        ((connected & maskC) << (2 * Config.Part))
                        | ((connected & maskC) >> (2 * Config.Part));

                    connected |= (maskSC & connectedLeftRight)
                              | (maskC & connectedVertical);

                    if (connected == last)
                        break;
                }

                result.Add(connected);
                remaining &= ~connected;
            }
        }

        return result;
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
        Queue<ulong> result = [];

        var groups = GroupBy(value);
        if (groups.Count == 0)
            return result;

        int[] supported = new int[groups.Count];
        bool[,] graph = new bool[groups.Count, groups.Count];

        // 建图：
        // 若 group[i] 下移一层后与 group[j] 相交，则 i 被 j 支撑。
        for (int i = 0; i < groups.Count - 1; i++)
        {
            ulong fall1 = groups[i] >> (2 * Config.Part);

            for (int j = i + 1; j < groups.Count; j++)
            {
                ulong fall2 = groups[j] >> (2 * Config.Part);

                if ((fall1 & groups[j]) != 0)
                {
                    supported[i]++;
                    graph[i, j] = true;
                }

                if ((fall2 & groups[i]) != 0)
                {
                    supported[j]++;
                    graph[j, i] = true;
                }
            }
        }

        // 拓扑排序：
        // 入度为 0 表示不被其它组支撑，可以先处理。
        Queue<int> queue = [];

        for (int i = 0; i < supported.Length; i++)
        {
            if (supported[i] == 0)
                queue.Enqueue(i);
        }

        while (queue.Count > 0)
        {
            int node = queue.Dequeue();
            result.Enqueue(groups[node]);

            for (int j = 0; j < groups.Count; j++)
            {
                if (graph[j, node])
                {
                    supported[j]--;

                    if (supported[j] == 0)
                        queue.Enqueue(j);
                }
            }
        }

        return result;
    }
}