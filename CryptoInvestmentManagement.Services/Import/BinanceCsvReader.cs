using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Import;
using static CryptoInvestmentManagement.Services.Import.BinanceCsvIssue;

namespace CryptoInvestmentManagement.Services.Import;

public sealed class BinanceCsvReader
{
    public const int MaxFileBytes = 32 * 1024 * 1024;
    public const int MaxRecords = 100_000;
    public const int MaxFieldBytes = 64 * 1024;

    // The first five names are indexed by BinanceCsvField. User ID is validated as a column only.
    private static readonly string[] Header = ["Time", "Account", "Operation", "Coin", "Change", "Remark", "User ID"];
    private const int RemarkIndex = 5;

    /// <summary>
    /// Enumerates movements and diagnostics in source order. Stop using the results if a fatal
    /// diagnostic occurs. The caller owns the stream, which may be read ahead by one buffer.
    /// </summary>
    public IAsyncEnumerable<BinanceCsvRecord> ReadAsync(Stream source, CancellationToken cancellationToken = default) =>
        ReadCoreAsync(source, null, useExportClock: true, cancellationToken);

    public IAsyncEnumerable<BinanceCsvRecord> ReadAsync(Stream source, BinanceCsvContext? context,
        CancellationToken cancellationToken = default) => ReadCoreAsync(source, context, useExportClock: false, cancellationToken);

    private async IAsyncEnumerable<BinanceCsvRecord> ReadCoreAsync(
        Stream source, BinanceCsvContext? context, bool useExportClock,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (!useExportClock && (context?.TimeZone is null || context.IntervalStart > context.IntervalEnd ||
            context.Coverage is not (BinanceCsvCoverage.Partial or BinanceCsvCoverage.Unknown or
                BinanceCsvCoverage.CompleteForDeclaredScope)))
        {
            yield return new BinanceCsvRecord(0, 0, null, ConfirmationRequired, IsFatal: true);
            yield break;
        }

        var reader = new BinanceCsvRecordReader(source, cancellationToken);
        var (headerLine, width, indexes, headerIssue) = await ReadHeaderAsync(reader).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (headerIssue is { } issue)
        {
            yield return new BinanceCsvRecord(1, headerLine, null, issue, IsFatal: true);
            yield break;
        }

        var fields = new string[RemarkIndex + 1];
        void CaptureField(int column, string value)
        {
            int index = Array.IndexOf(indexes, column);
            if (index is >= 0 and <= RemarkIndex)
                fields[index] = value;
        }

        int recordNumber = 2;
        while (true)
        {
            int line = reader.Line;
            var (columns, readIssue) = await TryReadAsync(
                reader, CaptureField, recordLimitReached: recordNumber > MaxRecords + 1).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (readIssue is { } fatal)
            {
                yield return new BinanceCsvRecord(recordNumber, line, null, fatal, IsFatal: true);
                yield break;
            }

            if (columns is null)
                yield break;
            if (columns == 0)
                continue;

            yield return columns == width
                ? ParseMovement(fields, context, recordNumber, line)
                : new BinanceCsvRecord(recordNumber, line, null, ColumnCountMismatch);
            recordNumber++;
        }
    }

    private static async ValueTask<(int Line, int Width, int[] Indexes, BinanceCsvIssue? Issue)> ReadHeaderAsync(
        BinanceCsvRecordReader reader)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var indexes = new int[Header.Length];
        Array.Fill(indexes, -1);

        void CaptureHeader(int column, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new BinanceCsvRecordReader.CsvReadException(InvalidHeader);
            if (!names.Add(name))
                throw new BinanceCsvRecordReader.CsvReadException(DuplicateHeader);
            int index = Array.IndexOf(Header, name);
            if (index >= 0)
                indexes[index] = column;
        }

