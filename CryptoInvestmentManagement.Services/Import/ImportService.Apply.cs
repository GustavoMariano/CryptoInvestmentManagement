using System.Collections.Immutable;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.Services.Portfolio;
using Microsoft.Data.Sqlite;

namespace CryptoInvestmentManagement.Services.Import;

public enum ImportCommitStatus { Applied, Rejected, Cancelled, FailedBeforeCommit, CommittedReloadFailed, NoChanges }

public sealed record ImportOutcomeCounts(int Added, int Updated, int Removed, int Consolidated, int Preserved,
    int UnknownCost, int UnknownQuantity, int EstimatedCost = 0);

public sealed record ImportCommitResult(ImportCommitStatus Status, ImmutableArray<AppliedImportAsset> Assets = default,
    string? BackupPath = null, PortfolioSnapshot? Portfolio = null, ImportApprovalStatus? Rejection = null,
    Exception? Cause = null)
{
    public bool Committed => Status is ImportCommitStatus.Applied or ImportCommitStatus.CommittedReloadFailed;
    public ImportOutcomeCounts? Counts { get; init; }
    public BinanceCsvIssue? SourceIssue { get; init; }
}

public sealed partial class ImportService
{
    public ImportCommitResult ApplyAutomatically(PreparedImport prepared, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        if (!prepared.IsExport)
            throw new ArgumentException("Automatic import requires the unmodified CSV export.", nameof(prepared));

        var plan = PreviewCore(prepared, null, cancellationToken, automatic: true);
        if (plan.BatchIssues.HasFlag(ReconstructionIssue.UnattributedInvalidRecord))
            return new(ImportCommitStatus.Rejected)
            {
                SourceIssue = plan.BatchDiagnostics.FirstOrDefault()?.Issue,
                Counts = CountOutcome(plan, prepared, applied: false)
            };
        var selected = plan.Assets.Where(asset => asset.Selected).ToArray();
        if (selected.Length == 0)
            return new(ImportCommitStatus.NoChanges) { Counts = CountOutcome(plan, prepared, applied: false) };

        // The selected document authorizes the automatic workflow. The internal approval still binds the
        // exact plan and removal IDs so the existing transaction can revalidate the wallet before writing.
        var consent = new ImportConfirmation(plan.Id, true, selected.Where(asset => asset.RequiresSeparateRemovalConfirmation)
            .SelectMany(asset => asset.RemovedPositionIds).ToImmutableArray());
        var approved = Confirm(plan, consent, cancellationToken);
        var result = approved.Approval is { } approval ? Apply(approval, cancellationToken)
            : new ImportCommitResult(ImportCommitStatus.Rejected, Rejection: approved.Status);
        return result with { Counts = CountOutcome(plan, prepared, result.Committed) };
    }

    private static ImportOutcomeCounts CountOutcome(ImportPlan plan, PreparedImport prepared, bool applied)
    {
        var changed = applied ? plan.Assets.Where(asset => asset.Selected).ToArray() : [];
        var observed = prepared.ObservedSpotAssets.Select(AssetKey).ToHashSet(StringComparer.Ordinal);
        return new(changed.Count(asset => asset.Action == ImportAction.Add),
            changed.Count(asset => asset.Action is ImportAction.Replace or ImportAction.Consolidate),
            changed.Where(asset => asset.Action == ImportAction.Remove).Sum(asset => asset.RemovedPositionIds.Length),
            changed.Where(asset => asset.Action == ImportAction.Consolidate).Sum(asset => asset.RemovedPositionIds.Length),
            plan.Assets.Where(asset => !applied || !asset.Selected).Sum(asset => asset.BeforePositions.Length),
            plan.Assets.Count(asset => observed.Contains(asset.Asset) &&
                asset.Reconstructed.Quantity is > 0m && asset.Reconstructed.CapitalUsd is null),
            plan.Assets.Count(asset => observed.Contains(asset.Asset) &&
                (asset.Reconstructed.Quantity is null || asset.Issues.HasFlag(ImportPlanIssue.ReconstructionPending))),
            plan.Assets.Count(asset => asset.Acquisition?.Estimated == true &&
                (asset.Selected ? asset.After : asset.Before).CapitalUsd is > 0m));
    }

    public ImportCommitResult Apply(ImportApproval approval, CancellationToken cancellationToken = default) =>
        Apply(approval, CsvEvidence, cancellationToken: cancellationToken);

    public ImportCommitResult Apply(ImportApproval approval, PositionReconstructionEvidence currentEvidence,
        IReadOnlyDictionary<int, BinanceMovementReference>? currentReferences = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var plan = approval.Plan;
        var consent = CheckConfirmation(plan, approval.Confirmation);
        if (consent != ImportApprovalStatus.Approved)
            return new(ImportCommitStatus.Rejected, Rejection: consent);

        WalletImportWrite written;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var changes = plan.Assets.Where(asset => asset.Selected).Select(Translate).ToImmutableArray();
            written = new WalletImportStore(wallet).Apply(changes, snapshot =>
            {
                var status = CheckCurrent(plan, currentEvidence, currentReferences, cancellationToken, snapshot);
                if (status != ImportApprovalStatus.Approved)
                    throw new RejectedApproval(status);
            }, cancellationToken);
        }
        catch (RejectedApproval rejected)
        {
            return new(ImportCommitStatus.Rejected, Rejection: rejected.Status);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new(ImportCommitStatus.Cancelled);
        }
        catch (Exception error) when (IsStorageFailure(error))
        {
            return new(ImportCommitStatus.FailedBeforeCommit, Cause: error);
        }

        return ReloadAfterCommit(written, cancellationToken);
    }

    private ImportCommitResult ReloadAfterCommit(WalletImportWrite write, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var portfolio = new PortfolioService(new CoinAppService(new CoinORM(wallet.Database)), quotes);
            var snapshot = portfolio.Load(recordHistory: false);
            return new(ImportCommitStatus.Applied,
                write.Assets, write.Backup, snapshot);
        }
        catch (Exception error) when (IsStorageFailure(error) || error is OperationCanceledException or PortfolioSnapshotOutdatedException)
        {
            return new(ImportCommitStatus.CommittedReloadFailed, write.Assets, write.Backup, Cause: error);
        }
    }

    private static bool IsStorageFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or SqliteException or InvalidOperationException;

    private static WalletImportChange Translate(ImportAssetPlan item)
    {
        var action = item.Action switch
        {
            ImportAction.Add => ImportWriteAction.Add,
            ImportAction.Replace => ImportWriteAction.Replace,
            ImportAction.Consolidate => ImportWriteAction.Consolidate,
            ImportAction.Remove => ImportWriteAction.Remove,
            _ => throw new InvalidOperationException("The approval contains an inapplicable change.")
        };
        var moves = item.GoalImpacts.Where(goal => goal.Kind == ImportGoalImpactKind.MoveToSurvivor)
            .Select(goal => new ImportGoalMove(goal.Goal.Id, goal.Goal.Definition.PositionId!.Value, goal.ProposedPositionId!.Value))
            .ToImmutableArray();
        return new(item.Asset, action, item.SurvivingPositionId, item.RemovedPositionIds, item.After.Quantity,
            item.After.CapitalUsd, moves, item.Acquisition);
    }

    private sealed class RejectedApproval(ImportApprovalStatus status) : Exception
    {
        public ImportApprovalStatus Status { get; } = status;
    }
}
