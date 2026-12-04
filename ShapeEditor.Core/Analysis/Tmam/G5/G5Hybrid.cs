using ShapeEditor.Core.Models;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>
/// hybrid：<b>会增长的块集合</b>（不是静态区域）。
///
/// <list type="bullet">
/// <item><b>初始化</b>：顶部连续、不含晶体的非空层，整层的块并入；</item>
/// <item><b>拆除</b>：I2 每层 strip 掉的块并入；</item>
/// <item><b>deny / S1 / S2</b>：把多拆的块从 hybrid 移出（还回去）。</item>
/// </list>
///
/// <para><c>stack = hybrid − deny</c>；因为 deny 直接从集合里移出，所以
/// <b>当前 hybrid 就是 stack</b>；<c>swapOnly = 目标图形 − stack</c>。</para>
///
/// <para>按 (层, 象限) 记录单元格；只记非空格（空格与否不影响图形运算）。</para>
/// </summary>
public sealed class G5Hybrid
{
    private readonly bool[,] _cells;

    public G5Hybrid(int layerCount, int partCount)
    {
        if (layerCount < 0)
        {
            layerCount = 0;
        }

        if (partCount < 0)
        {
            partCount = 0;
        }

        _cells = new bool[layerCount, partCount];
    }

    /// <summary>层数。</summary>
    public int LayerCount => _cells.GetLength(0);

    /// <summary>象限数。</summary>
    public int PartCount => _cells.GetLength(1);

    /// <summary>当前块数。</summary>
    public int Count { get; private set; }

    /// <summary>是否为空集合。</summary>
    public bool IsEmpty => Count == 0;

    /// <summary>该格是否在 hybrid 里。</summary>
    public bool Contains(int layer, int part)
    {
        return layer >= 0 && layer < LayerCount &&
               part >= 0 && part < PartCount &&
               _cells[layer, part];
    }

    /// <summary>把一格并入 hybrid；返回是否是新加入的。</summary>
    public bool Add(int layer, int part)
    {
        if (layer < 0 || layer >= LayerCount || part < 0 || part >= PartCount)
        {
            return false;
        }

        if (_cells[layer, part])
        {
            return false;
        }

        _cells[layer, part] = true;
        Count++;

        return true;
    }

    /// <summary>把一格从 hybrid 移出（deny / 还回去）；返回是否真的移出了。</summary>
    public bool Remove(int layer, int part)
    {
        if (!Contains(layer, part))
        {
            return false;
        }

        _cells[layer, part] = false;
        Count--;

        return true;
    }

    /// <summary>把某一层里<b>非空</b>的块整层并入（层初始化用）。</summary>
    public int AddLayer(ShapeDocument shape, int layer)
    {
        if (layer < 0 || layer >= Math.Min(shape.LayerCount, LayerCount))
        {
            return 0;
        }

        int added = 0;

        for (int part = 0; part < Math.Min(shape.PartCount, PartCount); part++)
        {
            if (shape[layer, part].Type == CellType.Empty)
            {
                continue;
            }

            if (Add(layer, part))
            {
                added++;
            }
        }

        return added;
    }

    /// <summary>当前 hybrid 的所有格子（层, 象限）。</summary>
    public IReadOnlyList<(int Layer, int Part)> Cells()
    {
        var cells = new List<(int Layer, int Part)>(Count);

        for (int layer = 0; layer < LayerCount; layer++)
        {
            for (int part = 0; part < PartCount; part++)
            {
                if (_cells[layer, part])
                {
                    cells.Add((layer, part));
                }
            }
        }

        return cells;
    }

    /// <summary>按层统计块数（日志用）。</summary>
    public string Describe()
    {
        if (Count == 0)
        {
            return "hybrid 0 格";
        }

        var layers = new List<string>();

        for (int layer = 0; layer < LayerCount; layer++)
        {
            int count = 0;

            for (int part = 0; part < PartCount; part++)
            {
                if (_cells[layer, part])
                {
                    count++;
                }
            }

            if (count > 0)
            {
                layers.Add($"L{layer}:{count}");
            }
        }

        return $"hybrid {Count} 格（{string.Join(" ", layers)}）";
    }
}
