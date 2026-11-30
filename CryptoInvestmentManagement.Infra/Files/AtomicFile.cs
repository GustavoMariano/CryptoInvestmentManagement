namespace CryptoInvestmentManagement.Infra.Files;

public sealed class DestinationExistsException(Exception? cause = null)
    : IOException("Choose a destination that does not already exist.", cause);

public static class AtomicFile
{
    public static void Write(string path, Action<Stream> write, bool overwrite = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(write);
        if (!Path.IsPathFullyQualified(path) || Path.GetFileName(path).Length == 0)
            throw new ArgumentException("Choose an absolute file path.", nameof(path));

        path = Path.GetFullPath(path);
        if (!overwrite && Exists(path))
            throw new DestinationExistsException();

        var staging = Path.Combine(Path.GetDirectoryName(path)!, $".cim-{Guid.NewGuid():N}.partial");
        var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            using (stream)
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            try
            {
                File.Move(staging, path, overwrite);
            }
            catch (IOException error) when (!overwrite && Exists(path))
            {
                throw new DestinationExistsException(error);
            }
        }
        catch (Exception error)
        {
            try
            {
                File.Delete(staging);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                error.Data["TemporaryFileCleanup"] = cleanup;
            }

            throw;
        }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
}
