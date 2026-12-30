using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Domain.Import;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.MarketData;
using static CryptoInvestmentManagement.Services.Import.ImportPlanIssue;

namespace CryptoInvestmentManagement.Services.Import;

public sealed partial class ImportService(WalletImportSnapshotReader wallet, MarketQuoteService quotes)
{
    private static readonly PositionReconstructionEvidence CsvEvidence = new(ImmutableDictionary<InventoryKey, InventoryCoverage>.Empty);

    public Task<PreparedImport> PrepareAsync(Stream source, CancellationToken cancellationToken = default) =>
        PrepareCoreAsync(source, null, CsvEvidence, null, cancellationToken);

    public Task<PreparedImport> PrepareMarketExportAsync(Stream source, string exportName,
        CancellationToken cancellationToken = default) =>
        PrepareCoreAsync(source, null, CsvEvidence, null, cancellationToken, quotes, ExportClock(exportName));

    public Task<PreparedImport> PrepareAsync(Stream source, BinanceCsvContext interval,
        PositionReconstructionEvidence evidence, IReadOnlyDictionary<int, BinanceMovementReference>? references = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(interval);
        if (interval.TimeZone is null || interval.IntervalStart > interval.IntervalEnd ||
            interval.Coverage is not (BinanceCsvCoverage.Partial or BinanceCsvCoverage.Unknown or BinanceCsvCoverage.CompleteForDeclaredScope))
            throw new ArgumentException("Confirmation of the time zone, interval and coverage is required.", nameof(interval));
        return PrepareCoreAsync(source, interval, evidence, references, cancellationToken);
    }

    private static async Task<PreparedImport> PrepareCoreAsync(Stream source, BinanceCsvContext? interval,
        PositionReconstructionEvidence evidence, IReadOnlyDictionary<int, BinanceMovementReference>? references,
        CancellationToken cancellationToken, MarketQuoteService? market = null, TimeZoneInfo? exportZone = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        bool export = interval is null;
        var frozen = Freeze(evidence, references, cancellationToken);
        using var boundedSource = new ImportSourceStream(source);
        var reader = new BinanceCsvReader();
        var grouper = new BinanceMovementGrouping();
        var clock = exportZone is null ? null : new BinanceCsvContext(exportZone,
            DateTimeOffset.MinValue, DateTimeOffset.MaxValue, BinanceCsvCoverage.Unknown);
        var grouping = export
            ? await grouper.GroupExportAsync(clock is null ? reader.ReadAsync(boundedSource, cancellationToken)
                : reader.ReadAsync(boundedSource, clock, cancellationToken), cancellationToken).ConfigureAwait(false)
            : await grouper.GroupAsync(reader.ReadAsync(boundedSource, interval, cancellationToken), frozen.References, cancellationToken).ConfigureAwait(false);
        await boundedSource.FinishAsync(cancellationToken).ConfigureAwait(false);
        var observed = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        var spot = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        DateTimeOffset? first = null;
        DateTimeOffset? last = null;
        bool wallClock = false;
        foreach (var record in grouping.Records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (record.Source.Movement is { } movement)
            {
                if (record.Operation != BinanceOperation.Futures && movement.AccountScope != ImportAccountScope.OutOfScope)
                {
                    if (first is null || movement.OccurredAt < first)
                        first = movement.OccurredAt;
                    if (last is null || movement.OccurredAt > last)
                        last = movement.OccurredAt;
                    wallClock |= record.Source.UsesExportClock;
                }
                observed.Add(movement.Asset);
                if (movement.Account == "Spot" && (export || movement.AccountScope == ImportAccountScope.SpotEligible) &&
                    record.Operation != BinanceOperation.Futures)
                    spot.Add(movement.Asset);
            }
            else if (export && record.Source is { AccountHint: "Spot", AssetHint: { } symbol } && !string.IsNullOrWhiteSpace(symbol))
            {
                observed.Add(symbol);
                spot.Add(symbol);
            }
        }
        if (export)
        {
            foreach (var symbol in observed.Where(BinanceOperationClassifier.IsFiatSettlementAsset).ToArray())
            {
                observed.Remove(symbol);
                spot.Remove(symbol);
            }
        }
        interval ??= new BinanceCsvContext(TimeZoneInfo.Utc, first ?? DateTimeOffset.MinValue,
            last ?? DateTimeOffset.MinValue, BinanceCsvCoverage.Unknown);
        var financialEvidence = export && market is not null
            ? await ReadExportEvidenceAsync(grouping, market, cancellationToken).ConfigureAwait(false)
            : frozen.Evidence;
        var reconstructor = new PositionReconstructor();
        var reconstructed = export
            ? reconstructor.ReconstructExport(grouping, interval, financialEvidence, cancellationToken)
            : reconstructor.Reconstruct(grouping, interval, frozen.Evidence, cancellationToken);
        return new PreparedImport(new("Spot", wallClock ? "CSV" : interval.TimeZone.Id,
            interval.IntervalStart, interval.IntervalEnd, interval.Coverage), frozen.Digest, reconstructed,
            observed.ToImmutable(), spot.ToImmutable(), export);
    }

