using System.ComponentModel;
using CryptoInvestmentManagement.Mobile.ViewModels;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace CryptoInvestmentManagement.Mobile.Views;

public partial class PortfolioPage : ContentPage
{
    private readonly PortfolioViewModel _model;
    private IReadOnlyList<AllocationItem>? _allocation;

    internal PortfolioPage(PortfolioViewModel model)
    {
        InitializeComponent();
        BindingContext = _model = model;
        model.PropertyChanged += OnPresentationChanged;
        AllocationChart.AnimationsSpeed = TimeSpan.Zero;
        AllocationChart.DataPointerDown += (_, points) =>
        {
            if (points.FirstOrDefault()?.Context.Series.Name is { } symbol &&
                _model.Allocation.FirstOrDefault(item => item.Symbol == symbol) is { } item)
                ShowAllocation(item);
        };
        UpdateChart();
    }

    private void OnPresentationChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(PortfolioViewModel.Allocation))
            UpdateChart();
    }

    private void UpdateChart()
    {
        if (ReferenceEquals(_allocation, _model.Allocation))
            return;

        _allocation = _model.Allocation;
        AllocationChart.Series = _allocation.Select(item => (ISeries)new PieSeries<decimal>
        {
            Name = item.Symbol,
            Values = [item.Row.Slice.Value],
            InnerRadius = 42,
            Fill = new SolidColorPaint(SKColor.Parse(item.Row.Color)),
            HoverPushout = 0
        }).ToArray();
    }

    private void PositionSelected(object? sender, SelectionChangedEventArgs args)
    {
        if (sender is CollectionView list && args.CurrentSelection.FirstOrDefault() is PositionRow row)
        {
            list.SelectedItem = null;
            if (_model.OpenPositionCommand.CanExecute(row.Value.Id))
                _model.OpenPositionCommand.Execute(row.Value.Id);
        }
    }

    private void AllocationSelected(object? sender, EventArgs args)
    {
        if (sender is Button { BindingContext: AllocationItem item })
            ShowAllocation(item);
    }

    private void ShowAllocation(AllocationItem item)
    {
        _model.SelectAllocation(item);
        SemanticScreenReader.Default.Announce(item.AccessibilityLabel);
    }
}
