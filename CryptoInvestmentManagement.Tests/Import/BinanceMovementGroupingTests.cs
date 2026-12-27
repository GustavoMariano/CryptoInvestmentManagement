using System.Runtime.CompilerServices;
using System.Text;
using CryptoInvestmentManagement.Domain.Import;
using CryptoInvestmentManagement.Services.Import;
using Xunit;
using static CryptoInvestmentManagement.Services.Import.BinanceGroupIssue;
using static CryptoInvestmentManagement.Services.Import.BinanceGroupStatus;

namespace CryptoInvestmentManagement.Tests.Import;

public sealed class BinanceMovementGroupingTests
{
    private static readonly DateTimeOffset Instant = new(2042, 7, 16, 9, 0, 0, TimeSpan.Zero);
    private static readonly BinanceMovementReference RefA = new("synthetic-execution-A", "123");
    private static readonly BinanceMovementReference RefB = new("synthetic-execution-B", "123");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private readonly BinanceMovementGrouping grouping = new();

    [Fact]
    public async Task CombinesComplementaryLegsAndPreservesOriginalSequenceAndPrecision()
    {
        using var csv = Csv("""
            synthetic,2042-07-16 09:00:00,Spot,Transaction Buy,TESTX,+0.1234567890123456789012345678,
            synthetic,2042-07-16 09:00:00,Spot,Transaction Sold,TESTY,-1.000,
            synthetic,2042-07-16 09:00:00,Spot,Transaction Spend,TESTQ,-9.000,
            synthetic,2042-07-16 09:00:00,Spot,Transaction Revenue,TESTQ,+8.00,
            synthetic,2042-07-16 09:00:00,Spot,Binance Convert,TESTZ,2,
            synthetic,2042-07-16 09:00:00,Spot,Binance Convert,TESTY,-3,
            """);

        var result = await grouping.GroupAsync(ReadCsv(csv), cancellationToken: Token);

        Assert.Equal([2, 3, 4, 5, 6, 7], result.Records.Select(record => record.Source.RecordNumber));
        Assert.Equal([new[] { 2, 4 }, new[] { 3, 5 }, new[] { 6, 7 }], result.Groups.Select(RecordNumbers).ToArray());
        Assert.All(result.Groups, group =>
        {
            Assert.Equal(Confirmed, group.Status);
            Assert.Equal(BinanceGroupEvidence.CompatibleLegs, group.Evidence);
        });
        var movement = result.Records[0].Source.Movement!;
        Assert.Equal(0.1234567890123456789012345678m, movement.Change);
        Assert.Equal("+0.1234567890123456789012345678", movement.ChangeText);
        Assert.Empty(result.AssetIssues);
    }

    [Fact]
    public async Task SameSecondAndIdenticalRemarksDoNotResolveCompetingPurchasesOrDeduplicate()
    {
        var rows = new[]
        {
            Row(2, "Transaction Buy", "TESTX", 1m), Row(3, "Transaction Spend", "TESTQ", -10m),
            Row(4, "Transaction Buy", "TESTX", 1m), Row(5, "Transaction Spend", "TESTR", -11m)
        };
        var result = await Group(rows);

        var group = Assert.Single(result.Groups);
        Assert.Equal(Ambiguous, group.Status);
        Assert.Equal(CompetingLegs, group.Issues);
        Assert.Equal(BinanceGroupEvidence.None, group.Evidence);
        Assert.Equal([2, 3, 4, 5], RecordNumbers(group));
        Assert.Equal(rows[0].Movement, rows[2].Movement);
        Assert.Equal(["TESTX", "TESTQ", "TESTR"], group.Assets);
        Assert.All(group.Assets, asset => Assert.Equal(CompetingLegs, result.AssetIssues[asset]));
    }

    [Fact]
    public async Task VerifiedScopedIdentitiesSeparateParallelPurchasesAndLinkThirdAssetFee()
    {
        var output = await Group(
            [Row(2, "Transaction Buy", "TESTX", 1m), Row(3, "Transaction Buy", "TESTX", 1m),
             Row(4, "Transaction Spend", "TESTQ", -12m, seconds: 1), Row(5, "Transaction Spend", "TESTQ", -9m),
             Row(6, "Transaction Fee", "TESTF", -0.00000001m, seconds: 2)],
            new Dictionary<int, BinanceMovementReference> { [2] = RefA, [3] = RefB, [4] = RefA, [5] = RefB, [6] = RefA });

        Assert.Collection(output.Groups, group =>
        {
            Assert.Equal(Confirmed, group.Status);
            Assert.Equal(BinanceGroupEvidence.VerifiedReference, group.Evidence);
            Assert.Equal(RefA, group.Reference);
            Assert.Equal([2, 4, 6], RecordNumbers(group));
            Assert.Equal(["TESTX", "TESTQ", "TESTF"], group.Assets);
            Assert.Equal(BinanceOperation.Fee, group.Records[2].Operation);
        }, group =>
        {
            Assert.Equal(Confirmed, group.Status);
            Assert.Equal(RefB, group.Reference);
            Assert.Equal([3, 5], RecordNumbers(group));
        });
    }

