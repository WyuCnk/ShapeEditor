using ShapeEditor.Core.Collections;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Research.Compare;
using ShapeEditor.Core.Research.Search;
using ShapeEditor.Core.Search;

namespace ShapeEditor.Tests;

/// <summary>
/// 分层位集（HierarchicalBitset）与搜索位集/并行路径的单元测试。
///
/// 覆盖：
/// - 随机 100 万个值：TryAdd / Contains / Count 与 HashSet 完全一致；
/// - 重复插入、越界高位掩码、层数可配置；
/// - 8 线程并发插入：计数不重不漏；
/// - 2 bit/值的状态机（AddQueued / TryClearQueued / Remove）与模型一致；
/// - 4q2l 小搜索：哈希 / 位集 / 并行三种模式集合相等、计数一致。
/// </summary>
internal static class HierarchicalBitsetTests
{
    /// <summary>
    /// 随机 100 万个值（含重复）与 HashSet 对照。
    /// </summary>
    public static void RandomMillionMatchesHashSet()
    {
        var random = new Random(20261202);
        var reference = new HashSet<ulong>();
        var bitset = new HierarchicalBitset(32, [8, 8, 8, 8]);

        for (int i = 0; i < 1_000_000; i++)
        {
            // 取值压缩到 2^24，故意制造大量重复。
            ulong value = (ulong)random.Next(1 << 24);

            bool expected = reference.Add(value);
            bool actual = bitset.TryAdd(value);

            if (expected != actual)
            {
                throw new InvalidOperationException(
                    $"第 {i} 次 TryAdd({value}) 返回 {actual}，期望 {expected}");
            }
        }

        Assert.Equal((long)reference.Count, bitset.Count, "Count 与 HashSet 不一致");
        Assert.Equal(reference.Count, (int)bitset.Count);

        foreach (ulong value in reference)
        {
            if (!bitset.Contains(value))
                throw new InvalidOperationException($"位集缺少 {value}");
        }

        // 随机抽查不存在的值。
        for (int i = 0; i < 100_000; i++)
        {
            ulong value = 0x0100_0000UL + (ulong)random.Next(1 << 24);
            Assert.Equal(reference.Contains(value), bitset.Contains(value));
        }
    }

    /// <summary>
    /// 升序枚举必须覆盖全部值且严格递增。
    /// </summary>
    public static void EnumerationIsAscendingAndComplete()
    {
        var random = new Random(7);
        var bitset = new HierarchicalBitset(40, [8, 8, 8, 4, 4, 8]);
        var reference = new HashSet<ulong>();

        for (int i = 0; i < 200_000; i++)
        {
            ulong value = ((ulong)random.NextInt64(1 << 20) << 20)
                          | (ulong)random.NextInt64(1 << 20);

            reference.Add(value);
            bitset.TryAdd(value);
        }

        var enumerated = bitset.EnumerateValues().ToArray();

        Assert.Equal(reference.Count, enumerated.Length, "枚举数量不一致");
        Assert.Equal(reference.Count, (int)bitset.Count);

        for (int i = 0; i < enumerated.Length; i++)
        {
            if (i > 0 && enumerated[i] <= enumerated[i - 1])
                throw new InvalidOperationException("枚举结果不是严格升序");

            Assert.True(reference.Contains(enumerated[i]), "枚举出现不存在的值");
        }
    }

    /// <summary>
    /// 越界高位被掩掉：keyBits 之外的变化视为同一个值。
    /// </summary>
    public static void OutOfRangeBitsAreMasked()
    {
        var bitset = new HierarchicalBitset(20, [4, 8, 8]);
        ulong value = 0x12345UL;

        Assert.True(bitset.TryAdd(value | (1UL << 40)));
        Assert.True(bitset.Contains(value), "高位应被掩掉");

        // 同一个值（含不同高位）再次插入必须返回 false。
        Assert.False(bitset.TryAdd(value | (1UL << 63)));
        Assert.Equal(1L, bitset.Count);
        Assert.True(bitset.Contains(value | (1UL << 55)));
    }

    /// <summary>
    /// 层数可配置：同一批值在不同层数下结果一致。
    /// </summary>
    public static void CustomLayerConfigurationsAgree()
    {
        var random = new Random(99);
        var configurations = new (int KeyBits, int[] Layers)[]
        {
            (32, [8, 8, 8, 8]),
            (32, [4, 4, 8, 8, 8]),
            (40, [8, 8, 8, 4, 4, 8]),
            (40, [4, 4, 8, 8, 8, 8]),
            (48, [8, 8, 8, 8, 8, 8]),
        };

        var values = new ulong[50_000];

        for (int i = 0; i < values.Length; i++)
            values[i] = (ulong)random.NextInt64() & ((1UL << 40) - 1);

        foreach ((int keyBits, int[] layers) in configurations)
        {
            ulong mask = keyBits == 64 ? ulong.MaxValue : (1UL << keyBits) - 1;
            var expected = new HashSet<ulong>();
            var bitset = new HierarchicalBitset(keyBits, layers);

            foreach (ulong value in values)
            {
                ulong masked = value & mask;

                if (expected.Add(masked))
                    Assert.True(bitset.TryAdd(value), "不同层数下 TryAdd 成功次数不一致");
                else
                    Assert.False(bitset.TryAdd(value), "不同层数下 TryAdd 返回值不一致");
            }

            Assert.Equal((long)expected.Count, bitset.Count, "不同层数下 Count 不一致");

            foreach (ulong value in expected)
                Assert.True(bitset.Contains(value), "不同层数下 Contains 不一致");
        }
    }

