using System.IO;
using ShapeEditor.Core.Bitwise;
using ShapeEditor.Core.Config;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Research.Compare;
using ShapeEditor.Core.Research.Search;
using ShapeEditor.Core.Research.Sets;
using ShapeEditor.Core.Research.Verify;
using ShapeEditor.Core.Search;
using ShapeEditor.Core.Storage;

namespace ShapeEditor.Tests;

/// <summary>
/// P1 服务层测试。
///
/// 常规测试只跑小集合与短时间搜索；
/// 4q4l 全量回归（约 3 分钟）放在探针里：
///   SHAPE_MIGRATION_P1=search
/// 见 MigrationP1Probe。
/// </summary>
internal static class MigrationP1Tests
{
    public static readonly ShapeConfig Config4x4 = new(4, 4);

    #region ShapeSet：构造 / 空集 / Contains

    public static void ShapeSetConstructionAndEmpty()
    {
        Assert.Equal(0, ShapeSet.Empty.Count);
        Assert.False(ShapeSet.Empty.Contains(0));
        Assert.Equal(0, ShapeSet.Empty.Stream().Count());
        Assert.Equal(0, ShapeSet.Empty.StreamItems().Count());
        Assert.Equal(0, ShapeSet.Empty.Sort().Count);
        Assert.Equal(0, ShapeSet.Empty.Normalize(Config4x4).Count);

        var set = new ShapeSet([7UL, 3UL, 7UL, 9UL, 3UL]);

        Assert.Equal(3, set.Count);
        Assert.True(set.Contains(3));
        Assert.True(set.Contains(7));
        Assert.True(set.Contains(9));
        Assert.False(set.Contains(8));

        var empty = new ShapeSet([]);
        Assert.Equal(0, empty.Count);

        var one = ShapeSet.Of(42);
        Assert.Equal(1, one.Count);
        Assert.True(one.Contains(42));
    }

    #endregion

    #region ShapeSet：Union / Difference / Intersect

    public static void ShapeSetUnion()
    {
        ShapeSet a = Set(1, 2, 3);
        ShapeSet b = Set(3, 4, 5);

        AssertSequence(Set(1, 2, 3, 4, 5), a.Union(b));

        Assert.Equal(0, ShapeSet.Empty.Union(ShapeSet.Empty).Count);
        AssertSequence(a, a.Union(ShapeSet.Empty));
        AssertSequence(a, ShapeSet.Empty.Union(a));
        AssertSequence(a, a.Union(a));

        // 不可变：入参不能被 Union 修改。
        AssertSequence(Set(1, 2, 3), a);
        AssertSequence(Set(3, 4, 5), b);
    }

    public static void ShapeSetDifference()
    {
        ShapeSet a = Set(1, 2, 3, 4);
        ShapeSet b = Set(3, 4, 5);

        AssertSequence(Set(1, 2), a.Difference(b));
        AssertSequence(a, a.Difference(ShapeSet.Empty));
        Assert.Equal(0, ShapeSet.Empty.Difference(a).Count);
        Assert.Equal(0, a.Difference(a).Count);
        AssertSequence(a, a.Difference(Set(99, 100)));

        AssertSequence(Set(1, 2, 3, 4), a);
        AssertSequence(Set(3, 4, 5), b);
    }

    public static void ShapeSetIntersect()
    {
        ShapeSet a = Set(1, 2, 3, 4);
        ShapeSet b = Set(3, 4, 5);

        AssertSequence(Set(3, 4), a.Intersect(b));
        AssertSequence(Set(3, 4), b.Intersect(a));
        Assert.Equal(0, a.Intersect(ShapeSet.Empty).Count);
        Assert.Equal(0, ShapeSet.Empty.Intersect(a).Count);
        Assert.Equal(0, a.Intersect(Set(99, 100)).Count);
        AssertSequence(a, a.Intersect(Set(1, 2, 3, 4, 5, 6)));

        AssertSequence(Set(1, 2, 3, 4), a);
        AssertSequence(Set(3, 4, 5), b);
    }

    #endregion

    #region ShapeSet：Normalize / Sort / Stream