    [Fact]
    public async Task PartialReferenceDoesNotTurnAnUnreferencedCandidateIntoAUniquePair()
    {
        var output = await Group(
            [Row(2, "Transaction Buy", "TESTX", 1m), Row(3, "Transaction Buy", "TESTY", 1m),
             Row(4, "Transaction Spend", "TESTQ", -12m)],
            new Dictionary<int, BinanceMovementReference> { [2] = RefA });
        Assert.Equal(Incomplete, output.Groups[0].Status);
        Assert.Equal(MissingLeg, output.Groups[0].Issues);
        Assert.Equal(Ambiguous, output.Groups[1].Status);
        Assert.Equal(CompetingLegs, output.AssetIssues["TESTQ"]);
    }

    [Fact]
    public async Task FeesWithoutVerifiedLinksStaySeparateEvenAtTheSameTime()
    {
        var result = await Group([Row(2, "Transaction Buy", "TESTX", 1), Row(3, "Transaction Spend", "TESTQ", -10),
            Row(4, "Fee", "TESTF", -0.1m), Row(5, "Transaction Fee", "TESTQ", -0.1m, seconds: 1)]);
        Assert.Equal([2, 3], RecordNumbers(result.Groups[0]));
        Assert.Equal(Pending, result.Groups[0].Status);
        Assert.Equal(PossibleFee, result.AssetIssues["TESTX"]);
        Assert.All(result.Groups.Skip(1), group => Assert.Equal(UnlinkedFee, group.Issues));
        Assert.Equal(UnlinkedFee, result.AssetIssues["TESTF"]);
    }

    [Fact]
    public async Task MissingAndIncompatibleLegsAndWrongSignsRemainVisible()
    {
        var output = await Group([Row(2, "Transaction Buy", "TESTX", 1m),
            Row(3, "Transaction Spend", "TESTQ", -1m, seconds: 1),
            Row(4, "Binance Convert", "TESTX", 1m), Row(5, "Binance Convert", "TESTX", -1m),
            Row(6, "Transaction Sold", "TESTY", 1m), Row(7, "Transaction Revenue", "TESTQ", 5m)]);
        Assert.All(output.Groups, group => Assert.Equal(Incomplete, group.Status));
        Assert.Equal(MissingLeg, output.Groups[0].Issues);
        Assert.Equal(MissingLeg, output.Groups[1].Issues);
        Assert.Equal(IncompatibleLegs, output.Groups[2].Issues);
        Assert.Equal(IncompatibleLegs | UnexpectedDirection, output.Groups[3].Issues);
    }

    [Fact]
    public async Task TransfersRequireDistinctAccountsMatchingAssetsAndExactOppositeQuantities()
    {
        const string transfer = "Transfer Between Spot Account and Funding Wallet";
        var output = await Group([Row(2, transfer, "TESTX", -1.23456789m),
            Row(3, transfer, "TESTX", 1.23456789m, "Funding"),
            Row(4, transfer, "TESTX", -1.1m), Row(5, transfer, "TESTX", 1.10000001m, "Funding"),
            Row(6, transfer, "TESTY", 3m), Row(7, transfer, "TESTY", -3m)]);
        Assert.Equal(BinanceGroupEvidence.CompatibleLegs, output.Groups[0].Evidence);
        Assert.Equal([2, 3], RecordNumbers(output.Groups[0]));
        Assert.Equal(Pending, output.Groups[0].Status);
        Assert.Equal(AccountPending, output.Groups[0].Issues);
        Assert.Equal(MissingLeg, output.Groups[1].Issues);
        Assert.Equal(MissingLeg | AccountPending, output.Groups[2].Issues);
        Assert.Equal(IncompatibleLegs, output.Groups[3].Issues);
    }

    [Fact]
    public async Task TransferReferenceCannotOverrideAmountsAndCrossScopeRemainsPending()
    {
        var output = await Group([Row(2, "Internal Transfer", "TESTX", -1),
            Row(3, "Internal Transfer", "TESTX", 2, "Funding"),
            Row(4, "Transfer Between Main Account and Futures Account", "TESTY", -5),
            Row(5, "Transfer Between Main Account and Futures Account", "TESTY", 5, "USD-M Futures", seconds: 1)],
            new Dictionary<int, BinanceMovementReference> { [2] = RefA, [3] = RefA, [4] = RefB, [5] = RefB });
        Assert.True(output.Groups[0].Issues.HasFlag(IncompatibleLegs));
        Assert.Equal(Incomplete, output.Groups[0].Status);
        Assert.Equal(Pending, output.Groups[1].Status);
        Assert.Equal(OutsideScope, output.AssetIssues["TESTY"]);
    }

