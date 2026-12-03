using ShapeEditor.Core.Analysis;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Services;
using ShapeEditor.Core.Theme;
using ShapeEditor.Presentation.Angles;
using ShapeEditor.Presentation.Cards;
using ShapeEditor.Presentation.Exchange;
using ShapeEditor.Presentation.Export;
using ShapeEditor.Presentation.Localization;
using ShapeEditor.Presentation.Styling;
using PresentationPalette = ShapeEditor.Presentation.Styling.ShapePalette;

namespace ShapeEditor.Tests;

/// <summary>
/// 共享展示模型 <c>ShapeEditor.Presentation</c> 的单元测试。
///
/// <para>
/// 迁移的验收口径是「行为不变」：这些用例把工序卡片投影、交换半边文案、
/// 角工序节点尺寸与样式常量钉在迁移前的数值上，避免以后改动时悄悄漂移。
/// </para>
/// </summary>
internal static class PresentationTests
{
    /// <summary>与 <c>--cards</c> 验收用的同一张图形（8 层，n = 4）。</summary>
    private const string UserExampleHalfOnly =
        "crCu----:CuCu----:--Cu----:CuCu----:--------:crcr----:P-cr----:Cucr----";

    /// <summary>
    /// 交换方向文案：两侧都是半边或列号互补时写「半边1 + 半边2」；
    /// 不互补时保留旧写法；非 4 象限原样返回。
    /// </summary>
    public static void ExchangeHalfTextRules()
    {
        const string Direction = "(1+2)+(3+4)";

        IReadOnlyList<IReadOnlyList<int>> bothHalves =
            new IReadOnlyList<int>[]
            {
                new[] { 0, 1 },
                new[] { 2, 3 }
            };

        Assert.Equal(
            "半边1 + 半边2",
            ExchangeDisplay.FormatDirection(Direction, 4, bothHalves),
            "两侧都是半边时应写「半边1 + 半边2」");

        IReadOnlyList<IReadOnlyList<int>> leftHalfOnly =
            new IReadOnlyList<int>[]
            {
                new[] { 0, 1 }
            };

        Assert.Equal(
            "半边1 + 半边2",
            ExchangeDisplay.FormatDirection(Direction, 4, leftHalfOnly),
            "只有一侧是半边、但两侧列号互补时仍写「半边1 + 半边2」");

        /* 两侧列号有重叠（1+2 / 2+3）时不互补：保留旧写法。 */
        Assert.Equal(
            "半边1 + (2+3)",
            ExchangeDisplay.FormatDirection("(1+2)+(2+3)", 4, leftHalfOnly),
            "列号不互补时应保留「半边1 + (2+3)」");

        Assert.Equal(
            Direction,
            ExchangeDisplay.FormatDirection(Direction, 6, bothHalves),
            "非 4 象限的方向文本必须原样返回");

        Assert.Equal(
            "半边1",
            ExchangeDisplay.FormatSideNodeTitle(
                "交换得到左半边",
                Direction,
                4,
                leftHalfOnly),
            "左侧是半边时，交换得到左半边的节点标题应简写为「半边1」");

        Assert.Equal(
            "半边2",
            ExchangeDisplay.FormatSideNodeTitle(
                "交换得到右半边",
                Direction,
                4,
                leftHalfOnly),
            "列号互补时，另一侧的节点标题也应写「半边2」");

        Assert.Equal(
            "制作零件 1",
            ExchangeDisplay.FormatSideNodeTitle(
                "制作零件 1",
                Direction,
                4,
                bothHalves),
            "其它节点标题不受影响");
    }

