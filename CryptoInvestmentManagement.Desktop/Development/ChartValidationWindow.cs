#if DEBUG
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using CryptoInvestmentManagement.Desktop.Localization;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.WPF;
using SkiaSharp;

namespace CryptoInvestmentManagement.Desktop.Development;

public sealed class ChartValidationWindow : Window
{
    private static readonly DependencyProperty PrimaryPaintProperty = PaletteProperty("PrimaryPaint");
    private static readonly DependencyProperty PositivePaintProperty = PaletteProperty("PositivePaint");
    private static readonly DependencyProperty WarningPaintProperty = PaletteProperty("WarningPaint");
    private static readonly DependencyProperty LabelPaintProperty = PaletteProperty("LabelPaint");
    private static readonly DependencyProperty SeparatorPaintProperty = PaletteProperty("SeparatorPaint");
    private static readonly int[] Allocation = [52, 31, 17];
    private static readonly double[] Trend = [42, 58, 53, 77];

    private readonly LocalizationSource _localization;
    private readonly TextBlock _heading = CreateText(28, FontWeights.SemiBold, "PrimaryTextBrush");
    private readonly TextBlock _description = CreateText(14, FontWeights.Normal, "SecondaryTextBrush");
    private readonly TextBlock _allocationHeading = CreateText(17, FontWeights.SemiBold, "PrimaryTextBrush");
    private readonly TextBlock _trendHeading = CreateText(17, FontWeights.SemiBold, "PrimaryTextBrush");
    private readonly WrapPanel _allocationLegend = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly WrapPanel _trendLegend = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly UniformGrid _cards = new() { Columns = 2, Margin = new Thickness(-6, 0, -6, 0) };
    private readonly PieChart _allocation = new()
    {
        Height = 226,
        Margin = new Thickness(0, 4, 0, 8),
        LegendPosition = LegendPosition.Hidden,
        TooltipPosition = TooltipPosition.Hidden,
        AnimationsSpeed = TimeSpan.Zero
    };
    private readonly CartesianChart _trend = new()
    {
        Height = 226,
        Margin = new Thickness(0, 4, 0, 8),
        LegendPosition = LegendPosition.Hidden,
        TooltipPosition = TooltipPosition.Hidden,
        AnimationsSpeed = TimeSpan.Zero
    };
    private bool _refreshQueued;

    public ChartValidationWindow(LocalizationSource localization)
    {
        _localization = localization;
        Width = 1050;
        Height = 555;
        MinWidth = 490;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");
        SetResourceReference(ForegroundProperty, "PrimaryTextBrush");
        SetResourceReference(FontFamilyProperty, "ApplicationFontFamily");
        SetResourceReference(PrimaryPaintProperty, "PrimaryBrush");
        SetResourceReference(PositivePaintProperty, "PositiveBrush");
        SetResourceReference(WarningPaintProperty, "WarningBrush");
        SetResourceReference(LabelPaintProperty, "SecondaryTextBrush");
        SetResourceReference(SeparatorPaintProperty, "BorderBrush");
        _allocation.SetResourceReference(Control.BackgroundProperty, "SurfaceBrush");
        _trend.SetResourceReference(Control.BackgroundProperty, "SurfaceBrush");

        var content = new StackPanel { Margin = new Thickness(28, 22, 28, 24) };
        content.Children.Add(_heading);
        _description.Margin = new Thickness(0, 5, 0, 22);
        content.Children.Add(_description);
        _cards.Children.Add(CreateCard(_allocationHeading, _allocation, _allocationLegend));
        _cards.Children.Add(CreateCard(_trendHeading, _trend, _trendLegend));
        content.Children.Add(_cards);
        Content = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        SizeChanged += (_, _) => _cards.Columns = ActualWidth < 750 ? 1 : 2;

        _localization.PropertyChanged += OnLanguageChanged;
        Loaded += (_, _) => RefreshPresentation();
        Closed += (_, _) => _localization.PropertyChanged -= OnLanguageChanged;
    }

    private static DependencyProperty PaletteProperty(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(ChartValidationWindow), new PropertyMetadata(null, OnPaletteChanged));

