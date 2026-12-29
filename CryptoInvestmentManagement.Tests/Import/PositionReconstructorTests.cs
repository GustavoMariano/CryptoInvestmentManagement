using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using CryptoInvestmentManagement.Domain.Import;
using CryptoInvestmentManagement.Services.Import;
using Xunit;
using static CryptoInvestmentManagement.Services.Import.ReconstructionIssue;
using static CryptoInvestmentManagement.Services.Import.ReconstructionStatus;

namespace CryptoInvestmentManagement.Tests.Import;

public sealed class PositionReconstructorTests
{
    private static readonly DateTimeOffset Start = new(2043, 6, 10, 0, 0, 0, TimeSpan.Zero);
    private static readonly BinanceCsvContext Interval = new(TimeZoneInfo.Utc, Start, Start.AddDays(1), BinanceCsvCoverage.Partial);
    private static readonly LocalImportEvidence Window = new("synthetic-window");
    private static readonly LocalImportEvidence Origin = new("synthetic-inception");
    private static readonly LocalImportEvidence Document = new("synthetic-opening-document");
    private static readonly LocalImportEvidence Settlement = new("synthetic-external-settlement");
    private static readonly LocalImportEvidence Continuity = new("synthetic-token-continuity");
    private static readonly LocalImportEvidence ValueProof = new("synthetic-historical-amount");
    private static readonly BinanceMovementReference Reference = new("synthetic-execution", "e1");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private readonly PositionReconstructor engine = new();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BuysUseMovingAverageAndSalesRemoveOnlyProportionalBasis(bool close)
    {
        const string header = "User ID,Time,Account,Operation,Coin,Change,Remark\n";
        string csv = header + """
            synthetic,2043-06-10 00:00:01,Spot,Transaction Buy,X,2,
            synthetic,2043-06-10 00:00:01,Spot,Transaction Spend,USD,-20,
            synthetic,2043-06-10 00:00:02,Spot,Transaction Buy,X,3,
            synthetic,2043-06-10 00:00:02,Spot,Transaction Spend,USD,-60,
            synthetic,2043-06-10 00:00:03,Spot,Transaction Sold,X,-2,
            synthetic,2043-06-10 00:00:03,Spot,Transaction Revenue,USD,50,
            """;
        if (close)
            csv += "\nsynthetic,2043-06-10 00:00:04,Spot,Transaction Sold,X,-3,\n" +
                "synthetic,2043-06-10 00:00:04,Spot,Transaction Revenue,USD,51,";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var grouping = await new BinanceMovementGrouping().GroupAsync(new BinanceCsvReader().ReadAsync(stream, Interval, Token),
            cancellationToken: Token);
        var result = engine.Reconstruct(grouping, Interval, new(Coverages(
            ("Spot", "USD", Opening(1000, 1000)), ("Spot", "X", Inception()))), Token);
        var asset = Get(result, "X");
        Assert.Equal(close ? 0m : 3m, asset.Quantity);
        Assert.Equal(close ? 0m : 48m, asset.CapitalUsd);
        Assert.Equal(close ? null : 16m, asset.AverageUsd);
        Assert.Equal(Eligible, asset.Status);
        Assert.Equal(close ? 1021m : 970m, Get(result, "USD").CapitalUsd);
        var account = Assert.Single(asset.Accounts);
        Assert.Equal([2, 3], account.Sources[1].RecordNumbers);
        Assert.Contains(Origin, account.Sources[0].LocalEvidence);
    }