    [Fact]
    public async Task CollidingTransfersDoNotChooseOneOfIdenticalFundingLegs()
    {
        var output = await Group([Row(2, "Internal Transfer", "TESTX", -1),
            Row(3, "Internal Transfer", "TESTX", 1, "Funding"), Row(4, "Internal Transfer", "TESTX", 1, "Funding")]);
        var group = Assert.Single(output.Groups);
        Assert.Equal(Ambiguous, group.Status);
        Assert.Equal([2, 3, 4], RecordNumbers(group));
    }

    [Theory]
    [InlineData("Deposit", 1, "Spot", BinanceOperation.Deposit, Confirmed)]
    [InlineData("Withdraw", -1, "Spot", BinanceOperation.Withdrawal, Confirmed)]
    [InlineData("Deposit", 1, "Funding", BinanceOperation.Deposit, Pending)]
    [InlineData("P2P Trading", 1, "Funding", BinanceOperation.P2P, Pending)]
    [InlineData("Buy Crypto With Fiat", 1, "Spot", BinanceOperation.FiatPurchase, Pending)]
    [InlineData("Fiat Withdraw", -1, "Spot", BinanceOperation.FiatWithdrawal, Pending)]
    [InlineData("Simple Earn Flexible Subscription", -1, "Spot", BinanceOperation.EarnPrincipal, Pending)]
    [InlineData("Simple Earn Locked Redemption", 1, "Spot", BinanceOperation.EarnPrincipal, Pending)]
    [InlineData("Simple Earn Locked Rewards", 1, "Spot", BinanceOperation.EarnYield, Pending)]
    [InlineData("Distribution", 1, "Spot", BinanceOperation.Reward, Pending)]
    [InlineData("Token Swap - Distribution", 1, "Spot", BinanceOperation.Migration, Pending)]
    [InlineData("Funding Fee", -1, "Spot", BinanceOperation.Futures, OutOfScope)]
    [InlineData("Realized Profit and Loss", 1, "USD-M Futures", BinanceOperation.Futures, OutOfScope)]
    [InlineData("Unrecognized", 1, "Spot", BinanceOperation.Unknown, Pending)]
    public async Task ClassifiesKnownFamiliesWithoutInventingAcquisitionOrSettlement(string label, int quantity, string account,
        BinanceOperation operation, BinanceGroupStatus status)
    {
        var result = await Group([Row(2, label, "TESTX", quantity, account)]);
        Assert.Equal(operation, Assert.Single(result.Records).Operation);
        Assert.Equal(status, Assert.Single(result.Groups).Status);
        if (status == OutOfScope)
            Assert.Empty(result.AssetIssues);
    }

    [Fact]
    public async Task ReferenceLinksMigrationLegsWhileLeavingTreatmentPending()
    {
        var result = await Group([Row(2, "Token Swap - Distribution", "TESTOLD", -1),
            Row(3, "Token Swap - Distribution", "TESTNEW", 3, seconds: 20)],
            new Dictionary<int, BinanceMovementReference> { [2] = RefA, [3] = RefA });
        var group = Assert.Single(result.Groups);
        Assert.Equal(BinanceGroupEvidence.VerifiedReference, group.Evidence);
        Assert.Equal(Pending, group.Status);
        Assert.Equal(OperationPending, group.Issues);
        Assert.Equal(["TESTOLD", "TESTNEW"], group.Assets);
    }

    [Fact]
    public async Task UnknownRowsFlagSameAssetAndContemporaneousRelatedLegs()
    {
        var result = await Group([Row(2, "Unexpected", "TESTE", 1), Row(3, "Transaction Buy", "TESTX", 1),
            Row(4, "Transaction Spend", "TESTQ", -4), Row(5, "Deposit", "TESTE", 1, seconds: 5),
            Row(6, "Deposit", "TESTN", 1, seconds: 5)]);
        Assert.Equal(UnknownOperation | RelatedUnknownOperation, result.AssetIssues["TESTE"]);
        Assert.Equal(RelatedUnknownOperation, result.AssetIssues["TESTX"]);
        Assert.Equal(RelatedUnknownOperation, result.AssetIssues["TESTQ"]);
        Assert.Equal(Pending, result.Groups[1].Status);
        Assert.Equal(Confirmed, result.Groups[^1].Status);
    }