    /// <summary>
    /// 同一图形的 4 种旋转必须归一到同一个 ulong；
    /// 镜像也归一（旧项目 ShapeValueOps.EquivalentShapeValue 是旋转+翻转取最小）。
    /// </summary>
    public static void ShapeSetNormalizeRotations()
    {
        ulong value = ShapeBridge.FromShortCode(
            "cr--CuP-:--Cu----:P---cr--:Cu------",
            Config4x4);

        var masks = new ShapeMasks(Config4x4);

        Span<ulong> variants = stackalloc ulong[16];

        int variantCount = ShapeValueOps.GetEquivalentShapeVariants(
            value,
            Config4x4,
            masks,
            variants);

        Assert.True(variantCount > 1, "样例太对称，无法验证旋转归一化");

        ulong expected = ShapeValueOps.EquivalentShapeValue(
            value,
            Config4x4,
            masks);

        var rotations = new List<ulong>();

        for (int angle = 0; angle < Config4x4.Part; angle++)
            rotations.Add(ShapeValueOps.RotateValue(value, angle, Config4x4));

        ShapeSet normalized = new ShapeSet(rotations).Normalize(Config4x4);

        Assert.Equal(1, normalized.Count);
        Assert.Equal(expected, normalized.ToArray()[0]);

        // 镜像也要归一：等价类不是只含 4 个旋转。
        ulong flipped = ShapeValueOps.FlipValue(value, Config4x4, masks);
        Assert.Equal(expected, new ShapeSet([flipped]).Normalize(Config4x4).ToArray()[0]);

        // 高位必须被截断，不参与等价类比较。
        ulong dirty = value | (0xDEADUL << 40);
        Assert.Equal(expected, new ShapeSet([dirty]).Normalize(Config4x4).ToArray()[0]);

        // 重复项归一后仍然只有一个元素。
        Assert.Equal(1, new ShapeSet([value, value, dirty]).Normalize(Config4x4).Count);
    }

    /// <summary>
    /// Normalize 逐项与 ShapeValueOps.EquivalentShapeValue 相等。
    /// </summary>
    public static void ShapeSetNormalizeMatchesReference()
    {
        var masks = new ShapeMasks(Config4x4);
        var random = new Random(20261130);
        var values = new List<ulong>();

        for (int i = 0; i < 200; i++)
        {
            ulong raw = ((ulong)(uint)random.NextInt64() << 32)
                | (uint)random.NextInt64();

            values.Add(raw & masks.TotalMask);
        }

        ShapeSet source = new(values);
        ShapeSet normalized = source.Normalize(Config4x4);

        var expected = new HashSet<ulong>();

        foreach (ulong value in source.StreamItems())
        {
            expected.Add(
                ShapeValueOps.EquivalentShapeValue(
                    value,
                    Config4x4,
                    masks));
        }

        Assert.Equal(expected.Count, normalized.Count);

        foreach (ulong value in expected)
            Assert.True(normalized.Contains(value), $"缺少归一化值 {value:X16}");
    }

    public static void ShapeSetSort()
    {
        var set = new ShapeSet([5UL, 1UL, 3UL, 1UL, 2UL]);

        AssertExactSequence(new ulong[] { 1, 2, 3, 5 }, set.Sort().ToArray());
        AssertExactSequence(new ulong[] { 1, 2, 3, 5 }, set.Sort().StreamItems().ToArray());

        Assert.Equal(0, ShapeSet.Empty.Sort().Count);
        Assert.Equal(1, Set(9).Sort().Count);

        ShapeSet sorted = set.Sort();
        AssertSequence(sorted, sorted.Sort());
    }

    public static void ShapeSetStreamAndImmutability()
    {
        ShapeSet set = Set(10, 20, 30, 40);

        var streamed = new List<ulong>();

        foreach (ulong value in set.StreamItems())
        {
            streamed.Add(value);

            if (streamed.Count == 2)
                break;
        }

        Assert.Equal(2, streamed.Count);

        ulong[] copy = set.ToArray();
        copy[0] = 999;

        Assert.False(set.Contains(999), "ToArray 返回的数组不能回写集合");

        ShapeSet union = set.Union(Set(50));
        Assert.Equal(4, set.Count);
        Assert.Equal(5, union.Count);

        ShapeSet difference = set.Difference(Set(10));
        Assert.Equal(4, set.Count);
        Assert.Equal(3, difference.Count);

        ShapeSet normalized = set.Normalize(Config4x4);
        Assert.Equal(4, set.Count);
        Assert.True(normalized.Count > 0);
        Assert.True(normalized.Count <= set.Count, "归一化只能合并等价项");
    }