    /// <summary>工序卡片三层投影的标题、种类、模式与角卡小字。</summary>
    public static void CardLayersMirrorCardSet()
    {
        ShapeDocument target = Parse(UserExampleHalfOnly);

        WorkOrderCardSet set = CardBuilder.Build(target);

        WorkOrderCardPresentation? view = WorkOrderCardPresentation.Create(set);

        Assert.True(view is not null, "有卡片时不应返回 null");
        Assert.Equal(3, view!.Layers.Count, "固定三层：交换 → 半边 → 角");
        Assert.Equal(set.Cards.Count, view.TotalCount);
        Assert.Equal(set.VerifiedCount, view.VerifiedCount);

        Assert.Equal(WorkOrderCardLayerKind.Exchange, view.Layers[0].Kind);
        Assert.Equal("交换工序", view.Layers[0].Title);
        Assert.Equal(1, view.Layers[0].Cards.Count);
        Assert.Equal("交换卡", view.Layers[0].Cards[0].KindText);
        Assert.Equal("目标图形", view.Layers[0].Cards[0].OutputCaption);

        Assert.Equal(WorkOrderCardLayerKind.Half, view.Layers[1].Kind);
        Assert.Equal("半边工序", view.Layers[1].Title);
        Assert.Equal(2, view.Layers[1].Cards.Count);
        Assert.Equal("半边卡", view.Layers[1].Cards[0].KindText);
        Assert.Equal("A 类 · 角产物交换", view.Layers[1].Cards[0].ModeText);
        Assert.Equal("整半边", view.Layers[1].Cards[1].ModeText);
        Assert.False(view.Layers[1].Cards[0].IsLegacyHalf, "v4 不应产生旧版 B 类卡");

        Assert.Equal(WorkOrderCardLayerKind.Corner, view.Layers[2].Kind);
        Assert.Equal("角工序", view.Layers[2].Title);

        WorkOrderCardItem corner = view.Layers[2].Cards[0];

        Assert.Equal("角卡", corner.KindText);
        Assert.Equal("Q1 目标角 / Q2 右柱 / Q4 左柱", corner.ColumnCaption);
        Assert.Equal("Q1 目标角 + 双柱（已归一化）", corner.OutputCaption);

        /*
         * 可见步骤必须与 Core 的 Hidden 标记严格对应：
         * 页面 / 导出看到的步骤数 = Core 里 Hidden == false 的步骤数。
         */
        foreach (WorkOrderCardLayer layer in view.Layers)
        {
            foreach (WorkOrderCardItem card in layer.Cards)
            {
                WorkOrderCardView source = set.Cards.First(
                    candidate =>
                        candidate.Kind == card.Kind &&
                        candidate.Title == card.Title);

                Assert.Equal(
                    source.Steps.Count(step => !step.Hidden),
                    card.Steps.Count,
                    $"卡「{card.Title}」的可见步骤数应与 Core 一致");
            }
        }
    }

    /// <summary>导出投影与页面投影逐字段一致（页面与导出图不会各算一遍）。</summary>
    public static void ExportLayersMirrorPresentation()
    {
        ShapeDocument target = Parse(UserExampleHalfOnly);

        WorkOrderCardPresentation view =
            WorkOrderCardPresentation.Create(CardBuilder.Build(target))!;

        IReadOnlyList<WorkOrderCardExportLayer> layers = view.ToExportLayers();

        Assert.Equal(view.Layers.Count, layers.Count);

        int exported = 0;

        for (int index = 0; index < layers.Count; index++)
        {
            WorkOrderCardLayer source = view.Layers[index];
            WorkOrderCardExportLayer export = layers[index];

            Assert.Equal(source.Title, export.Title);
            Assert.Equal(source.Cards.Count, export.Count);

            exported += export.Cards.Count;
        }

        Assert.Equal(view.TotalCount, exported, "导出的卡片总数必须与页面一致");

        WorkOrderCardItem corner = view.Layers[2].Cards[0];
        WorkOrderCardExportCard exportCorner = layers[2].Cards[0];

        Assert.Equal(corner.Title, exportCorner.Title);
        Assert.Equal(corner.KindText, exportCorner.KindText);
        Assert.Equal(corner.ModeText, exportCorner.ModeText);
        Assert.Equal(corner.Verified, exportCorner.Verified);
        Assert.Equal(corner.IsLegacyHalf, exportCorner.IsLegacyHalf);
        Assert.Equal(corner.OutputCaption, exportCorner.OutputCaption);
        Assert.Equal(corner.ColumnCaption, exportCorner.CornerCaption);
        Assert.Equal(corner.PreStateTitle, exportCorner.PreStateTitle);

        ShapeCanvasState output = exportCorner.Output!;

        Assert.Equal(corner.Output.PartCount, output.Columns);
        Assert.Equal(corner.Output.LayerCount, output.Rows);
        Assert.Equal(
            corner.Output.PartCount * corner.Output.LayerCount,
            output.Cells.Count,
            "导出快照必须逐格完整");

        Assert.Equal(corner.Inputs.Count, exportCorner.Inputs.Count);
        Assert.Equal(corner.Steps.Count, exportCorner.Steps.Count);

        WorkOrderCardItem half = view.Layers[1].Cards[0];
        WorkOrderCardExportCard exportHalf = layers[1].Cards[0];

        Assert.Equal(2, half.Inputs.Count, "A 类半边卡应带两张角卡产物");
        Assert.Equal(half.Inputs[0].Title, exportHalf.Inputs[0].Title);
        Assert.True(exportHalf.Inputs[0].State is not null);
    }