    public ImportPlan Preview(PreparedImport prepared, IReadOnlyDictionary<string, ImportAssetSelection>? choices = null,
        CancellationToken cancellationToken = default) =>
        PreviewCore(prepared, choices, cancellationToken, automatic: false);

    private ImportPlan PreviewCore(PreparedImport prepared, IReadOnlyDictionary<string, ImportAssetSelection>? choices,
        CancellationToken cancellationToken, bool automatic)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        var snapshot = wallet.Read(cancellationToken);
        var imported = prepared.Reconstruction.Assets.Where(asset => prepared.ObservedAssets.Contains(asset.Asset))
            .ToLookup(asset => AssetKey(asset.Asset), StringComparer.Ordinal);
        var positions = snapshot.Positions.ToLookup(position => AssetKey(position.Symbol), StringComparer.Ordinal);
        var positionGoals = snapshot.Goals.Where(goal => goal.Definition.PositionId.HasValue)
            .ToLookup(goal => goal.Definition.PositionId!.Value);
        var assetGoals = snapshot.Goals.Where(goal => goal.Definition.AssetSymbol is not null)
            .ToLookup(goal => AssetKey(goal.Definition.AssetSymbol!), StringComparer.Ordinal);
        var symbols = imported.Select(group => group.Key).Concat(positions.Select(group => group.Key)).ToHashSet(StringComparer.Ordinal);
        var selection = new Dictionary<string, ImportAssetSelection>(StringComparer.Ordinal);
        if (choices is not null)
        {
            foreach (var (symbol, choice) in choices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!symbols.Contains(AssetKey(symbol)) || choice is null || !selection.TryAdd(AssetKey(symbol), choice))
                    throw new ArgumentException("A selection must identify one asset in this preview.", nameof(choices));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        var support = quotes.ReadLocalSupport(symbols);
        var manualOverrides = snapshot.QuoteSettings.Where(quote =>
            quote is { Mode: AssetQuoteMode.ManualOnly, ManualQuote: not null })
            .Select(quote => quote.Symbol).ToHashSet(StringComparer.Ordinal);
        var assets = ImmutableArray.CreateBuilder<ImportAssetPlan>(symbols.Count);
        foreach (var symbol in symbols.Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = BuildAsset(symbol, imported[symbol], positions[symbol].ToImmutableArray(),
                positionGoals, assetGoals[symbol], selection.GetValueOrDefault(symbol), support.GetValueOrDefault(symbol),
                prepared.ObservedSpotAssets, prepared.IsExport, automatic);
            if (manualOverrides.Contains(symbol))
                item = item with { QuoteMode = ImportQuoteMode.ManualOnly };
            assets.Add(item);
        }
        var portfolioGoals = snapshot.Goals.Where(goal => goal.Definition.Scope == GoalScope.Portfolio).ToImmutableArray();
        return new ImportPlan(prepared, snapshot.Revision, assets.MoveToImmutable(), portfolioGoals,
            prepared.Reconstruction.BatchDiagnostics.ToImmutableArray());
    }

    public ImportApprovalResult Confirm(ImportPlan plan, ImportConfirmation confirmation, CancellationToken cancellationToken = default) =>
        Confirm(plan, confirmation, CsvEvidence, cancellationToken: cancellationToken);