    [Fact]
    public async Task ParserFailuresRetainDiagnosticsAndFlagUnattributedImpact()
    {
        using var csv = Csv("""
            synthetic,2042-07-16 09:00:00,Spot,Transaction Buy,TESTX,1,
            synthetic,2042-07-16 09:00:00,Spot,Transaction Spend,TESTQ,broken,
            synthetic,2042-07-16 09:00:00,Spot,Deposit,TESTZ,3,
            synthetic,2042-07-16 09:00:00,Spot,Deposit,TESTN,3,"unclosed
            """);
        var result = await grouping.GroupAsync(ReadCsv(csv),
            new Dictionary<int, BinanceMovementReference> { [2] = RefA, [3] = RefA }, Token);
        Assert.True(result.HasUnattributedInvalidRecord);
        Assert.Equal([2, 3, 4, 5], result.Records.Select(record => record.Source.StartLine));
        Assert.Equal(BinanceCsvIssue.InvalidDecimal, result.Records[1].Source.Issue);
        Assert.Equal(BinanceCsvField.Change, result.Records[1].Source.Field);
        Assert.Equal(BinanceCsvIssue.MalformedCsv, result.Records[3].Source.Issue);
        Assert.True(result.Records[3].Source.IsFatal);
        Assert.Equal([2, 3], RecordNumbers(result.Groups[0]));
        Assert.Equal(InvalidRecord | UnattributedInvalidRecord | MissingLeg, result.AssetIssues["TESTX"]);
        Assert.Equal(UnattributedInvalidRecord, result.AssetIssues["TESTZ"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandlesDenseCollisionsAndEnforcesTheRecordBudget(bool excess)
    {
        var rows = Enumerable.Range(2, BinanceCsvReader.MaxRecords + (excess ? 1 : 0))
            .Select(number => number % 2 == 0 ? Row(number, "Transaction Buy", "TESTX", 1)
                : Row(number, "Transaction Spend", "TESTQ", -1));
        var result = await Group(rows);

        var collision = result.Groups[0];
        Assert.Equal(Ambiguous, collision.Status);
        Assert.Equal(BinanceCsvReader.MaxRecords, collision.Records.Count);
        Assert.Equal(BinanceCsvReader.MaxRecords + 1, collision.Records[^1].Source.RecordNumber);
        Assert.Equal(excess ? 2 : 1, result.Groups.Count);
        Assert.Equal(excess, result.HasUnattributedInvalidRecord);
        if (excess)
            Assert.Equal(BinanceCsvIssue.RecordLimitExceeded, result.Records[^1].Source.Issue);
    }

    [Fact]
    public async Task PropagatesCancellationDuringInputWithoutReturningPartialGroups()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        async IAsyncEnumerable<BinanceCsvRecord> CancelAfterFirst([EnumeratorCancellation] CancellationToken token = default)
        {
            yield return Row(2, "Transaction Buy", "TESTX", 1);
            await cancel.CancelAsync();
            token.ThrowIfCancellationRequested();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => grouping.GroupAsync(CancelAfterFirst(cancel.Token),
            cancellationToken: cancel.Token));
    }

    private Task<BinanceGroupingResult> Group(IEnumerable<BinanceCsvRecord> rows,
        IReadOnlyDictionary<int, BinanceMovementReference>? references = null) =>
        grouping.GroupAsync(AsAsync(rows, Token), references, Token);

    private static int[] RecordNumbers(BinanceMovementGroup group) =>
        group.Records.Select(record => record.Source.RecordNumber).ToArray();

    private static BinanceCsvRecord Row(int number, string operation, string asset, decimal change,
        string account = "Spot", int seconds = 0)
    {
        var scope = account switch
        {
            "Spot" => ImportAccountScope.SpotEligible,
            "USD-M Futures" => ImportAccountScope.OutOfScope,
            _ => ImportAccountScope.PendingReview
        };
        return new BinanceCsvRecord(number, number, new WalletMovement(Instant.AddSeconds(seconds), account, scope,
            operation, asset, change, change.ToString(System.Globalization.CultureInfo.InvariantCulture), "Order ID: 123"));
    }

    private static MemoryStream Csv(string data) =>
        new(Encoding.UTF8.GetBytes("User ID,Time,Account,Operation,Coin,Change,Remark\n" + data));

    private static IAsyncEnumerable<BinanceCsvRecord> ReadCsv(Stream stream) =>
        new BinanceCsvReader().ReadAsync(stream, new BinanceCsvContext(TimeZoneInfo.Utc, Instant.AddDays(-1),
            Instant.AddDays(1), BinanceCsvCoverage.Partial), Token);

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
