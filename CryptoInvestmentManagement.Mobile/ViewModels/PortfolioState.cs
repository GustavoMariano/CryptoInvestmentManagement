using CommunityToolkit.Mvvm.ComponentModel;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal sealed class PortfolioState : ObservableObject
{
    public bool IsLoading { get; private set; } = true;
    public PortfolioSnapshot? Snapshot { get; private set; }

    public void Apply(PortfolioSnapshot? snapshot)
    {
        Snapshot = snapshot;
        IsLoading = false;
        OnPropertyChanged(nameof(Snapshot));
    }
}
