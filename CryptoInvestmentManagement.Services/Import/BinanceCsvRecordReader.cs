using System.Text;

namespace CryptoInvestmentManagement.Services.Import;

internal sealed class BinanceCsvRecordReader(Stream source, CancellationToken cancellationToken)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly byte[] buffer = new byte[8192];
    private readonly byte[] field = new byte[BinanceCsvReader.MaxFieldBytes];
    private int bytesRead;
    private int cursor;
    private int buffered;
    private bool endOfStream;

    public int Line { get; private set; } = 1;

    private enum FieldState { Start, Unquoted, Quoted, AfterQuote }

    public async ValueTask InitializeAsync()
    {
        // A short read may split the BOM across multiple calls, including on provider streams.
        while (buffered < 3 && !endOfStream)
            buffered += await FillAsync(buffered).ConfigureAwait(false);

        if (buffered >= 3 && buffer.AsSpan(0, 3).SequenceEqual("\uFEFF"u8))
            cursor = 3;
    }

    // Null indicates EOF, zero indicates an empty physical line.
    public async ValueTask<int?> ReadAsync(Action<int, string> acceptField, bool recordLimitReached)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int column = 0;
        int length = 0;
        var state = FieldState.Start;

        while (true)
        {
            int next = await NextAsync().ConfigureAwait(false);
            if (next == 0)
                throw new CsvReadException(BinanceCsvIssue.InvalidEncoding);

            if (state == FieldState.Quoted)
            {
                if (next < 0)
                    throw new CsvReadException(BinanceCsvIssue.MalformedCsv);
                if (next == '"')
                {
                    state = FieldState.AfterQuote;
                    continue;
                }
                if (next == '\n')
                    Line++;
                Append(next, ref length);
                continue;
            }

            if (next is '\r' or '\n' or -1)
            {
                if (next == '\r' && await NextAsync().ConfigureAwait(false) != '\n')
                    throw new CsvReadException(BinanceCsvIssue.MalformedCsv);
                if (next >= 0)
                    Line++;
                if (column == 0 && state == FieldState.Start)
                    return next < 0 ? null : 0;
                acceptField(column, Utf8.GetString(field, 0, length));
                return column + 1;
            }

            if (recordLimitReached)
                throw new CsvReadException(BinanceCsvIssue.RecordLimitExceeded);

            if (next == ',')
            {
                acceptField(column++, Utf8.GetString(field, 0, length));
                length = 0;
                state = FieldState.Start;
                continue;
            }

            if (next == '"')
            {
                if (state == FieldState.Unquoted)
                    throw new CsvReadException(BinanceCsvIssue.MalformedCsv);
                if (state == FieldState.AfterQuote)
                    Append(next, ref length);
                state = FieldState.Quoted;
                continue;
            }

            if (state == FieldState.AfterQuote)
                throw new CsvReadException(BinanceCsvIssue.MalformedCsv);
            Append(next, ref length);
            state = FieldState.Unquoted;
        }
    }

    private void Append(int value, ref int length)
    {
        if (length == field.Length)
            throw new CsvReadException(BinanceCsvIssue.FieldLimitExceeded);
        field[length++] = (byte)value;
    }

    private ValueTask<int> NextAsync() =>
        cursor < buffered ? ValueTask.FromResult((int)buffer[cursor++]) : RefillAsync();

    private async ValueTask<int> RefillAsync()
    {
        buffered = await FillAsync(0).ConfigureAwait(false);
        cursor = 0;
        return buffered == 0 ? -1 : buffer[cursor++];
    }

    private async ValueTask<int> FillAsync(int start)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (endOfStream)
            return 0;

        int remaining = BinanceCsvReader.MaxFileBytes - bytesRead;
        int count = Math.Min(buffer.Length - start, Math.Max(1, remaining));
        int read = await source.ReadAsync(buffer.AsMemory(start, count), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (read > remaining)
            throw new CsvReadException(BinanceCsvIssue.FileLimitExceeded);

        bytesRead += read;
        endOfStream = read == 0;
        return read;
    }

    internal sealed class CsvReadException(BinanceCsvIssue issue) : Exception
    {
        public BinanceCsvIssue Issue { get; } = issue;
    }
}
