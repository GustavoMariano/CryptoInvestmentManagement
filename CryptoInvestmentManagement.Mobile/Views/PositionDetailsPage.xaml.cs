using System.ComponentModel;
using CryptoInvestmentManagement.Mobile.ViewModels;

namespace CryptoInvestmentManagement.Mobile.Views;

public partial class PositionDetailsPage : ContentPage
{
    private readonly PortfolioState _state;

    internal PositionDetailsPage(PortfolioState state)
    {
        InitializeComponent();
        _state = state;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _state.PropertyChanged -= SnapshotChanged;
        _state.PropertyChanged += SnapshotChanged;
        (BindingContext as PositionDetailsViewModel)?.Update();
    }

    protected override void OnDisappearing()
    {
        _state.PropertyChanged -= SnapshotChanged;
        base.OnDisappearing();
    }

    private void SnapshotChanged(object? sender, PropertyChangedEventArgs args) =>
        (BindingContext as PositionDetailsViewModel)?.Update();
}
