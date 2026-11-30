using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CryptoInvestmentManagement.Desktop.Converters;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.ViewModels;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace CryptoInvestmentManagement.Desktop.Views;

public partial class PortfolioView : UserControl
{
    private static readonly DependencyProperty TooltipTextResourceProperty = PaletteProperty("TooltipTextResource");
    private static readonly DependencyProperty TooltipBackgroundResourceProperty = PaletteProperty("TooltipBackgroundResource");
    private readonly Dictionary<string, AllocationItem> _series = new(StringComparer.Ordinal);
    private PieSeries<ObservableValue>[] _order = [];
    private PortfolioViewModel? _viewModel;
    private bool? _compactHeight;
    private bool _adjustingDistribution;
    private readonly Dictionary<DataGridColumn, double> _columnWidths = new();
    private readonly Dictionary<DataGridColumn, double> _appliedWidths = new();

    public PortfolioView()
    {
        InitializeComponent();
        foreach (var column in PositionsTable.Columns)
            _columnWidths[column] = _appliedWidths[column] = column.Width.Value;
        SetResourceReference(TooltipTextResourceProperty, "PrimaryTextBrush");
        SetResourceReference(TooltipBackgroundResourceProperty, "SurfaceInsetBrush");
        AllocationPie.AnimationsSpeed = TimeSpan.Zero;
        SizeChanged += (_, _) => AdjustLayout();
        PositionsTable.SizeChanged += (_, _) => FitColumns();
        DistributionExpander.Expanded += (_, _) => RememberDistribution();
        DistributionExpander.Collapsed += (_, _) => RememberDistribution();
        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) =>
        {
            Attach();
            AdjustLayout();
            RefreshTooltipPaints();
        };
        Unloaded += (_, _) => Detach();
    }

    private void AdjustLayout()
    {
        var columns = ActualWidth >= 770 ? 4 : 2;
        if (FinancialCards.Columns != columns)
            FinancialCards.Columns = columns;

        var compactHeight = ActualHeight < 500;
        SummaryViewport.MaxHeight = compactHeight ? Math.Max(0, ActualHeight - 195) : double.PositiveInfinity;
        if (_compactHeight != compactHeight)
        {
            _compactHeight = compactHeight;
            _adjustingDistribution = true;
            try { DistributionExpander.IsExpanded = !compactHeight && (_viewModel?.UserExpandedDistribution ?? true); }
            finally { _adjustingDistribution = false; }
        }
    }

    private void RememberDistribution()
    {
        if (!_adjustingDistribution && _compactHeight == false && _viewModel is not null)
            _viewModel.UserExpandedDistribution = DistributionExpander.IsExpanded;
    }

    private void FitColumns()
    {
        foreach (var column in _columnWidths.Keys.ToArray())
            if (Math.Abs(column.Width.Value - _appliedWidths[column]) > 1d)
                _columnWidths.Remove(column);
        if (_columnWidths.Count == 0)
            return;

        var adjustable = _columnWidths.Values.Sum();
        var fixedWidth = PositionsTable.Columns.Where(column => !_columnWidths.ContainsKey(column))
            .Sum(column => column.ActualWidth);
        var additional = Math.Max(0d, PositionsTable.ActualWidth - 20d - fixedWidth - adjustable);
        foreach (var (column, width) in _columnWidths)
        {
            var next = Math.Round(width + additional * width / adjustable);
            if (_appliedWidths[column] == next)
                continue;
            _appliedWidths[column] = next;
            column.Width = new DataGridLength(next);
        }
    }

    private void Attach()
    {
        var model = DataContext as PortfolioViewModel;
        if (!IsLoaded || ReferenceEquals(model, _viewModel))
            return;

        Detach();
        _viewModel = model;
        if (_viewModel is not null)
            _viewModel.PropertyChanged += OnModelChanged;
        RefreshAllocation();
    }

    private void Detach()
    {
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnModelChanged;
        _viewModel = null;
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(PortfolioViewModel.Distribution) or null or "")
            RefreshAllocation();
    }

    private void RefreshAllocation()
    {
        var ordered = new List<PieSeries<ObservableValue>>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        if (_viewModel is not null)
        {
            foreach (var slice in _viewModel.Distribution)
            {
                used.Add(slice.Identity);
                if (!_series.TryGetValue(slice.Identity, out var item))
                {
                    item = new AllocationItem(slice.Name, slice.ColorIndex);
                    _series.Add(slice.Identity, item);
                }
                item.Update(slice.Name, slice.Value, slice.Percent, slice.ColorIndex);
                ordered.Add(item.Series);
            }
        }
        foreach (var key in _series.Keys.Where(key => !used.Contains(key)).ToArray())
            _series.Remove(key);

        if (!_order.SequenceEqual(ordered))
        {
            _order = ordered.ToArray();
            AllocationPie.Series = _order;
        }
    }

    private static DependencyProperty PaletteProperty(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(PortfolioView), new PropertyMetadata(null, OnPaletteChanged));

    private static void OnPaletteChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((PortfolioView)sender).RefreshTooltipPaints();

    private void RefreshTooltipPaints()
    {
        if (AllocationPie is null)
            return;
        if (GetValue(TooltipTextResourceProperty) is SolidColorBrush text)
            AllocationPie.TooltipTextPaint = new SolidColorPaint(ToSkiaColor(text.Color));
        if (GetValue(TooltipBackgroundResourceProperty) is SolidColorBrush background)
            AllocationPie.TooltipBackgroundPaint = new SolidColorPaint(ToSkiaColor(background.Color));
    }

    private static SKColor ToSkiaColor(Color color) => new(color.R, color.G, color.B, color.A);

    private void SelectContextRow(object sender, MouseButtonEventArgs args)
    {
        if (sender is DataGrid table && args.OriginalSource is DependencyObject element)
            table.SelectedItem = ItemsControl.ContainerFromElement(table, element) is DataGridRow row ? row.Item : null;
    }

    private void EditPositionOnDoubleClick(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton != MouseButton.Left || sender is not DataGrid table ||
            args.OriginalSource is not DependencyObject element ||
            ItemsControl.ContainerFromElement(table, element) is not DataGridRow ||
            _viewModel?.EditPositionCommand.CanExecute(null) != true)
            return;

        _viewModel.EditPositionCommand.Execute(null);
        args.Handled = true;
    }

    private sealed class AllocationItem
    {
        private readonly ObservableValue _weight = new(0);
        private decimal _value;
        private decimal? _percent;
        private int _colorIndex;

        public AllocationItem(string name, int colorIndex)
        {
            _colorIndex = colorIndex;
            Series = new PieSeries<ObservableValue>
            {
                Name = name,
                Values = [_weight],
                InnerRadius = 47,
                Fill = CreateFill(colorIndex),
                Stroke = null,
                Pushout = 0,
                HoverPushout = 2,
                ToolTipLabelFormatter = _ => FormatTooltip()
            };
        }

        public PieSeries<ObservableValue> Series { get; }

        public void Update(string name, decimal value, decimal? percent, int colorIndex)
        {
            if (Series.Name != name)
                Series.Name = name;
            if (_colorIndex != colorIndex)
            {
                _colorIndex = colorIndex;
                Series.Fill = CreateFill(colorIndex);
            }
            if (_value == value && _percent == percent)
                return;
            _value = value;
            _percent = percent;
            _weight.Value = (double)value;
        }

        private static SolidColorPaint CreateFill(int colorIndex) =>
            new(ToSkiaColor(AllocationColorConverter.GetColor(colorIndex)));

        private string FormatTooltip()
        {
            var culture = LocalizationSource.Shared.Culture;
            var value = PortfolioNumberConverter.Format(_value, PortfolioNumberKind.Usd, culture, fullPrecision: true);
            var percentage = PortfolioNumberConverter.Format(_percent, PortfolioNumberKind.Percent, culture);
            return $"{Series.Name} · {value} · {percentage}";
        }
    }
}