        bool initialize = true;
        while (true)
        {
            int line = reader.Line;
            var (columns, issue) = await TryReadAsync(reader, CaptureHeader, initialize: initialize).ConfigureAwait(false);
            if (issue is not null)
                return (line, 0, indexes, issue);
            if (columns is null)
                return (line, 0, indexes, MissingHeader);
            if (columns > 0)
                return (line, columns.Value, indexes, indexes.Contains(-1) ? InvalidHeader : null);
            initialize = false;
        }
    }

    private static async ValueTask<(int? Columns, BinanceCsvIssue? Issue)> TryReadAsync(
        BinanceCsvRecordReader reader, Action<int, string> acceptField,
        bool initialize = false, bool recordLimitReached = false)
    {
        try
        {
            if (initialize)
                await reader.InitializeAsync().ConfigureAwait(false);
            return (await reader.ReadAsync(acceptField, recordLimitReached).ConfigureAwait(false), null);
        }
        catch (BinanceCsvRecordReader.CsvReadException error) { return (null, error.Issue); }
        catch (DecoderFallbackException) { return (null, InvalidEncoding); }
        catch (IOException) { return (null, StreamReadFailed); }
    }

    private static BinanceCsvRecord ParseMovement(string[] fields, BinanceCsvContext? context, int recordNumber, int line)
    {
        string account = fields[(int)BinanceCsvField.Account];
        string asset = fields[(int)BinanceCsvField.Coin];
        string time = fields[(int)BinanceCsvField.Time];
        bool wallClock = context is null && time.Length == 19;
        // For an export without offsets the numeric timestamp is a key in the export's clock, independent of host zone.
        var timeIssue = ParseTime(time, context?.TimeZone ?? TimeZoneInfo.Utc, out var occurredAt);
        BinanceCsvRecord Error(BinanceCsvIssue issue, BinanceCsvField field) => new(recordNumber, line, null, issue, field)
        {
            AccountHint = account,
            AssetHint = asset,
            TimeHint = timeIssue is null ? occurredAt : null,
            UsesExportClock = wallClock
        };

        for (int i = 0; i < RemarkIndex; i++)
        {
            if (string.IsNullOrWhiteSpace(fields[i]))
                return Error(RequiredValueMissing, (BinanceCsvField)i);
        }

        if (timeIssue is { } issue)
            return Error(issue, BinanceCsvField.Time);
        if (context is not null && (occurredAt < context.IntervalStart || occurredAt > context.IntervalEnd))
            return Error(TimestampOutsideInterval, BinanceCsvField.Time);

        string changeText = fields[(int)BinanceCsvField.Change];
        if (!HasDecimalSyntax(changeText) || !DecimalInput.TryParse(changeText, CultureInfo.InvariantCulture, out var change))
            return Error(InvalidDecimal, BinanceCsvField.Change);

        string operation = fields[(int)BinanceCsvField.Operation];
        var scope = account switch
        {
            "USD-M Futures" or "COIN-M Futures" or "Futures" => ImportAccountScope.OutOfScope,
            "Spot" when !operation.StartsWith("Simple Earn ", StringComparison.Ordinal) => ImportAccountScope.SpotEligible,
            _ => ImportAccountScope.PendingReview
        };
        var movement = new WalletMovement(occurredAt, account, scope, operation,
            asset, change, changeText, fields[RemarkIndex]);
        return new BinanceCsvRecord(recordNumber, line, movement) { UsesExportClock = wallClock };
    }

    private static BinanceCsvIssue? ParseTime(string text, TimeZoneInfo zone, out DateTimeOffset time)
    {
        time = default;
        var culture = CultureInfo.InvariantCulture;
        // TryParseExact also accepts offsets without a colon or with a single-digit hour.
        if (text.Length == 25 && text[22] == ':' &&
            DateTimeOffset.TryParseExact(text, "yyyy-MM-dd'T'HH:mm:sszzz", culture, DateTimeStyles.None, out time))
            return null;
        if (text.Length == 20 && text[^1] == 'Z' &&
            DateTimeOffset.TryParseExact(text, "yyyy-MM-dd'T'HH:mm:ss'Z'", culture, DateTimeStyles.AssumeUniversal, out time))
            return null;

        if (text.Length != 19 ||
            !DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", culture, DateTimeStyles.None, out var wallTime))
            return InvalidTimestamp;
        if (zone.IsInvalidTime(wallTime))
            return NonexistentLocalTime;
        if (zone.IsAmbiguousTime(wallTime))
            return AmbiguousLocalTime;
        try
        {
            time = new DateTimeOffset(wallTime, zone.GetUtcOffset(wallTime));
            return null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return InvalidTimestamp;
        }
    }

    private static bool HasDecimalSyntax(ReadOnlySpan<char> text)
    {
        if (text[0] is '+' or '-')
            text = text[1..];
        int point = text.IndexOf('.');
        return point < 0 ? IsDigits(text) : IsDigits(text[..point]) && IsDigits(text[(point + 1)..]);
    }

    private static bool IsDigits(ReadOnlySpan<char> text) =>
        !text.IsEmpty && text.IndexOfAnyExceptInRange('0', '9') < 0;
}