    /// <summary>
    /// 8 线程并发插入：最终计数等于去重后的数量。
    /// </summary>
    public static void ConcurrentInsertsAreExact()
    {
        const int perThread = 200_000;
        const int threads = 8;

        var bitset = new HierarchicalBitset(32, [8, 8, 8, 8]);
        var expected = new HashSet<ulong>();

        // 所有线程写同一份值域：有大量竞争与重复。
        for (int i = 0; i < perThread; i++)
            expected.Add((ulong)(i % 50_000));

        long newlyAdded = 0;

        Parallel.For(0, threads, _ =>
        {
            for (int i = 0; i < perThread; i++)
            {
                if (bitset.TryAdd((ulong)(i % 50_000)))
                    Interlocked.Increment(ref newlyAdded);
            }
        });

        Assert.Equal((long)expected.Count, bitset.Count, "并发插入后 Count 不对");
        Assert.Equal((long)expected.Count, newlyAdded, "并发 TryAdd 成功次数不对");

        foreach (ulong value in expected)
            Assert.True(bitset.Contains(value), "并发插入后缺少值");
    }

    /// <summary>
    /// 2 bit/值状态机与 HashSet + queued 模型逐操作一致。
    /// </summary>
    public static void TwoStateOperationsMatchModel()
    {
        var random = new Random(12345);
        var bitset = new HierarchicalBitset(32, [8, 8, 8, 8], stateBits: 2);

        var present = new HashSet<ulong>();
        var queued = new HashSet<ulong>();

        for (int step = 0; step < 500_000; step++)
        {
            ulong value = (ulong)random.Next(1 << 16);
            int operation = random.Next(4);

            switch (operation)
            {
                case 0:
                {
                    bool expectedAdd = !present.Contains(value);
                    bool actualAdd = bitset.TryAddQueued(value);

                    Assert.Equal(expectedAdd, actualAdd, "TryAddQueued 返回值不一致");

                    if (expectedAdd)
                    {
                        present.Add(value);
                        queued.Add(value);
                    }

                    break;
                }

                case 1:
                {
                    bool expectedClear = present.Contains(value) && queued.Contains(value);
                    bool actualClear = bitset.TryClearQueued(value);

                    Assert.Equal(expectedClear, actualClear, "TryClearQueued 返回值不一致");

                    if (expectedClear)
                        queued.Remove(value);

                    break;
                }

                case 2:
                {
                    bool expectedRemove = present.Contains(value);
                    bool actualRemove = bitset.TryRemove(value);

                    Assert.Equal(expectedRemove, actualRemove, "TryRemove 返回值不一致");

                    if (expectedRemove)
                    {
                        present.Remove(value);
                        queued.Remove(value);
                    }

                    break;
                }

                default:
                    Assert.Equal(present.Contains(value), bitset.Contains(value), "Contains 不一致");
                    Assert.Equal(queued.Contains(value), bitset.IsQueued(value), "IsQueued 不一致");
                    break;
            }

            Assert.Equal((long)present.Count, bitset.Count, "Count 不一致");
            Assert.Equal((long)queued.Count, bitset.QueuedCount, "QueuedCount 不一致");
        }
    }

    /// <summary>
    /// 4q2l 小搜索：哈希 / 位集 / 并行 三种模式集合相等、计数一致。
    /// </summary>
    public static void SearchModesAgreeOnTinyConfig()
    {
        static SearchResult Run(SearchOptions options) =>
            new UnswappableSearchService().Run(options);

        SearchResult hash = Run(new SearchOptions
        {
            Layer = 2,
            Part = 4,
            PerLogCount = 0,
        });

        SearchResult bitset = Run(new SearchOptions
        {
            Layer = 2,
            Part = 4,
            PerLogCount = 0,
            UseBitset = true,
        });

        SearchResult parallel = Run(new SearchOptions
        {
            Layer = 2,
            Part = 4,
            PerLogCount = 0,
            Parallelism = 4,
        });

        foreach (SearchResult candidate in new[] { bitset, parallel })
        {
            Assert.Equal(hash.Statistics.TraversedCount, candidate.Statistics.TraversedCount);
            Assert.Equal(hash.Statistics.CornerCount, candidate.Statistics.CornerCount);
            Assert.Equal(hash.Statistics.HalfCount, candidate.Statistics.HalfCount);
            Assert.Equal(hash.Statistics.UnswappableShapeCount, candidate.Statistics.UnswappableShapeCount);

            ComparisonResult comparison = ShapeSetComparer.MergeJoin(
                hash.UnswappableShapes.Sort().Stream(),
                candidate.UnswappableShapes.Sort().Stream());

            Assert.Equal(0L, comparison.OnlyACount, "集合 OnlyA 应为 0");
            Assert.Equal(0L, comparison.OnlyBCount, "集合 OnlyB 应为 0");
        }
    }

    /// <summary>
    /// 位集键空间按 Part * Layer * 2 计算（4q3l = 24 bit、4q4l = 32 bit、4q5l = 40 bit）。
    /// </summary>
    public static void KeySpaceFollowsShapeDimensions()
    {
        foreach ((int layer, int part, int expectedBits) in new[]
                 {
                     (2, 4, 16),
                     (3, 4, 24),
                     (4, 4, 32),
                     (5, 4, 40),
                     (6, 4, 48),
                     (8, 4, 64),
                 })
        {
            var config = new ShapeConfig(layer, part);
            int keyBits = config.Part * config.Layer * 2;

            Assert.Equal(expectedBits, keyBits);

            var bitset = new HierarchicalBitset(keyBits);
            Assert.Equal(keyBits, bitset.KeyBits);
            Assert.Equal(0L, bitset.Count);
        }
    }
}