    private static void OnPaletteChanged(DependencyObject target, DependencyPropertyChangedEventArgs args) =>
        ((ChartValidationWindow)target).QueueRefresh();

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs args) => QueueRefresh();

    private void QueueRefresh()
    {
        if (!IsLoaded || _refreshQueued)
            return;

        _refreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.DataBind, (Action)(() =>
        {
            _refreshQueued = false;
            if (IsLoaded)
                RefreshPresentation();
        }));
    }

    private void RefreshPresentation()
    {
        Title = _heading.Text = _localization["ChartValidationTitle"];
        _description.Text = _localization["ChartValidationDescription"];
        _allocationHeading.Text = _localization["ChartDonutTitle"];
        _trendHeading.Text = _localization["ChartLineTitle"];
        AutomationProperties.SetName(_allocation, _allocationHeading.Text);
        AutomationProperties.SetName(_trend, _trendHeading.Text);

        var accent = ReadColor(PrimaryPaintProperty);
        SKColor[] colors = [accent, ReadColor(PositivePaintProperty), ReadColor(WarningPaintProperty)];
        string[] names = [_localization["ChartSeriesA"], _localization["ChartSeriesB"], _localization["ChartSeriesC"]];
        _allocation.Series = Allocation.Select((value, index) => new PieSeries<int>
        {
            Name = names[index],
            Values = [value],
            InnerRadius = 54,
            Fill = new SolidColorPaint(colors[index]),
            Stroke = null,
            HoverPushout = 0,
            IsHoverable = false
        }).ToArray();

        var trendName = _localization["ChartTrend"];
        _trend.Series =
        [
            new LineSeries<double>
            {
                Name = trendName,
                Values = Trend,
                Stroke = new SolidColorPaint(accent, 3),
                Fill = null,
                GeometryFill = new SolidColorPaint(accent),
                GeometryStroke = null,
                GeometrySize = 8,
                LineSmoothness = 0.2,
                IsHoverable = false
            }
        ];
        var label = ReadColor(LabelPaintProperty);
        var separator = ReadColor(SeparatorPaintProperty);
        var culture = _localization.Culture;
        _trend.XAxes =
        [
            new Axis
            {
                Labels = Enumerable.Range(1, 4).Select(index => _localization["ChartWeek" + index]).ToArray(),
                LabelsPaint = new SolidColorPaint(label),
                TextSize = 12
            }
        ];
        _trend.YAxes =
        [
            new Axis
            {
                MinLimit = 0,
                LabelsPaint = new SolidColorPaint(label),
                SeparatorsPaint = new SolidColorPaint(separator),
                Labeler = value => value.ToString("0", culture),
                TextSize = 12
            }
        ];

        _allocationLegend.Children.Clear();
        for (var index = 0; index < names.Length; index++)
        {
            var percent = (Allocation[index] / 100m).ToString("P0", culture);
            AddLegend(_allocationLegend, colors[index], $"{names[index]} · {percent}");
        }
        _trendLegend.Children.Clear();
        AddLegend(_trendLegend, accent, trendName);
    }

    private SKColor ReadColor(DependencyProperty property) =>
        GetValue(property) is SolidColorBrush brush
            ? new SKColor(brush.Color.R, brush.Color.G, brush.Color.B, brush.Color.A)
            : SKColors.Transparent;

    private static Border CreateCard(TextBlock title, FrameworkElement chart, WrapPanel legend)
    {
        var group = new StackPanel();
        group.Children.Add(title);
        group.Children.Add(chart);
        group.Children.Add(legend);
        var card = new Border
        {
            Child = group,
            Margin = new Thickness(6),
            Padding = new Thickness(16, 14, 16, 16),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1)
        };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return card;
    }

    private static void AddLegend(WrapPanel legend, SKColor color, string label)
    {
        var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(7, 3, 7, 3) };
        item.Children.Add(new Border
        {
            Height = 9,
            Width = 9,
            CornerRadius = new CornerRadius(4.5),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 5, 0),
            Background = new SolidColorBrush(Color.FromArgb(color.Alpha, color.Red, color.Green, color.Blue))
        });
        var caption = CreateText(12, FontWeights.SemiBold, "SecondaryTextBrush");
        caption.Text = label;
        item.Children.Add(caption);
        legend.Children.Add(item);
    }

    private static TextBlock CreateText(double size, FontWeight weight, string resource)
    {
        var text = new TextBlock { FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, resource);
        return text;
    }
}
#endif
