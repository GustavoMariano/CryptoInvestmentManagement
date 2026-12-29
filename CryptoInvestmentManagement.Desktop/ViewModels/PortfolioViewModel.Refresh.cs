using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public sealed partial class PortfolioViewModel
{
    private static readonly TimeSpan AgeCheckInterval = TimeSpan.FromMinutes(1);
    private CancellationTokenSource? _refreshCancellation;
    private CancellationTokenSource? _scheduleDelay;
    private Task? _maintenanceTask;
    private int _scheduleVersion;

    public void UsePreferences(LocalSettings preferences)
    {
        var reschedule = _preferences.AutoRefreshEnabled != preferences.AutoRefreshEnabled ||
                         _preferences.AutoRefreshMinutes != preferences.AutoRefreshMinutes;
        _preferences = preferences;
        if (reschedule)
        {
            _scheduleVersion++;
            _scheduleDelay?.Cancel();
        }
    }

    private void InvalidateRefresh()
    {
        _generation++;
        _refreshCancellation?.Cancel();
    }

    private async Task RefreshMarketAsync(bool afterImport = false)
    {
        if ((!afterImport && !CanRefreshPortfolio()) || _refreshCancellation is not null || !HasPositions || _snapshot is not { } baseline)
            return;

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_stop);
        _refreshCancellation = cancellation;
        var generation = _generation;
        SetRefreshing(true);
        try
        {
            var result = await Task.Run(() => _services.Portfolio.RefreshAsync(baseline, cancellation.Token,
                recordHistory: !afterImport), cancellation.Token);
            if (cancellation.IsCancellationRequested || generation != _generation)
                return;

            _refreshFailed = false;
            Apply(result);
            foreach (var failure in result.Market.Failures)
                _services.Diagnostics.TryWrite(DiagnosticEvent.MarketRefresh, failure.Cause,
                    reason: (int)failure.Error, httpStatus: (int?)failure.Status);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (PortfolioSnapshotOutdatedException) when (generation == _generation && !_stop.IsCancellationRequested)
        {
            await ReloadAfterConflictAsync();
        }
        catch (Exception error)
        {
            if (!_stop.IsCancellationRequested)
            {
                _services.Diagnostics.TryWrite(DiagnosticEvent.MarketRefresh, error);
                if (generation == _generation)
                    _refreshFailed = true;
            }
        }
        finally
        {
            _refreshCancellation = null;
            SetRefreshing(false);
        }
    }

    private async Task RunMaintenanceAsync()
    {
        await RefreshMarketAsync();

        var version = -1;
        DateTimeOffset? nextRefresh = null;
        while (!_stop.IsCancellationRequested)
        {
            if (version != _scheduleVersion)
            {
                version = _scheduleVersion;
                nextRefresh = NextRefresh();
            }
            var remaining = nextRefresh is DateTimeOffset due ? due - _clock.GetUtcNow() : AgeCheckInterval;
            if (remaining > AgeCheckInterval)
                remaining = AgeCheckInterval;
            if (remaining > TimeSpan.Zero && !await WaitForMaintenanceAsync(remaining))
                continue;
            if (_stop.IsCancellationRequested)
                break;
            if (version != _scheduleVersion)
                continue;

            if (nextRefresh is DateTimeOffset target && _clock.GetUtcNow() >= target)
            {
                await RefreshMarketAsync();
                nextRefresh = NextRefresh();
            }
            else
            {
                await ReassessQuotesAsync();
            }
        }
    }

    private DateTimeOffset? NextRefresh() => _preferences.AutoRefreshEnabled
        ? _clock.GetUtcNow().AddMinutes(_preferences.AutoRefreshMinutes)
        : null;

    private async Task<bool> WaitForMaintenanceAsync(TimeSpan interval)
    {
        using var delay = CancellationTokenSource.CreateLinkedTokenSource(_stop);
        _scheduleDelay = delay;
        try
        {
            await Task.Delay(interval, _clock, delay.Token);
            return true;
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            _scheduleDelay = null;
        }
    }

    private async Task ReassessQuotesAsync()
    {
        if (IsRefreshing || IsOperationBusy || _snapshot is not { } baseline)
            return;
        var generation = _generation;
        try
        {
            var result = await Task.Run(() => _services.Portfolio.Reassess(baseline), _stop);
            if (!_stop.IsCancellationRequested && generation == _generation &&
                ReferenceEquals(_snapshot, baseline) && !ReferenceEquals(result, baseline))
                Apply(result);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (PortfolioSnapshotOutdatedException) when (!_stop.IsCancellationRequested &&
            generation == _generation && ReferenceEquals(_snapshot, baseline))
        {
            await ReloadAfterConflictAsync();
        }
        catch (Exception error)
        {
            if (!_stop.IsCancellationRequested)
                _services.Diagnostics.TryWrite(DiagnosticEvent.WalletRead, error);
        }
    }

    private async Task ReloadAfterConflictAsync()
    {
        try { await ReloadLocalAsync(); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!_stop.IsCancellationRequested)
                _services.Diagnostics.TryWrite(DiagnosticEvent.WalletRead, error);
        }
    }
}
