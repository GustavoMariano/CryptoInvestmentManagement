namespace CryptoInvestmentManagement.Services.Import;

// The caller owns the input stream. This wrapper verifies the file limit even if parsing ends early.
internal sealed class ImportSourceStream(Stream source) : Stream
{
    private int count;
    private bool eof;
    private bool readFailed;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int capacity = Math.Min(buffer.Length, BinanceCsvReader.MaxFileBytes + 1 - count);
        if (capacity == 0 || eof)
            return 0;
        int read;
        try
        {
            read = await source.ReadAsync(buffer[..capacity], cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            readFailed = true;
            throw;
        }
        count += read;
        eof = read == 0;
        return read;
    }

    internal async Task FinishAsync(CancellationToken token)
    {
        if (readFailed)
            throw new InvalidDataException("The complete import source could not be read.");
        if (!eof && count <= BinanceCsvReader.MaxFileBytes)
        {
            var buffer = new byte[8192];
            while (!eof && count <= BinanceCsvReader.MaxFileBytes)
                await ReadAsync(buffer, token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        if (count > BinanceCsvReader.MaxFileBytes)
            throw new InvalidDataException("The import source exceeds the file limit.");
    }

    public override bool CanRead => source.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Flush() => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