    /// <summary>角工序节点链沿用 CardMetrics 的卡片尺寸，不含魔法数。</summary>
    public static void AngleWorkNodesUseCardMetrics()
    {
        ShapeDocument target = Parse(UserExampleHalfOnly);

        IReadOnlyList<AngleWorkColumn> works = AngleWorkColumnBuilder.Build(target);

        Assert.Equal(target.PartCount, works.Count, "每个非空角一张列卡片");

        foreach (AngleWorkColumn work in works)
        {
            foreach (AngleWorkNode node in work.Nodes)
            {
                Assert.Equal(
                    CardMetrics.NodeWidth(node.Shape.PartCount),
                    node.Width,
                    "节点宽度 = 象限数 × 30 + 16");

                Assert.Equal(
                    CardMetrics.NodeHeight(node.Shape.LayerCount),
                    node.Height,
                    "节点高度 = 50 + 层数 × 30");

                Assert.True(
                    node.KindClass.StartsWith("angle-kind-", StringComparison.Ordinal),
                    "节点样式类应沿用 angle-kind-* 前缀");
            }

            if (work.Half is not null)
            {
                Assert.Equal(AngleHalfWork.TitleText, work.Half.Title);
                Assert.Equal(
                    "目标半边 = " + work.Half.CardTitle,
                    work.Half.TargetLine);
            }
        }
    }

    /// <summary>样式常量必须与 Core 的调色板 / 主题数据逐项一致。</summary>
    public static void StylingConstantsMatchCore()
    {
        ShapeThemeData theme = ShapeThemeData.Default;

        foreach (char code in ShapeColor.All)
        {
            string key = code.ToString();

            Assert.Equal(theme.Colors[key], PresentationPalette.Hex(code));
            Assert.Equal(
                ShapeEditor.Core.Theme.ShapePalette.FromCode(code),
                PresentationPalette.Argb(code));
            Assert.Equal(
                ShapeEditor.Core.Theme.ShapePalette.GetShortName(code),
                PresentationPalette.ShortName(code));
            Assert.Equal(
                theme.CrystalBands[key].Length,
                PresentationPalette.CrystalBands(code).Length);
        }

        Assert.Equal(0xFFFFFFFFu, PresentationPalette.Empty);
        Assert.True(
            PresentationPalette.NeedsLightText('k'),
            "黑色需要白色文字");

        Assert.Equal("S", CellGlyph.For(CellType.Shape));
        Assert.Equal("", CellGlyph.For(CellType.Pin));
        Assert.Equal("c", CellGlyph.For(CellType.Crystal));
        Assert.Equal("", CellGlyph.For(CellType.Empty));
        Assert.True(CellGlyph.HasText(CellType.Crystal));
        Assert.False(CellGlyph.HasText(CellType.Pin), "顶针在竖式图里改画黑条，不再画字");
        Assert.Equal("crystal", CellGlyph.KindName(CellType.Crystal));
        Assert.Equal("shape", CellGlyph.KindName(CellType.Shape));
        Assert.Equal("empty", CellGlyph.KindName(CellType.Empty));

        Assert.Equal(30, CardMetrics.CellSize);
        Assert.Equal(50, CardMetrics.NodeHeaderHeight);
        Assert.Equal(16, CardMetrics.NodeHorizontalPadding);
        Assert.Equal(4 * 30 + 16, CardMetrics.NodeWidth(4));
        Assert.Equal(50 + 2 * 30, CardMetrics.NodeHeight(2));
    }

    /// <summary>没有卡片（例如 n = 2）时返回 null，页面据此回退旧渲染。</summary>
    public static void EmptyCardSetReturnsNull()
    {
        Assert.True(WorkOrderCardPresentation.Create(null) is null);
    }