    /// <summary>
    /// Stream() 返回批次：最后一批可以短于 batchSize，空集不产生批次。
    /// </summary>
    public static void ShapeSetStreamBatches()
    {
        ShapeSet set = Set(10, 20, 30, 40, 50);

        ulong[][] batches = set.Stream(batchSize: 2).ToArray();

        Assert.Equal(3, batches.Length);
        Assert.Equal(2, batches[0].Length);
        Assert.Equal(2, batches[1].Length);
        Assert.Equal(1, batches[2].Length);
        Assert.Equal(set.Count, batches.Sum(batch => batch.Length));

        ulong[][] empty = ShapeSet.Empty.Stream(2).ToArray();
        Assert.Equal(0, empty.Length);

        AssertExactSequence(
            set.Sort().ToArray(),
            set.Stream(batchSize: 3).SelectMany(batch => batch).OrderBy(value => value).ToArray());

        Assert.Throws<ArgumentOutOfRangeException>(
            () => set.Stream(batchSize: 0).ToArray());
    }

    #endregion

    #region Compare

    public static void ShapeSetComparerCountsAndDifferences()
    {
        ShapeSet a = Set(1, 2, 3);
        ShapeSet b = Set(3, 4);

        ComparisonResult result = ShapeSetComparer.Compare(a, b);

        Assert.Equal(2L, result.OnlyACount);
        Assert.Equal(1L, result.OnlyBCount);
        Assert.Equal(1L, result.BothCount);
        Assert.Equal(3L, result.TotalA);
        Assert.Equal(2L, result.TotalB);
        Assert.False(result.AreEqual);

        AssertSequence(Set(1, 2), result.OnlyA!);
        AssertSequence(Set(4), result.OnlyB!);

        ComparisonResult same = ShapeSetComparer.Compare(a, Set(3, 2, 1));
        Assert.True(same.AreEqual);
        Assert.Equal(3L, same.BothCount);
        Assert.Equal(0, same.OnlyACount);
        Assert.Equal(0, same.OnlyBCount);
    }

    public static void ShapeSetComparerEmptyAndIdentity()
    {
        ComparisonResult empty = ShapeSetComparer.Compare(ShapeSet.Empty, ShapeSet.Empty);
        Assert.True(empty.AreEqual);
        Assert.Equal(0L, empty.BothCount);

        ComparisonResult left = ShapeSetComparer.Compare(Set(1, 2), ShapeSet.Empty);
        Assert.False(left.AreEqual);
        Assert.Equal(2L, left.OnlyACount);
        AssertSequence(Set(1, 2), left.OnlyA!);

        ShapeSet one = Set(1, 2);
        ComparisonResult identity = ShapeSetComparer.Compare(one, one);
        Assert.True(identity.AreEqual);
        Assert.Equal(2L, identity.BothCount);
    }

