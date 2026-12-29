using System.Globalization;
using System.Text;
using CryptoInvestmentManagement.Domain.Import;
using CryptoInvestmentManagement.Services.Import;
using Xunit;
using static CryptoInvestmentManagement.Services.Import.BinanceCsvIssue;

namespace CryptoInvestmentManagement.Tests.Import;

public sealed class BinanceCsvReaderTests
{
    private const string Header = "User ID,Time,Account,Operation,Coin,Change,Remark";
    private const string Day = "2041-05-12 10:00:00";
    private const string SyntheticId = "synthetic-user";
    private static readonly BinanceCsvContext Context = new(TimeZoneInfo.Utc,
        new DateTimeOffset(2041, 1, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2041, 12, 31, 23, 59, 59, TimeSpan.Zero),
        BinanceCsvCoverage.Unknown);
    private readonly BinanceCsvReader reader = new();
    private static CancellationToken TestCancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("\r\n", true)]
    [InlineData("\n", false)]
    public async Task ReadsQuotedAndMultilineRecordsOnFragmentedNonSeekableStream(string newline, bool bom)
    {
        var input = string.Join(newline, Header, "", Row(remark: $"\"texto, \"\"citação\"\"{newline}continuação\""),
            Row(remark: "\"fim\""));
        using var stream = new FragmentedStream(Encoding.UTF8.GetBytes((bom ? "\uFEFF" : "") + input));

        var results = await ReadAllAsync(stream);

        Assert.Collection(results, first =>
        {
            Assert.Equal(2, first.RecordNumber);
            Assert.Equal(3, first.StartLine);
            Assert.Equal($"texto, \"citação\"{newline}continuação", first.Movement!.Remark);
        }, second =>
        {
            Assert.Equal(3, second.RecordNumber);
            Assert.Equal(5, second.StartLine);
            Assert.Equal("fim", second.Movement!.Remark);
        });
        Assert.True(stream.CanRead);
    }

    [Fact]
    public async Task AcceptsReorderedQuotedHeaderAndNamedAdditionalColumn()
    {
        var row = Assert.Single(await ReadTextAsync(
            "\"Coin\",Change,Operation,Time,Account,Remark,User ID,Optional\n" +
            $"XTEST,+1.20,Example,{Day},Spot,,{SyntheticId},ignored"));
        Assert.Equal("XTEST", row.Movement!.Asset);
        Assert.Equal("+1.20", row.Movement.ChangeText);
        Assert.Empty(row.Movement.Remark);
        Assert.DoesNotContain(SyntheticId, row.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(row.Movement.ChangeText, row.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", MissingHeader, 1)]
    [InlineData("\uFEFF\n\r\n", MissingHeader, 3)]
    [InlineData("User ID,Time,Account,Operation,Coin,Remark", InvalidHeader, 1)]
    [InlineData("\nUser ID,Time,Account,Operation,Coin,Change,Remark,Time", DuplicateHeader, 2)]
    [InlineData(Header + ",Extra,Extra", DuplicateHeader, 1)]
    [InlineData(Header + ",", InvalidHeader, 1)]
    public async Task RejectsMissingAndInvalidHeaders(string input, BinanceCsvIssue issue, int line)
    {
        AssertFailure(Assert.Single(await ReadTextAsync(input)), issue, 1, line, fatal: true);
    }

    [Fact]
    public async Task AcceptsHeaderOnlyAndSkipsOnlyEmptyLines()
    {
        Assert.Empty(await ReadTextAsync("\n" + Header + "\n\r\n"));
        var results = await ReadTextAsync(Header + "\n \n\"\"\n" + Row());
        AssertFailure(results[0], ColumnCountMismatch, 2, 2);
        AssertFailure(results[1], ColumnCountMismatch, 3, 3);
        Assert.NotNull(results[2].Movement);
    }

    [Theory]
    [InlineData("un\"quoted")]
    [InlineData("\"closed\"x")]
    [InlineData("\"unfinished\ncontinuation")]
    [InlineData("\"escaped at end\"\"")]
    [InlineData("bare\rreturn")]
    public async Task StopsAtMalformedCsvAndReportsRecordStart(string brokenRemark)
    {
        var results = await ReadTextAsync(Header + "\n" + Row(remark: "\"a\nb\"") + "\n" + Row(remark: brokenRemark));
        Assert.Equal(2, results.Count);
        Assert.NotNull(results[0].Movement);
        AssertFailure(results[1], MalformedCsv, 3, 4, fatal: true);
    }

    [Fact]
    public async Task RejectsInvalidUtf8InDataAndAnUnsupportedBom()
    {
        byte[] prefix = Encoding.UTF8.GetBytes(Header + "\n" + Row(remark: "safe"));
        using var invalid = new FragmentedStream([.. prefix, 0xf0, 0x9f]);
        AssertFailure(Assert.Single(await ReadAllAsync(invalid)), InvalidEncoding, 2, 2, fatal: true);
        using var utf16 = new FragmentedStream([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Header)]);
        AssertFailure(Assert.Single(await ReadAllAsync(utf16)), InvalidEncoding, 1, 1, fatal: true);
        using var invalidExtra = new FragmentedStream([.. Encoding.UTF8.GetBytes(Header + ",Extra\n" + Row() + ","), 0xff]);
        AssertFailure(Assert.Single(await ReadAllAsync(invalidExtra)), InvalidEncoding, 2, 2, fatal: true);
    }

    [Fact]
    public async Task RecoversFromInvalidWidthAndMissingRequiredValueWithoutLeakingContent()
    {
        var results = await ReadTextAsync(string.Join('\n', Header, Row() + ",private-extra",
            Row(account: " "), Row()[..^1], Row(remark: "private-valid")));
        AssertFailure(results[0], ColumnCountMismatch, 2, 2);
        AssertFailure(results[1], RequiredValueMissing, 3, 3, field: BinanceCsvField.Account);
        AssertFailure(results[2], ColumnCountMismatch, 4, 4);
        Assert.DoesNotContain("private", results[0].ToString(), StringComparison.Ordinal);
        Assert.Equal("private-valid", results[3].Movement!.Remark);
        Assert.DoesNotContain("private", results[3].ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("pt-BR")]
    [InlineData("en-US")]
    public async Task PreservesOrderMultiplicitySignAndPrecisionAcrossCultures(string cultureName)
    {
        var priorCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            string earlier = Row(time: "2041-01-03 09:00:00", change: "-0.1234567890123456789012345678");
            var results = await ReadTextAsync(string.Join('\n', Header, Row(change: "+1.0"), earlier, earlier,
                Row(change: "0.00000001"), Row(change: "-0.00000000"), Row(change: "79228162514264337593543950335"),
                Row(change: "79228162514264337593543950334"), Row(change: "-79228162514264337593543950335")));
            Assert.Equal(8, results.Count);
            Assert.Equal(1.0m, results[0].Movement!.Change);
            Assert.Equal("+1.0", results[0].Movement!.ChangeText);
            Assert.True(results[0].Movement!.OccurredAt > results[1].Movement!.OccurredAt);
            Assert.Equal(-0.1234567890123456789012345678m, results[1].Movement!.Change);
            Assert.Equal(results[1].Movement, results[2].Movement);
            Assert.Equal(3, results[1].RecordNumber);
            Assert.Equal(4, results[2].RecordNumber);
            Assert.Equal(0.00000001m, results[3].Movement!.Change);
            Assert.Equal(0m, results[4].Movement!.Change);
            Assert.Equal("-0.00000000", results[4].Movement!.ChangeText);
            Assert.Equal(decimal.MaxValue, results[5].Movement!.Change);
            Assert.Equal(decimal.MaxValue - 1m, results[6].Movement!.Change);
            Assert.Equal(decimal.MinValue, results[7].Movement!.Change);
        }
        finally
        {
            CultureInfo.CurrentCulture = priorCulture;
        }
    }

    [Theory]
    [InlineData("\"1,2\"")]
    [InlineData("1e-8")]
    [InlineData(" 1.20")]
    [InlineData("1.")]
    [InlineData(".12")]
    [InlineData("１.０")]
    [InlineData("+")]
    [InlineData("79228162514264337593543950336")]
    [InlineData("79228162514264337593543950335.1")]
    [InlineData("0.12345678901234567890123456789")]
    [InlineData("-0.00000000000000000000000000001")]
    public async Task RejectsUnsupportedOrInexactDecimals(string value)
    {
        var result = Assert.Single(await ReadTextAsync(Header + "\n" + Row(change: value)));
        AssertFailure(result, InvalidDecimal, 2, 2, field: BinanceCsvField.Change);
    }

    [Fact]
    public async Task NeedsExplicitContextBeforeReadingAnyBytesEvenWithAnOffset()
    {
        using var stream = new FragmentedStream(Encoding.UTF8.GetBytes(Header + "\n" + Row(time: "2041-05-12T10:00:00Z")));
        BinanceCsvContext?[] invalid = [null, Context with { TimeZone = null! },
            Context with { Coverage = BinanceCsvCoverage.Unspecified }, Context with { Coverage = (BinanceCsvCoverage)99 },
            Context with { IntervalStart = Context.IntervalEnd.AddTicks(1) }];
        foreach (var context in invalid)
        {
            var results = new List<BinanceCsvRecord>();
            await foreach (var result in reader.ReadAsync(stream, context, TestCancellation))
                results.Add(result);
            AssertFailure(Assert.Single(results), ConfirmationRequired, 0, 0, fatal: true);
        }
        Assert.Equal(0, stream.BytesDelivered);
    }

    [Fact]
    public async Task ResolvesConfirmedLocalTimeAndOffsetAndValidatesInclusiveInterval()
    {
        var local = TimeZoneInfo.CreateCustomTimeZone("Synthetic", TimeSpan.FromHours(3), "Synthetic", "Synthetic");
        var start = new DateTimeOffset(2041, 5, 12, 7, 0, 0, TimeSpan.Zero);
        var context = new BinanceCsvContext(local, start, start.AddHours(2), BinanceCsvCoverage.Partial);
        var results = await ReadTextAsync(string.Join('\n', Header, Row(),
            Row(time: "2041-05-12T07:00:00Z"), Row(time: "2041-05-12T06:30:00-02:30"),
            Row(time: "2041-05-12T06:59:59Z"), Row(time: "2041-05-12 12:00:01"),
            Row(time: "2041-04-31 10:00:00"), Row(time: "12/05/2041 10:00:00"),
            Row(time: "2041-05-12T10:00:00+3:00"), Row(time: "2041-05-12T10:00:00+0300")), context);
        Assert.Equal(start, results[0].Movement!.OccurredAt);
        Assert.Equal(TimeSpan.FromHours(3), results[0].Movement!.OccurredAt.Offset);
        Assert.Equal(start, results[1].Movement!.OccurredAt);
        Assert.Equal(TimeSpan.Zero, results[1].Movement!.OccurredAt.Offset);
        Assert.Equal(context.IntervalEnd, results[2].Movement!.OccurredAt);
        Assert.Equal(TimeSpan.FromMinutes(-150), results[2].Movement!.OccurredAt.Offset);
        AssertFailure(results[3], TimestampOutsideInterval, 5, 5, field: BinanceCsvField.Time);
        AssertFailure(results[4], TimestampOutsideInterval, 6, 6, field: BinanceCsvField.Time);
        AssertFailure(results[5], InvalidTimestamp, 7, 7, field: BinanceCsvField.Time);
        AssertFailure(results[6], InvalidTimestamp, 8, 8, field: BinanceCsvField.Time);
        AssertFailure(results[7], InvalidTimestamp, 9, 9, field: BinanceCsvField.Time);
        AssertFailure(results[8], InvalidTimestamp, 10, 10, field: BinanceCsvField.Time);
    }

    [Fact]
    public async Task ReportsAmbiguousAndNonexistentWallTimes()
    {
        var two = new DateTime(1, 1, 1, 2, 0, 0);
        var adjustment = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2041, 1, 1), new DateTime(2041, 12, 31),
            TimeSpan.FromHours(1), TimeZoneInfo.TransitionTime.CreateFixedDateRule(two, 3, 1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(two, 10, 1));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Synthetic-DST", TimeSpan.Zero, "Synthetic", "Standard", "Daylight", [adjustment]);
        var results = await ReadTextAsync(string.Join('\n', Header, Row(time: "2041-03-01 02:30:00"),
            Row(time: "2041-10-01 01:30:00"), Row(time: "2041-10-01T01:30:00+01:00")), Context with { TimeZone = zone });
        AssertFailure(results[0], NonexistentLocalTime, 2, 2, field: BinanceCsvField.Time);
        AssertFailure(results[1], AmbiguousLocalTime, 3, 3, field: BinanceCsvField.Time);
        Assert.Equal(TimeSpan.FromHours(1), results[2].Movement!.OccurredAt.Offset);
    }

    [Theory]
    [InlineData("Spot", "Synthetic operation", ImportAccountScope.SpotEligible)]
    [InlineData("Spot", "Simple Earn Synthetic Interest", ImportAccountScope.PendingReview)]
    [InlineData("Funding", "Synthetic operation", ImportAccountScope.PendingReview)]
    [InlineData("Earn", "Synthetic operation", ImportAccountScope.PendingReview)]
    [InlineData("Unrecognized", "Synthetic operation", ImportAccountScope.PendingReview)]
    [InlineData("USD-M Futures", "Synthetic operation", ImportAccountScope.OutOfScope)]
    [InlineData("COIN-M Futures", "Synthetic operation", ImportAccountScope.OutOfScope)]
    public async Task PreservesRowsFromAllAccountScopes(string account, string operation, ImportAccountScope scope)
    {
        var result = Assert.Single(await ReadTextAsync(Header + "\n" + Row(account: account, operation: operation)));
        Assert.Equal(scope, result.Movement!.AccountScope);
        Assert.Equal(account, result.Movement.Account);
        Assert.Equal(operation, result.Movement.Operation);
    }

    [Fact]
    public async Task CountsFieldPayloadInUtf8BytesWithoutCountingEscapedSyntax()
    {
        string text = new string('ç', (BinanceCsvReader.MaxFieldBytes - 2) / 2) + "\"x";
        string escaped = "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal);
        var results = await ReadTextAsync(string.Join('\n', Header,
            Row(remark: escaped + "\""), Row(remark: escaped + "x\"")));
        Assert.Equal(text, results[0].Movement!.Remark);
        AssertFailure(results[1], FieldLimitExceeded, 3, 3, fatal: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BoundsFileAtExactByteLimitIncludingBom(bool extraByte)
    {
        using var stream = new MemoryStream(BinanceCsvReader.MaxFileBytes + 1);
        stream.Write(Encoding.UTF8.GetBytes("\uFEFF" + Header + "\n"));
        byte[] row = Encoding.UTF8.GetBytes(Row(remark: new string('x', BinanceCsvReader.MaxFieldBytes)) + "\n");
        int rows = (BinanceCsvReader.MaxFileBytes - (int)stream.Length) / row.Length;
        for (int i = 0; i < rows; i++)
            stream.Write(row);
        int padding = BinanceCsvReader.MaxFileBytes - (int)stream.Length;
        stream.Write(Encoding.UTF8.GetBytes(new string('\n', padding)));
        if (extraByte)
            stream.WriteByte((byte)'\n');
        stream.Position = 0;

        int number = 0;
        await foreach (var result in reader.ReadAsync(stream, Context, TestCancellation))
        {
            number++;
            if (number <= rows)
                Assert.NotNull(result.Movement);
            else
                AssertFailure(result, FileLimitExceeded, rows + 2, rows + 2 + padding, fatal: true);
        }
        Assert.Equal(rows + (extraByte ? 1 : 0), number);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CountsInvalidDataRecordsAndExcludesEmptyLinesFromRecordLimit(bool extraRecord)
    {
        using var stream = new MemoryStream();
        stream.Write(Encoding.UTF8.GetBytes(Header + "\n"));
        byte[] row = Encoding.UTF8.GetBytes(Row() + "\n");
        for (int i = 0; i < BinanceCsvReader.MaxRecords - 1; i++)
            stream.Write(row);
        stream.Write("\ninvalid\n\n"u8);
        if (extraRecord)
            stream.Write(row);
        stream.Position = 0;

        int number = 0;
        await foreach (var result in reader.ReadAsync(stream, Context, TestCancellation))
        {
            number++;
            if (number < BinanceCsvReader.MaxRecords)
                Assert.NotNull(result.Movement);
            else if (number == BinanceCsvReader.MaxRecords)
                AssertFailure(result, ColumnCountMismatch, number + 1, number + 2);
            else
                AssertFailure(result, RecordLimitExceeded, number + 1, number + 3, fatal: true);
        }
        Assert.Equal(BinanceCsvReader.MaxRecords + (extraRecord ? 1 : 0), number);
    }

    [Fact]
    public async Task SanitizesStreamIoFailureAfterYieldingCompletedRows()
    {
        using var stream = new FragmentedStream(Encoding.UTF8.GetBytes(Header + "\n" + Row() + "\n"), failAtEnd: true);
        var results = await ReadAllAsync(stream);
        Assert.NotNull(results[0].Movement);
        AssertFailure(results[1], StreamReadFailed, 3, 3, fatal: true);
        Assert.DoesNotContain("synthetic-path", results[1].ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancelsBeforeTheFirstReadWithoutOwningTheStream()
    {
        using var stream = new FragmentedStream(Encoding.UTF8.GetBytes(Header));
        using var tokenSource = new CancellationTokenSource();
        await tokenSource.CancelAsync();
        await using var results = reader.ReadAsync(stream, Context, tokenSource.Token).GetAsyncEnumerator(TestCancellation);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => results.MoveNextAsync().AsTask());
        Assert.Equal(0, stream.BytesDelivered);
        Assert.True(stream.CanRead);
    }

    [Fact]
    public async Task CancelsAReadInProgressViaEnumerationToken()
    {
        using var stream = new BlockingStream();
        using var tokenSource = new CancellationTokenSource();
        await using var results = reader.ReadAsync(stream, Context, TestCancellation).GetAsyncEnumerator(tokenSource.Token);
        var read = results.MoveNextAsync().AsTask();
        await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestCancellation);
        await tokenSource.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(5), TestCancellation));
        Assert.True(stream.CanRead);
    }

    [Fact]
    public async Task DoesNotReadTheRestOfTheStreamWhenConsumerStops()
    {
        byte[] input = Encoding.UTF8.GetBytes(Header + "\n" + Row() + "\n" + Row());
        using var stream = new FragmentedStream(input);
        await using (var results = reader.ReadAsync(stream, Context, TestCancellation).GetAsyncEnumerator(TestCancellation))
        {
            Assert.True(await results.MoveNextAsync());
            Assert.NotNull(results.Current.Movement);
        }
        Assert.InRange(stream.BytesDelivered, Header.Length + Row().Length + 2, input.Length - 1);
        Assert.True(stream.CanRead);
    }

    private static string Row(string time = Day, string account = "Spot", string operation = "Synthetic operation",
        string change = "1.25", string remark = "") => $"{SyntheticId},{time},{account},{operation},XTEST,{change},{remark}";

    private async Task<List<BinanceCsvRecord>> ReadTextAsync(string text, BinanceCsvContext? context = null)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        return await ReadAllAsync(stream, context);
    }

    private async Task<List<BinanceCsvRecord>> ReadAllAsync(Stream stream, BinanceCsvContext? context = null)
    {
        var results = new List<BinanceCsvRecord>();
        await foreach (var result in reader.ReadAsync(stream, context ?? Context, TestCancellation))
            results.Add(result);
        return results;
    }

    private static void AssertFailure(BinanceCsvRecord result, BinanceCsvIssue issue, int record, int line,
        bool fatal = false, BinanceCsvField? field = null)
    {
        Assert.Null(result.Movement);
        Assert.Equal(issue, result.Issue);
        Assert.Equal(record, result.RecordNumber);
        Assert.Equal(line, result.StartLine);
        Assert.Equal(fatal, result.IsFatal);
        Assert.Equal(field, result.Field);
    }

    private sealed class FragmentedStream(byte[] bytes, bool failAtEnd = false) : Stream
    {
        private bool disposed;
        public int BytesDelivered { get; private set; }
        public override bool CanRead => !disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (BytesDelivered == bytes.Length)
                return failAtEnd ? ValueTask.FromException<int>(new IOException("synthetic-path")) : ValueTask.FromResult(0);
            buffer.Span[0] = bytes[BytesDelivered++];
            return ValueTask.FromResult(1);
        }

        protected override void Dispose(bool disposing)
        {
            disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class BlockingStream : MemoryStream
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }
}
