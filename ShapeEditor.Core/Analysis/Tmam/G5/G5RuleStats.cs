using System;
using System.Collections.Generic;

namespace ShapeEditor.Core.Analysis.Tmam.G5;

/// <summary>
/// 规则级三计数（阶段 A 的 <c>rules-hit.tsv</c>）：被求值 / 命中 / 被覆盖。
///
/// <para><b>口径</b>：</para>
/// <list type="bullet">
/// <item><b>evaluated</b>：求值器轮到这条规则、检查局部键与谓词的次数；</item>
/// <item><b>hit</b>：键与谓词都成立、命中并执行了动作的次数；</item>
/// <item><b>covered</b>：命中但对本层最终掩码没有任何增量的次数。</item>
/// </list>
///
/// <para><b>为什么 covered 只会出现在带 continue 的 strip 命中上</b>：当前求值器对掩码
/// 只做按位或（并集就是结果），不存在「先生效、后被覆盖」的规则；唯一被明确覆盖的情况，
/// 是带 <c>"continue": true</c> 的 strip 规则命中了，但它的掩码位已经被<b>前面</b>的
/// continue 规则全部并进来，自己没有带来新位。命中即停（<c>continue:false</c>）的规则
/// 即使掩码位冗余，也终止了后面的求值、对结果有影响，因此不计入 covered。</para>
///
/// <para><b>线程</b>：本类不是线程安全的；批量探针给每个工作线程一个实例，跑完后再合并。</para>
/// </summary>
public sealed class G5RuleStats
{
    /// <summary>I4 抬升表的表名（rules-hit.tsv 的 table 列）。</summary>
    public const string I4Table = "I4";

    /// <summary>一张表的计数数组（下标 = 规则位置 − 1）。</summary>
    private sealed class Counters
    {
        public long[] Evaluated = new long[8];

        public long[] Hit = new long[8];

        public long[] Covered = new long[8];
    }

    private readonly Dictionary<string, Counters> _tables = new(StringComparer.Ordinal);

    /// <summary>
    /// 前缀冗余计数：表 → 规则位置 → 每条顶层谓词的 <c>would_change</c>。
    /// 只在 <see cref="CollectPrefix"/> 打开时写入。
    /// </summary>
    private readonly Dictionary<string, Dictionary<int, long[]>> _prefix =
        new(StringComparer.Ordinal);

    /// <summary>是否收集 <c>--prefix-redundancy</c> 的 would_change（同一套插桩）。</summary>
    public bool CollectPrefix { get; }

    public G5RuleStats(bool collectPrefix = false)
    {
        CollectPrefix = collectPrefix;
    }

    /// <summary>表名集合（调试 / 报告用）。</summary>
    public IReadOnlyCollection<string> Tables => _tables.Keys;

    /// <summary>按表预分配计数数组；规则位置从 1 开始。</summary>
    public void Ensure(string table, int ruleCount)
    {
        if (ruleCount <= 0)
        {
            return;
        }

        Counters counters = GetOrAdd(table);

        if (counters.Evaluated.Length < ruleCount)
        {
            Grow(counters, ruleCount);
        }
    }

    /// <summary>记一次求值（<paramref name="position"/> 从 1 开始）。</summary>
    public void Record(string table, int position, bool hit, bool covered)
    {
        if (position <= 0)
        {
            return;
        }

        Counters counters = GetOrAdd(table);
        int index = position - 1;

        if (index >= counters.Evaluated.Length)
        {
            Grow(counters, index + 1);
        }

        counters.Evaluated[index]++;

        if (hit)
        {
            counters.Hit[index]++;
        }

        if (covered)
        {
            counters.Covered[index]++;
        }
    }

    /// <summary>该规则被求值的次数。</summary>
    public long Evaluated(string table, int position)
    {
        return Read(table, position, 0);
    }

    /// <summary>该规则命中的次数。</summary>
    public long Hit(string table, int position)
    {
        return Read(table, position, 1);
    }

    /// <summary>该规则命中但掩码已被覆盖（没有增量）的次数。</summary>
    public long Covered(string table, int position)
    {
        return Read(table, position, 2);
    }

    /// <summary>
    /// 记一条非 continue 规则的前缀冗余样本：<paramref name="values"/> 是该规则
    /// <b>每个顶层谓词</b>的取值；<paramref name="ruleReached"/> 为真表示规则确实轮到了
    /// （它前面没有非 continue 规则命中，且局部键成立——键不成立时删谓词也不会命中）。
    ///
    /// <para>对每个 <c>values[i] == false</c> 的项：若其它顶层项全部成立，
    /// 则删掉它这条规则就会命中，记一次 <c>would_change</c>。</para>
    /// </summary>
    public void RecordPrefixWouldChange(
        string table,
        int position,
        ReadOnlySpan<bool> values,
        bool ruleReached = true)
    {
        if (!CollectPrefix || position <= 0 || values.IsEmpty || !ruleReached)
        {
            return;
        }

        for (int index = 0; index < values.Length; index++)
        {
            if (values[index])
            {
                continue;
            }

            bool othersHold = true;

            for (int other = 0; other < values.Length && othersHold; other++)
            {
                if (other != index)
                {
                    othersHold = values[other];
                }
            }

            if (othersHold)
            {
                RecordPrefix(table, position, index);
            }
        }
    }

    /// <summary>谓词 <paramref name="termIndex"/> 的 would_change 次数。</summary>
    public long PrefixWouldChange(string table, int position, int termIndex)
    {
        if (termIndex < 0 ||
            !_prefix.TryGetValue(table, out Dictionary<int, long[]>? rules) ||
            !rules.TryGetValue(position, out long[]? counts) ||
            termIndex >= counts.Length)
        {
            return 0;
        }

        return counts[termIndex];
    }

    private void RecordPrefix(string table, int position, int termIndex)
    {
        if (!_prefix.TryGetValue(table, out Dictionary<int, long[]>? rules))
        {
            rules = new Dictionary<int, long[]>();
            _prefix[table] = rules;
        }

        if (!rules.TryGetValue(position, out long[]? counts))
        {
            counts = new long[Math.Max(termIndex + 1, 4)];
            rules[position] = counts;
        }
        else if (termIndex >= counts.Length)
        {
            Array.Resize(ref counts, Math.Max(termIndex + 1, counts.Length * 2));
            rules[position] = counts;
        }

        counts[termIndex]++;
    }

    private long Read(string table, int position, int kind)
    {
        if (position <= 0 || !_tables.TryGetValue(table, out Counters? counters))
        {
            return 0;
        }

        int index = position - 1;

        if (index >= counters.Evaluated.Length)
        {
            return 0;
        }

        return kind switch
        {
            1 => counters.Hit[index],
            2 => counters.Covered[index],
            _ => counters.Evaluated[index]
        };
    }

    private Counters GetOrAdd(string table)
    {
        if (_tables.TryGetValue(table, out Counters? counters))
        {
            return counters;
        }

        counters = new Counters();
        _tables[table] = counters;

        return counters;
    }

    private static void Grow(Counters counters, int size)
    {
        int capacity = counters.Evaluated.Length;

        while (capacity < size)
        {
            capacity *= 2;
        }

        Array.Resize(ref counters.Evaluated, capacity);
        Array.Resize(ref counters.Hit, capacity);
        Array.Resize(ref counters.Covered, capacity);
    }
}