    public ImportApprovalResult Confirm(ImportPlan plan, ImportConfirmation confirmation,
        PositionReconstructionEvidence currentEvidence, IReadOnlyDictionary<int, BinanceMovementReference>? currentReferences = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(confirmation);
        cancellationToken.ThrowIfCancellationRequested();
        var consent = CheckConfirmation(plan, confirmation);
        if (consent != ImportApprovalStatus.Approved)
            return new(consent);
        var status = CheckCurrent(plan, currentEvidence, currentReferences, cancellationToken);
        return new(status, status == ImportApprovalStatus.Approved ? new ImportApproval(plan, confirmation) : null);
    }

    private static ImportApprovalStatus CheckConfirmation(ImportPlan plan, ImportConfirmation confirmation)
    {
        if (confirmation.PlanId != plan.Id || !confirmation.ConfirmSelectedChanges)
            return ImportApprovalStatus.ConfirmationRequired;
        var selected = plan.Assets.Where(asset => asset.Selected).ToArray();
        if (selected.Length == 0)
            return ImportApprovalStatus.NoSelectedChanges;
        if (selected.Any(asset => asset.Action == ImportAction.Preserve))
            return ImportApprovalStatus.BlockedSelection;
        var requiredRemovals = selected.Where(asset => asset.RequiresSeparateRemovalConfirmation)
            .SelectMany(asset => asset.RemovedPositionIds).ToHashSet();
        var confirmed = confirmation.ConfirmedRemovals.IsDefault ? ImmutableArray<int>.Empty : confirmation.ConfirmedRemovals;
        if (confirmed.Length != requiredRemovals.Count || !requiredRemovals.SetEquals(confirmed))
            return ImportApprovalStatus.RemovalConfirmationRequired;
        return ImportApprovalStatus.Approved;
    }

    public ImportApprovalStatus ValidateApproval(ImportApproval approval, PositionReconstructionEvidence currentEvidence,
        IReadOnlyDictionary<int, BinanceMovementReference>? currentReferences = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(approval);
        return CheckCurrent(approval.Plan, currentEvidence, currentReferences, cancellationToken);
    }

    private ImportApprovalStatus CheckCurrent(ImportPlan plan, PositionReconstructionEvidence evidence,
        IReadOnlyDictionary<int, BinanceMovementReference>? references, CancellationToken token,
        WalletImportSnapshot? lockedSnapshot = null)
    {
        token.ThrowIfCancellationRequested();
        if (plan.EvidenceDigest != Freeze(evidence, references, token).Digest)
            return ImportApprovalStatus.EvidenceChanged;
        if (plan.WalletRevision != (lockedSnapshot ?? wallet.Read(token)).Revision)
            return ImportApprovalStatus.WalletChanged;

        var selected = plan.Assets.Where(asset => asset.Selected && asset.Action != ImportAction.Remove).ToArray();
        var support = quotes.ReadLocalSupport(selected.Select(asset => asset.Asset));
        token.ThrowIfCancellationRequested();
        if (selected.Any(asset => support.GetValueOrDefault(asset.Asset) != asset.MarketSupport))
            return ImportApprovalStatus.QuotePolicyChanged;
        return ImportApprovalStatus.Approved;
    }

