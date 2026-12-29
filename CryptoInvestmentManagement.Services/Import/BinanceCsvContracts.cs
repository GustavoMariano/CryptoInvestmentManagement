using CryptoInvestmentManagement.Domain.Import;

namespace CryptoInvestmentManagement.Services.Import;

public enum BinanceCsvCoverage
{
    Unspecified,
    Partial,
    Unknown,
    CompleteForDeclaredScope
}

/// <summary>The caller's explicit confirmation of time zone, inclusive interval, and declared coverage.</summary>
public sealed record BinanceCsvContext(
    TimeZoneInfo TimeZone,
    DateTimeOffset IntervalStart,
    DateTimeOffset IntervalEnd,
    BinanceCsvCoverage Coverage);

public enum BinanceCsvIssue
{
    ConfirmationRequired,
    MissingHeader,
    InvalidHeader,
    DuplicateHeader,
    InvalidEncoding,
    MalformedCsv,
    FileLimitExceeded,
    FieldLimitExceeded,
    RecordLimitExceeded,
    ColumnCountMismatch,
    RequiredValueMissing,
    InvalidTimestamp,
    AmbiguousLocalTime,
    NonexistentLocalTime,
    TimestampOutsideInterval,
    InvalidDecimal,
    StreamReadFailed
}

public enum BinanceCsvField
{
    Time,
    Account,
    Operation,
    Coin,
    Change
}

/// <summary>One-based record and physical line. The header is record 1. Zero marks a file-level issue.</summary>
public sealed record BinanceCsvRecord(
    int RecordNumber,
    int StartLine,
    WalletMovement? Movement,
    BinanceCsvIssue? Issue = null,
    BinanceCsvField? Field = null,
    bool IsFatal = false)
{
    internal string? AccountHint { get; init; }
    internal string? AssetHint { get; init; }
    internal DateTimeOffset? TimeHint { get; init; }
    internal bool UsesExportClock { get; init; }
}
