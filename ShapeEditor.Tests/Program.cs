using System.Diagnostics;

namespace ShapeEditor.Tests;

/// <summary>
/// 无第三方依赖的测试入口。
///
/// 运行：
///   dotnet run --project ShapeEditor.Tests -c Release
///
/// 全部通过返回 0，有失败返回 1，可直接用于 CI。
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        /*
         * 兜底：任何未处理异常都必须留下输出（stdout 先 flush，stderr 打一行），
         * 不允许出现「进程没了但什么也没说」的静默退出。
         */
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                Console.Out.Flush();
                Console.Error.WriteLine(
                    "[ShapeEditor.Tests] 未处理异常：" + e.ExceptionObject);
                Console.Error.Flush();
            }
            catch
            {
                // 兜底里不再抛。
            }
        };

        /*
         * TMAM-G5-S（4,872 个特殊图形的固定算法）入口（不是测试项）：
         *   --g5s run --file <bin> --out artifacts/g5s/R1 [--limit N]
         * 详见 G5SpecialProbe 的注释。
         */
        if (G5SpecialProbe.TryRun(args, out int g5sExitCode))
        {
            return g5sExitCode;
        }

        /*
         * TMAM-G5 实验框架（数据驱动、条件表留空）的入口（不是测试项）：
         *   --g5 run --file <bin> [--conditions <json>] --mode failfast|full --out artifacts/g5/R1
         * 详见 G5Probe 的注释。
         */
        if (G5Probe.TryRun(args, out int g5ExitCode))
        {
            return g5ExitCode;
        }

        /*
         * Solver4 校验探针（不是测试项）：
         *   --solver4 witnesses / bin / sample / enumerate
         * 详见 Solver4Probe 的注释。
         */
        if (Solver4Probe.TryRun(args, out int solver4ExitCode))
        {
            return solver4ExitCode;
        }

        /*
         * 搜索性能/内存探针（不是测试项）：
         *   SHAPE_SEARCH_PERF=1
         * 只跑 4q4l（或更小的安全尺寸），落 6 个文件并对照 SHA256。
         */
        if (SearchPerfProbe.TryRun(args, out int searchPerfExitCode))
        {
            return searchPerfExitCode;
        }

        /*
         * P1 迁移探针（不是测试项）：
         *   SHAPE_MIGRATION_P1=search / all
         * 只在这些环境变量存在时进入。
         */
        if (MigrationP1Probe.TryRun(args, out int migrationP1ExitCode))
        {
            return migrationP1ExitCode;
        }

        /*
         * P0 迁移探针（不是测试项）：
         *   SHAPE_MIGRATION_P0=compat / calibrate / calibrate-sample / lifted / search / all
         * 只在这些环境变量存在时进入。
         */
        if (MigrationP0Probe.TryRun(args, out int migrationExitCode))
        {
            return migrationExitCode;
        }

        if (Environment.GetEnvironmentVariable("SHAPE_PROBE") == "1")
        {
            return 0;
        }
        /*
         * 半边工序的手动测试入口（不是测试项）：
         *   --half "u" "v" / --half-shape "短代码" / --half-file 路径
         * 或环境变量 SHAPE_HALF="u|v" / SHAPE_HALF_FILE=路径。
         * 没有这些参数时完全不输出任何内容，行为与以前一致。
         */
        if (HalfTestCli.TryRun(args, out int halfExitCode))
        {
            return halfExitCode;
        }

        /*
         * 工序卡片的命令行入口（不是测试项）：
         *   --cards "短代码" / --cards-col "列文本" --parts N / SHAPE_CARDS=短代码
         * 只打印卡片树，不跑断言；没有参数时完全静默。
         */
        if (CardCli.TryRun(args, out int cardExitCode))
        {
            return cardExitCode;
        }

        /*
         * 单列诊断 / 审计入口（不是测试项）：
         *   --col ".T.cTT.c" --parts 6
         *   --audit --parts 6
         * 或环境变量 SHAPE_DIAG_COLUMNS + SHAPE_DIAG_PARTS / SHAPE_DIAG_AUDIT。
         */
        if (AngleDiagCli.TryRun(args, out int diagExitCode))
        {
            return diagExitCode;
        }

        /*
         * 导出入口（不是测试项）：把 3–9 层的四份列清单写进 docs/handoff/lists/。
         * 只有设置 SHAPE_EXPORT_LISTS=1 时才会进入，只跑导出、不跑断言。
         */
        if (Environment.GetEnvironmentVariable("SHAPE_EXPORT_LISTS") == "1")
        {
            return ExportLists.Run();
        }

        /*
         * 逐格诊断入口（不是测试项）：构造 H 前态回放 / 单列路线 / 弱落统计。
         * 只有设置 SHAPE_PROBE_MODE 时才会进入。
         */
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SHAPE_PROBE_MODE")))
        {
            return Probes.Run();
        }

        /*
         * 诊断入口（不是测试项）：两段开关的失败清单与 7 步中间值。
         * 不设置 SHAPE_TWO_STAGE_AUDIT 时行为与以前完全一致。
         */
        if (Environment.GetEnvironmentVariable("SHAPE_TWO_STAGE_AUDIT") == "1")
        {
            return TwoStageAudit.Run();
        }

        /*
         * WPF 的画刷等对象需要 STA 线程，
         * 测试统一在 STA 上跑。
         */
        int exitCode = 1;

        var thread = new Thread(() => exitCode = RunAll())
        {
            IsBackground = true
        };

        thread.SetApartmentState(ApartmentState.STA);

        thread.Start();

        thread.Join();

        return exitCode;
    }

    private static int RunAll()
    {
        var tests = new (string Name, Action Run)[]
        {
            ("主题:调色板与 Web 色值一致", ThemeTests.PaletteMatchesWebHexValues),
            ("主题:未知颜色回退白色", ThemeTests.UnknownColorFallsBackToWhite),
            ("主题:晶体七段", ThemeTests.CrystalBandsHaveSevenSteps),
            ("主题:晶体条带对称", ThemeTests.CrystalBandsAreSymmetric),
            ("主题:晶体高光更亮", ThemeTests.CrystalHighlightIsBrighterThanBase),
            ("主题:黑色晶体高光加强", ThemeTests.BlackCrystalUsesStrongerHighlight),
            ("主题:适应屏幕缩放有上下限", ThemeTests.FitScaleIsClamped),
            ("主题:Web 主题数据来自 Core", ThemeTests.WebThemeDataMirrorsCore),

            ("短代码:完整格式往返", ShortCodeTests.FullCodeRoundTrip),
            ("短代码:超短格式往返", ShortCodeTests.SuperCodeRoundTrip),
            ("短代码:尺寸推断", ShortCodeTests.InferDimensionsWorks),
            ("短代码:非法代码报错", ShortCodeTests.InvalidCodeFails),
            ("短代码:省略顶层空层", ShortCodeTests.EmptyLayersAreOmitted),

            // P0 迁移：ShapeBridge 往返 / ShapeSetStore 兼容性 / 差分校准冒烟。
            ("迁移:ShapeBridge ulong 往返", MigrationP0Tests.BridgeValueRoundTrip),
            ("迁移:ShapeBridge 短代码往返", MigrationP0Tests.BridgeShortCodeRoundTrip),
            ("迁移:ShapeBridge 回放样例逐格", MigrationP0Tests.BridgeReplaySamplesMatchCells),
            ("迁移:旧 bin 读回兼容", MigrationP0Tests.OldBinsAreReadBackCompatible),
            ("迁移:两套 reader 序列一致", MigrationP0Tests.TwoReadersProduceSameSequence),
            ("迁移:差分校准冒烟", MigrationP0Tests.CalibrationSmokeTestPasses),
            ("迁移:六个高风险点逐例", MigrationP0Tests.RiskPointsMatchPhysics),

            // P1 迁移：ShapeSet / Compare / Verify / Search 服务层。
            ("迁移P1:ShapeSet 构造与空集", MigrationP1Tests.ShapeSetConstructionAndEmpty),
            ("迁移P1:ShapeSet 并集", MigrationP1Tests.ShapeSetUnion),
            ("迁移P1:ShapeSet 差集", MigrationP1Tests.ShapeSetDifference),
            ("迁移P1:ShapeSet 交集", MigrationP1Tests.ShapeSetIntersect),
            ("迁移P1:归一化四种旋转", MigrationP1Tests.ShapeSetNormalizeRotations),
            ("迁移P1:归一化与基准一致", MigrationP1Tests.ShapeSetNormalizeMatchesReference),
            ("迁移P1:排序去重", MigrationP1Tests.ShapeSetSort),
            ("迁移P1:流式枚举与不可变", MigrationP1Tests.ShapeSetStreamAndImmutability),
            ("迁移P1:批次流边界", MigrationP1Tests.ShapeSetStreamBatches),
            ("迁移P1:比较计数与差集", MigrationP1Tests.ShapeSetComparerCountsAndDifferences),
            ("迁移P1:比较空集与自身", MigrationP1Tests.ShapeSetComparerEmptyAndIdentity),
            ("迁移P1:归并比较与集合版一致", MigrationP1Tests.ShapeSetComparerMergeJoinMatchesCompare),
            ("迁移P1:存储按批读取边界", MigrationP1Tests.ShapeSetStoreStreamBatchesHonorsBoundaries),
            ("迁移P1:校验 canonical 通过", MigrationP1Tests.VerifyCanonicalPasses),
            ("迁移P1:校验非归一化失败", MigrationP1Tests.VerifyCanonicalDetectsNonNormalized),
            ("迁移P1:校验高位越界", MigrationP1Tests.VerifyInRangeDetectsHighBits),
            ("迁移P1:校验首个失败即停", MigrationP1Tests.VerifyStopOnFirstFailure),
            ("迁移P1:校验未知实验报错", MigrationP1Tests.VerifyUnknownExperimentThrows),
            ("迁移P1:校验进度上报", MigrationP1Tests.VerifyProgressReports),
            ("迁移P1:流式校验计数一致", MigrationP1Tests.VerifyStreamingCountsMatchSetVersion),
            ("迁移P1:文档黑箱流式校验", MigrationP1Tests.VerifyDocumentCheckStreaming),
            ("迁移P1:失败样本有上限", MigrationP1Tests.VerifyFailedSamplesAreBounded),
            ("迁移P1:搜索服务 4q2l", MigrationP1Tests.SearchServiceTinyRun),
            ("迁移P1:搜索服务 Simplified", MigrationP1Tests.SearchServiceSimplifiedDatasetRuns),
            ("迁移P1:搜索服务取消令牌", MigrationP1Tests.SearchServicePreCanceledThrows),

            // 分层位集 visited（docs/search-optimization-plan.md）。
            ("位集:随机百万与 HashSet 一致", HierarchicalBitsetTests.RandomMillionMatchesHashSet),
            ("位集:枚举升序且完整", HierarchicalBitsetTests.EnumerationIsAscendingAndComplete),
            ("位集:越界高位掩码", HierarchicalBitsetTests.OutOfRangeBitsAreMasked),
            ("位集:层数可配置", HierarchicalBitsetTests.CustomLayerConfigurationsAgree),
            ("位集:8 线程并发插入不重不漏", HierarchicalBitsetTests.ConcurrentInsertsAreExact),
            ("位集:2bit 状态机与模型一致", HierarchicalBitsetTests.TwoStateOperationsMatchModel),
            ("位集:键空间随尺寸", HierarchicalBitsetTests.KeySpaceFollowsShapeDimensions),
            ("搜索:哈希/位集/并行三模式 4q2l 一致", HierarchicalBitsetTests.SearchModesAgreeOnTinyConfig),

            // P2 迁移：CLI 命令级测试（外壳，不重复服务层用例）。
            ("CLI:4q5l 未加 --allow-huge 被拒绝", CliCommandTests.SearchRejects4q5lWithoutAllowHuge),
            ("CLI:4q5l dry-run 放行且不写文件", CliCommandTests.Search4q5lDryRunIsAllowedWithoutWriting),
            ("CLI:compare --verify-against 目录校验", CliCommandTests.CompareVerifyAgainstDirectoryReportsAllSame),
            ("CLI:未知参数打印用法", CliCommandTests.UnknownOptionPrintsUsage),
            ("CLI:sort 排序去重", CliCommandTests.SortDeduplicatesAndSorts),
            ("CLI:compare 自身比较", CliCommandTests.CompareIdenticalBinsReportsZeroDifferences),
            ("CLI:export CSV 可读", CliCommandTests.ExportWritesReadableCsv),

            // Tools：Excel 竖式图导出（EPPlus 只在 ShapeEditor.Tools）。
            ("Tools:竖式图单元格规则", ToolsTests.ConverterMapsCellTypes),
            ("Tools:失败清单 CSV 读取", ToolsTests.FailureCsvReadsHexAndShortCode),
            ("Tools:失败清单 xlsx 结构", ToolsTests.FailureReportWorkbookHasTwoSheets),

            ("存档:往返一致", SaveFileTests.RoundTripKeepsDocument),
            ("存档:拒绝未知版本", SaveFileTests.RejectsUnknownVersion),
            ("存档:拒绝非法尺寸", SaveFileTests.RejectsInvalidDimensions),
            ("存档:拒绝坏 JSON", SaveFileTests.RejectsBrokenJson),
            ("存档:尺寸上限", SaveFileTests.DimensionLimitMatchesParsers),

            ("镜像:4 象限左右", MirrorTests.MirrorHorizontalFourQuadrants),
            ("镜像:4 象限上下", MirrorTests.MirrorVerticalFourQuadrants),
            ("镜像:6 象限左右", MirrorTests.MirrorHorizontalSixQuadrants),
            ("镜像:6 象限上下", MirrorTests.MirrorVerticalSixQuadrants),

            ("编辑器:形状画笔", EditorViewModelTests.PaintWithShapeBrush),
            ("编辑器:形状+颜色", EditorViewModelTests.CombinedBrushAppliesColor),
            ("编辑器:撤销", EditorViewModelTests.UndoRestoresPreviousState),
            ("编辑器:调整尺寸", EditorViewModelTests.ApplyDimensionsResizes),
            ("编辑器:拒绝超限尺寸", EditorViewModelTests.RejectsOversizedDimensions),
            ("编辑器:解析短代码", EditorViewModelTests.ParseCodeBuildsDocument),
            ("编辑器:解析超短代码", EditorViewModelTests.ParseSuperCode),
            ("编辑器:非法代码提示", EditorViewModelTests.BadCodeShowsError),
            ("编辑器:上移一层", EditorViewModelTests.MoveUpShiftsLayers),
            ("编辑器:清空", EditorViewModelTests.ClearDocumentEmptiesGrid),
            ("编辑器:切换模式清画笔", EditorViewModelTests.ModeSwitchClearsBrushes),

            ("批量:解析并跳过空行", BatchViewModelTests.ParsesLinesAndSkipsBlank),
            ("批量:统计失败条目", BatchViewModelTests.CountsFailedEntries),
            ("批量:上一条下一条", BatchViewModelTests.NavigatesBetweenEntries),
            ("批量:分页", BatchViewModelTests.PagingCapsPageCount),
            ("批量:选中项映射", BatchViewModelTests.SelectedOffsetMapsToGlobalIndex),
            ("批量:清空", BatchViewModelTests.ClearResetsEverything),
            ("批量:空输入报错", BatchViewModelTests.EmptyInputShowsError),

            ("物理:悬空单格落底", PhysicsTests.FloatingCellFallsToFloor),
            ("物理:受支撑塔不动", PhysicsTests.SupportedColumnStays),
            ("物理:悬空塔整体下落", PhysicsTests.FloatingTowerFallsTogether),
            ("物理:下落消晶", PhysicsTests.FallingCrystalDisappears),
            ("物理:坍塌幂等", PhysicsTests.CollapseIsIdempotent),
            ("物理:循环支撑悬空", PhysicsTests.CycleSupportKeepsFloatingShape),
            ("工作区:保存后可重新加载", WorkspaceStorePersistenceTests.SaveAndReloadKeepsData),
            ("工作区:交换创建与重算", WorkspaceExchangeTests.ExchangeCreatesTwoResultsAndRecomputes),
            ("工作区:旋转重算为父节点顺时针 90°", WorkspaceRotateTests.RecomputeRotatesParentClockwiseOneQuadrant),
            ("工作区:父节点重算后旋转结果刷新", WorkspaceRotateTests.RotateResultRefreshesAfterParentRecompute),
            ("工作区:缺失父节点旋转失败不崩溃", WorkspaceRotateTests.MissingParentFailsWithoutCrash),
            ("分析:顶针在最底层合法", AnalysisTests.LegalAngleWithPinOnBottom),
            ("分析:顶针下方为空非法", AnalysisTests.PinWithEmptyBelowIsIllegal),
            ("分析:顶针未顶到底非法", AnalysisTests.PinUnderCrystalMustReachBottom),
            ("分析:晶体间只有一格非法", AnalysisTests.CrystalGapNeedsTwoFilledCells),
            ("分析:晶体间两格合法", AnalysisTests.CrystalGapWithTwoFilledCellsIsLegal),
            ("分析:最低晶体无支撑非法", AnalysisTests.LowestCrystalNeedsSupport),
            ("分析:最低晶体在顶针上合法", AnalysisTests.LowestCrystalOnPinsIsLegal),
            ("分析:逐角结果", AnalysisTests.AnalyzeReportsPerAngle),
            ("分析:实心柱稳定", AnalysisTests.FilledColumnIsStable),
            ("分析:悬空晶体不稳定", AnalysisTests.FloatingCrystalIsUnstable),
            ("分析:实心块可交换", AnalysisTests.HalfStabilityOnSolidBlock),
            ("分析:悬空形状不可交换", AnalysisTests.HalfStabilityRejectsFloatingShape),
            ("分析:性质-间隙", AnalysisTests.PropertiesDetectGaps),
            ("分析:性质-晶下间隙", AnalysisTests.PropertiesDetectCrystalGap),
            ("分析:性质-循环支撑", AnalysisTests.PropertiesMarkCycleSupport),
            ("分析:交换保持象限数", AnalysisTests.ExchangeKeepsPartCount),
            ("分析:交换拒绝不同象限", AnalysisTests.ExchangeRejectsDifferentPartCount),
            ("分析:制作路径冒烟", AnalysisTests.ProductionPathSmokeTest),
            ("分析:制作路径-6 象限", AnalysisTests.ProductionPathSixQuadrants),
            ("分析:制作路径-8 象限", AnalysisTests.ProductionPathEightQuadrants),
            ("分析:制作路径-4 象限", AnalysisTests.ProductionPathFourQuadrants),
            ("分析:制作路径图-4 象限", AnalysisTests.ProductionGraphFourQuadrants),
            ("分析:制作路径-2 象限不可制作", AnalysisTests.ProductionPathTwoQuadrantsIsImpossible),
            ("分析:用户样例轴 0 无合法方向", AnalysisTests.UserSampleHasNoLegalAxisZeroDirection),
            ("分析:制作路径-20 象限性能", AnalysisTests.ProductionPathTwentyQuadrantsIsFast),
            ("分析:优化结果一致", AnalysisTests.OptimizedHalfStabilityMatchesRecordedBaseline),
            ("工作区:素材跨工作区共享", WorkspaceStorePersistenceTests.MaterialSurvivesNewProject),
            ("物理:堆叠拒绝不同象限数", PhysicsTests.StackRejectsDifferentPartCount),
            ("物理:堆叠清晶并使用上限", PhysicsTests.StackClearsTopCrystalsAndUsesLimit),
            ("物理:堆叠超限截断", PhysicsTests.StackTruncatesAboveLimit),
            ("物理:顶针加底", PhysicsTests.PinAddsPinsAtBottom),
            ("物理:顶针截顶层", PhysicsTests.PinDropsTopLayerOverLimit),
            ("物理:切割返回两半", PhysicsTests.CutReturnsBothHalves),
            ("物理:切割保持象限数", PhysicsTests.CutKeepsPartCount),
            ("物理:切割破碎跨线晶体", PhysicsTests.CutBreaksSpanningCrystal),
            ("物理:奇数象限被拒", PhysicsTests.OddPartCountIsRejected),
            ("物理:象限数取偶", PhysicsTests.NormalizePartCountRoundsUpToEven),

            // 2026-11-21 物理基准对齐（docs/reasoner-repo-notes.md §7）：四处核对各一例。
            ("物理基准:顶针删掉整组（含普通格）", PhysicsBaselineAlignTests.PinDropsAllTopCellsAndWholeFusedGroup),
            ("物理基准:顶针按删前底掩码补针", PhysicsBaselineAlignTests.PinUsesPreDeleteBottomMask),
            ("物理基准:堆叠统一结算不预删上料晶体", PhysicsBaselineAlignTests.StackSettlesOnceWithoutPreDeletingTopCrystals),
            ("物理基准:交换合并后不再结算", PhysicsBaselineAlignTests.ExchangeDoesNotSettleAfterMerge),

            // 结晶原语、角分类与角工序（构造 G/F/H、填充+暴破、多轮 G）。
            ("结晶:空格与顶针变晶体", AngleWorkOrderTests.CrystallizeFillsEmptyAndPin),
            ("结晶:纯函数与颜色校验", AngleWorkOrderTests.CrystallizeIsPureAndValidatesColor),
            ("角分类:简单角", AngleWorkOrderTests.ClassifySimpleAngles),
            ("角分类:碎晶角", AngleWorkOrderTests.ClassifyNeedsCrystalBreakAngles),
            ("角分类:用户 8 象限 9 层样例", AngleWorkOrderTests.ClassifyUserSample),
            ("角工序:简单角只有说明", AngleWorkOrderTests.SimpleAngleHasOnlyNote),
            ("角工序:构造 G 真实回放", AngleWorkOrderTests.ConstructionGReplaysToTarget),
            ("角工序:构造 G 规格例子", AngleWorkOrderTests.ConstructionGMatchesSpecExample),
            ("角工序:构造 F 用户样例两列", AngleWorkOrderTests.ConstructionFHandlesUserSample),
            ("角工序:构造 F 多层缺口", AngleWorkOrderTests.ConstructFHandlesMultiLayerGap),
            ("角工序:用户前态切开目标列", AngleWorkOrderTests.UserPrestateCutsToTargetColumn),
            ("角工序:用户三个例子分档", AngleWorkOrderTests.FillBreakCoversUserExamples),
            ("角工序:分档优先级与回退", AngleWorkOrderTests.FillBreakIsPreferredOverLegacyConstructions),
            ("角工序:核心/尾部拆分接回尾部", AngleWorkOrderTests.CoreTailSplitAppendsTail),
            ("角工序:T3 十二个尾部角两步法", AngleWorkOrderTests.TailTwoStepAcceptsPaperCorpus),
            ("角工序:T4/T7 D 两列与 FillBreak 标注", AngleWorkOrderTests.DirectionalBreakPrefersTwoColumnsAndAnnotatesFillBreak),
            ("角工序:族 A 尾部接回", AngleWorkOrderTests.CoreTailCoversFamilyA),
            ("角工序:族 B 底块提升/底针分档", AngleWorkOrderTests.FamilyBIsConstructible),
            ("角工序:族 C FillBreak 删层", AngleWorkOrderTests.FamilyCColumnIsConstructible),
            ("角工序:缺口不在塔下走通用实现", AngleWorkOrderTests.ConstructionFillBreakHandlesGapNotUnderTower),
            ("角工序:填充暴破失败保留前缀", AngleWorkOrderTests.FillBreakKeepsVerifiedPrefixOnMismatch),
            ("角工序:多轮 G 多层缺口", AngleWorkOrderTests.FourQuadrantMultiLayerGapUsesRepeatedG),
            ("角工序:多层缺口诚实报未实现", AngleWorkOrderTests.ConstructionGDoesNotFakeMultiLayerGap),
            ("角工序:前态不稳定时保留前缀", AngleWorkOrderTests.UnstablePrestateKeepsVerifiedPrefix),
            ("角工序:cap 高于目标高度", AngleWorkOrderTests.ConstructionHandlesCapAboveTargetHeight),
            ("角工序:算法 6 造塔出 .T.c", AngleWorkOrderTests.Algorithm6BuildsDotTcFromTower),
            ("角工序:算法 6 造塔出 .T.T.c", AngleWorkOrderTests.Algorithm6BuildsDotDotTcFromTower),
            ("角工序:非法前态候选被拒", AngleWorkOrderTests.IllegalPreStateIsRejected),
            ("角工序:辅助列的洞换晶体", AngleWorkOrderTests.AuxiliaryColumnHolesBecomeCrystals),
            ("角工序:前态洞闸门区分列", AngleWorkOrderTests.PreStateHoleGateDistinguishesAuxiliaryAndTarget),
            ("角工序:算法 6 侧向支撑角", AngleWorkOrderTests.Algorithm6BuildsSideSupportedAngles),
            ("角工序:§7 六个回归角", AngleWorkOrderTests.RegressionCornersAreConstructible),
            ("角工序:§7.2 用户正解塔顶针出目标", AngleWorkOrderTests.UserGivenTowersPinToTarget),
            ("角工序:满高托柱兜底 D 不成立分支", AngleWorkOrderTests.PillarHolderRemainsFallbackForNonDBranches),
            ("角工序:算法 1/2/3/4 分档", AngleWorkOrderTests.AlgorithmTiersSelectPaperBranch),
            ("角工序:算法 4 的 §11 通用实现", AngleWorkOrderTests.Algorithm4GenericPlanCoversAcceptanceCorpus),
            ("角工序:构造 G 是长段标准路线", AngleWorkOrderTests.ConstructGIsStandardRouteForLongCrystalRuns),
            ("角工序:双闸门案例填紧前态", AngleWorkOrderTests.DoubleGateGapFillsTargetColumn),
            ("角工序:路线 F 4–9 层全枚举 0 未覆盖", AngleWorkOrderTests.RouteFFullyCoveredForFourToNineLayers),
            ("角工序:n ≥ 6 分档出算法 1/2/3", AngleWorkOrderTests.SixPlusCornersFollowAlgorithmTiers),
            ("角工序:构造 F 的四列布局", AngleWorkOrderTests.ConstructFLaysFourColumns),
            ("角工序:n ≥ 6 合法列都能做", AngleWorkOrderTests.SixPlusLegalColumnsAreAllConstructible),
            ("角工序:n ≥ 6 区分未覆盖与不可制作", AngleWorkOrderTests.SixPlusDistinguishesUncoveredFromNotProducible),
            ("角工序:算法 5 底格是针", AngleWorkOrderTests.Algorithm5BuildsBottomPinAngle),
            ("角工序:不合法角不可制作", AngleWorkOrderTests.IllegalAngleIsNotProducible),
            ("角工序:合法非 S 判不可制作", AngleWorkOrderTests.PillarHolderDoesNotClaimNonSCriterion),
            // 2026-11-21 第二十一轮：半边工序 v4（删减 v3 / 三候选）。
            ("角工序:半边 v4 经典例", AngleWorkOrderTests.HalfSideV4BuildsAnchor),
            ("角工序:半边 v4 回归族 2–5", AngleWorkOrderTests.HalfSideV4CoversRegressionFamily),
            ("角工序:半边 v4 反例 A", AngleWorkOrderTests.HalfSideV4ReproducesCounterexampleA),
            ("角工序:半边 v4 反例 B", AngleWorkOrderTests.HalfSideV4ReproducesCounterexampleB),
            ("角工序:半边 v4 第 6 条不可制作", AngleWorkOrderTests.HalfSideV4RejectsSixthRegression),
            ("角工序:半边 v4 非法列不冒领", AngleWorkOrderTests.HalfSideV4DoesNotClaimIllegalColumns),
            ("角工序:半边 v4 对齐右半边", AngleWorkOrderTests.HalfSideV4AlignsRightHalf),
            ("角工序:半边 v4 单列目标不可制作", AngleWorkOrderTests.HalfSideV4SingleColumnTargetIsNotProducible),
            ("角工序:半边 v4 前态 P1", AngleWorkOrderTests.HalfSideV4PreStateIsLiftedAndP1Clean),
            ("角工序:半边 v4 交换两根柱", AngleWorkOrderTests.HalfSideV4ExchangeHasTwoSupportPillars),
            ("角工序:k 列半边候选 1", AngleWorkOrderTests.HalfSideAlgo8SelfBuildsStableHalf),
            ("角工序:k 列半边（n=6/8）", AngleWorkOrderTests.HalfSideGeneralizesToKColumns),
            ("角工序:k 列半边不做假阳性", AngleWorkOrderTests.HalfSideKColumnsDoesNotFakeUnstableHalf),
            ("角工序:半边 v4 失败不写未覆盖", AngleWorkOrderTests.HalfSideV4NotesAreNotUncovered),
            ("角工序:半边 v4 五步中间态顺序", AngleWorkOrderTests.HalfSideV4WireFormatMatchesCliSequence),
            ("角工序:P1 审计（§R1）", ConstructedHGeneralTests.P1AuditIsClean),
            ("角工序:§R9 三个样例（通用 H）", ConstructedHGeneralTests.ThreePaperSamplesUseGeneralH),
            ("角工序:§0.4 覆盖深间隙与 §17 三族", ConstructedHGeneralTests.Rule17CoversDeepGapFamily),
            ("角工序:≤8 层构造 H 语料", ConstructedHGeneralTests.HCorpusUnderEightLayers),
            ("角工序:§15 多刀半破三例", MultiCutHalfBreakTests.ThreeCorporaUseMultiCut),
            ("角工序:构造 H §0.4 逐列", ConstructedHPaperTests.GeneralSolutionMatchesDocs),
            ("角工序:§0.8 十五个样例回归", FourStepAlgorithm6Tests.Docs08RegressionSamples),
            ("角工序:Q1 子配方审计（§19.4）", ConstructedHPaperTests.PinOrdersCarryQ1SubRecipe),
            ("角工序:构造 G 的 G5/G8/G8a", AuxiliaryColumnRulesTests.ConstructGFollowsG5G8AndG8a),
            ("角工序:整图 Hc 取法（§5.3）", AuxiliaryColumnRulesTests.TailBoundaryUsesWholeShapeHc),
            ("角工序:孤立列产物规则（§14.4）", AuxiliaryColumnRulesTests.IsolatedColumnDowngradeRule),

            // 2026-11-17 第三轮：路由短路、N 连续针段族、弱落五项写法。
            ("角工序:「N 连续针段」四个回归前态", PinFamilyRegressionTests.FourRegressionsReplay),
            ("角工序:构造 H 路由短路（t[1]=T 不试 H）", PinFamilyRegressionTests.RouteShortCircuitSkipsConstructH),
            ("角工序:弱落工序五项写法", PinFamilyRegressionTests.WeakDropStepsWriteFiveParts),
            ("角工序:残余 47 列改走一次顶针", PinFamilyRegressionTests.Residual47ColumnsUseOnePin),
            ("角工序:n=4 ≤6 层穷举审计", AngleAuditTests.ExhaustiveFourQuadrantAudit),
            ("角工序:7–8 层穷举审计", AngleAuditTests.ExhaustiveSevenEightLayerAudit),
            ("角工序:9 层两个缺口（底块提升 H）", NineLayerAuditTests.TwoNineLayerGapsUseLiftedConstructedH),
            ("角工序:9 层穷举审计", NineLayerAuditTests.ExhaustiveNineLayerAudit),
            ("角工序:前态紧列审计（§17.7）", AngleAuditTests.PreStateTightnessAudit),
            ("角工序:构造分布与辅助列基线", AngleAuditTests.ConstructionDistributionAudit),
            ("角工序:半边工序 7–9 层审计", AngleAuditTests.HalfSideAudit),

            // 2026-11-17 第五轮：O-v2 碎晶路线（碎晶优先 / 统一收尾 / 五步交换 / M1–M7）。
            ("角工序:O-v2 四个碎晶基线", AngleRouteOptimalV2Tests.FourCrystalBreakBaselines),
            ("角工序:O-v2 五步交换支撑柱", AngleRouteOptimalV2Tests.SupportExchangeHasFiveSteps),
            ("角工序:O-v2 收尾统一形态", AngleRouteOptimalV2Tests.TargetShapeIsUnified),
            ("角工序:O-v2 指标 M1–M7", AngleRouteOptimalV2Tests.MetricsRecordedAndNotWorse),
            ("角工序:O-v2 碎晶前态 P1 与抬升上界", AngleRouteOptimalV2Tests.CrystalBreakPreStateSatisfiesP1AndMaximalLift),

            // 2026-11-18 第六轮：碎晶·一刀的第二类模板 OneCutTight（docs §8.2）。
            ("角工序:模板 B 两个样例逐格", OneCutTightTests.RegressionSamplesReplay),
            ("角工序:模板 B 判定谓词", OneCutTightTests.PredicateAcceptsHungLandingFamily),
            ("角工序:预制底针计入 M2", OneCutTightTests.PrePlacedPinsCountTowardM2),
            ("角工序:模板 B 扩大一刀覆盖（3–9 层）", OneCutTightTests.CoversMoreOneCutColumns),

            // 交接规格 §5 的 9 组验收语料。
            ("语料1:角判据计数 4..12688", ProductionPathAcceptanceTests.AngleCriterionCounts),
            ("语料2:论文举例列与 n=4 的 S 判定", ProductionPathAcceptanceTests.PaperExampleColumns),
            ("语料3:n=6 2 层 {.,T,c} 全枚举", ProductionPathAcceptanceTests.TwoLayerEnumeration),
            ("语料4:n=6 3 层 {.,T} 全枚举", ProductionPathAcceptanceTests.ThreeLayerBinaryEnumeration),
            ("语料5:n=6 3 层 {.,T,c} 固定种子抽样", ProductionPathAcceptanceTests.ThreeLayerRandomSample),
            ("语料6:claw 中间事实", ProductionPathAcceptanceTests.ClawIntermediateFacts),
            ("语料6:claw 完整路径（xfail）", ProductionPathAcceptanceTests.ClawShouldBeProducible),
            ("语料7:二择 stability table", ProductionPathAcceptanceTests.TwoChoiceStabilityTable),
            ("语料7:二择 完整路径（xfail）", ProductionPathAcceptanceTests.TwoChoiceShouldBeProducible),
            ("语料8:n=6 交换链逐格复现", ProductionPathAcceptanceTests.SixQuadrantExchangeChain),
            ("语料9:n=8 交换链逐格复现", ProductionPathAcceptanceTests.EightQuadrantExchangeChain),
            ("解析器:节点链含堆叠/目标", ProductionPathAcceptanceTests.ParserEmitsOperationChain),
            ("解析器:结论分级", ProductionPathAcceptanceTests.ParserClassifiesOutcomes),
            ("语料10:n=2 孤立列拼装成功", ProductionPathAcceptanceTests.TwoQuadrantIsolatedAssembly),
            ("语料10:n=2 非孤立列返回未覆盖", ProductionPathAcceptanceTests.TwoQuadrantNonIsolatedIsUncovered),
            ("语料11:n=4 定理6 联合逆提升", ProductionPathAcceptanceTests.FourQuadrantTheorem6JointInverseLift),
            ("语料11:n=4 只在 axis=1 成功仍可回放", ProductionPathAcceptanceTests.FourQuadrantAxisOneOnlyStillReplays),
            ("语料11:n=4 可交换判据与交换链一致", ProductionPathAcceptanceTests.FourQuadrantSwappableMatchesChain),

            // 语料 12：k 列半边装配（P3 落地清单第 5 条）。
            ("语料12:n=6/8 半边装配整图", ProductionPathAcceptanceTests.HalfAssemblyBuildsSixAndEightQuadrantGraphs),
            ("语料12:示例图形半边装配（两个方向）", ProductionPathAcceptanceTests.HalfAssemblyBuildsGivenExampleBothDirections),
            ("语料12:方向 B 半圈回转（不同半边）", ProductionPathAcceptanceTests.HalfAssemblySwappedDirectionRotatesBackDistinctHalves),
            ("语料12:半边装配不越权", ProductionPathAcceptanceTests.HalfAssemblyFenceOnChainFailures),
            ("语料12:管线半边装配诊断", ProductionPathAcceptanceTests.HalfAssemblyPipelineReportsDiagnosisOnChainFailure),
            ("语料13:空半边废料是真实交换副产物", ProductionPathAcceptanceTests.EmptyHalfWasteIsRealExchangeByproduct),
            ("语料14:贴地半边废料是真实交换副产物", ProductionPathAcceptanceTests.FlatHalfWasteIsRealExchangeByproduct),
            ("语料14:铺满目标保持交换链", ProductionPathAcceptanceTests.DenseTargetsKeepExchangeChain),

            // 工序卡片层级（docs/work-order-card-hierarchy-plan.md §3 / §3.5）。
            ("卡片:NormalizeToQ1 n=4", CardHierarchyTests.NormalizeQ1FourQuadrants),
            ("卡片:NormalizeToQ1 n=6", CardHierarchyTests.NormalizeQ1SixQuadrants),
            ("卡片:角卡数量与真实回放", CardHierarchyTests.CardCountsAndReplayForUserExamples),
            ("卡片:角卡产物固定 Q1", CardHierarchyTests.CornerCardOutputsAreFixedAtQ1),
            ("卡片:半边卡真实回放", CardHierarchyTests.HalfCardsReplayWithRealPhysics),
            ("卡片:角卡归属 v4 半边（角产物）", CardHierarchyTests.HalfOwnedCornersUseV4CornerProducts),
            ("卡片:半边卡角输入与拆柱跌落", CardHierarchyTests.HalfCardUsesCornerInputsAndDropsPillars),
            ("卡片:独立角保留碎晶", CardHierarchyTests.IndependentCornersKeepCrystalBreak),
            ("卡片:只有 v4 半边的角用角产物", CardHierarchyTests.OnlyV4HalfCornersUseCornerProducts),
            ("卡片:n=6 六角两层", CardHierarchyTests.SixQuadrantCardsAreComplete),
            ("卡片:校验失败降级", CardHierarchyTests.FailedCardsDropInputsAndExplain),

            // Solver4（理论 II §4）：四象限任意层的完备逆推求解器。
            ("Solver4:4q4l 跨半针撑门拱见证", Solver4Tests.GateArchWitnessSolvesAndReplays),
            ("Solver4:规则 A 否定悬空晶体", Solver4Tests.RuleARejectsFloatingCrystal),
            ("Solver4:K 类否定悬空粘连组", Solver4Tests.SupportClassRejectsHoveringGroup),
            ("Solver4:K 类接受接地满柱", Solver4Tests.SupportClassAcceptsGroundedBlock),
            ("Solver4:尾针上界公式", Solver4Tests.PinBoundMatchesTheory),
            ("Solver4:回放拒绝被篡改的明细", Solver4Tests.ReplayRejectsTamperedDetails),
            ("Solver4:4q1l 全枚举 256 条", Solver4Tests.OneLayerEnumerationAllSolvable),
            ("Solver4:4q2l 抽样全部回放通过", Solver4Tests.TwoLayerSampleAlwaysReplays),
            ("Solver4:轴 1 交换起点（旋转）求解并回放", Solver4Tests.AxisOneMinimalStartSolvesAndReplays),
            ("Solver4:120 条已知误判全解", Solver4Tests.KnownMisjudgmentCodesAllSolve),
            ("Solver4:底部针见证求解并回放", Solver4Tests.BottomPinWitnessSolvesAndReplays),
            ("Solver4:顶针前态全部经真实 Pin 复核", Solver4Tests.PinPredecessorsEnumerateRealPinsOnly),
            ("Solver4:列前缀闭包含 43 步中间态", Solver4Tests.StackPredecessorsCoverBottomPinPrefix),
            ("Solver4:列判定与规则 A 穷举一致", Solver4Tests.ColumnAdmissibleMatchesRuleA),
            ("Solver4:顶针前缀上界分支", Solver4Tests.PinPrefixLimitsMatchReferenceCases),
            ("Solver4:非四象限报不支持", Solver4Tests.NonFourQuadrantsIsUnsupported),
            ("Solver4:并行分块不重不漏", Solver4Tests.ParallelChunksCoverEveryIndexOnce),
            ("Solver4:4q5l 双针见证（必用两次尾针）求解并回放", Solver4Tests.TwoPinWitnessSolvesAndReplays),
            ("Solver4:4q6l 可构造半边直接交换（rank 0）", Solver4SixLayerTests.ConstructibleHalvesSolveAtRankZero),
            ("Solver4:4q6l 反例半边必须 HalfUnproven", Solver4SixLayerTests.CounterExampleHalfIsHalfUnproven),
            ("Solver4:4q6l 含晶体层一次顶针（rank 1）", Solver4SixLayerTests.CrystalLayerRankOneSolvesAndReplays),
            ("Solver4:4q6l 悬空 / 规则 A 否定", Solver4SixLayerTests.UnstableSixLayerShapesAreUnsolvable),
            ("Solver4:4q6l 200 条随机半边真实构造 100%", Solver4SixLayerTests.TwoHundredRandomHalvesConstructionIsComplete),
            ("Solver4:顶针族成员共用一次真实 Pin", Solver4Tests.PinFamiliesMembersShareOneRealPin),
            ("Solver4:顶针像判据与真实 Pin 一致", Solver4Tests.PinImageMatchesAgreesWithRealPin),
            ("Solver4:切割逆像族真实 Cut 切回目标", Solver4Tests.CutFamiliesRecoverTargetHalf),
            ("Solver4:optional_top 只豁免最高层普通格", Solver4Tests.OptionalTopOnlyRelaxesOrdinaryTopCells),
            ("Solver4:--stride 按全局文件行号均匀取样", Solver4Tests.StridedBatchesSelectEveryNthFileRow),
            ("Solver4:--skip 从指定文件行断点续跑", Solver4Tests.SkipStartsAtRequestedFileRow),
            ("Solver4:failfast 命中必须打印失败并退出 1", Solver4Tests.FailFastPrintsFailureInsteadOfExitingSilently),
            ("Solver4:控制台卡住不拖死校验", Solver4Tests.BlockedConsoleDoesNotStallVerification),

            // 半形配方缓存（只读记忆化）：判定 / 配方逐条不变，容量与线程安全。
            ("Solver4:半形缓存开/关判定逐条一致", HalfRecipeCacheTests.CacheOffAndOnAgreeOnVerdicts),
            ("Solver4:半形缓存第二轮命中且配方不变", HalfRecipeCacheTests.SecondPassHitsCacheAndKeepsRecipes),
            ("Solver4:半形缓存否定结果也缓存", HalfRecipeCacheTests.NegativeResultsAreCached),
            ("Solver4:半形缓存多线程结果一致", HalfRecipeCacheTests.CacheIsThreadSafe),
            ("Solver4:半形缓存容量上限生效", HalfRecipeCacheTests.CapacityLimitsAreEnforced),
            ("Solver4:半形缓存 key 含颜色", HalfRecipeCacheTests.ColorsArePartOfTheKey),
            ("Solver4:默认关闭内部自检且外层回放兜底", HalfRecipeCacheTests.DefaultSkipsInternalVerifyButOuterReplayCovers),

            // --fast = 只判定：半形按定理判据（规则 A + 整半稳定）判定，不构造子配方。
            ("Solver4:--fast 只判定不调交换链", HalfRecipeCacheTests.FastModeNeverCallsExchangeChain),

            // 半边白名单：数据集 halves.bin 当「可造半边」的穷尽列表。
            ("Solver4:半边白名单读取与规格校验", HalfWhitelistTests.LoadReadsBinAndValidates),
            ("Solver4:半边白名单 key 与翻转/朝向无关", HalfWhitelistTests.KeyIgnoresMirrorAndOrientation),
            ("Solver4:半边白名单命中即可造、未命中即不可造", HalfWhitelistTests.HitAndMissDriveSolver),
            ("Solver4:半边白名单构造模式仍可回放", HalfWhitelistTests.WhitelistWorksWithoutRecipeMode),

            // 共享展示模型 ShapeEditor.Presentation（迁移自 Web，行为不变）。
            ("展示:交换半边文案", PresentationTests.ExchangeHalfTextRules),
            ("展示:工序卡片三层投影", PresentationTests.CardLayersMirrorCardSet),
            ("展示:卡片导出投影", PresentationTests.ExportLayersMirrorPresentation),
            ("展示:角工序节点尺寸", PresentationTests.AngleWorkNodesUseCardMetrics),
            ("展示:样式常量与 Core 一致", PresentationTests.StylingConstantsMatchCore),
            ("展示:无卡片返回 null", PresentationTests.EmptyCardSetReturnsNull),
            ("展示:中英字形映射", PresentationTests.GlyphMappingSwitchesWithLanguage),
            ("展示:粘连组规则与物理一致", PresentationTests.AdhesionGroupsFollowPhysicsRules),
            ("展示:绘制快照顶针无字且带组号", PresentationTests.CanvasStateKeepsPinTextEmptyAndGroups),
            ("展示:默认语言为中文", PresentationTests.DefaultDisplayLanguageIsChinese),
            ("展示:竖式图与导出图语言独立", PresentationTests.DiagramAndExportLanguagesAreIndependent),

            // Web 分析页的「TMAM 判定（严格版，无查表）」卡片：服务层文案投影。
            ("TMAM:4 层可做 rank 0", TmamVerdictTests.FourLayerSolvedShowsRankZero),
            ("TMAM:5 层两针可做 rank 2", TmamVerdictTests.FiveLayerTwoPinShowsRankTwo),
            ("TMAM:规则 A 判不可做", TmamVerdictTests.RuleAViolationIsUnsolvable),
            ("TMAM:非 4 象限仅报不支持", TmamVerdictTests.NonFourQuadrantsIsUnsupported),
            ("TMAM:摘要与配色", TmamVerdictTests.SummaryAndToneMatchOutcome),
            ("TMAM:4 层 17 步带前态", TmamVerdictTests.FourLayerStepsAreFlattenedWithPreStates),
            ("TMAM:5 层 19 步末两步顶针", TmamVerdictTests.FiveLayerStepsEndWithTwoPins),
            ("TMAM:共享子配方只展开一次", TmamVerdictTests.SharedRecipeNodeIsExpandedOnce),

            // TMAM-G5-S：4,872 个特殊图形的固定算法（rank → 拆 hybrid → 下移 → 填充 → 顶针 → 堆回）。
            ("G5-S:rank1 无 hybrid 可做", G5SpecialTests.Rank1WithoutHybridIsConstructible),
            ("G5-S:rank1 L2q2 hybrid 堆回", G5SpecialTests.Rank1L2Q2HybridIsStackedBack),
            ("G5-S:rank2 两次顶针", G5SpecialTests.Rank2UsesTwoPins),
            ("G5-S:L4q2 顶针规则", G5SpecialTests.L4Q2PinRuleIsStripped),
            ("G5-S:L4q2 第 1 条（左邻标记2）", G5SpecialTests.L4Q2RuleOneUsesLeftNeighbourMarkTwo),
            ("G5-S:L4q2 第 2 条（右邻标记1）", G5SpecialTests.L4Q2RuleTwoUsesRightNeighbourMarkOne),
            ("G5-S:L4q2 第 3 条（中心标记4）", G5SpecialTests.L4Q2RuleThreeIsDiagonalRight),
            ("G5-S:L4q2 第 4 条（中心标记3）", G5SpecialTests.L4Q2RuleFourIsDiagonalLeft),
            ("G5-S:L4q2 第 5 条（中心两标记假）", G5SpecialTests.L4Q2RuleFiveIsCenterBothFalse),
            ("G5-S:L4q2 第 6 条（中心标记2）", G5SpecialTests.L4Q2RuleSixIsCenterMarkTwo),
            ("G5-S:L4q2 第 7 条（中心标记1）", G5SpecialTests.L4Q2RuleSevenIsCenterMarkOne),
            ("G5-S:旋转后 canonical 目标一致", G5SpecialTests.RotationNormalizesToSameCanonicalTarget),
            ("G5-S:非 5 层报不支持", G5SpecialTests.NonFiveLayerShapeIsUnsupported),

            // TMAM-G5 实验框架（数据驱动、条件表可编辑、不做 ulong 化）。
            ("G5:条件表解析（R1 基线）", G5Tests.BaselineTableParses),
            ("G5:条件表自检", G5Tests.TableValidationCatchesMistakes),
            ("G5:I0 无晶体+稳定 ⇒ 可做", G5Tests.SimpleShapeWithoutCrystalsIsSolved),
            ("G5:I0 无晶体+不稳定 ⇒ 不可做", G5Tests.UnstableShapeWithoutCrystalsIsUnsolvable),
            ("G5:含晶体跳过 I0", G5Tests.CrystalShapeSkipsSimpleIteration),
            ("G5:I1 初始可交换命中", G5Tests.I1HitsSwappableOriginal),
            ("G5:I2 空表停在 enable-zero", G5Tests.I2EmptyTableStopsAtEnableZero),
            ("G5:层初始化后直接 AC", G5Tests.LayerInitAcHitsWithoutTable),
            ("G5:I2 逐层校验提前停止", G5Tests.I2VerifiesAfterEveryStripAndStopsEarly),
            ("G5:I3 管线（fill → pin-stack）", G5Tests.I3PipelineStopsAtPinStack),
            ("G5:堆叠失败必须报出来", G5Tests.StackFailureIsReported),
            ("G5:hybrid 增长与 deny 缩回", G5Tests.HybridGrowsOnStripAndShrinksOnDeny),
            ("G5:I4 抬升 1 层", G5Tests.LiftMovesOneLayer),
            ("G5:I4 抬升 2 层", G5Tests.LiftMovesTwoLayers),
            ("G5:I4 抬升规则互斥", G5Tests.LiftRulesAreMutuallyExclusive),
            ("G5:I4 moves 原子多块", G5Tests.LiftMovesListIsAtomicAndMultiBlock),
            ("G5:I4 any 条件 OR", G5Tests.LiftAnyConditionUsesOr),
            ("G5:I4 C16 L1q2 抬到 L2q2", G5Tests.LiftC16MovesL1Q2ToL2Q2),
            ("G5:I4 C17 1b 优先于 1a", G5Tests.LiftC17OneBPrefersOverOneA),
            ("G5:I4 C17-5 两子", G5Tests.LiftC17Rule5MovesTwoBlocks),
            ("G5:I4 C17-6 两子", G5Tests.LiftC17Rule6MovesTwoBlocks),
            ("G5:deny 第一条命中即停", G5Tests.DenyRuleRemovesHybridAndStopsAtFirst),
            ("G5:deny 顺序回退下一条", G5Tests.DenyRuleFallsThroughToNext),
            ("G5:stripped 内联条件", G5Tests.InlineStrippedConditionChecksHybrid),
            ("G5:失败 bin 读写", G5Tests.FailuresBinRoundTripsSortedUnique),
            ("G5:I4 旧 lift 映射兼容", G5Tests.LegacyLiftMappingStillWorks),
            ("G5:I4 抬升源块缺失报错", G5Tests.LiftFailsWhenSourceMissing),
            ("G5:I4 抬升后管线继续", G5Tests.LiftStageContinuesPipeline),
            ("G5:I4 fillable 条件为真", G5Tests.LiftFillableConditionIsTrue),
            ("G5:I4 fillable 条件为假", G5Tests.LiftFillableConditionIsFalse),
            ("G5:I4 fillable 取反", G5Tests.LiftFillableConditionNegates),
            ("G5:I4 管线停在 lift", G5Tests.I4PipelineSkeletonStopsAtLift),
            ("G5:填充晶体示例1", G5Tests.CrystalFillMatchesExampleOne),
            ("G5:填充 R31 静态标记 BFS", G5Tests.CrystalFillR31KeepsQ1AndBlocksQ0),
            ("G5:填充 ⑤ 晶体下方隔空禁填", G5Tests.CrystalFillRuleFiveBlocksAboveGap),
            ("G5:填充环邻接禁填", G5Tests.CrystalFillRespectsRingAdjacency),
            ("G5:填充晶体示例2", G5Tests.CrystalFillMatchesExampleTwo),
            ("G5:填充非主列向下蔓延", G5Tests.CrystalFillSpreadsDownFromNonMainPart),
            ("G5:填充两侧横向蔓延", G5Tests.CrystalFillSpreadsBothSides),
            ("G5:顶针传播禁填命中", G5Tests.CrystalFillPinPropagationBlocks),
            ("G5:顶针传播下方空不命中", G5Tests.CrystalFillPinPropagationAllowsWhenBelowEmpty),
            ("G5:后处理撤销 L3", G5Tests.CrystalFillPostProcessUndoesL3),
            ("G5:后处理不命中保持", G5Tests.CrystalFillPostProcessKeepsWhenNotMatched),
            ("G5:FastFill 侧列 L1 q0", G5Tests.FastFillSideL1AtQ0),
            ("G5:FastFill q0 L2 前提命中", G5Tests.FastFillQ0L2WithPrereq),
            ("G5:FastFill q0 L1 缺前提", G5Tests.FastFillQ0L1RequiresPrereq),
            ("G5:FastFill 侧列 L2 q1", G5Tests.FastFillSideL2AtQ1),
            ("G5:FastFill 侧列 L3 q3", G5Tests.FastFillSideL3AtQ3),
            ("G5:FastFill q2 L4", G5Tests.FastFillQ2L4),
            ("G5:FastFill q2 L3", G5Tests.FastFillQ2L3),
            ("G5:FastFill q2 L2", G5Tests.FastFillQ2L2),
            ("G5:FastFill q2 L1", G5Tests.FastFillQ2L1),
            ("G5:FastFill q0 无 L3 规则", G5Tests.FastFillQ0HasNoL3Rule),
            ("G5:FastFill q2 L1 补充", G5Tests.FastFillQ2L1SupplementAfterQ2),
            ("G5:FastFill q1 断开撤销", G5Tests.FastFillDisconnectedQ1IsUndone),
            ("G5:FastFill q1 连通保留", G5Tests.FastFillConnectedQ1IsKept),
            ("G5:FastFill q3 断开撤销", G5Tests.FastFillDisconnectedQ3IsUndone),
            ("G5:FastFill q1/q3 同时撤销", G5Tests.FastFillDisconnectedQ1AndQ3AreUndone),
            ("G5:FastFill 规则4 q0+q3", G5Tests.FastFillRule4RevokesQ0AndQ3),
            ("G5:FastFill 规则5 q0+q1", G5Tests.FastFillRule5RevokesQ0AndQ1),
            ("G5:FastFill q0 断开撤销", G5Tests.FastFillDisconnectedQ0IsUndone),
            ("G5:AC 堆回验证", G5Tests.AcStackBackUsesRealStacking),
            ("G5:半边白名单两方向", G5Tests.HalvesCheckTriesBothDirections),
            ("G5:规范化把顶晶旋到 q0", G5Tests.NormalizationMovesTopCrystalToQ0),
            ("G5:镜像交换 q1/q3", G5Tests.MirrorSwapsQ1AndQ3),
            ("G5:旋转不变（判定与 rank）", G5Tests.RotationInvarianceKeepsVerdictAndRank),
            ("G5:比对步骤可插拔", G5Tests.CompareStageIsPluggable),
            ("G5:S1/S2 槽位钩子留痕", G5Tests.SlotHooksAreInvokedAndRecorded),
            ("G5:加 strip 规则改变结论", G5Tests.StripRuleChangesOutcome),
            ("G5:enable 位限制下层可拆", G5Tests.EnableBitGatesTheLowerLayer),
            ("G5:enable 全 0 时停止拆层", G5Tests.EnableZeroStopsBeforeNextLayer),
            ("G5:I3–I5 已路由（I5 特殊集固定链）", G5Tests.UnimplementedIterationsAreRouted),
            ("G5:I5 主链样例判可做", G5Tests.SpecialChainIsReachedAndSolvesSample),
            ("G5:I5 非 5 层跳过", G5Tests.SpecialChainSkipsNonFiveLayerShapes),
            ("G5:管线轨迹记录每一步", G5Tests.PipelineTraceRecordsEveryStep),
            ("G5:轨迹图形多行竖式图", G5Tests.TraceShapeRendersAsMultiLineLadder),
            ("G5:差异定位", G5Tests.ShapeDiffReportsPosition),
            ("G5:单图形模式", G5Tests.SingleShapeModeRunsAndWritesTrace),
            ("G5:失败报告含竖式图与支撑标记", G5Tests.FailureMarkdownHasLadderAndSupports),
            ("G5:OR 组并集", G5Tests.GroupUnionOrsMasks),
            ("G5:组优先级只取第一个命中组", G5Tests.GroupPriorityTakesFirstMatchingGroup),
            ("G5:C00 命中后继续看后面条件", G5Tests.ContinueAfterHitUnionsLaterRules),
            ("G5:没有 continue 时命中即停", G5Tests.WithoutContinueStopsAfterFirstHit),
            ("G5:否定谓词取反", G5Tests.NegatedPredicateInvertsResult),
            ("G5:谓词位置与类型断言", G5Tests.PredicatesReadPositionTypeAndState),
            ("G5:内联谓词 any/all 与绝对层", G5Tests.InlinePredicatesSupportAnyAllAndAbsoluteLayers),
            ("G5:内联谓词引用 P 编号", G5Tests.InlinePredicatesCanReferencePredicateIds),
            ("G5:内联谓词缺号报错", G5Tests.InlinePredicateMissingReferenceFailsLoad),
            ("G5:内联谓词 not 取反", G5Tests.InlinePredicateNotNegatesNestedCondition),
            ("G5:I2 下探并命中 L0 规则", G5Tests.I2QueriesAndHitsL0Rule),
            ("G5:反事实提示给谓词翻转", G5Tests.CandidateRulesReportPredicateFlips),
            ("G5:支撑标记按附录 D", G5Tests.SupportFlagsFollowAppendixD),
            ("G5:支撑标记 4 对角右", G5Tests.SupportFlagFourIsMirrored),
            ("G5:悬挂晶体按附录 D", G5Tests.HangingCrystalFollowsAppendixD),
            ("G5:统计开关只支持批量模式", G5Tests.ProbeBatchStatsSwitchesRejectSingleShapeMode),
            ("G5:动作摘要确定性", G5Tests.ActionDigestIsDeterministicAcrossRuns),
            ("G5:动作摘要上限", G5Tests.ActionDigestStopsAtConfiguredLimit),
            ("G5:前缀冗余识别恒真谓词", G5Tests.PrefixRedundancyFindsAlwaysTruePredicate),
            ("G5:镜像规则计数", G5Tests.RulesHitCountsMirrorOnlyRule),

            // 列条件表（阶段 B 的 2.0 表）：解析 / 同生共死 / 折叠等价 / 行为摘要。
            ("G5:列表解析（旧/新两种写法）", G5Tests.ColumnTableParsesBothFormats),
            ("G5:列表组同生共死", G5Tests.ColumnGroupTakesEffectTogether),
            ("G5:折叠表与展开表逐层一致", G5Tests.ColumnFoldMatchesExpandedOnSample),
            ("G5:行为摘要不含规则位置", G5Tests.BehaviorDigestIgnoresRulePositions)
        };

        /*
         * 规格 §5 第 6、7 组明确标注为 xfail：
         * TowerFill 只做直接填充、HybridStrips 只拆单顶针，完整路径尚未覆盖。
         * 这里把它们标成预期失败；将来实现后，测试会打印 XPASS。
         */
        var expectedFailures = new HashSet<string>(StringComparer.Ordinal)
        {
            "语料6:claw 完整路径（xfail）",
            "语料7:二择 完整路径（xfail）"
        };

        int failed = 0;

        int expectedFailCount = 0;

        /*
         * 迭代调试用：SHAPE_TEST_FILTER 只跑名字里含该子串的用例。
         * 不设置时行为与以前完全一致（全量跑）。
         */
        string? filter = Environment.GetEnvironmentVariable("SHAPE_TEST_FILTER");

        if (!string.IsNullOrEmpty(filter))
        {
            tests = tests
                .Where(test => test.Name.Contains(filter, StringComparison.Ordinal))
                .ToArray();
        }

        Stopwatch stopwatch = Stopwatch.StartNew();

        foreach ((string name, Action run) in tests)
        {
            bool expectedFailure = expectedFailures.Contains(name);

            try
            {
                run();

                if (expectedFailure)
                {
                    Console.WriteLine($"  XPASS {name}");
                    Console.WriteLine("        预期失败但通过了，请移除 xfail 标记");
                }
                else
                {
                    Console.WriteLine($"  PASS  {name}");
                }
            }
            catch (Exception exception)
            {
                if (expectedFailure)
                {
                    expectedFailCount++;

                    Console.WriteLine($"  XFAIL {name}");
                    Console.WriteLine($"        {exception.Message}");
                }
                else
                {
                    failed++;

                    Console.WriteLine($"  FAIL  {name}");
                    Console.WriteLine($"        {exception.Message}");

                    if (Environment.GetEnvironmentVariable("SHAPE_TEST_STACK") == "1")
                        Console.WriteLine(exception);
                }
            }
        }

        stopwatch.Stop();

        Console.WriteLine();
        Console.WriteLine(
            $"{tests.Length - failed}/{tests.Length} 通过" +
            (expectedFailCount > 0
                ? $"（其中 {expectedFailCount} 项是规格标注的 XFAIL）"
                : string.Empty) +
            $"，用时 {stopwatch.ElapsedMilliseconds} ms");

        return failed == 0 ? 0 : 1;
    }
}
