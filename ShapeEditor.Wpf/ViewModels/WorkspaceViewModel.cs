using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using ShapeEditor.Core.Analysis.Production;
using ShapeEditor.Core.Models;
using ShapeEditor.Core.Physics;
using ShapeEditor.Core.Services;
using ShapeEditor.Core.Workspaces;
using ShapeEditor.Presentation.Styling;
using ShapeEditor.Wpf.Rendering;
using ShapeEditor.Wpf.Services;

namespace ShapeEditor.Wpf.ViewModels;

/// <summary>
/// 工作区页面：多工作区、素材库、制作路径图。
///
/// 节点卡片只负责显示；下落、顶针、切割、旋转、堆叠、交换、复制、粘贴、删除、撤销
/// 全部集中到标签行下方的工具条。
/// </summary>
public sealed class WorkspaceViewModel : ObservableObject
{
    /// <summary>「图：中 / 图：EN」按钮文字。</summary>
    public string DiagramLanguageText =>
        DisplayLanguageStore.DiagramButtonText;

    /// <summary>「导出：中 / 导出：EN」按钮文字。</summary>
    public string ExportLanguageText =>
        DisplayLanguageStore.ExportButtonText;

    /// <summary>切换竖式图语言；节点缩略图、素材缩略图与文本行一起重建。</summary>
    public void ToggleDiagramLanguage()
    {
        DisplayLanguageStore.ToggleDiagram();

        OnPropertyChanged(nameof(DiagramLanguageText));

        Refresh();
    }

    /// <summary>切换导出图语言；只影响之后的「导出图片」。</summary>
    public void ToggleExportLanguage()
    {
        DisplayLanguageStore.ToggleExport();

        OnPropertyChanged(nameof(ExportLanguageText));
    }

    /// <summary>工作区是否画粘连组（默认关）。</summary>
    public bool ShowAdhesion => AdhesionStore.Workspace;

    /// <summary>「粘连 开 / 粘连 关」按钮文字。</summary>
    public string AdhesionButtonText =>
        AdhesionStore.ButtonText(ShowAdhesion);

    /// <summary>图例标题：「粘连组：N」。</summary>
    public string AdhesionLegendTitle =>
        AdhesionGroups.LegendText(AdhesionLegendCount);

    /// <summary>图例里的颜色小方块（取当前选中节点的图形）。</summary>
    public IReadOnlyList<AdhesionLegendRow> AdhesionLegend =>
        AdhesionLegendVisuals.Create(AdhesionLegendCount);

    private int AdhesionLegendCount
    {
        get
        {
            if (SelectedNode?.Document is not ShapeDocument document)
            {
                return 0;
            }

            AdhesionGroups.Label(document, out int groupCount);

            return groupCount;
        }
    }

    /// <summary>切换粘连组描边；节点缩略图与图例一起重建。</summary>
    public void ToggleAdhesion()
    {
        AdhesionStore.ToggleWorkspace();

        OnPropertyChanged(nameof(ShowAdhesion));
        OnPropertyChanged(nameof(AdhesionButtonText));
        OnPropertyChanged(nameof(AdhesionLegendTitle));
        OnPropertyChanged(nameof(AdhesionLegend));

        Refresh();
    }
    private const string DefaultHint =
        "提示：选中节点后使用工具条操作；双击素材或把素材拖到画布可加入。数据目录：";

    private const string StackHint =
        "堆叠：再点一个节点作为第二个输入，Esc 取消。数据目录：";

    private const string ExchangeHint =
        "交换：再点一个节点作为第二个输入，Esc 取消。数据目录：";

    private const int MaxUndoCount = 100;

    /// <summary>素材拖放时使用的数据格式，值为素材 Id。</summary>
    public const string MaterialDragFormat = "ShapeEditor.Material";

    private readonly WorkspaceStore _store;

    private readonly ShortCodeExporter _exporter = new();

    private WorkspaceTabViewModel? _selectedTab;

    private MaterialViewModel? _selectedMaterial;

    private WorkspaceNodeViewModel? _selectedNode;

    private double _canvasWidth = 800;

    private double _canvasHeight = 500;

    private bool _storageErrorShown;

    /// <summary>复制下来的短代码以及原始尺寸。</summary>
    private string? _clipCode;

    private ShortCodeFormat _clipFormat = ShortCodeFormat.Full;

    private int _clipLayers;

    private int _clipParts;

    /// <summary>正在进行中的堆叠：第一个输入的节点 Id；为空表示没有待选的第二输入。</summary>
    private string? _stackFirstId;

    /// <summary>正在进行中的交换：第一个输入的节点 Id；为空表示没有待选的第二输入。</summary>
    private string? _exchangeFirstId;

    private string _hintText = DefaultHint;

    /// <summary>
    /// 工作区撤销栈：记录每次「生成节点」前已有的节点 Id，
    /// 撤销时把这次新建的节点删掉（Core 的 Store 没有快照 / Save 公开入口，
    /// 因此只回滚本层新增的结果节点，不回滚删除与拖动）。
    /// </summary>
    private readonly Stack<WorkspaceUndoEntry> _undoStack = new();

    public WorkspaceViewModel(
        WorkspaceStore? store = null)
    {
        _store = store ?? new WorkspaceStore();

        _store.Changed += Refresh;

        CollapseCommand = new RelayCommand(p => ApplyNode(p, "collapse"));
        PinCommand = new RelayCommand(p => ApplyNode(p, "pin"));
        CutCommand = new RelayCommand(p => ApplyNode(p, "cut"));
        RotateCommand = new RelayCommand(p => ApplyRotate(p));
        UndoCommand = new RelayCommand(Undo);
        StackCommand = new RelayCommand(_ => BeginStackFromToolbar());
        ExchangeCommand = new RelayCommand(_ => BeginExchangeFromToolbar());
        CopyCommand = new RelayCommand(_ => CopySelected());
        PasteCommand = new RelayCommand(_ => PasteClipboard());
        DeleteNodeCommand = new RelayCommand(p => DeleteNode(p));
        AutoLayoutCommand = new RelayCommand(_ => AutoLayout());
        SelectNodeCommand = new RelayCommand(p => SelectNode(p));
        RemoveMaterialCommand = new RelayCommand(p => RemoveMaterial(p));
        AddToEditorCommand = new RelayCommand(AddSelectedToEditor);

        NewNodeCommand = new RelayCommand(() => _store.CreateNode());
        NewProjectCommand = new RelayCommand(NewProject);
        ExportImageCommand = new RelayCommand(ExportImage);
        ExportProjectCommand = new RelayCommand(ExportProject);
        ImportProjectCommand = new RelayCommand(ImportProject);
        ClearNodesCommand = new RelayCommand(ClearNodes);

        Refresh();
    }