    private static ImportAssetPlan BuildAsset(string symbol, IEnumerable<ReconstructedAsset> imported,
        ImmutableArray<ImportWalletPosition> current, ILookup<int, FinancialGoal> positionGoals,
        IEnumerable<FinancialGoal> assetGoals, ImportAssetSelection? choice, LocalMarketSupport market,
        ImmutableHashSet<string> spot, bool export, bool automatic)
    {
        var candidates = imported.ToArray();
        var reconstructed = candidates.Length == 1 ? candidates[0] : null;
        var balances = new ImportPositionValues(reconstructed?.Quantity, reconstructed?.CapitalUsd, reconstructed?.AverageUsd);
        var before = current.Select(position => new ImportPositionBefore(position, Values(position.Quantity, position.CapitalUsd)))
            .ToImmutableArray();
        var totals = Totals(before);
        var linked = current.SelectMany(position => positionGoals[position.Id]).ToArray();
        var issues = None;
        var action = ImportAction.Preserve;
        int? survivor = null;
        bool eligible = false;
        var impacts = ImmutableArray.CreateBuilder<ImportGoalImpact>();
        if (candidates.Length > 1 || MarketPrice.NormalizeSymbol(symbol) is null ||
            (!automatic && market.Evidence == MarketSupportEvidence.AmbiguousCatalog))
            issues |= AmbiguousSymbol;
        if (candidates.Length == 0)
            issues |= AbsentFromSource;
        if (reconstructed is not null && (!spot.Contains(reconstructed.Asset) ||
            (automatic ? reconstructed.Quantity is null : reconstructed.Status != ReconstructionStatus.Eligible)))
            issues |= ReconstructionPending;

        bool zero = automatic ? reconstructed?.HasVerifiedZeroFromExport == true : balances.Quantity == 0m && balances.CapitalUsd == 0m;
        if (automatic && reconstructed is not null)
        {
            if (!zero && balances.Quantity == 0m)
                issues |= ReconstructionPending;
            else if (!zero && (balances.CapitalUsd is not > 0m || balances.AverageUsd is not > 0m))
                balances = balances with { CapitalUsd = null, AverageUsd = null };
        }
        else if (reconstructed is { Status: ReconstructionStatus.Eligible } &&
            !zero && (balances.Quantity is not > 0m || balances.CapitalUsd is not > 0m || balances.AverageUsd is not > 0m))
            issues |= UnsupportedPositionValues;

        bool residualEstimate = false;
        if (automatic && issues == None && balances is { Quantity: > 0m, CapitalUsd: null } &&
            reconstructed is { UnpricedQuantity: > 0m, KnownRemainingUsd: > 0m } residual &&
            (residual.Issues & (ReconstructionIssue.PrecisionLimit | ReconstructionIssue.UnattributedInvalidRecord |
                ReconstructionIssue.NegativeInventory)) == 0 &&
            InventoryArithmetic.EstimateResidualCapital(balances.Quantity.Value, residual.UnpricedQuantity.Value,
                residual.KnownRemainingUsd.Value) is decimal estimated &&
            InventoryArithmetic.Average(estimated, balances.Quantity.Value) is decimal average)
        {
            balances = balances with { CapitalUsd = estimated, AverageUsd = average };
            residualEstimate = true;
        }

        PositionAcquisition? acquisition = null;
        if (automatic && reconstructed is not null && balances.Quantity is > 0m)
        {
            var observations = reconstructed.Accounts.Where(account => account.Key.Account == "Spot")
                .SelectMany(account => account.Sources).SelectMany(source => source.LocalEvidence)
                .Select(evidence => evidence.Reference).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            var quality = residualEstimate ? "CSV: residual estimated at the known weighted average (99.90% quantity / USD 1 limit)"
                : balances.CapitalUsd is null ? "CSV: " + reconstructed.Issues
                : reconstructed.HasEstimatedCost ? "CSV and estimated settlements" : "CSV settlement and reconciled movements";
            var description = string.Join("; ", observations.Prepend(quality));
            var provenance = description[..Math.Min(512, description.Length)];
            acquisition = new(reconstructed.AcquiredQuantity, reconstructed.SoldQuantity,
                reconstructed.HistoricalOutlayUsd, residualEstimate || reconstructed.HasEstimatedCost, provenance,
                balances.CapitalUsd is null || residualEstimate ? reconstructed.KnownRemainingUsd : null, reconstructed.UnpricedQuantity);
        }

        if (issues == None)
        {
            eligible = true;
            if (current.Length == 0)
            {
                action = zero ? ImportAction.Preserve : ImportAction.Add;
                if (zero)
                    issues |= NoLocalPositionToRemove;
            }
            else if (automatic && zero)
                action = ImportAction.Remove;
            else if (current.Length == 1 && before[0].Values == balances &&
                (!automatic || current[0].Acquisition == acquisition))
                issues |= ValuesUnchanged;
            else if (current.Length == 1)
            {
                if (!export && choice?.ConfirmScopeMatch != true)
                    issues |= ScopeMatchRequired;
                else if (zero)
                    action = ImportAction.Remove;
                else
                {
                    action = ImportAction.Replace;
                    survivor = current[0].Id;
                }
            }
            else if (automatic)
            {
                survivor = current.OrderByDescending(position => position.TargetProfitPrice > 0m)
                    .ThenByDescending(position => positionGoals[position.Id].Count())
                    .ThenBy(position => position.Id).First().Id;
                action = ImportAction.Consolidate;
                foreach (var goal in linked)
                {
                    var previous = goal.Definition.PositionId;
                    impacts.Add(previous == survivor ? new(goal, ImportGoalImpactKind.KeepAssociation, previous)
                        : goal.IsLegacy ? new(goal, ImportGoalImpactKind.RetainFormerPositionId, previous)
                        : new(goal, ImportGoalImpactKind.MoveToSurvivor, survivor));
                }
            }
            else
            {
                if (zero || choice?.SurvivorId is null)
                    issues |= MultiplePositions;
                else if (!current.Any(position => position.Id == choice.SurvivorId.Value))
                    issues |= SurvivorRequired;
                else if (!export && !choice.ConfirmScopeMatch)
                    issues |= ScopeMatchRequired;
                else
                {
                    survivor = choice.SurvivorId;
                    issues |= ReviewConsolidation(linked, survivor.Value, choice.GoalReviews, impacts);
                    if (issues == None)
                        action = ImportAction.Consolidate;
                }
            }
        }

        if (impacts.Count == 0)
        {
            foreach (var goal in linked)
                impacts.Add(new(goal, action == ImportAction.Remove ? ImportGoalImpactKind.RetainFormerPositionId
                    : ImportGoalImpactKind.KeepAssociation, goal.Definition.PositionId));
        }
        foreach (var goal in assetGoals)
            impacts.Add(new(goal, action == ImportAction.Preserve ? ImportGoalImpactKind.KeepAssociation
                : ImportGoalImpactKind.EvaluationMayChange, null));

        var removals = action switch
        {
            ImportAction.Remove => current.Select(position => position.Id).ToImmutableArray(),
            ImportAction.Consolidate => current.Where(position => position.Id != survivor).Select(position => position.Id).ToImmutableArray(),
            _ => ImmutableArray<int>.Empty
        };
        var mode = market.Availability == MarketSupport.Unsupported ? ImportQuoteMode.ManualOnly : ImportQuoteMode.AutomaticAllowed;
        return new ImportAssetPlan(symbol, action, automatic ? action != ImportAction.Preserve : choice?.Selected == true, eligible, issues,
            candidates.Aggregate(ReconstructionIssue.None, (reasons, asset) => reasons | asset.Issues),
            market, mode, before, totals, balances, action == ImportAction.Preserve ? totals : balances,
            action == ImportAction.Preserve ? null : survivor, removals, impacts.ToImmutable())
            { Acquisition = acquisition };
    }