    /// <summary>
    /// 有序双流归并与集合版 Compare 对同一对数据必须给出相同计数，
    /// 且 MergeJoin 不物化差集。
    /// </summary>
    public static void ShapeSetComparerMergeJoinMatchesCompare()
    {
        ulong[] left = [1, 2, 3, 5, 8, 13, 21];
        ulong[] right = [2, 3, 4, 5, 9, 13];

        ComparisonResult sets = ShapeSetComparer.Compare(
            new ShapeSet(left),
            new ShapeSet(right));

        ComparisonResult merged = ShapeSetComparer.MergeJoin(
            Batches(left, 3),
            Batches(right, 2));

        Assert.Equal(sets.OnlyACount, merged.OnlyACount);
        Assert.Equal(sets.OnlyBCount, merged.OnlyBCount);
        Assert.Equal(sets.BothCount, merged.BothCount);
        Assert.Equal(sets.AreEqual, merged.AreEqual);
        Assert.False(merged.HasDifferenceSets, "MergeJoin 不应物化差集");

        ComparisonResult empty = ShapeSetComparer.MergeJoin(
            [],
            Batches(right, 2));

        Assert.Equal(0L, empty.BothCount);
        Assert.Equal(6L, empty.OnlyBCount);

        ComparisonResult same = ShapeSetComparer.MergeJoin(
            Batches(left, 2),
            Batches(left, 5));

        Assert.True(same.AreEqual);
        Assert.Equal((long)left.Length, same.BothCount);

        // 防御性去重：重复值按集合语义处理。
        ComparisonResult duplicate = ShapeSetComparer.MergeJoin(
            Batches([1, 1, 2], 2),
            Batches([1, 2, 2], 2));

        Assert.True(duplicate.AreEqual);
        Assert.Equal(2L, duplicate.BothCount);

        // 乱序必须报错，避免静默算错。
        Assert.Throws<InvalidOperationException>(
            () => ShapeSetComparer.MergeJoin(
                Batches([3, 1, 2], 2),
                Batches([1, 2, 3], 2)));
    }

    #endregion

    #region ShapeSetStore 流式读取