    /// <summary>
    /// 中文 / English 字形映射：图 / 晶 与 S / c；
    /// 顶针在竖式图里两种语言都不画字（改画白底黑条），
    /// 但在文字行里恒用中性的 <c>P</c>。
    /// </summary>
    public static void GlyphMappingSwitchesWithLanguage()
    {
        Assert.Equal("图", CellGlyph.For(CellType.Shape, GlyphLanguage.Chinese));
        Assert.Equal("", CellGlyph.For(CellType.Pin, GlyphLanguage.Chinese),
            "顶针不参与中英文切换，竖式图里不画字");
        Assert.Equal("晶", CellGlyph.For(CellType.Crystal, GlyphLanguage.Chinese));
        Assert.Equal("", CellGlyph.For(CellType.Empty, GlyphLanguage.Chinese));

        Assert.Equal("S", CellGlyph.For(CellType.Shape, GlyphLanguage.English));
        Assert.Equal("", CellGlyph.For(CellType.Pin, GlyphLanguage.English),
            "English 也不画 P：顶针统一画黑条");
        Assert.Equal("c", CellGlyph.For(CellType.Crystal, GlyphLanguage.English));
        Assert.Equal("", CellGlyph.For(CellType.Empty, GlyphLanguage.English));

        Assert.True(CellGlyph.HasText(CellType.Shape, GlyphLanguage.Chinese));
        Assert.False(CellGlyph.HasText(CellType.Pin, GlyphLanguage.Chinese));
        Assert.False(CellGlyph.HasText(CellType.Pin, GlyphLanguage.English));
        Assert.False(CellGlyph.HasText(CellType.Empty, GlyphLanguage.Chinese));
        Assert.False(CellGlyph.HasText(CellType.Empty, GlyphLanguage.English));

        Assert.Equal("普通形状", CellGlyph.DisplayName(CellType.Shape, GlyphLanguage.Chinese));
        Assert.Equal("顶针", CellGlyph.DisplayName(CellType.Pin, GlyphLanguage.Chinese));
        Assert.Equal("晶体", CellGlyph.DisplayName(CellType.Crystal, GlyphLanguage.Chinese));
        Assert.Equal("空位", CellGlyph.DisplayName(CellType.Empty, GlyphLanguage.Chinese));
        Assert.Equal("Shape", CellGlyph.DisplayName(CellType.Shape, GlyphLanguage.English));
        Assert.Equal("Pin", CellGlyph.DisplayName(CellType.Pin, GlyphLanguage.English));
        Assert.Equal("Crystal", CellGlyph.DisplayName(CellType.Crystal, GlyphLanguage.English));
        Assert.Equal("Empty", CellGlyph.DisplayName(CellType.Empty, GlyphLanguage.English));

        Assert.Equal('图', ShapeTextGlyphs.Letter('-', CellType.Shape, GlyphLanguage.Chinese));
        Assert.Equal('P', ShapeTextGlyphs.Letter('-', CellType.Pin, GlyphLanguage.Chinese),
            "文字行里顶针仍用中性字母 P");
        Assert.Equal('晶', ShapeTextGlyphs.Letter('-', CellType.Crystal, GlyphLanguage.Chinese));
        Assert.Equal('-', ShapeTextGlyphs.Letter('-', CellType.Empty, GlyphLanguage.Chinese));

        Assert.Equal('S', ShapeTextGlyphs.Letter('-', CellType.Shape, GlyphLanguage.English));
        Assert.Equal('P', ShapeTextGlyphs.Letter('-', CellType.Pin, GlyphLanguage.English));
        Assert.Equal('c', ShapeTextGlyphs.Letter('-', CellType.Crystal, GlyphLanguage.English));
        Assert.Equal('-', ShapeTextGlyphs.Letter('-', CellType.Empty, GlyphLanguage.English));

        ShapeDocument document = Parse("SrckP---");

        IReadOnlyList<string> chinese = ShapeTextGlyphs.Lines(
            document,
            GlyphLanguage.Chinese);

        IReadOnlyList<string> english = ShapeTextGlyphs.Lines(
            document,
            GlyphLanguage.English);

        Assert.Equal("图晶P-", chinese[0]);
        Assert.Equal("ScP-", english[0]);
    }

