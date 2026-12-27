using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Desktop.Services;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Services.Diagnostics;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public sealed partial class PortfolioViewModel
{
    private bool CanEditPortfolio() => !_disposed && !IsLoading && !IsOperationBusy && _snapshot is not null;
    private bool CanEditSelection() => CanEditPortfolio() && SelectedPosition is not null;
    private bool CanRefreshPortfolio() => !_disposed && _initialized && !IsLoading && !IsRefreshing && !IsOperationBusy;

    [RelayCommand(CanExecute = nameof(CanEditPortfolio))]
    private Task AddPositionAsync() => RunOperationAsync(DiagnosticEvent.PositionWrite, async () =>
    {
        var expected = _snapshot!;
        var quotes = await ReadEditorQuotesAsync();
        if (_stop.IsCancellationRequested || _dialogs.EditPosition(null, symbol => CachedQuote(expected.Market, quotes, symbol)) is not Coin position)
            return;

        InvalidateRefresh();
        if (await Task.Run(() => _services.Coins.InsertCoin(position, expected), _stop))
            await PublishChangeAsync("PortfolioPositionAdded");
    });

    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private Task EditPositionAsync() => RunOperationAsync(DiagnosticEvent.PositionWrite, async () =>
    {
        var expected = _snapshot!;
        var id = SelectedPosition!.Id;
        var original = await FindCurrentPositionAsync(id, expected);
        if (original is null || _stop.IsCancellationRequested)
            return;
        var quotes = await ReadEditorQuotesAsync();
        if (_stop.IsCancellationRequested || _dialogs.EditPosition(original, symbol => CachedQuote(expected.Market, quotes, symbol)) is not Coin edited)
            return;

        InvalidateRefresh();
        var updated = await Task.Run(() => _services.Coins.UpdateCoin(id, edited, expected), _stop);
        await PublishChangeAsync(updated ? "PortfolioPositionEdited" : null);
    });

    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private Task DeletePositionAsync() => RunOperationAsync(DiagnosticEvent.PositionWrite, async () =>
    {
        var expected = _snapshot!;
        var id = SelectedPosition!.Id;
        var original = await FindCurrentPositionAsync(id, expected);
        if (original is null || _stop.IsCancellationRequested || !_dialogs.ConfirmDelete(original))
            return;

        InvalidateRefresh();
        var removed = await Task.Run(() => _services.Coins.DeleteCoin(id, expected), _stop);
        await PublishChangeAsync(removed ? "PortfolioPositionDeleted" : null);
    });

    [RelayCommand(CanExecute = nameof(CanEditPortfolio))]
    private Task ExportAsync() => RunOperationAsync(DiagnosticEvent.Export, async () =>
    {
        var expected = _snapshot!;
        if (_dialogs.ChooseExportDestination() is not ExportDestination destination)
            return;

        await Task.Run(() =>
        {
            _stop.ThrowIfCancellationRequested();
            var snapshot = _services.Portfolio.Reassess(expected);
            _services.Exporter.Export(destination.Path, snapshot, destination.Overwrite);
        }, _stop);
        if (!_stop.IsCancellationRequested)
            ShowNotice("PortfolioExported");
    });

    [RelayCommand(CanExecute = nameof(CanRefreshPortfolio))]
    private async Task RefreshAsync()
    {
        if (!CanRefreshPortfolio())
            return;

        if (_snapshot is null || !HasPositions)
        {
            var localOnly = _importReloadPending;
            SetLoading(true);
            try
            {
                await ReloadLocalAsync();
                if (!_stop.IsCancellationRequested)
                    ShowNotice(null);
                if (localOnly)
                    return;
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                ShowError(DiagnosticEvent.WalletRead, error);
                return;
            }
            finally
            {
                SetLoading(false);
            }
        }
        await RefreshMarketAsync();
    }

    private async Task RunOperationAsync(DiagnosticEvent operation, Func<Task> action)
    {
        if (!CanEditPortfolio())
            return;

        SetOperationBusy(true);
        ShowNotice(null);
        try
        {
            await action();
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!_stop.IsCancellationRequested)
            {
                ShowError(operation, error);
                if (OperationFailure.FromException(error).Kind == OperationError.StaleSnapshot)
                    await ReloadAfterConflictAsync();
            }
        }
        finally
        {
            SetOperationBusy(false);
        }
    }

    private async Task<Coin?> FindCurrentPositionAsync(int id, PortfolioSnapshot expected)
    {
        var position = await Task.Run(() =>
        {
            var current = _services.Coins.GetCoinById(id);
            if (current is not null && !_services.Portfolio.IsCurrent(expected))
                throw new PortfolioSnapshotOutdatedException();
            return current;
        }, _stop);
        if (position is null && !_stop.IsCancellationRequested)
            await PublishChangeAsync(null);
        return position;
    }

    private async Task PublishChangeAsync(string? success)
    {
        try
        {
            await ReloadLocalAsync();
        }
        catch (Exception error) when (!_stop.IsCancellationRequested && success is not null)
        {
            _services.Diagnostics.TryWrite(DiagnosticEvent.WalletRead, error);
            ShowNotice("PortfolioSavedReloadFailed");
            return;
        }

        if (_stop.IsCancellationRequested)
            return;
        if (success is null)
            ShowError(OperationError.MissingRecord);
        else
            ShowNotice(success);
    }

    private async Task<IReadOnlyDictionary<string, QuoteStatus>> ReadEditorQuotesAsync()
    {
        var catalog = await Task.Run(_services.Market.ReadLocalCatalog, _stop);
        foreach (var failure in catalog.Failures)
            _services.Diagnostics.TryWrite(DiagnosticEvent.MarketRefresh, failure.Cause, reason: (int)failure.Error);
        return catalog.Quotes;
    }

    private static QuoteStatus CachedQuote(MarketSnapshot market, IReadOnlyDictionary<string, QuoteStatus> catalog, string? symbol)
    {
        var current = market.ForSymbol(symbol);
        if (!market.CanUseApiFeatures(symbol) || current.Availability == QuoteAvailability.Fresh || current.Error == MarketError.Ambiguous)
            return current;
        return MarketPrice.NormalizeSymbol(symbol) is { } key && catalog.TryGetValue(key, out var quote) ? quote : current;
    }

    private void UpdateCommands()
    {
        AddPositionCommand.NotifyCanExecuteChanged();
        EditPositionCommand.NotifyCanExecuteChanged();
        DeletePositionCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        ImportBinanceCommand.NotifyCanExecuteChanged();
        EditManualQuoteCommand.NotifyCanExecuteChanged();
    }
}
