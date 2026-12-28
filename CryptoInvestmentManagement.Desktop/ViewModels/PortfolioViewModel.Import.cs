using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Desktop.Services;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Services.Import;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public sealed partial class PortfolioViewModel
{
    private bool _importReloadPending;
    private bool CanImport() => CanEditPortfolio() && _dialogs is IPortfolioImportDialogs;
    private bool CanEditQuote() => CanImport() && SelectedPosition is not null;

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task ImportBinanceAsync() => RunOperationAsync(DiagnosticEvent.PositionWrite, async () =>
    {
        if (_dialogs is not IPortfolioImportDialogs dialogs)
            return;
        InvalidateRefresh();
        var workflow = new ImportWizardViewModel(_services.Import, _localization, dialogs.ChooseImportSource,
            () => _services.Portfolio.Load(recordHistory: false), _stop);
        dialogs.ShowImport(workflow);
        if (workflow.Committed)
            await ReloadImportLocallyAsync(workflow.ReloadedSnapshot, "ImportResultApplied");
        if (!_importReloadPending && workflow.CommitResult is { Status: ImportCommitStatus.Applied or ImportCommitStatus.NoChanges })
            await RefreshMarketAsync(afterImport: true);
    });

    [RelayCommand(CanExecute = nameof(CanEditQuote))]
    private Task EditManualQuoteAsync() => RunOperationAsync(DiagnosticEvent.PositionWrite, async () =>
    {
        if (_dialogs is not IPortfolioImportDialogs dialogs ||
            MarketPrice.NormalizeSymbol(SelectedPosition?.Symbol) is not { } symbol)
            return;
        InvalidateRefresh();
        var (ids, settings, support) = await Task.Run(() =>
        {
            var ids = _services.Coins.GetAllCoins().Where(coin => MarketPrice.NormalizeSymbol(coin.Symbol) == symbol)
                .Select(coin => coin.Id).ToArray();
            var settings = _services.AssetQuotes.ReadAll().FirstOrDefault(item => item.Symbol == symbol);
            var support = _services.Market.ReadLocalSupport([symbol]).GetValueOrDefault(symbol);
            return (ids, settings, support);
        }, _stop);
        _stop.ThrowIfCancellationRequested();
        var editor = new ManualQuoteViewModel(_services.AssetQuotes, _localization, symbol, ids, settings, support, _stop);
        dialogs.EditManualQuote(editor);
        if (editor.Saved)
            await ReloadImportLocallyAsync(null, "ManualSaved");
    });

    private async Task ReloadImportLocallyAsync(PortfolioSnapshot? snapshot, string success)
    {
        InvalidateRefresh();
        _importReloadPending = true;
        try
        {
            if (snapshot is not null && _services.Portfolio.IsCurrent(snapshot))
                Apply(snapshot);
            else
                await ReloadLocalAsync();
            _importReloadPending = false;
            ShowNotice(success);
        }
        catch (Exception) when (!_stop.IsCancellationRequested)
        {
            ClearSnapshot();
            ShowNotice("ImportResultCommittedReloadFailed");
        }
    }
}
