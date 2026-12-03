using System.Collections;
using System.Windows;
using System.Windows.Controls;

namespace ShapeEditor.Wpf.Controls;

/// <summary>
/// 粘连组图例：标题（「粘连组：N」）+ 颜色小方块列表。
/// 三个页面共用同一份控件，避免各写一套颜色 / 间距。
/// </summary>
public partial class AdhesionLegend : UserControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(
            nameof(Title),
            typeof(string),
            typeof(AdhesionLegend),
            new PropertyMetadata(""));

    public static readonly DependencyProperty ItemsProperty =
        DependencyProperty.Register(
            nameof(Items),
            typeof(IEnumerable),
            typeof(AdhesionLegend),
            new PropertyMetadata(null));

    public AdhesionLegend()
    {
        InitializeComponent();
    }

    /// <summary>图例标题，例如「粘连组：3」。</summary>
    public string Title
    {
        get => (string)GetValue(TitleProperty);

        set => SetValue(TitleProperty, value);
    }

    /// <summary>图例行（<c>AdhesionLegendRow</c>：颜色 + 组号）。</summary>
    public IEnumerable? Items
    {
        get => (IEnumerable?)GetValue(ItemsProperty);

        set => SetValue(ItemsProperty, value);
    }
}