    public ObservableCollection<WorkspaceTabViewModel> Tabs { get; } = new();

    public ObservableCollection<MaterialViewModel> Materials { get; } = new();

    public ObservableCollection<WorkspaceNodeViewModel> Nodes { get; } = new();

    public ObservableCollection<WorkspaceEdgeViewModel> Edges { get; } = new();

    /// <summary>
    /// 由主窗口注入：载入编辑器并切页。返回 false 表示载入失败，
    /// 具体错误由编辑器自己的错误提示显示。
    /// </summary>
    public Func<AnalysisTarget, bool>? AddToEditorHandler { get; set; }

    /// <summary>
    /// 删除工作区前的确认回调；默认为 MessageBox 二次确认。
    /// 自检入口可以替换成直接返回 true，避免离屏运行时弹出模态框。
    /// </summary>
    public Func<WorkspaceTabViewModel, bool>? ConfirmDeleteProject { get; set; }

    public System.Windows.Input.ICommand CollapseCommand { get; }

    public System.Windows.Input.ICommand PinCommand { get; }

    public System.Windows.Input.ICommand CutCommand { get; }

    /// <summary>旋转：对选中节点顺时针旋转 1 个象限，生成「旋转」结果节点。</summary>
    public System.Windows.Input.ICommand RotateCommand { get; }

    /// <summary>撤销最近一次生成节点的操作。</summary>
    public System.Windows.Input.ICommand UndoCommand { get; }

    public System.Windows.Input.ICommand StackCommand { get; }

    /// <summary>交换：先选中第一个输入，点一次进入待选，再点第二个节点完成。</summary>
    public System.Windows.Input.ICommand ExchangeCommand { get; }

    public System.Windows.Input.ICommand CopyCommand { get; }

    public System.Windows.Input.ICommand PasteCommand { get; }

    public System.Windows.Input.ICommand DeleteNodeCommand { get; }

    public System.Windows.Input.ICommand AutoLayoutCommand { get; }

    public System.Windows.Input.ICommand SelectNodeCommand { get; }

    /// <summary>删除素材库中的一条素材，执行前会二次确认。</summary>
    public System.Windows.Input.ICommand RemoveMaterialCommand { get; }

    /// <summary>
    /// 把选中节点或选中素材的图形载入编辑器，成功后由主窗口切到编辑器页。
    /// </summary>
    public System.Windows.Input.ICommand AddToEditorCommand { get; }

    public System.Windows.Input.ICommand NewNodeCommand { get; }

    public System.Windows.Input.ICommand ExportImageCommand { get; }

    public System.Windows.Input.ICommand NewProjectCommand { get; }

    public System.Windows.Input.ICommand ExportProjectCommand { get; }

    public System.Windows.Input.ICommand ImportProjectCommand { get; }

    public System.Windows.Input.ICommand ClearNodesCommand { get; }

    public WorkspaceTabViewModel? SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (_selectedTab == value)
            {
                return;
            }

            _selectedTab = value;

            OnPropertyChanged();

            ClearUndoHistory();

