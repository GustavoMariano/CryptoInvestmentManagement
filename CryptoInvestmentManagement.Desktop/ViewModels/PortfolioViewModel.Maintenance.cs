using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Services.Diagnostics;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public sealed partial class PortfolioViewModel
{
    public async Task RunWalletOperationAsync(Action operation, bool reload, bool invalidateRefresh, bool resetSnapshot = false)
    {
        _stop.ThrowIfCancellationRequested();
        if (!CanEditPortfolio())
            throw new WalletOperationBusyException();
        SetOperationBusy(true);
        if (invalidateRefresh)
            InvalidateRefresh();

        try
        {
            await Task.Run(operation, _stop);
            _stop.ThrowIfCancellationRequested();
            if (resetSnapshot)
                ClearSnapshot();
            if (reload)
                await ReloadLocalAsync();
        }
        finally { SetOperationBusy(false); }
    }

    private void ClearSnapshot()
    {
        _snapshot = null;
        _rows = [];
        _distribution = [];
        SelectedPosition = null;
        ShowNotice(null);
        foreach (var property in new[] { nameof(Snapshot), nameof(Rows), nameof(Distribution), nameof(TotalInvested),
            nameof(PortfolioValue), nameof(TotalProfit), nameof(TotalReturn), nameof(FinancialCoverage), nameof(DistributionTotal), nameof(HasPositions),
            nameof(HasDistribution), nameof(IsEmpty), nameof(IsPartial), nameof(IsStale), nameof(StatusText) })
            OnPropertyChanged(property);
    }
}

public sealed class WalletOperationBusyException() : InvalidOperationException("The wallet is busy.");
