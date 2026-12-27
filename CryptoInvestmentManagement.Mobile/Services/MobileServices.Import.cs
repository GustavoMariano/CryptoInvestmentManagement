using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Services.Import;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Mobile.Services;

internal sealed partial class MobileServices
{
    public Task<ImportCommitResult> ApplyImportAsync(ImportApproval approval, PositionReconstructionEvidence evidence,
        IReadOnlyDictionary<int, BinanceMovementReference>? references, CancellationToken token)
    {
        var foreground = ImportForeground;
        return RunMaintenanceAsync(() =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, foreground);
            var result = Import.Apply(approval, evidence, references, linked.Token);
            if (result.Batch is not null)
            {
                _loadImportLocally = result.Portfolio is null || foreground.IsCancellationRequested;
                PublishCurrent(result.Portfolio);
            }
            return result;
        });
    }

    public Task<PortfolioSnapshot> ReloadImportedAsync() => RunMaintenanceAsync(() =>
    {
        ImportForeground.ThrowIfCancellationRequested();
        var snapshot = Portfolio.Load(recordHistory: false);
        _loadImportLocally = false;
        PublishCurrent(snapshot);
        return snapshot;
    });

    public Task<AssetQuoteSettings> WriteAssetQuoteAsync(Func<AssetQuoteSettings> write)
    {
        var token = ImportForeground;
        return RunMaintenanceAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            var settings = write();
            _loadImportLocally = !ReloadConfirmed();
            return settings;
        });
    }
}