    private static ImportPlanIssue ReviewConsolidation(FinancialGoal[] goals, int survivor,
        ImmutableDictionary<Guid, GoalReviewDecision>? reviews, ImmutableArray<ImportGoalImpact>.Builder impacts)
    {
        var issues = None;
        var validIds = goals.Select(goal => goal.Id).ToHashSet();
        if (reviews is not null && reviews.Keys.Any(id => !validIds.Contains(id)))
            issues |= IncompatibleGoalReview;
        foreach (var goal in goals)
        {
            int position = goal.Definition.PositionId!.Value;
            if (reviews is null || !reviews.TryGetValue(goal.Id, out var decision))
            {
                issues |= GoalReviewRequired;
                impacts.Add(new(goal, ImportGoalImpactKind.ReviewRequired, null));
            }
            else if (decision == GoalReviewDecision.MoveToSurvivor && (position == survivor || goal.IsLegacy) ||
                decision is not (GoalReviewDecision.KeepAssociation or GoalReviewDecision.MoveToSurvivor))
            {
                issues |= IncompatibleGoalReview;
                impacts.Add(new(goal, ImportGoalImpactKind.ReviewRequired, null));
            }
            else if (decision == GoalReviewDecision.MoveToSurvivor)
                impacts.Add(new(goal, ImportGoalImpactKind.MoveToSurvivor, survivor));
            else
                impacts.Add(new(goal, position == survivor ? ImportGoalImpactKind.KeepAssociation
                    : ImportGoalImpactKind.RetainFormerPositionId, position));
        }
        return issues;
    }

    private static ImportPositionValues Totals(ImmutableArray<ImportPositionBefore> positions)
    {
        decimal? quantity = 0m;
        decimal? capital = 0m;
        foreach (var item in positions)
        {
            quantity = quantity is decimal q ? InventoryArithmetic.AddExact(q, item.Position.Quantity) : null;
            capital = capital is decimal c && item.Position.CapitalUsd is decimal known ? InventoryArithmetic.AddExact(c, known) : null;
        }
        return Values(quantity, capital);
    }