    [Fact]
    public async Task AcquisitionFeesAffectPaymentNetReceiptAndThirdInventoryWithoutDoubleCounting()
    {
        var output = await Run([
            Row(2, "Transaction Buy", "X", 2), Row(3, "Transaction Spend", "USD", -20),
            Row(4, "Transaction Fee", "USD", -2), Row(5, "Transaction Fee", "X", -0.25m),
            Row(6, "Transaction Fee", "F", -2)],
            Coverages(("Spot", "USD", Opening(100, 100)), ("Spot", "X", Inception()), ("Spot", "F", Opening(8, 40))),
            refs: Refs(2, 3, 4, 5, 6), fees: new Dictionary<int, HistoricUsdAmount> { [6] = Usd(15) });

        AssertInventory(output, "X", 1.75m, 37, Eligible);
        AssertInventory(output, "USD", 78, 78, Eligible);
        AssertInventory(output, "F", 6, 30, Eligible);
        Assert.Equal(37m / 1.75m, Get(output, "X").AverageUsd);
        var proof = Get(output, "X").Accounts[0].Sources[^1];
        Assert.Equal(Reference, proof.GroupReference);
        Assert.Contains(ValueProof, proof.LocalEvidence);
        Assert.Equal([2, 3, 4, 5, 6], proof.RecordNumbers);
    }

    [Fact]
    public async Task UnknownThirdFeeValueLeavesQuantityKnownAndPropagatesPendingCost()
    {
        var result = await Run([Row(2, "Transaction Buy", "X", 2), Row(3, "Transaction Spend", "USD", -20),
            Row(4, "Fee", "F", -2)],
            Coverages(("Spot", "USD", Opening(100, 100)), ("Spot", "X", Inception()), ("Spot", "F", Opening(4, 20))),
            refs: Refs(2, 3, 4));
        AssertInventory(result, "X", 2, null, Pending);
        AssertInventory(result, "F", 2, 10, Pending);
        Assert.True(Get(result, "X").Issues.HasFlag(FeeValueUnknown));
    }

