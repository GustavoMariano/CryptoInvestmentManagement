using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CryptoInvestmentManagement.Infra.Files;

namespace CryptoInvestmentManagement.Infra.Settings;

public sealed record LocalSettings(bool AutoRefreshEnabled = true, int AutoRefreshMinutes = 5,
    bool PortfolioHistoryEnabled = false)
{
    public static IReadOnlyList<int> RefreshIntervals { get; } = Array.AsReadOnly(new[] { 5, 15, 30 });
}

public enum SettingsLoadState { Loaded, Missing, Invalid, Unsupported, Unavailable }

public sealed record SettingsLoadResult(LocalSettings Settings, SettingsLoadState State, Exception? Cause = null);

public sealed class LocalSettingsStore(string path)
{
    private const int CurrentVersion = 1;
    private const long MaximumBytes = 16 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true
    };
    private readonly string _path = Path.IsPathFullyQualified(path) && Path.GetFileName(path).Length > 0
        ? Path.GetFullPath(path) : throw new ArgumentException("Choose an absolute settings file path.", nameof(path));

    public SettingsLoadResult Load()
    {
        try
        {
            RequireRegularFile();
            using var file = File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length > MaximumBytes)
                throw new InvalidDataException("The settings file exceeds the supported size.");

            using var json = JsonDocument.Parse(file);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var versionField) ||
                versionField.ValueKind != JsonValueKind.Number || !versionField.TryGetInt32(out var version) || version < 1)
                throw new InvalidDataException("The settings version is missing or invalid.");
            if (version != CurrentVersion)
                return new SettingsLoadResult(new LocalSettings(), SettingsLoadState.Unsupported);
            if (!root.TryGetProperty("autoRefreshEnabled", out var enabled) ||
                enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                !root.TryGetProperty("autoRefreshMinutes", out var minutesField) ||
                minutesField.ValueKind != JsonValueKind.Number || !minutesField.TryGetInt32(out var minutes) ||
                !LocalSettings.RefreshIntervals.Contains(minutes))
                throw new InvalidDataException("The auto-refresh preference is missing or invalid.");

            var historyEnabled = false;
            if (root.TryGetProperty("portfolioHistoryEnabled", out var history))
            {
                if (history.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidDataException("The portfolio history preference is invalid.");
                historyEnabled = history.GetBoolean();
            }
            return new SettingsLoadResult(new LocalSettings(enabled.GetBoolean(), minutes, historyEnabled), SettingsLoadState.Loaded);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new SettingsLoadResult(new LocalSettings(), SettingsLoadState.Missing);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            return new SettingsLoadResult(new LocalSettings(), SettingsLoadState.Invalid, error);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new SettingsLoadResult(new LocalSettings(), SettingsLoadState.Unavailable, error);
        }
    }

    public void Save(LocalSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!LocalSettings.RefreshIntervals.Contains(settings.AutoRefreshMinutes))
            throw new ArgumentOutOfRangeException(nameof(settings), "Choose a 5, 15, or 30 minute interval.");

        WithWriteLock(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var current = Load();
            if (current.State == SettingsLoadState.Unsupported)
                throw new InvalidDataException("This settings version is newer than the application supports.");
            if (current.State == SettingsLoadState.Unavailable)
                throw new IOException("The existing settings file could not be checked.", current.Cause);

            AtomicFile.Write(_path, stream => JsonSerializer.Serialize(stream,
                new SettingsDocument(CurrentVersion, settings.AutoRefreshEnabled, settings.AutoRefreshMinutes,
                    settings.PortfolioHistoryEnabled), JsonOptions), overwrite: true);
            return true;
        });
    }

    /// <summary>Serializes the final opt-in check and synchronous recording with preference changes.</summary>
    public T WhileHistoryEnabled<T>(Func<T> record, T disabled) =>
        WithWriteLock(() => Load().Settings.PortfolioHistoryEnabled ? record() : disabled);

    private T WithWriteLock<T>(Func<T> action)
    {
        var identity = OperatingSystem.IsWindows() ? _path.ToUpperInvariant() : _path;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        using var mutex = new Mutex(initiallyOwned: false, "CimSettings-" + key);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(5)))
                throw new IOException("Settings are in use.");
        }
        catch (AbandonedMutexException)
        {
            // The lock is now owned and atomic replacement keeps the previous or new settings document.
        }

        try { return action(); }
        finally { mutex.ReleaseMutex(); }
    }

    private void RequireRegularFile()
    {
        if ((File.GetAttributes(_path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("Choose a regular settings file.");
    }

    private sealed record SettingsDocument(int Version, bool AutoRefreshEnabled, int AutoRefreshMinutes, bool PortfolioHistoryEnabled);
}
