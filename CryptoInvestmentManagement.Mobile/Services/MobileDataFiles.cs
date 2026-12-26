using System.Collections.Concurrent;

namespace CryptoInvestmentManagement.Mobile.Services;

internal enum DocumentDelivery { Canceled, Saved, Shared }

internal sealed class MobileDataFiles(MobileStorage storage)
{
    private readonly ConcurrentDictionary<string, byte> _active = new(StringComparer.Ordinal);
    private static readonly TimeSpan Retention = TimeSpan.FromDays(1);

    public TransferArtifact Create(string fileName)
    {
        var directory = Path.Combine(storage.Transfers, Guid.NewGuid().ToString("N"));
        _active.TryAdd(directory, 0);
        try
        {
            Directory.CreateDirectory(directory);
            return new TransferArtifact(directory, Path.Combine(directory, fileName), Release);
        }
        catch
        {
            _active.TryRemove(directory, out _);
            throw;
        }
    }

    public async Task<DocumentDelivery> SendAsync(TransferArtifact artifact,
        Func<string, CancellationToken, Task<DocumentDelivery>> deliver, CancellationToken cancellation = default)
    {
        var result = await deliver(artifact.Path, cancellation).ConfigureAwait(false);
        if (result == DocumentDelivery.Shared)
            artifact.Retain();
        return result;
    }

    public void Prune(DateTimeOffset now)
    {
        if (!Directory.Exists(storage.Transfers))
            return;
        foreach (var directory in Directory.EnumerateDirectories(storage.Transfers))
        {
            if (!_active.ContainsKey(directory) && now.UtcDateTime - Directory.GetLastWriteTimeUtc(directory) >= Retention)
                MobileStorage.DeleteOwnedTree(directory);
        }
    }

    private void Release(string directory, bool keep)
    {
        try
        {
            if (keep)
                Directory.SetLastWriteTimeUtc(directory, DateTime.UtcNow);
            else if (Directory.Exists(directory))
                MobileStorage.DeleteOwnedTree(directory);
        }
        finally { _active.TryRemove(directory, out _); }
    }
}

internal sealed class TransferArtifact(string directory, string path, Action<string, bool> release) : IDisposable
{
    private bool _retained;
    private int _disposed;
    public string Directory { get; } = directory;
    public string Path { get; } = path;

    public void Retain() => _retained = true;
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            release(Directory, _retained);
    }
}