    public static void ShapeSetStoreStreamBatchesHonorsBoundaries()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            $"shapeeditor-p1-{Guid.NewGuid():N}.bin");

        ulong[] values = [3, 5, 7, 11, 13, 17, 19];

        try
        {
            using (var writer = new ShapeSetBinWriter(
                       path,
                       Config4x4,
                       ShapeSetFlags.Sorted | ShapeSetFlags.Unique))
            {
                writer.WriteRange(values);
            }

            using (ShapeSetBatchStream stream = ShapeSetStore.OpenBatches(path, batchSize: 3))
            {
                Assert.Equal(7L, stream.Header.Count);
                Assert.Equal(Config4x4, stream.Config);

                ulong[][] batches = stream.Batches.ToArray();

                Assert.Equal(3, batches.Length);
                Assert.Equal(3, batches[0].Length);
                Assert.Equal(3, batches[1].Length);
                Assert.Equal(1, batches[2].Length);
                AssertExactSequence(values, batches.SelectMany(batch => batch).ToArray());
            }

            IEnumerable<ulong[]> lazy = ShapeSetStore.StreamBatches(
                path,
                batchSize: 4,
                out ShapeSetHeader header);

            ulong[][] lazyBatches = lazy.ToArray();

            Assert.Equal(7L, header.Count);
            Assert.Equal(2, lazyBatches.Length);
            Assert.Equal(4, lazyBatches[0].Length);
            Assert.Equal(3, lazyBatches[1].Length);
            AssertExactSequence(values, lazyBatches.SelectMany(batch => batch).ToArray());
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    #endregion

    #region Verify

    public static void VerifyCanonicalPasses()
    {
        var masks = new ShapeMasks(Config4x4);

        ulong value = ShapeBridge.FromShortCode(
            "cr--CuP-:--Cu----:P---cr--:Cu------",
            Config4x4);

        ShapeSet set = new([
            0UL,
            ShapeValueOps.EquivalentShapeValue(value, Config4x4, masks),
        ]);

        var result = new VerifyService().Run(set, Config4x4);

        Assert.True(result.AllPassed, result.Describe());
        Assert.Equal(2L, result.ProcessedCount);
        Assert.Equal(2L, result.PassedCount);
        Assert.Equal(0L, result.FailedCount);
        Assert.Equal(0, result.FailedShapes.Count);
        Assert.Equal(0L, result.RuleFailureCounts["in-range"]);
        Assert.Equal(0L, result.RuleFailureCounts["equivalent-normalized"]);
        Assert.True(result.RuleSnapshot.Any(line => line.StartsWith("Rule[", StringComparison.Ordinal)));
    }

    public static void VerifyCanonicalDetectsNonNormalized()
    {
        ulong nonNormalized = ShapeBridge.FromShortCode("--Cu----", Config4x4);

        var result = new VerifyService().Run(
            new ShapeSet([nonNormalized]),
            Config4x4);

        Assert.False(result.AllPassed);
        Assert.Equal(1L, result.FailedCount);
        Assert.True(result.FailedShapes.Contains(nonNormalized));
        Assert.Equal(1L, result.RuleFailureCounts["equivalent-normalized"]);
        Assert.True(
            result.FirstFailureRuleIds.Contains("equivalent-normalized"),
            "首个失败应记录 equivalent-normalized");
        Assert.True(!string.IsNullOrEmpty(result.FirstFailureCode));
    }

    public static void VerifyInRangeDetectsHighBits()
    {
        ulong dirty = 1UL << 40;

        var result = new VerifyService().Run(
            new ShapeSet([dirty]),
            Config4x4,
            new VerifyOptions { Experiment = "in-range" });

        Assert.Equal(1L, result.FailedCount);
        Assert.Equal(1L, result.RuleFailureCounts["in-range"]);
        Assert.True(result.FailedShapes.Contains(dirty));
    }

    public static void VerifyStopOnFirstFailure()
    {
        ulong dirty1 = 1UL << 40;
        ulong dirty2 = 1UL << 41;

        var result = new VerifyService().Run(
            new ShapeSet([dirty1, dirty2]),
            Config4x4,
            new VerifyOptions
            {
                Experiment = "in-range",
                StopOnFirstFailure = true,
            });

        Assert.Equal(1L, result.ProcessedCount);
        Assert.Equal(1L, result.FailedCount);
        Assert.Equal(2L, result.TotalCount);
    }

    public static void VerifyUnknownExperimentThrows()
    {
        Assert.Throws<ArgumentException>(
            () => new VerifyService().Run(
                ShapeSet.Empty,
                Config4x4,
                new VerifyOptions { Experiment = "not-registered" }));
    }

    public static void VerifyProgressReports()
    {
        var sink = new ProgressSink<VerifyProgress>();
        var set = new ShapeSet([0UL, 1UL, 2UL, 3UL]);

        var result = new VerifyService().Run(
            set,
            Config4x4,
            new VerifyOptions
            {
                Experiment = "in-range",
                ProgressInterval = 1,
                Progress = sink,
            });

        Assert.Equal(4L, result.ProcessedCount);
        Assert.True(sink.Values.Count >= 2, "至少应有开始和结束两次进度");
        Assert.Equal(4L, sink.Values[^1].ProcessedCount);
    }

    /// <summary>
    /// 流式入口与集合版入口对同一批数据必须给出相同计数。
    /// </summary>
    public static void VerifyStreamingCountsMatchSetVersion()
    {
        ulong nonNormalized = ShapeBridge.FromShortCode("--Cu----", Config4x4);
        ulong[] values = [0UL, nonNormalized];

        var service = new VerifyService();

        var options = new VerifyOptions { Experiment = "canonical" };

        VerifyReport setReport = service.Run(
            new ShapeSet(values),
            Config4x4,
            options);

        VerifyReport streamReport = service.Run(
            Batches(values, 1),
            Config4x4,
            options);

        Assert.Equal(setReport.TotalCount, streamReport.TotalCount);
        Assert.Equal(setReport.ProcessedCount, streamReport.ProcessedCount);
        Assert.Equal(setReport.PassedCount, streamReport.PassedCount);
        Assert.Equal(setReport.FailedCount, streamReport.FailedCount);
        Assert.Equal(
            setReport.RuleFailureCounts["equivalent-normalized"],
            streamReport.RuleFailureCounts["equivalent-normalized"]);

        Assert.True(streamReport.FailedShapes.Contains(nonNormalized));
    }

    /// <summary>
    /// 父任务要求的 Func&lt;ShapeDocument,bool&gt; 流式入口：
    /// 规则仍由 ExperimentRegistry 生成，不在此处 new 规则。
    /// </summary>
    public static void VerifyDocumentCheckStreaming()
    {
        ulong nonNormalized = ShapeBridge.FromShortCode("--Cu----", Config4x4);
        ulong[] values = [0UL, nonNormalized];

        Func<ShapeDocument, bool> check =
            ExperimentRegistry.CreateDocumentCheck("canonical", Config4x4);

        VerifyReport report = new VerifyService().Run(
            Batches(values, 1),
            Config4x4,
            check);

        Assert.Equal("custom", report.ExperimentName);
        Assert.Equal(2L, report.ProcessedCount);
        Assert.Equal(1L, report.PassedCount);
        Assert.Equal(1L, report.FailedCount);
        Assert.Equal(1L, report.RuleFailureCounts["check"]);
        Assert.True(report.FailedShapes.Contains(nonNormalized));
    }

    public static void VerifyFailedSamplesAreBounded()
    {
        ulong[] values = [1UL << 40, 1UL << 41, 1UL << 42];

        VerifyReport report = new VerifyService().Run(
            new ShapeSet(values),
            Config4x4,
            new VerifyOptions
            {
                Experiment = "in-range",
                FailedShapeSampleLimit = 2,
            });

        Assert.Equal(3L, report.FailedCount);
        Assert.Equal(2, report.FailedShapes.Count);
        Assert.True(report.FailedShapesAreSampled);
    }

    #endregion

    #region Search service（只跑 4q2l 小搜索）

    public static void SearchServiceTinyRun()
    {
        var service = new UnswappableSearchService();
        var sink = new ProgressSink<SearchProgress>();

        SearchResult result = service.Run(
            new SearchOptions
            {
                Layer = 2,
                Part = 4,
                Dataset = SearchDataset.Grouped,
                PerLogCount = 0,
                Progress = sink,
            });

        Assert.True(result.Corners.Count > 0, "角集合不应为空");
        Assert.True(result.Halves.Count > 0, "半边集合不应为空");
        Assert.True(result.UnswappableShapes.Count > 0, "图形集合不应为空");

        Assert.Equal(result.Corners.Count, result.Statistics.CornerCount);
        Assert.Equal(result.Halves.Count, result.Statistics.HalfCount);
        Assert.Equal(result.UnswappableShapes.Count, result.Statistics.UnswappableShapeCount);

        Assert.True(sink.Values.Count >= 2, "搜索应上报开始与结束进度");
        Assert.Equal(SearchPhase.Completed, sink.Values[^1].Phase);
    }

    public static void SearchServiceSimplifiedDatasetRuns()
    {
        var service = new UnswappableSearchService();

        SearchResult result = service.Run(
            new SearchOptions
            {
                Layer = 2,
                Part = 4,
                Dataset = SearchDataset.Simplified,
                PerLogCount = 0,
            });

        Assert.True(result.UnswappableShapes.Count > 0);
    }

    public static void SearchServicePreCanceledThrows()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => new UnswappableSearchService().Run(
                new SearchOptions
                {
                    Layer = 1,
                    Part = 4,
                    PerLogCount = 0,
                },
                cts.Token));
    }

    #endregion

    #region 工具

    private static ShapeSet Set(params ulong[] values) => new(values);

    /// <summary>
    /// 把数组切成固定大小的批次；最后一批可以更短。
    /// </summary>
    private static IEnumerable<ulong[]> Batches(ulong[] values, int batchSize)
    {
        for (int offset = 0; offset < values.Length; offset += batchSize)
        {
            int length = Math.Min(batchSize, values.Length - offset);
            var batch = new ulong[length];

            Array.Copy(values, offset, batch, 0, length);

            yield return batch;
        }
    }

    private static void AssertExactSequence(ulong[] expected, ulong[] actual)
    {
        Assert.Equal(expected.Length, actual.Length, "序列长度不一致");

        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(
                expected[i],
                actual[i],
                $"第 {i} 个元素不一致（期望 {expected[i]}，实际 {actual[i]}）");
        }
    }

    private static void AssertSequence(ShapeSet expected, ShapeSet actual)
    {
        ulong[] expectedSorted = expected.ToArray();
        ulong[] actualSorted = actual.ToArray();

        Array.Sort(expectedSorted);
        Array.Sort(actualSorted);

        Assert.Equal(expected.Count, actual.Count, "集合大小不一致");

        for (int i = 0; i < expectedSorted.Length; i++)
        {
            Assert.Equal(
                expectedSorted[i],
                actualSorted[i],
                $"第 {i} 个元素不一致");
        }
    }

    private sealed class ProgressSink<T> : IProgress<T>
    {
        public List<T> Values { get; } = [];

        public void Report(T value) => Values.Add(value);
    }

    #endregion
}