    /// <summary>两个语言设置默认都是中文；未知系统语言也回退中文。</summary>
    public static void DefaultDisplayLanguageIsChinese()
    {
        var settings = new DisplayLanguageSettings();

        Assert.Equal(DisplayLanguage.Chinese, settings.Diagram);
        Assert.Equal(DisplayLanguage.Chinese, settings.Export);
        Assert.Equal(DisplayLanguage.Chinese, DisplayLanguageSettings.DefaultLanguage);
        Assert.Equal(DisplayLanguage.Chinese, DisplayLanguageSettings.Default.Diagram);
        Assert.Equal(DisplayLanguage.Chinese, DisplayLanguageCodes.FromCulture(null));
        Assert.Equal(
            DisplayLanguage.Chinese,
            DisplayLanguageCodes.FromCulture(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(
            DisplayLanguage.English,
            DisplayLanguageCodes.FromCulture(
                System.Globalization.CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal(
            DisplayLanguage.Chinese,
            DisplayLanguageCodes.FromCulture(
                System.Globalization.CultureInfo.GetCultureInfo("zh-CN")));

        Assert.Equal("zh", DisplayLanguageCodes.ToCode(DisplayLanguage.Chinese));
        Assert.Equal("en", DisplayLanguageCodes.ToCode(DisplayLanguage.English));

        Assert.True(
            DisplayLanguageCodes.TryParse("en", out DisplayLanguage parsedEnglish));

        Assert.Equal(DisplayLanguage.English, parsedEnglish);

        Assert.False(
            DisplayLanguageCodes.TryParse("fr", out DisplayLanguage parsedUnknown));

        Assert.Equal(DisplayLanguage.Chinese, parsedUnknown);
    }

    /// <summary>两个设置互不影响：改 Diagram 不动 Export，反之亦然。</summary>
    public static void DiagramAndExportLanguagesAreIndependent()
    {
        var settings = new DisplayLanguageSettings
        {
            Diagram = DisplayLanguage.English
        };

        Assert.Equal(DisplayLanguage.English, settings.Diagram);
        Assert.Equal(DisplayLanguage.Chinese, settings.Export);
        Assert.Equal(GlyphLanguage.English, settings.DiagramGlyphs);
        Assert.Equal(GlyphLanguage.Chinese, settings.ExportGlyphs);

        settings.Export = DisplayLanguage.English;
        settings.Diagram = DisplayLanguage.Chinese;

        Assert.Equal(DisplayLanguage.Chinese, settings.Diagram);
        Assert.Equal(DisplayLanguage.English, settings.Export);
        Assert.Equal(GlyphLanguage.Chinese, settings.DiagramGlyphs);
        Assert.Equal(GlyphLanguage.English, settings.ExportGlyphs);

        // Web localStorage 的两个键必须不同，避免两个开关写同一个位置。
        Assert.True(
            DisplayLanguageCodes.DiagramStorageKey !=
            DisplayLanguageCodes.ExportStorageKey,
            "竖式图与导出图的语言必须存两个不同的 key");

        Assert.Equal("shape.diagram-lang", DisplayLanguageCodes.DiagramStorageKey);
        Assert.Equal("shape.export-lang", DisplayLanguageCodes.ExportStorageKey);
    }

    /// <summary>
    /// 粘连组规则必须与真实物理（<c>ShapeEngine.GroupBy</c>）一致：
    /// 普通形状只左右连（含 q3 ↔ q0 环绕）、晶体上下也连、
    /// 形状与晶体只左右连、顶针永远独立（组号 0）。
    /// </summary>
    public static void AdhesionGroupsFollowPhysicsRules()
    {
        // 1) 同层普通形状左右相邻，且 q3 ↔ q0 环绕：两块应当同组。
        var wrap = new ShapeDocument(1, 4);

        wrap[0, 0] = ShapeCell.Shape('C', 'r');
        wrap[0, 3] = ShapeCell.Shape('C', 'b');

        int[,] labels = AdhesionGroups.Label(wrap, out int groupCount);

        int wrapGroupCount = groupCount;

        Assert.Equal(1, groupCount, "q3 与 q0 环绕后应合成一组");
        Assert.Equal(labels[0, 0], labels[0, 3]);
        Assert.Equal(1, labels[0, 0], "组号按（最低层, 最小列）归一后应为 1");

        // 2) 形状压晶体：上下不连，应为两组。
        var stacked = new ShapeDocument(2, 2);

        stacked[0, 0] = ShapeCell.Crystal('r');
        stacked[1, 0] = ShapeCell.Shape('C', 'r');

        labels = AdhesionGroups.Label(stacked, out groupCount);

        Assert.Equal(2, groupCount, "普通形状与晶体上下不相连");
        Assert.NotEqual(labels[0, 0], labels[1, 0]);
        Assert.Equal(1, labels[0, 0], "最低层的晶体应是组 1");
        Assert.Equal(2, labels[1, 0], "上层的形状应是组 2");

        // 3) 晶体上下相邻：同组。
        var crystals = new ShapeDocument(2, 1);

        crystals[0, 0] = ShapeCell.Crystal('r');
        crystals[1, 0] = ShapeCell.Crystal('r');

        labels = AdhesionGroups.Label(crystals, out groupCount);

        Assert.Equal(1, groupCount, "上下相邻的晶体应同组");
        Assert.Equal(labels[0, 0], labels[1, 0]);

        // 4) 顶针独立：两边形状不通过顶针相连，顶针自身组号为 0。
        var withPin = new ShapeDocument(1, 4);

        withPin[0, 0] = ShapeCell.Shape('C', 'r');
        withPin[0, 1] = ShapeCell.Pin();
        withPin[0, 2] = ShapeCell.Shape('C', 'b');

        labels = AdhesionGroups.Label(withPin, out groupCount);

        Assert.Equal(2, groupCount, "顶针把左右两块形状隔开");
        Assert.Equal(0, labels[0, 1], "顶针不参与分组，组号恒为 0");
        Assert.NotEqual(labels[0, 0], labels[0, 2]);
        Assert.Equal(1, labels[0, 0]);
        Assert.Equal(2, labels[0, 2]);

        // 5) 空位永远是 0；调色板 10 色且取模循环。
        var empty = new ShapeDocument(1, 2);

        labels = AdhesionGroups.Label(empty, out groupCount);

        Assert.Equal(0, groupCount, "全空图形没有组");
        Assert.Equal(0, labels[0, 0]);

        Assert.Equal(10, AdhesionGroups.Palette.Count);
        Assert.Equal(
            AdhesionGroups.ColorOf(1),
            AdhesionGroups.ColorOf(11),
            "组号对 10 取模，颜色循环");
        Assert.True(
            AdhesionGroups.HexOf(1).StartsWith("#", StringComparison.Ordinal),
            "Web 颜色应为 #RRGGBB");

        Console.WriteLine(
            $"        （环绕组 {wrapGroupCount} 组；形状压晶体 2 组；" +
            $"晶体上下 1 组；含针 2 组；调色板 {AdhesionGroups.Palette.Count} 色）");
    }

    /// <summary>
    /// 传给 Web / 导出图的快照：顶针文字恒为空（三端统一画黑条），
    /// 粘连开关打开时才带组号。
    /// </summary>
    public static void CanvasStateKeepsPinTextEmptyAndGroups()
    {
        ShapeDocument document = Parse("Cr--:----");

        ShapeCanvasState without = ShapeCanvasState.Create(
            document,
            GlyphLanguage.Chinese);

        Assert.False(without.Adhesion, "默认不画粘连组");
        Assert.Equal(4, without.Cells.Count, "2 层 × 2 象限");

        ShapeCanvasState with = ShapeCanvasState.Create(
            document,
            GlyphLanguage.Chinese,
            adhesion: true);

        Assert.True(with.Adhesion);
        Assert.True(with.GroupCount >= 1, "两个左右相邻的形状应至少一组");

        foreach (ShapeCanvasCell cell in with.Cells)
        {
            if (cell.Type == CellGlyph.KindName(CellType.Pin))
            {
                Assert.Equal("", cell.Text, "顶针不画字");
            }
        }

        // 顶针 + 形状：顶针 Group 必须为 0。
        var pinDocument = new ShapeDocument(1, 2);

        pinDocument[0, 0] = ShapeCell.Pin();
        pinDocument[0, 1] = ShapeCell.Shape('C', 'r');

        ShapeCanvasState pinState = ShapeCanvasState.Create(
            pinDocument,
            GlyphLanguage.English,
            adhesion: true);

        Assert.Equal("", pinState.Cells[0].Text, "English 也不画 P");
        Assert.Equal(0, pinState.Cells[0].Group, "顶针不参与分组");
    }

    /// <summary>按短代码解析出目标图形（与 <c>--cards</c> 的入口一致）。</summary>
    private static ShapeDocument Parse(string code)
    {
        Assert.True(
            ShortCodeParser.TryInferDimensions(
                code,
                out int layers,
                out int parts,
                out string? inferError),
            inferError ?? "短代码尺寸推断失败");

        ParseResult parsed = new ShortCodeParser().Parse(code, layers, parts);

        Assert.True(
            parsed.Success && parsed.Document is not null,
            parsed.Error ?? "短代码解析失败");

        return parsed.Document!;
    }
}