            if (value is not null)
            {
                _store.ActivateProject(value.Id);
            }
        }
    }

    public MaterialViewModel? SelectedMaterial
    {
        get => _selectedMaterial;
        set
        {
            if (SetProperty(ref _selectedMaterial, value))
            {
                OnPropertyChanged(nameof(HasSelectedMaterial));
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public bool HasSelectedMaterial => _selectedMaterial is not null;

    /// <summary>
    /// 选中节点或素材时，「加到编辑区」等工具条按钮才可用。
    /// </summary>
    public bool HasSelection =>
        _selectedNode is not null ||
        _selectedMaterial is not null;

    public WorkspaceNodeViewModel? SelectedNode
    {
        get => _selectedNode;
        private set
        {
            if (SetProperty(ref _selectedNode, value))
            {
                OnPropertyChanged(nameof(HasSelectedNode));
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public bool HasSelectedNode => _selectedNode is not null;

    /// <summary>画布上是否有节点；没有节点时禁用自动布局。</summary>
    public bool HasNodes => Nodes.Count > 0;

    /// <summary>
    /// 是否正在等待堆叠的第二个输入。
    /// 此时点击节点只用于选第二输入，视图层不要进入拖动。
    /// </summary>
    public bool IsStackPending => _stackFirstId is not null;

    /// <summary>
    /// 是否正在等待交换的第二个输入。
    /// 与堆叠一样，此时点击节点只用于选第二输入，不进入拖动。
    /// </summary>
    public bool IsExchangePending => _exchangeFirstId is not null;

    public double CanvasWidth
    {
        get => _canvasWidth;
        private set => SetProperty(ref _canvasWidth, value);
    }

    public double CanvasHeight
    {
        get => _canvasHeight;
        private set => SetProperty(ref _canvasHeight, value);
    }

    /// <summary>工具条下方的提示文字。</summary>
    public string HintText
    {
        get => _hintText;
        private set => SetProperty(ref _hintText, value);
    }

    /// <summary>是否有可撤销的「生成节点」操作。</summary>
    public bool CanUndo => _undoStack.Count > 0;

    public bool IsCycleMode => _store.Mode == CollapseMode.IncludeCycles;

    public bool IsFloorMode => _store.Mode == CollapseMode.FloorOnly;

    /// <summary>当前工作区使用的下落类型，分析窗口会沿用同一规则。</summary>
    public CollapseMode Mode => _store.Mode;

    /// <summary>
    /// 高度上限，绑定到输入框。
    /// </summary>
    public int MaxLayers
    {
        get => _store.MaxLayers;
        set
        {
            if (value == _store.MaxLayers)
            {
                return;
            }

            _store.SetMaxLayers(value);

            (int updated, int failed) = _store.RecomputeAll();

            ReportRecompute(updated, failed);
        }
    }

    public string StatusText { get; private set; } = "";

    /// <summary>数据实际保存的位置，便于排查。</summary>
    public string StoragePath => StoragePaths.Root;

    /// <summary>没有图形时，空节点按工作区默认象限数显示。</summary>
    private int FallbackParts
    {
        get
        {
            int parts = _store.Active?.PartCount ?? 0;

            return parts > 0 ? parts : 4;
        }
    }

    #region 模式

    public void SetMode(
        CollapseMode mode)
    {
        if (_store.Mode == mode)
        {
            return;
        }

        _store.SetMode(mode);

        (int updated, int failed) = _store.RecomputeAll();

        ReportRecompute(updated, failed);

        OnPropertyChanged(nameof(IsCycleMode));
        OnPropertyChanged(nameof(IsFloorMode));
    }

    private void ReportRecompute(
        int updated,
        int failed)
    {
        if (failed > 0)
        {
            MessageBox.Show(
                $"已按新设置重算 {updated} 个节点，{failed} 个节点因输入缺失被跳过。",
                "重新计算",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }

    #endregion

    #region 刷新

    public void Refresh()
    {
        if (_undoStack.Count > 0 &&
            _undoStack.Peek().ProjectId != (_store.Active?.Id ?? ""))
        {
            // 工作区被外部切换（例如新建工作区）后，旧撤销记录不再适用
            ClearUndoHistory();
        }

        if (_stackFirstId is not null && _store.FindNode(_stackFirstId) is null)
        {
            // 第一个输入被删除或切换了工作区，堆叠待选自动取消
            _stackFirstId = null;

            HintText = DefaultHint;
        }

        if (_exchangeFirstId is not null && _store.FindNode(_exchangeFirstId) is null)
        {
            // 第一个输入被删除或切换了工作区，交换待选自动取消
            _exchangeFirstId = null;

            HintText = DefaultHint;
        }

        if (_store.LastError is not null && !_storageErrorShown)
        {
            _storageErrorShown = true;

            MessageBox.Show(
                $"工作区保存失败，数据可能无法恢复。\n原因：{_store.LastError}",
                "存储失败",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        Tabs.Clear();

        foreach (WorkspaceProject project in _store.Projects)
        {
            Tabs.Add(new WorkspaceTabViewModel
            {
                Id = project.Id,
                Name = project.Name,
                IsActive = project.Id == _store.Active?.Id
            });
        }

        _selectedTab = Tabs.FirstOrDefault(tab => tab.IsActive);

        OnPropertyChanged(nameof(SelectedTab));

        Materials.Clear();

        foreach (WorkspaceItem item in _store.Materials)
        {
            Materials.Add(new MaterialViewModel
            {
                Id = item.Id,
                Name = item.Name,
                DimensionText = item.DimensionText,
                Code = item.Code,
                Format = item.Format,
                Layers = item.Layers,
                Parts = item.Parts,
                Thumbnail = RenderThumbnail(item.Code, item.Format, item.Layers, item.Parts)
            });
        }

        BuildNodes();

        OnPropertyChanged(nameof(HasNodes));
        OnPropertyChanged(nameof(MaxLayers));
        OnPropertyChanged(nameof(IsCycleMode));
        OnPropertyChanged(nameof(IsFloorMode));
    }

    private void BuildNodes()
    {
        Nodes.Clear();
        Edges.Clear();

        int fallbackParts = FallbackParts;

        IReadOnlyList<WorkspaceNode> nodes = _store.Nodes;

        var nodeLookup = new Dictionary<string, WorkspaceNodeViewModel>();

        foreach (WorkspaceNode node in nodes)
        {
            ShapeDocument? document = _store.GetEffectiveDocument(node);

            var viewModel = new WorkspaceNodeViewModel(
                node,
                document,
                fallbackParts,
                node.Id == _store.SelectedNode?.Id)
            {
                CodeText = document is null
                    ? ""
                    : string.Join(
                        Environment.NewLine,
                        ShapeTextGlyphs.Lines(
                            document,
                            DisplayLanguageStore.DiagramGlyphs)),
                CodeSummary = document is null
                    ? ""
                    : ShapeText.Summary(document)
            };

            nodeLookup[node.Id] = viewModel;

            Nodes.Add(viewModel);
        }

        foreach (WorkspaceEdge edge in _store.Edges)
        {
            if (!nodeLookup.TryGetValue(edge.FromId, out WorkspaceNodeViewModel? from) ||
                !nodeLookup.TryGetValue(edge.ToId, out WorkspaceNodeViewModel? to))
            {
                continue;
            }

            Edges.Add(new WorkspaceEdgeViewModel(edge, from, to));
        }

        double maxRight = 0;

        double maxBottom = 0;

        foreach (WorkspaceNodeViewModel node in Nodes)
        {
            maxRight = Math.Max(maxRight, node.Left + node.NodeWidth);

            maxBottom = Math.Max(maxBottom, node.Top + node.NodeHeight);
        }

        CanvasWidth = Math.Max(800, Math.Ceiling(maxRight + 80));

        CanvasHeight = Math.Max(500, Math.Ceiling(maxBottom + 80));

        SyncSelectedNode();
    }

    /// <summary>
    /// 刷新会重建节点视图模型，选中项要重新按 Id 对应，
    /// 否则工具条会保留已删除节点的旧引用。
    /// </summary>
    private void SyncSelectedNode()
    {
        WorkspaceNode? selected = _store.SelectedNode;

        _selectedNode = selected is null
            ? null
            : Nodes.FirstOrDefault(node => node.Id == selected.Id);

        OnPropertyChanged(nameof(SelectedNode));
        OnPropertyChanged(nameof(HasSelectedNode));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(AdhesionLegendTitle));
        OnPropertyChanged(nameof(AdhesionLegend));
    }

    private static ImageSource? RenderThumbnail(
        string code,
        ShortCodeFormat format,
        int layers,
        int parts)
    {
        ParseResult result = new ShortCodeParser().Parse(code, layers, parts, format);

        return result.Success && result.Document is not null
            ? new DrawingImage(
                ShapeGridDrawing.Build(
                    result.Document,
                    100,
                    76,
                    language: DisplayLanguageStore.DiagramGlyphs,
                    adhesion: AdhesionStore.Workspace))
            : null;
    }

    #endregion

    #region 节点操作

    private WorkspaceNode? ResolveNode(
        object? parameter)
    {
        if (parameter is WorkspaceNodeViewModel viewModel)
        {
            return _store.FindNode(viewModel.Id);
        }

        if (parameter is WorkspaceNode node)
        {
            return _store.FindNode(node.Id) ?? node;
        }

        return _store.SelectedNode;
    }

    private void SelectNode(
        object? parameter)
    {
        if (parameter is not WorkspaceNodeViewModel node)
        {
            return;
        }

        SelectedNode = node;

        _store.SelectNode(node.Node);
    }

    #region 撤销

    /// <summary>
    /// 操作前先记下已有的节点 Id；操作完成后用差集找出这次新建的节点。
    /// </summary>
    private HashSet<string> CaptureNodeIds()
    {
        return _store.Nodes
            .Select(node => node.Id)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// 把一次「生成节点」记进撤销栈。没有新建节点（例如定位到已有结果）时不记。
    ///
    /// WPF 的 Core WorkspaceStore 没有公开的快照 / Save 接口，
    /// 因此这里按「新增节点 Id」记录，撤销时用 DeleteNode 删除；
    /// 与 Web 的整图快照不同，删除与拖动不在撤销范围内。
    /// </summary>
    private void RecordCreatedNodes(
        string label,
        HashSet<string> before,
        string? selectedBefore)
    {
        string[] created = _store.Nodes
            .Where(node => !before.Contains(node.Id))
            .Select(node => node.Id)
            .ToArray();

        if (created.Length == 0)
        {
            return;
        }

        _undoStack.Push(new WorkspaceUndoEntry(
            label,
            created,
            selectedBefore,
            _store.Active?.Id ?? ""));

        while (_undoStack.Count > MaxUndoCount)
        {
            WorkspaceUndoEntry[] items = _undoStack.ToArray();

            _undoStack.Clear();

            for (int index = items.Length - 2;
                 index >= 0;
                 index--)
            {
                _undoStack.Push(items[index]);
            }
        }

        OnPropertyChanged(nameof(CanUndo));
    }

    /// <summary>
    /// 撤销最近一次生成节点的操作：删掉这次新增的节点（含其下游连线），
    /// 并尽量把选中状态还给操作前的节点。
    /// </summary>
    public void Undo()
    {
        if (_undoStack.Count == 0)
        {
            return;
        }

        WorkspaceUndoEntry entry = _undoStack.Pop();

        OnPropertyChanged(nameof(CanUndo));

        if (entry.ProjectId != (_store.Active?.Id ?? ""))
        {
            // 跨工作区的历史不再适用，直接丢弃
            _undoStack.Clear();

            OnPropertyChanged(nameof(CanUndo));

            HintText = "已切换工作区，撤销历史已清空。数据目录：";

            return;
        }

        for (int index = entry.CreatedNodeIds.Count - 1;
             index >= 0;
             index--)
        {
            _store.DeleteNode(entry.CreatedNodeIds[index]);
        }

        WorkspaceNode? previous = entry.SelectedNodeId is null
            ? null
            : _store.FindNode(entry.SelectedNodeId);

        _store.SelectNode(previous);

        HintText = $"已撤销：{entry.Label}。数据目录：";
    }

    /// <summary>切换工作区后旧撤销记录不再适用。</summary>
    private void ClearUndoHistory()
    {
        if (_undoStack.Count == 0)
        {
            return;
        }

        _undoStack.Clear();

        OnPropertyChanged(nameof(CanUndo));
    }

    #endregion

    /// <summary>
    /// 拖动过程中实时重算与当前节点相连的连线。
    ///
    /// 只替换受影响的 Edge 视图模型（线段和箭头都绑定它），
    /// 不重建节点列表；松手后仍由 SetNodePosition 触发一次完整 Refresh。
    /// </summary>
    public void UpdateEdgesForDrag(
        WorkspaceNodeViewModel movedNode,
        double x,
        double y)
    {
        bool affected = Edges.Any(
            edge => edge.Edge.FromId == movedNode.Id ||
                    edge.Edge.ToId == movedNode.Id);

        if (!affected)
        {
            return;
        }

        var lookup = Nodes.ToDictionary(
            node => node.Id,
            node => node);

        // 临时节点只用于算几何，不建缩略图，也不写回 Store
        WorkspaceNodeViewModel preview = CreatePreviewNode(
            movedNode,
            x,
            y);

        for (int index = 0; index < Edges.Count; index++)
        {
            WorkspaceEdgeViewModel edge = Edges[index];

            if (edge.Edge.FromId != movedNode.Id &&
                edge.Edge.ToId != movedNode.Id)
            {
                continue;
            }

            WorkspaceNodeViewModel? from = edge.Edge.FromId == movedNode.Id
                ? preview
                : lookup.GetValueOrDefault(edge.Edge.FromId);

            WorkspaceNodeViewModel? to = edge.Edge.ToId == movedNode.Id
                ? preview
                : lookup.GetValueOrDefault(edge.Edge.ToId);

            if (from is null || to is null)
            {
                continue;
            }

            Edges[index] = new WorkspaceEdgeViewModel(
                edge.Edge,
                from,
                to);
        }
    }

    /// <summary>
    /// 按拖动中的临时坐标复制一个节点视图模型。
    /// 用 Parts/Layers 直接给出尺寸，Document 传空，避免每次移动都重画缩略图。
    /// </summary>
    private WorkspaceNodeViewModel CreatePreviewNode(
        WorkspaceNodeViewModel source,
        double x,
        double y)
    {
        WorkspaceNode node = source.Node;

        var preview = new WorkspaceNode
        {
            Id = node.Id,
            Kind = node.Kind,
            Code = node.Code,
            Format = node.Format,
            Layers = WorkspaceLayout.ResolveLayerCount(
                node,
                source.Document),
            Parts = WorkspaceLayout.ResolvePartCount(
                node,
                source.Document,
                FallbackParts),
            IsResult = node.IsResult,
            OpKey = node.OpKey,
            TargetId = node.TargetId,
            BaseId = node.BaseId,
            InputAId = node.InputAId,
            InputBId = node.InputBId,
            StackBaseIsTop = node.StackBaseIsTop,
            TopInput = node.TopInput,
            Seq = node.Seq,
            Row = node.Row,
            Col = node.Col,
            X = x,
            Y = y,
            Label = node.Label
        };

        return new WorkspaceNodeViewModel(
            preview,
            document: null,
            FallbackParts,
            source.IsSelected);
    }

    /// <summary>
    /// 拖动结束后写回节点坐标。
    ///
    /// SetNodePosition 负责 10px 吸附、保存并触发 Changed；
    /// 订阅的 Refresh 会重建节点卡片并重算连线，因此这里不需要额外刷新。
    /// </summary>
    public void MoveNodeTo(
        WorkspaceNodeViewModel node,
        double x,
        double y)
    {
        node.Node.X = x;

        node.Node.Y = y;

        _store.SetNodePosition(
            node.Id,
            x,
            y);
    }

    /// <summary>
    /// 处理节点点击：交换/堆叠待选时把该节点作为第二输入，否则只做选中。
    /// </summary>
    public void HandleNodeClick(
        WorkspaceNodeViewModel node)
    {
        if (_exchangeFirstId is not null)
        {
            WorkspaceNode? first = _store.FindNode(_exchangeFirstId);

            if (first is null)
            {
                CancelExchange();
            }
            else if (node.Id == first.Id)
            {
                HintText = "交换：不能用同一个节点作为第二个输入，请选择另一个节点（Esc 取消）。数据目录：";

                return;
            }
            else if (_store.FindNode(node.Id) is WorkspaceNode second)
            {
                CompleteExchange(first, second);

                return;
            }
        }

        if (_stackFirstId is not null)
        {
            WorkspaceNode? first = _store.FindNode(_stackFirstId);

            if (first is null)
            {
                CancelStack();
            }
            else if (node.Id == first.Id)
            {
                HintText = "堆叠：不能用同一个节点作为第二个输入，请选择另一个节点（Esc 取消）。数据目录：";

                return;
            }
            else
            {
                CompleteStack(first, node.Node);

                return;
            }
        }

        SelectNode(node);
    }

    private void ApplyNode(
        object? parameter,
        string operation)
    {
        WorkspaceNode? source = ResolveNode(parameter);

        if (source is null)
        {
            return;
        }

        HashSet<string> before = CaptureNodeIds();

        string? selectedBefore = _store.SelectedNode?.Id;

        NodeActionResult result = operation switch
        {
            "pin" => _store.ApplyPin(source.Id),
            "cut" => _store.ApplyCut(source.Id),
            _ => _store.ApplyCollapse(source.Id)
        };

        if (result.Node is null)
        {
            if (!result.Created)
            {
                MessageBox.Show(
                    result.Message,
                    "提示",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }

            return;
        }

        PositionResult(source, result.Node, operation);

        _store.SelectNode(result.Node);

        RecordCreatedNodes(
            operation switch
            {
                "pin" => "顶针",
                "cut" => "切割",
                _ => "下落"
            },
            before,
            selectedBefore);
    }

    /// <summary>
    /// 旋转：把选中节点的图形顺时针旋转 1 个象限，生成一个新的「旋转」步骤。
    ///
    /// 与 Web 的 ApplyRotate 对齐：结果标题「旋转」、连线标签「旋转」、
    /// 排在源节点正下方；旋转只重排象限，不改变层数与象限数。
    ///
    /// OpKey 写成 rotate:{源节点 Id}：Core 的 WorkspaceStore.RecomputeAll
    /// 已能按旋转规则重算，父节点刷新后旋转结果会跟着刷新；
    /// 幂等判断同时兼容早期没写 OpKey 的旧节点（源节点 + 旋转连线）。
    /// </summary>
    private void ApplyRotate(
        object? parameter)
    {
        WorkspaceNode? source = ResolveNode(parameter);

        if (source is null)
        {
            return;
        }

        WorkspaceNode? existing = FindRotateResult(source);

        if (existing is not null)
        {
            _store.SelectNode(existing);

            HintText = "该节点已经旋转过，已定位到结果。数据目录：";

            return;
        }

        ShapeDocument? document = _store.GetEffectiveDocument(source);

        if (document is null)
        {
            MessageBox.Show(
                "请先选择一个有图形的节点，再点“旋转”。",
                "旋转",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            return;
        }

        ShapeDocument rotated = ShapeOps.Rotate(document, 1);

        Size sourceSize = WorkspaceLayout.SizeFor(
            source,
            document,
            FallbackParts);

        Rect sourceBounds = WorkspaceLayout.BoundsFor(source, sourceSize);

        double x = sourceBounds.Left;

        double y = sourceBounds.Bottom + 56;

        HashSet<string> before = CaptureNodeIds();

        string? selectedBefore = _store.SelectedNode?.Id;

        WorkspaceNode created = _store.CreateNodeAtPoint(x, y);

        created.Code = _exporter.Export(
            rotated,
            omitTopEmptyLayers: true);

        created.Format = ShortCodeFormat.Full;

        created.Layers = rotated.LayerCount;

        created.Parts = rotated.PartCount;

        created.IsResult = true;

        created.Label = "旋转";

        created.OpKey = $"rotate:{source.Id}";

        created.InputAId = source.Id;

        /*
         * 连线直接写进当前工作区的公开集合；
         * 随后的 SetNodePosition 会触发 Store 的 Save + Changed，
         * 把节点字段与这条连线一起落盘。
         */
        _store.Active?.Edges.Add(new WorkspaceEdge
        {
            FromId = source.Id,
            ToId = created.Id,
            Label = "旋转"
        });

        _store.SetNodePosition(created.Id, x, y);

        _store.SelectNode(created);

        RecordCreatedNodes("旋转", before, selectedBefore);

        HintText = "已生成旋转结果。数据目录：";
    }

    /// <summary>
    /// 找出该源节点已经生成过的旋转结果。
    /// 先认新 OpKey（rotate:{源节点 Id}），再兼容早期「源节点 + 旋转连线」的旧节点。
    /// </summary>
    private WorkspaceNode? FindRotateResult(
        WorkspaceNode source)
    {
        string key = $"rotate:{source.Id}";

        return _store.Nodes.FirstOrDefault(node =>
            node.Id != source.Id &&
            (node.OpKey == key ||
             (node.Label == "旋转" &&
              _store.Edges.Any(edge =>
                  edge.FromId == source.Id &&
                  edge.ToId == node.Id &&
                  edge.Label == "旋转"))));
    }

    /// <summary>
    /// 结果节点放在源节点正下方；
    /// 切割生成的两个节点分别放在源节点左下、右下。
    /// </summary>
    private void PositionResult(
        WorkspaceNode source,
        WorkspaceNode result,
        string operation)
    {
        ShapeDocument? sourceDocument = _store.GetEffectiveDocument(source);

        Size sourceSize = WorkspaceLayout.SizeFor(
            source,
            sourceDocument,
            FallbackParts);

        Rect sourceBounds = WorkspaceLayout.BoundsFor(source, sourceSize);

        double below = sourceBounds.Bottom + 56;

        if (operation != "cut")
        {
            _store.SetNodePosition(
                result.Id,
                sourceBounds.Left,
                below);

            return;
        }

        WorkspaceNode? west = _store.Nodes.FirstOrDefault(
            node => node.OpKey == $"cutw:{source.Id}");

        WorkspaceNode? east = _store.Nodes.FirstOrDefault(
            node => node.OpKey == $"cute:{source.Id}");

        if (west is null && east is null)
        {
            _store.SetNodePosition(
                result.Id,
                sourceBounds.Left - 260,
                below);

            return;
        }

        if (west is not null)
        {
            _store.SetNodePosition(
                west.Id,
                Math.Max(WorkspaceLayout.Padding, sourceBounds.Left - 260),
                below);
        }

        if (east is not null)
        {
            _store.SetNodePosition(
                east.Id,
                sourceBounds.Left + 260,
                below);
        }
    }

    private void DeleteNode(
        object? parameter)
    {
        WorkspaceNode? node = ResolveNode(parameter);

        if (node is null)
        {
            return;
        }

        int downstream = _store.Downstream(node.Id).Count;

        if (downstream > 0)
        {
            MessageBoxResult answer = MessageBox.Show(
                $"将删除该节点及其 {downstream} 个下游节点，继续？",
                "删除节点",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);

            if (answer != MessageBoxResult.OK)
            {
                return;
            }
        }

        _store.DeleteNode(node.Id);

        /*
         * 撤销栈只记录「这次新建了哪些节点」，无法还原被删除的节点；
         * 删除后旧记录可能指向不存在的节点，直接清空避免误撤销。
         */
        ClearUndoHistory();
    }

    /// <summary>
    /// 按依赖关系重新排列所有节点；坐标由 Store 落盘，Changed 会触发重绘。
    /// </summary>
    private void AutoLayout()
    {
        int moved = _store.AutoLayout();

        HintText = moved > 0
            ? $"已自动布局，移动 {moved} 个节点。数据目录："
            : "已自动布局，节点位置没有变化。数据目录：";
    }

    #endregion

    #region 素材加入画布

    /// <summary>
    /// 双击素材：在 (80, 80) 新建节点并写入图形。
    /// </summary>
    public void AddMaterialAtDefaultPoint(
        MaterialViewModel material)
    {
        AddMaterialToCanvas(
            material,
            80,
            80);
    }

    /// <summary>
    /// 把素材放到画布坐标 (x, y)；
    /// 失败时弹出提示，适合双击/拖放这类直接操作。
    /// </summary>
    public void AddMaterialToCanvas(
        MaterialViewModel material,
        double x,
        double y)
    {
        if (!TryAddMaterialToCanvas(
                material,
                x,
                y,
                out string? error))
        {
            ShowMessage(
                error ?? "素材写入失败。",
                "加入素材");
        }
    }

    /// <summary>
    /// 尝试把素材放到画布坐标 (x, y)。
    /// 象限数不符、数据无效或写入失败时返回 false，不弹窗，便于自检。
    /// </summary>
    public bool TryAddMaterialToCanvas(
        MaterialViewModel material,
        double x,
        double y,
        out string? error)
    {
        error = null;

        if (material.Layers <= 0 ||
            material.Parts <= 0 ||
            string.IsNullOrWhiteSpace(material.Code))
        {
            error = "该素材缺少可用的图形数据。";

            return false;
        }

        if (!_store.PartsAllowed(material.Parts))
        {
            error = $"该工作区的象限数已固定为 {_store.WorkspaceParts}";

            return false;
        }

        HashSet<string> before = CaptureNodeIds();

        string? selectedBefore = _store.SelectedNode?.Id;

        WorkspaceNode node = _store.CreateNodeAtPoint(
            x,
            y);

        _store.ReplaceNodeShape(
            node.Id,
            material.Code,
            material.Format,
            material.Layers,
            material.Parts);

        if (!node.HasShape)
        {
            // 写入失败（例如象限数在两次检查之间被锁定）时撤掉空节点
            error = _store.LastError ?? "素材写入失败。";

            _store.DeleteNode(node.Id);

            return false;
        }

        _store.SelectNode(node);

        RecordCreatedNodes("加入素材", before, selectedBefore);

        HintText = $"已把素材 #{node.Seq} 加入画布。数据目录：";

        return true;
    }

    /// <summary>拖放结束时按素材 Id 查找素材并放入画布。</summary>
    public void DropMaterial(
        string materialId,
        double x,
        double y)
    {
        MaterialViewModel? material = Materials.FirstOrDefault(
            item => item.Id == materialId);

        if (material is null)
        {
            return;
        }

        AddMaterialToCanvas(
            material,
            x,
            y);
    }

    /// <summary>
    /// 删除素材库中的一条素材；删除前用 MessageBox 二次确认。
    /// 如果被删的正好是当前选中的素材，删除后清空选中。
    /// </summary>
    private void RemoveMaterial(
        object? parameter)
    {
        MaterialViewModel? material = parameter as MaterialViewModel
            ?? _selectedMaterial;

        if (material is null)
        {
            return;
        }

        MessageBoxResult answer = MessageBox.Show(
            $"将从素材库删除「{material.Name}」。\n\n此操作不可撤销，继续？",
            "删除素材",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning);

        if (answer != MessageBoxResult.OK)
        {
            return;
        }

        bool wasSelected = _selectedMaterial?.Id == material.Id;

        _store.RemoveMaterial(material.Id);

        if (wasSelected)
        {
            SelectedMaterial = null;
        }
    }

    /// <summary>
    /// 取当前选中节点或选中素材的短代码，供分析窗口使用。
    /// 节点优先；节点没有图形时退回当前选中的素材。
    /// </summary>
    public bool TryGetAnalysisTarget(
        out AnalysisTarget target)
    {
        target = default!;

        WorkspaceNode? node = _store.SelectedNode;

        if (node is not null)
        {
            ShapeDocument? document = _store.GetEffectiveDocument(node);

            if (document is not null)
            {
                target = new AnalysisTarget(
                    _exporter.Export(document, omitTopEmptyLayers: false),
                    document.LayerCount,
                    document.PartCount,
                    ShortCodeFormat.Full);

                return true;
            }

            if (!string.IsNullOrWhiteSpace(node.Code) &&
                node.Layers > 0 &&
                node.Parts > 0)
            {
                target = new AnalysisTarget(
                    node.Code,
                    node.Layers,
                    node.Parts,
                    node.Format);

                return true;
            }
        }

        MaterialViewModel? material = _selectedMaterial;

        if (material is not null &&
            !string.IsNullOrWhiteSpace(material.Code) &&
            material.Layers > 0 &&
            material.Parts > 0)
        {
            target = new AnalysisTarget(
                material.Code,
                material.Layers,
                material.Parts,
                material.Format);

            return true;
        }

        return false;
    }

    private static void ShowMessage(
        string message,
        string title)
    {
        MessageBox.Show(
            message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    #endregion

    #region 工具条操作

    /// <summary>
    /// 工具条「加到编辑区」：复用分析入口的取图逻辑，
    /// 取选中节点（优先）或选中素材的短代码与原始尺寸，交给主窗口载入编辑器。
    /// 载入成功后的切页由主窗口负责，这里不直接操作界面。
    /// </summary>
    private void AddSelectedToEditor()
    {
        if (!TryGetAnalysisTarget(out AnalysisTarget target))
        {
            MessageBox.Show(
                "请先选中一个有图形的节点，或选中一条素材。",
                "加到编辑区",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            return;
        }

        if (AddToEditorHandler is null ||
            !AddToEditorHandler(target))
        {
            MessageBox.Show(
                "载入编辑器失败，请检查该图形的短代码。",
                "加到编辑区",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void BeginStackFromToolbar()
    {
        if (_stackFirstId is not null)
        {
            CancelStack();

            return;
        }

        WorkspaceNode? source = _store.SelectedNode;

        if (source is null)
        {
            return;
        }

        // 同一时间只保留一个待选流程；点“堆叠”会取消进行中的交换
        CancelExchange();

        if (_store.GetEffectiveDocument(source) is null)
        {
            MessageBox.Show(
                "请先选择一个有图形的节点，再点“堆叠”。",
                "堆叠",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            return;
        }

        _stackFirstId = source.Id;

        HintText = StackHint;
    }

    /// <summary>
    /// 第二个输入就绪：直接调用 ComputeStackOf，
    /// 结果节点放在第二个输入右侧 80px 并选中。
    /// </summary>
    private void CompleteStack(
        WorkspaceNode first,
        WorkspaceNode second)
    {
        HashSet<string> before = CaptureNodeIds();

        string? selectedBefore = _store.SelectedNode?.Id;

        NodeActionResult result = _store.ComputeStackOf(
            first.Id,
            second.Id,
            baseIsTop: true);

        if (result.Node is null)
        {
            MessageBox.Show(
                result.Message,
                "堆叠",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            // 输入仍不完整时留在待选状态，方便换一个节点重试
            return;
        }

        ShapeDocument? secondDocument = _store.GetEffectiveDocument(second);

        Rect secondBounds = WorkspaceLayout.BoundsFor(
            second,
            WorkspaceLayout.SizeFor(second, secondDocument, FallbackParts));

        _store.SetNodePosition(
            result.Node.Id,
            secondBounds.Right + 80,
            secondBounds.Top);

        _stackFirstId = null;

        HintText = result.Created
            ? "已生成堆叠结果。数据目录："
            : $"{result.Message}数据目录：";

        _store.SelectNode(result.Node);

        RecordCreatedNodes("堆叠", before, selectedBefore);
    }

    /// <summary>
    /// 取消进行中的堆叠（Esc、再点“堆叠”或点画布空白处）。
    /// 新流程不再创建 ref 槽位，因此这里只清状态。
    /// </summary>
    public void CancelStack()
    {
        if (_stackFirstId is null)
        {
            return;
        }

        _stackFirstId = null;

        HintText = DefaultHint;
    }

    /// <summary>
    /// 交换第一击：记住当前选中节点，提示再点第二个输入。
    /// 已经在等待第二输入时，再点按钮等于取消。
    /// </summary>
    private void BeginExchangeFromToolbar()
    {
        if (_exchangeFirstId is not null)
        {
            CancelExchange();

            return;
        }

        WorkspaceNode? source = _store.SelectedNode;

        if (source is null)
        {
            return;
        }

        // 同一时间只保留一个待选流程；点“交换”会取消进行中的堆叠
        CancelStack();

        _exchangeFirstId = source.Id;

        HintText = ExchangeHint;
    }

    /// <summary>
    /// 交换第二击：生成（或定位）两个交换结果节点，并按第二个输入摆放在下方左右。
    /// 左结果对应 exchange1（First），右结果对应 exchange2（Second）。
    /// </summary>
    private void CompleteExchange(
        WorkspaceNode first,
        WorkspaceNode second)
    {
        HashSet<string> before = CaptureNodeIds();

        string? selectedBefore = _store.SelectedNode?.Id;

        (NodeActionResult firstResult, NodeActionResult secondResult) =
            _store.ComputeExchange(
                first.Id,
                second.Id,
                _store.Mode);

        if (firstResult.Node is null || secondResult.Node is null)
        {
            MessageBox.Show(
                firstResult.Message,
                "交换",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            // 输入仍不完整时留在待选状态，方便换一个第二输入重试
            return;
        }

        _exchangeFirstId = null;

        ShapeDocument? secondDocument = _store.GetEffectiveDocument(second);

        Rect secondBounds = WorkspaceLayout.BoundsFor(
            second,
            WorkspaceLayout.SizeFor(second, secondDocument, FallbackParts));

        double resultY = secondBounds.Top + 420;

        // 左结果放在第二个输入下方左侧，最左不小于画布留白
        _store.SetNodePosition(
            firstResult.Node.Id,
            Math.Max(WorkspaceLayout.Padding, secondBounds.Left - 260),
            resultY);

        // 右结果放在第二个输入下方右侧
        _store.SetNodePosition(
            secondResult.Node.Id,
            secondBounds.Left + 260,
            resultY);

        HintText = firstResult.Created || secondResult.Created
            ? "已生成交换结果。数据目录："
            : $"{firstResult.Message}数据目录：";

        _store.SelectNode(firstResult.Node);

        RecordCreatedNodes("交换", before, selectedBefore);
    }

    /// <summary>
    /// 取消进行中的交换（Esc、再点“交换”或点画布空白处）。
    /// </summary>
    public void CancelExchange()
    {
        if (_exchangeFirstId is null)
        {
            return;
        }

        _exchangeFirstId = null;

        HintText = DefaultHint;
    }

    private void CopySelected()
    {
        WorkspaceNode? node = _store.SelectedNode;

        if (node is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(node.Code))
        {
            _clipCode = node.Code;

            _clipFormat = node.Format;

            _clipLayers = node.Layers;

            _clipParts = node.Parts;
        }
        else
        {
            ShapeDocument? document = _store.GetEffectiveDocument(node);

            if (document is null)
            {
                MessageBox.Show(
                    "该节点还没有图形，无法复制。",
                    "复制",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                return;
            }

            _clipCode = _exporter.Export(document, omitTopEmptyLayers: false);

            _clipFormat = ShortCodeFormat.Full;

            _clipLayers = document.LayerCount;

            _clipParts = document.PartCount;
        }

        if (_clipLayers <= 0 ||
            _clipParts <= 0 ||
            string.IsNullOrWhiteSpace(_clipCode))
        {
            return;
        }

        HintText = $"已复制 #{node.Seq} 的短代码。数据目录：";
    }

    private void PasteClipboard()
    {
        if (_clipCode is null ||
            _clipLayers <= 0 ||
            _clipParts <= 0)
        {
            MessageBox.Show(
                "剪贴板里还没有复制过的图形。",
                "粘贴",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            return;
        }

        HashSet<string> before = CaptureNodeIds();

        string? selectedBefore = _store.SelectedNode?.Id;

        WorkspaceNode node = _store.CreateNodeAtPoint(
            80,
            80);

        node.Label = "素材节点";

        _store.ReplaceNodeShape(
            node.Id,
            _clipCode,
            _clipFormat,
            _clipLayers,
            _clipParts);

        _store.SelectNode(node);

        RecordCreatedNodes("粘贴", before, selectedBefore);

        HintText = "已粘贴到 (80, 80)。数据目录：";
    }

    #endregion

    #region 工作区操作

    private void NewProject()
    {
        _store.CreateProject();
    }

    public void RenameProject(
        WorkspaceTabViewModel tab,
        string? name)
    {
        _store.RenameProject(tab.Id, name);
    }

    /// <summary>
    /// 删除工作区：先二次确认，再由 Store 删掉该项目及其中节点。
    /// 删除当前工作区后会自动切到剩下的第一个；删光时 Store 会补一个空工作区。
    /// 素材库是全局共享的，不随工作区删除。
    /// </summary>
    public void DeleteProject(
        WorkspaceTabViewModel tab)
    {
        bool confirmed = ConfirmDeleteProject is not null
            ? ConfirmDeleteProject(tab)
            : MessageBox.Show(
                  $"将删除工作区「{tab.Name}」及其中的全部节点，素材列表不受影响。",
                  "删除工作区",
                  MessageBoxButton.OKCancel,
                  MessageBoxImage.Warning) == MessageBoxResult.OK;

        if (!confirmed)
        {
            return;
        }

        _store.DeleteProject(tab.Id);
    }

    private void ExportImage()
    {
        if (_store.Nodes.Count == 0)
        {
            MessageBox.Show("画布是空的。", "导出图片", MessageBoxButton.OK, MessageBoxImage.Information);

            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "导出路径图",
            Filter = "PNG 图片 (*.png)|*.png",
            InitialDirectory = StoragePaths.Root,
            FileName = $"shape-path-{DateTime.Now:yyyyMMdd-HHmmss}.png"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            WorkspaceImageExporter.Export(
                dialog.FileName,
                _store.Nodes,
                _store.Edges,
                _store.GetEffectiveDocument,
                FallbackParts,
                DisplayLanguageStore.ExportGlyphs);

            MessageBox.Show($"已导出：{dialog.FileName}", "导出图片", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (UnauthorizedAccessException)
        {
            string fallback = Path.Combine(
                StoragePaths.Root,
                Path.GetFileName(dialog.FileName));

            MessageBoxResult answer = MessageBox.Show(
                $"当前运行环境没有写入该目录的权限。\n\n是否改存到数据目录？\n{fallback}",
                "导出图片",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (answer != MessageBoxResult.Yes)
            {
                return;
            }

            try
            {
                WorkspaceImageExporter.Export(
                    fallback,
                    _store.Nodes,
                    _store.Edges,
                    _store.GetEffectiveDocument,
                    FallbackParts,
                    DisplayLanguageStore.ExportGlyphs);

                MessageBox.Show($"已导出：{fallback}", "导出图片", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ExportProject()
    {
        string json = _store.ExportProject();

        var dialog = new SaveFileDialog
        {
            Title = "导出工作区",
            Filter = "工作区 JSON (*.json)|*.json",
            InitialDirectory = StoragePaths.Root,
            FileName = $"workspace-{DateTime.Now:yyyyMMdd-HHmmss}.json"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dialog.FileName, json);
        }
        catch (UnauthorizedAccessException)
        {
            string fallback = Path.Combine(
                StoragePaths.Root,
                Path.GetFileName(dialog.FileName));

            MessageBoxResult answer = MessageBox.Show(
                $"当前运行环境没有写入该目录的权限。\n\n是否改存到数据目录？\n{fallback}",
                "导出工作区",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (answer == MessageBoxResult.Yes)
            {
                File.WriteAllText(fallback, json);

                MessageBox.Show($"已导出：{fallback}", "导出工作区", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
    }

    private void ImportProject()
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入工作区",
            Filter = "工作区 JSON (*.json)|*.json|所有文件 (*.*)|*.*"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        if (!_store.ImportProject(File.ReadAllText(dialog.FileName), out string? error))
        {
            MessageBox.Show(error ?? "导入失败。", "导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ClearNodes()
    {
        if (_store.Nodes.Count == 0)
        {
            return;
        }

        MessageBoxResult answer = MessageBox.Show(
            "将删除画布上的所有节点，素材列表不受影响。",
            "清空画布",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning);

        if (answer == MessageBoxResult.OK)
        {
            _store.ClearNodes();

            ClearUndoHistory();
        }
    }

    /// <summary>
    /// 从编辑器把当前图形加入素材库。
    /// </summary>
    public void AddMaterial(
        ShapeDocument document,
        string source = "editor")
    {
        string code = _exporter.Export(document, omitTopEmptyLayers: true);

        WorkspaceAddResult result = _store.AddMaterial(
            code,
            ShortCodeFormat.Full,
            document.LayerCount,
            document.PartCount,
            source);

        MessageBox.Show(
            result switch
            {
                WorkspaceAddResult.Added => "已加入工作区素材库。",
                WorkspaceAddResult.Duplicate => "素材库里已经有相同的图形。",
                WorkspaceAddResult.Full => "素材库已满 200 条。",
                _ => "当前图形无法加入素材库。"
            },
            "加入工作区",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    #endregion
}

/// <summary>
/// 工作区撤销栈的一条记录：这次操作新建了哪些节点，
/// 以及操作前选中的节点（撤销后尽量还原选中）。
/// </summary>
internal sealed record WorkspaceUndoEntry(
    string Label,
    IReadOnlyList<string> CreatedNodeIds,
    string? SelectedNodeId,
    string ProjectId);

/// <summary>
/// 标签页。
/// </summary>
public sealed class WorkspaceTabViewModel
{
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public bool IsActive { get; init; }
}

/// <summary>
/// 素材条目。
/// </summary>
public sealed class MaterialViewModel
{
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public string DimensionText { get; init; } = "";

    public string Code { get; init; } = "";

    public ShortCodeFormat Format { get; init; }

    public int Layers { get; init; }

    public int Parts { get; init; }

    public ImageSource? Thumbnail { get; init; }
}