    private static ImportPositionValues Values(decimal? quantity, decimal? capital) =>
        new(quantity, capital, quantity is decimal q && capital is decimal c ? Coin.CalculateAveragePurchaseValue(q, c) : null);

    private static string AssetKey(string symbol) => MarketPrice.NormalizeSymbol(symbol) ?? symbol;

    private static FrozenEvidence Freeze(PositionReconstructionEvidence evidence,
        IReadOnlyDictionary<int, BinanceMovementReference>? references, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if (evidence.Coverages.Count > BinanceCsvReader.MaxRecords || evidence.Operations?.Count > BinanceCsvReader.MaxRecords ||
            evidence.Fees?.Count > BinanceCsvReader.MaxRecords || references?.Count > BinanceCsvReader.MaxRecords)
            throw new ArgumentException("Historical evidence exceeds the record budget.", nameof(evidence));
        var frozen = new PositionReconstructionEvidence(evidence.Coverages.ToImmutableDictionary(),
            evidence.Operations?.ToImmutableDictionary(), evidence.Fees?.ToImmutableDictionary());
        var verified = references?.ToImmutableDictionary() ?? ImmutableDictionary<int, BinanceMovementReference>.Empty;
        using var hash = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(frozen.Coverages.Count);
        foreach (var (key, coverage) in frozen.Coverages.OrderBy(entry => entry.Key.Account, StringComparer.Ordinal)
            .ThenBy(entry => entry.Key.Asset, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            writer.Write(key.Account);
            writer.Write(key.Asset);
            WriteSource(writer, coverage.IntervalSource);
            WriteSource(writer, coverage.ZeroFromInception);
            writer.Write(coverage.Opening is not null);
            if (coverage.Opening is { } opening)
            {
                writer.Write(opening.At.UtcTicks);
                writer.Write(opening.Quantity);
                writer.Write(opening.CapitalUsd.HasValue);
                if (opening.CapitalUsd is decimal capital)
                    writer.Write(capital);
                WriteSource(writer, opening.Source);
            }
        }
        var operations = frozen.Operations ?? ImmutableDictionary<int, HistoricalOperationEvidence>.Empty;
        writer.Write(operations.Count);
        foreach (var (record, operation) in operations.OrderBy(entry => entry.Key))
        {
            token.ThrowIfCancellationRequested();
            writer.Write(record);
            WriteHistoricalAmount(writer, operation.Principal);
            WriteSource(writer, operation.Continuity);
            WriteSource(writer, operation.ExternalSettlement);
            writer.Write(operation.P2PSide.HasValue);
            if (operation.P2PSide is { } side)
                writer.Write((int)side);
        }
        var fees = frozen.Fees ?? ImmutableDictionary<int, HistoricUsdAmount>.Empty;
        writer.Write(fees.Count);
        foreach (var (record, amount) in fees.OrderBy(entry => entry.Key))
        {
            token.ThrowIfCancellationRequested();
            writer.Write(record);
            WriteHistoricalAmount(writer, amount);
        }
        writer.Write(verified.Count);
        foreach (var (record, reference) in verified.OrderBy(entry => entry.Key))
        {
            token.ThrowIfCancellationRequested();
            writer.Write(record);
            writer.Write(reference.Scope);
            writer.Write(reference.Id);
        }
        writer.Flush();
        stream.FlushFinalBlock();
        return new FrozenEvidence(frozen, verified, Convert.ToHexString(hash.Hash!));
    }

    private static void WriteSource(BinaryWriter writer, LocalImportEvidence? source)
    {
        writer.Write(source?.Reference is not null);
        if (source?.Reference is { } reference)
            writer.Write(reference);
    }

    private static void WriteHistoricalAmount(BinaryWriter writer, HistoricUsdAmount? amount)
    {
        writer.Write(amount is not null);
        if (amount is null)
            return;
        writer.Write(amount.Amount);
        WriteSource(writer, amount.Source);
    }
    private sealed record FrozenEvidence(PositionReconstructionEvidence Evidence,
        ImmutableDictionary<int, BinanceMovementReference> References, string Digest);
}