    [Fact]
    public async Task SaleFeesPreserveTheSoldAssetsMovingAverage()
    {
        var result = await Run([
            Row(2, "Transaction Sold", "X", -4), Row(3, "Transaction Revenue", "USD", 30),
            Row(4, "Fee", "USD", -2), Row(5, "Fee", "F", -1), Row(6, "Fee", "X", -1)],
            Coverages(("Spot", "X", Opening(10, 120)), ("Spot", "USD", Inception()), ("Spot", "F", Opening(2, 4))),
            refs: Refs(2, 3, 4, 5, 6));
        AssertInventory(result, "X", 5, 60, Eligible);
        Assert.Equal(12, Get(result, "X").AverageUsd);
        AssertInventory(result, "USD", 28, 28, Eligible);
        AssertInventory(result, "F", 1, 2, Eligible);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConversionNeedsHistoricalUsdAndDoesNotAssumeUsdtParity(bool documented)
    {
        var result = await Run([Row(2, "Binance Convert", "USDT", -10), Row(3, "Binance Convert", "X", 2)],
            Coverages(("Spot", "USDT", Opening(20, 24)), ("Spot", "X", Inception())),
            documented ? new Dictionary<int, HistoricalOperationEvidence> { [2] = new(Usd(9)) } : null);
        AssertInventory(result, "USDT", 10, 12, documented ? Eligible : Pending);
        AssertInventory(result, "X", 2, documented ? 9 : null, documented ? Eligible : Pending);
        if (!documented)
            Assert.True(Get(result, "X").Issues.HasFlag(HistoricalCostUnknown));
    }

    [Fact]
    public async Task ConversionUsesAnExplicitUsdLegAndRejectsConflictingLocalAmounts()
    {
        BinanceCsvRecord[] rows = [Row(2, "Binance Convert", "X", -2), Row(3, "Binance Convert", "USD", 19)];
        var coverage = Coverages(("Spot", "X", Opening(4, 48)), ("Spot", "USD", Inception()));
        var direct = await Run(rows, coverage);
        AssertInventory(direct, "X", 2, 24, Eligible);
        AssertInventory(direct, "USD", 19, 19, Eligible);
        var conflict = await Run(rows, coverage, new Dictionary<int, HistoricalOperationEvidence> { [2] = new(Usd(20)) });
        AssertInventory(conflict, "USD", 19, null, Pending);
        Assert.True(Get(conflict, "USD").Issues.HasFlag(InvalidEvidence));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DepositCostNeedsEvidenceAndWithdrawalUsesInventoryBasis(bool documented)
    {
        var result = await Run([Row(2, "Deposit", "X", 4, second: 10), Row(3, "Withdraw", "X", -1, second: 20)],
            Coverages(("Spot", "X", Inception())),
            documented ? new Dictionary<int, HistoricalOperationEvidence> { [2] = new(Usd(16)) } : null);
        AssertInventory(result, "X", 3, documented ? 12 : null, documented ? Eligible : Pending);
    }

    [Fact]
    public async Task OpeningMustMatchTheIntervalAndRequiresIndependentCoverage()
    {
        var coverage = Coverages(("Spot", "WRONG", new(Window, new InventoryOpening(Start.AddSeconds(-1), 4, 10, Document))),
            ("Spot", "NOOPEN", new(Window)), ("Spot", "NOBASE", Opening(2, null)));
        var result = await Run([Row(2, "Withdraw", "WRONG", -1), Row(3, "Withdraw", "NOOPEN", -1),
            Row(4, "Withdraw", "NOBASE", -1), Row(5, "Withdraw", "NOCOVER", -1)], coverage);
        AssertInventory(result, "NOBASE", 1, null, Pending);
        Assert.True(Get(result, "NOBASE").Issues.HasFlag(OpeningCostUnknown));
        Assert.True(Get(result, "WRONG").Issues.HasFlag(InvalidEvidence));
        Assert.True(Get(result, "NOOPEN").Issues.HasFlag(OpeningUnproven));
        Assert.True(Get(result, "NOCOVER").Issues.HasFlag(CoverageUnproven));
        Assert.Null(Get(result, "NOCOVER").Quantity);
    }

    [Theory]
    [InlineData("P2P Trading")]
    [InlineData("Buy Crypto With Fiat")]
    public async Task ExternalSettlementsNeedEvidenceOfThePaymentAndItsUsdEquivalent(string label)
    {
        BinanceCsvRecord[] rows = [Row(2, label, "X", 2)];
        var coverage = Coverages(("Spot", "X", Inception()));
        var complete = await Run(rows, coverage, new Dictionary<int, HistoricalOperationEvidence>
            { [2] = new(Usd(36), ExternalSettlement: Settlement) });
        var unknownAmount = await Run(rows, coverage, new Dictionary<int, HistoricalOperationEvidence>
            { [2] = new(ExternalSettlement: Settlement) });
        var missingSettlement = await Run(rows, coverage, new Dictionary<int, HistoricalOperationEvidence> { [2] = new(Usd(36)) });
        AssertInventory(complete, "X", 2, 36, Eligible);
        AssertInventory(unknownAmount, "X", 2, null, Pending);
        AssertInventory(missingSettlement, "X", 2, null, Pending);
        Assert.True(Get(missingSettlement, "X").Issues.HasFlag(SettlementUnproven));
    }

    [Fact]
    public async Task DocumentedExternalP2PSaleOnlyRemovesProportionalBasis()
    {
        var output = await Run([Row(2, "P2P Trading", "X", -2)], Coverages(("Spot", "X", Opening(5, 60))),
            new Dictionary<int, HistoricalOperationEvidence> { [2] = new(Usd(46), ExternalSettlement: Settlement) });
        AssertInventory(output, "X", 3, 36, Eligible);
        Assert.Equal(12m, Get(output, "X").AverageUsd);
        Assert.Single(output.Assets);
    }

    [Fact]
    public async Task OverlappingMultiInstantGroupsBlockAnUnprovenSequence()
    {
        var result = await Run([Row(2, "Transaction Buy", "X", 2, second: 3),
            Row(3, "Transaction Spend", "USD", -40, second: 1),
            Row(4, "Withdraw", "X", -1, second: 2)],
            Coverages(("Spot", "USD", Opening(50, 50)), ("Spot", "X", Opening(3, 24))), refs: Refs(2, 3));
        Assert.True(Get(result, "X").Issues.HasFlag(UncertainOrder));
        Assert.True(Get(result, "USD").Issues.HasFlag(UncertainOrder));
    }

    [Fact]
    public async Task VerifiedTransferCarriesBasisBetweenSeparateInventoriesAndRetainsFundingPending()
    {
        BinanceCsvRecord[] rows = [Row(2, "Internal Transfer", "X", -2), Row(3, "Internal Transfer", "X", 2, "Funding"),
            Row(4, "Internal Transfer", "X", -1, "Funding", second: 2), Row(5, "Internal Transfer", "X", 1, second: 2)];
        var coverage = Coverages(("Spot", "X", Opening(4, 40)), ("Funding", "X", Opening(1, 4)));
        var result = await Run(rows, coverage, refs: new Dictionary<int, BinanceMovementReference>
        {
            [2] = Reference, [3] = Reference, [4] = Reference with { Id = "e2" }, [5] = Reference with { Id = "e2" }
        });
        AssertInventory(result, "X", 3, 28, Pending);
        var funding = Get(result, "X").Accounts.Single(account => account.Key.Account == "Funding");
        Assert.Equal(2, funding.Quantity);
        Assert.Equal(16, funding.CapitalUsd);
        Assert.Equal(Pending, funding.Status);

        var unproved = await Run(rows[..2], coverage);
        Assert.True(Get(unproved, "X").Issues.HasFlag(ContinuityUnproven));
        Assert.Null(Get(unproved, "X").Accounts.Single(account => account.Key.Account == "Funding").CapitalUsd);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MigrationCarriesOnlyProportionalBasisWhenContinuityIsProven(bool proved)
    {
        var result = await Run([Row(2, "Token Swap - Distribution", "OLD", -2), Row(3, "Token Swap - Distribution", "NEW", 5)],
            Coverages(("Spot", "OLD", Opening(4, 32)), ("Spot", "NEW", Inception())),
            proved ? new Dictionary<int, HistoricalOperationEvidence> { [2] = new(Continuity: Continuity) } : null, Refs(2, 3));
        AssertInventory(result, "OLD", 2, 16, proved ? Eligible : Pending);
        AssertInventory(result, "NEW", 5, proved ? 16 : null, proved ? Eligible : Pending);
    }

    [Fact]
    public async Task RewardsNeedKnownCostAndFuturesAndEarnRetainTheirScopes()
    {
        var result = await Run([Row(2, "Distribution", "X", 2), Row(3, "Distribution", "Y", 1),
            Row(4, "Simple Earn Flexible Interest", "Z", 2), Row(5, "Realized Profit and Loss", "F", 5, "USD-M Futures")],
            Coverages(("Spot", "X", Inception()), ("Spot", "Y", Inception()), ("Spot", "Z", Inception())),
            new Dictionary<int, HistoricalOperationEvidence> { [3] = new(Usd(0)) });
        AssertInventory(result, "X", 2, null, Pending);
        AssertInventory(result, "Y", 1, 0, Eligible);
        Assert.Equal(0, Get(result, "Y").AverageUsd);
        Assert.Equal(AccountPending, Get(result, "Z").Issues);
        AssertInventory(result, "F", null, null, OutOfScope);
    }

    [Fact]
    public async Task AmbiguitiesAndUnlinkedFeesBlockOnlyInvolvedAssets()
    {
        var result = await Run([Row(2, "Transaction Buy", "X", 1), Row(3, "Transaction Buy", "Y", 1),
            Row(4, "Transaction Spend", "USD", -10), Row(5, "Fee", "F", -1),
            Row(6, "Deposit", "INDEPENDENT", 5, second: 9)],
            Coverages(("Spot", "X", Inception()), ("Spot", "Y", Inception()), ("Spot", "USD", Opening(100, 100)),
                ("Spot", "F", Opening(8, 9)), ("Spot", "INDEPENDENT", Inception())),
            new Dictionary<int, HistoricalOperationEvidence> { [6] = new(Usd(18)) });
        foreach (string asset in new[] { "X", "Y", "USD", "F" })
        {
            AssertInventory(result, asset, null, null, Pending);
            Assert.True(Get(result, asset).Issues.HasFlag(UnresolvedGroup));
        }
        AssertInventory(result, "INDEPENDENT", 5, 18, Eligible);
    }

    [Fact]
    public async Task UnattributedCsvFailureBlocksTheBatchIncludingInventoryWithoutMovements()
    {
        var result = await Run([Row(2, "Deposit", "X", 3), new BinanceCsvRecord(3, 3, null, BinanceCsvIssue.InvalidDecimal)],
            Coverages(("Spot", "X", Inception()), ("Spot", "Y", Opening(3, 8))),
            new Dictionary<int, HistoricalOperationEvidence> { [2] = new(Usd(6)) });
        Assert.Equal(UnattributedInvalidRecord, result.BatchIssues);
        Assert.Equal(BinanceCsvIssue.InvalidDecimal, Assert.Single(result.BatchDiagnostics).Issue);
        AssertInventory(result, "X", null, null, Pending);
        AssertInventory(result, "Y", null, null, Pending);
    }

    [Fact]
    public async Task ChronologicalOrderIsDeterministicAndMaterialSameTimeOrderBlocks()
    {
        BinanceCsvRecord[] rows = [Row(2, "Withdraw", "X", -2, second: 2), Row(3, "Deposit", "X", 4, second: 1)];
        var coverages = Coverages(("Spot", "X", Inception()));
        var history = new Dictionary<int, HistoricalOperationEvidence> { [3] = new(Usd(8)) };
        var ordered = await Run(rows, coverages, history);
        AssertInventory(ordered, "X", 2, 4, Eligible);
        var ambiguous = await Run([Row(2, "Withdraw", "X", -2), rows[1]], coverages, history);
        AssertInventory(ambiguous, "X", null, null, Pending);
        Assert.True(Get(ambiguous, "X").Issues.HasFlag(UncertainOrder));
    }

    [Fact]
    public async Task IndependentCreditsCanShareAnInstantWithoutInventingAnOrder()
    {
        var result = await Run([Row(2, "Deposit", "X", 2), Row(3, "Deposit", "X", 3)],
            Coverages(("Spot", "X", Inception())),
            new Dictionary<int, HistoricalOperationEvidence> { [2] = new(Usd(6)), [3] = new(Usd(9)) });
        AssertInventory(result, "X", 5, 15, Eligible);
    }

    [Fact]
    public async Task NegativePaymentInventoryBlocksBothAssetsAndKeepsIndependentKnownQuantity()
    {
        var result = await Run([Row(2, "Transaction Buy", "X", 1), Row(3, "Transaction Spend", "USD", -10)],
            Coverages(("Spot", "X", Inception()), ("Spot", "USD", Inception())));
        AssertInventory(result, "USD", null, null, Pending);
        Assert.True(Get(result, "USD").Issues.HasFlag(NegativeInventory));
        AssertInventory(result, "X", 1, 10, Pending);
        Assert.True(Get(result, "X").Issues.HasFlag(RelatedInventoryPending));
    }

    [Fact]
    public async Task DecimalOverflowLostDigitsUnderflowAndFullClosureAreDistinguished()
    {
        const decimal minimum = 0.0000000000000000000000000001m;
        var result = await Run([
            Row(2, "Deposit", "LIMIT", 1), Row(3, "Deposit", "SCALE", minimum),
            Row(4, "Withdraw", "SMALL", -1), Row(5, "Withdraw", "CLOSE", -decimal.MaxValue)],
            Coverages(("Spot", "LIMIT", Opening(decimal.MaxValue, 1)), ("Spot", "SCALE", Opening(10, 1)),
                ("Spot", "SMALL", Opening(2, minimum)), ("Spot", "CLOSE", Opening(decimal.MaxValue, decimal.MaxValue)),
                ("Spot", "AVG", Opening(minimum, 10))),
            new Dictionary<int, HistoricalOperationEvidence> { [2] = new(Usd(1)), [3] = new(Usd(1)) });
        AssertInventory(result, "LIMIT", null, null, Pending);
        AssertInventory(result, "SCALE", null, null, Pending);
        AssertInventory(result, "SMALL", 1, null, Pending);
        AssertInventory(result, "CLOSE", 0, 0, Eligible);
        AssertInventory(result, "AVG", minimum, 10, Pending);
        Assert.Null(Get(result, "AVG").AverageUsd);
        foreach (string asset in new[] { "LIMIT", "SCALE", "SMALL", "AVG" })
            Assert.True(Get(result, asset).Issues.HasFlag(PrecisionLimit));
    }

    [Fact]
    public void RejectsCancellationAndInputsBeyondTheGroupingLimit()
    {
        var clean = new BinanceGroupingResult([], [], new Dictionary<string, BinanceGroupIssue>(), false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => engine.Reconstruct(clean, Interval, new(Coverages()), cancellation.Token));
        var excessive = clean with { Records = new ClassifiedBinanceMovement[BinanceCsvReader.MaxRecords + 2] };
        Assert.Throws<ArgumentException>(() => engine.Reconstruct(excessive, Interval, new(Coverages()), Token));
    }

    private async Task<PositionReconstructionResult> Run(IEnumerable<BinanceCsvRecord> rows,
        IReadOnlyDictionary<InventoryKey, InventoryCoverage> covers, IReadOnlyDictionary<int, HistoricalOperationEvidence>? operations = null,
        IReadOnlyDictionary<int, BinanceMovementReference>? refs = null, IReadOnlyDictionary<int, HistoricUsdAmount>? fees = null)
    {
        var grouping = await new BinanceMovementGrouping().GroupAsync(AsAsync(rows, Token), refs, Token);
        return engine.Reconstruct(grouping, Interval, new(covers, operations, fees), Token);
    }

    private static ReconstructedAsset Get(PositionReconstructionResult result, string symbol) =>
        Assert.Single(result.Assets, asset => asset.Asset == symbol);

    private static void AssertInventory(PositionReconstructionResult result, string symbol, decimal? quantity,
        decimal? capital, ReconstructionStatus status)
    {
        var asset = Get(result, symbol);
        Assert.Equal(quantity, asset.Quantity);
        Assert.Equal(capital, asset.CapitalUsd);
        Assert.Equal(status, asset.Status);
    }

    private static Dictionary<InventoryKey, InventoryCoverage> Coverages(params (string Account, string Asset, InventoryCoverage Coverage)[] values) =>
        values.ToDictionary(value => new InventoryKey(value.Account, value.Asset), value => value.Coverage);

    private static InventoryCoverage Inception() => new(Window, ZeroFromInception: Origin);

    private static InventoryCoverage Opening(decimal quantity, decimal? capital) =>
        new(Window, new InventoryOpening(Start, quantity, capital, Document));

    private static HistoricUsdAmount Usd(decimal amount) => new(amount, ValueProof);

    private static Dictionary<int, BinanceMovementReference> Refs(params int[] numbers) =>
        numbers.ToDictionary(number => number, _ => Reference);

    private static BinanceCsvRecord Row(int number, string label, string asset, decimal change, string account = "Spot", int second = 1)
    {
        var scope = account switch
        {
            "USD-M Futures" => ImportAccountScope.OutOfScope,
            "Spot" when !label.StartsWith("Simple Earn ", StringComparison.Ordinal) => ImportAccountScope.SpotEligible,
            _ => ImportAccountScope.PendingReview
        };
        return new BinanceCsvRecord(number, number,
            new WalletMovement(Start.AddSeconds(second), account, scope, label, asset, change,
                change.ToString(CultureInfo.InvariantCulture), ""));
    }

    private static async IAsyncEnumerable<BinanceCsvRecord> AsAsync(IEnumerable<BinanceCsvRecord> rows,
        [EnumeratorCancellation] CancellationToken token = default)
    {
        await Task.CompletedTask;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            yield return row;
        }
    }
}
