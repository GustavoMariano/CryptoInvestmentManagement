using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CryptoInvestmentManagement.Desktop.Converters;
using CryptoInvestmentManagement.Desktop.ViewModels;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace CryptoInvestmentManagement.Desktop.Views;

public partial class HistoryView : UserControl
{
    private static readonly DependencyProperty InkProperty = Palette("HistoryInk");
    private static readonly DependencyProperty AccentProperty = Palette("HistoryAccent");
    private static readonly DependencyProperty GridInkProperty = Palette("HistoryGridInk");
    private static readonly DependencyProperty SurfaceProperty = Palette("HistorySurface");
    private HistoryViewModel? _model;
    private Window? _host;

    public HistoryView()
    {
        InitializeComponent();
        SetResourceReference(InkProperty, "SecondaryTextBrush");
        SetResourceReference(AccentProperty, "PrimaryBrush");
        SetResourceReference(GridInkProperty, "BorderBrush");
        SetResourceReference(SurfaceProperty, "SurfaceInsetBrush");
        Loaded += (_, _) =>
        {
            _host = Window.GetWindow(this);
            if (_host is not null)
                _host.SizeChanged += OnHostResized;
            Observe(DataContext as HistoryViewModel);
        };
        Unloaded += (_, _) =>
        {
            if (_host is not null)
                _host.SizeChanged -= OnHostResized;
            _host = null;
            Observe(null);
        };
        SizeChanged += (_, change) =>
        {
            if (change.WidthChanged)
                ArrangePanels();
        };
        DataContextChanged += (_, _) => { if (IsLoaded) Observe(DataContext as HistoryViewModel); };
    }

    private static DependencyProperty Palette(string name) => DependencyProperty.Register(name,
        typeof(Brush), typeof(HistoryView), new PropertyMetadata(null, (sender, _) => ((HistoryView)sender).Draw()));

    private void Observe(HistoryViewModel? model)
    {
        if (_model is not null)
            _model.PropertyChanged -= OnChanged;
        _model = model;
        if (_model is not null)
            _model.PropertyChanged += OnChanged;
        Draw();
        ArrangePanels();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(HistoryViewModel.Points) or nameof(HistoryViewModel.Metric) or nameof(HistoryViewModel.MetricLabel))
            Draw();
        if (e.PropertyName == nameof(HistoryViewModel.HasDetails))
            ArrangePanels();
    }

    private void OnHostResized(object sender, SizeChangedEventArgs args)
    {
        if (args.HeightChanged)
            ArrangePanels();
    }

    private void ArrangePanels()
    {
        var height = _host?.ActualHeight ?? 760;
        HistoryChart.Height = Math.Clamp((height - 140) * 0.36, 190, 430);
        HistoryRows.Height = HistoryDetailsTable.Height = Math.Clamp((height - 200) * 0.32, 148, 320);
        var sideBySide = ActualWidth >= 1240 && _model?.HasDetails == true;
        DetailsColumn.Width = sideBySide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(DetailsPane, sideBySide ? 1 : 0);
        Grid.SetRow(DetailsPane, sideBySide ? 0 : 1);
        DetailsPane.Margin = sideBySide ? new Thickness(12, 0, 0, 0) : new Thickness(0, 12, 0, 0);
    }

    private void Draw()
    {
        if (HistoryChart is null || _model is not { } model)
            return;
        var points = model.Points.OrderBy(point => point.Date).ToArray();
        var culture = model.Texts.Culture;
        var kind = model.Metric == HistoryMetric.Return ? PortfolioNumberKind.Percent : PortfolioNumberKind.Usd;
        var plotted = new List<ObservablePoint?>();
        var source = new Dictionary<int, HistoryPoint>();
        int? previousDay = null;
        foreach (var point in points)
        {
            var day = point.Date.DayNumber;
            if (previousDay is int previous && day > previous + 1)
                plotted.Add(null);
            source[day] = point;
            plotted.Add(point.For(model.Metric) is decimal value ? new ObservablePoint(day, (double)value) : null);
            previousDay = day;
        }

        var ink = ColorAt(InkProperty, SKColors.Gray);
        var accent = ColorAt(AccentProperty, SKColors.DodgerBlue);
        HistoryChart.AnimationsSpeed = TimeSpan.Zero;
        HistoryChart.TooltipTextPaint = new SolidColorPaint(ink);
        HistoryChart.TooltipBackgroundPaint = new SolidColorPaint(ColorAt(SurfaceProperty, SKColors.White));
        HistoryChart.Series =
        [
            new LineSeries<ObservablePoint?>
            {
                Name = model.MetricLabel, Values = plotted, EnableNullSplitting = true, LineSmoothness = 0,
                Stroke = new SolidColorPaint(accent, 2), Fill = null, GeometryFill = new SolidColorPaint(accent),
                GeometryStroke = null, GeometrySize = points.Length > 100 ? 0 : 6,
                YToolTipLabelFormatter = chartPoint =>
                {
                    var day = (int)chartPoint.Coordinate.SecondaryValue;
                    if (!source.TryGetValue(day, out var item))
                        return "";
                    var value = PortfolioNumberConverter.Format(item.For(model.Metric), kind, culture, fullPrecision: true);
                    return $"{item.Date.ToString("d", culture)} · {value} · {new HistoryRow(item, model.Texts).State}";
                }
            }
        ];
        HistoryChart.XAxes =
        [
            new Axis
            {
                MinStep = 1, LabelsPaint = new SolidColorPaint(ink), TextSize = 12,
                Labeler = number => number >= 0 && number <= DateOnly.MaxValue.DayNumber
                    ? DateOnly.FromDayNumber((int)Math.Round(number)).ToString("d", culture) : ""
            }
        ];
        HistoryChart.YAxes =
        [
            new Axis
            {
                LabelsPaint = new SolidColorPaint(ink), TextSize = 12,
                SeparatorsPaint = new SolidColorPaint(ColorAt(GridInkProperty, SKColors.LightGray)),
                Labeler = number => number > (double)decimal.MinValue && number < (double)decimal.MaxValue
                    ? PortfolioNumberConverter.Format((decimal)number, kind, culture)
                    : number.ToString("G4", culture)
            }
        ];
    }

    private SKColor ColorAt(DependencyProperty property, SKColor fallback) =>
        GetValue(property) is SolidColorBrush brush ? new SKColor(brush.Color.R, brush.Color.G, brush.Color.B, brush.Color.A) : fallback;
}
