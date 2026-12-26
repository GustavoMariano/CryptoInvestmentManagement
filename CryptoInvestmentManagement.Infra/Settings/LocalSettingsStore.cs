using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CryptoInvestmentManagement.Infra.Files;

namespace CryptoInvestmentManagement.Infra.Settings;

public enum DesktopTheme { Dark, Light }

public sealed record LocalSettings(bool AutoRefreshEnabled = true, int AutoRefreshMinutes = 5,
    bool PortfolioHistoryEnabled = false)
{
    public const string EnglishLanguage = "en-US";
    public const string BrazilianPortugueseLanguage = "pt-BR";

    public static IReadOnlyList<int> RefreshIntervals { get; } = Array.AsReadOnly(new[] { 5, 15, 30 });

    public DesktopTheme Theme { get; init; } = DesktopTheme.Dark;
    public string Language { get; init; } = EnglishLanguage;
    public bool IsSidebarExpanded { get; init; } = true;
}

public enum SettingsLoadState { Loaded, Missing, Invalid, Unsupported, Unavailable }

public sealed record SettingsLoadResult(LocalSettings Settings, SettingsLoadState State, Exception? Cause = null);

public sealed class LocalSettingsStore(string path)
{
    private const int CurrentVersion = 1;
    private const long MaximumBytes = 16 * 1024;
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
            return ReadDesktopPreferences(root, new LocalSettings(enabled.GetBoolean(), minutes, historyEnabled));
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
        Validate(settings);
        Update(_ => settings);
    }

    /// <summary>Applies a change to the latest settings under the same lock used for the atomic write.</summary>
    public LocalSettings Update(Func<LocalSettings, LocalSettings> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        return WithWriteLock(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var current = Load();
            if (current.State == SettingsLoadState.Unsupported)
                throw new InvalidDataException("This settings version is newer than the application supports.");
            if (current.State == SettingsLoadState.Unavailable)
                throw new IOException("The existing settings file could not be checked.", current.Cause);

            var settings = update(current.Settings);
            Validate(settings);
            AtomicFile.Write(_path, stream => WriteSettings(stream, settings), overwrite: true);
            return settings;
        });
    }

    private static void WriteSettings(Stream stream, LocalSettings settings)
    {
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteNumber("version", CurrentVersion);
        writer.WriteBoolean("autoRefreshEnabled", settings.AutoRefreshEnabled);
        writer.WriteNumber("autoRefreshMinutes", settings.AutoRefreshMinutes);
        writer.WriteBoolean("portfolioHistoryEnabled", settings.PortfolioHistoryEnabled);
        writer.WriteString("theme", settings.Theme == DesktopTheme.Dark ? "dark" : "light");
        writer.WriteString("language", settings.Language);
        writer.WriteBoolean("isSidebarExpanded", settings.IsSidebarExpanded);
        writer.WriteEndObject();
    }

    private static SettingsLoadResult ReadDesktopPreferences(JsonElement root, LocalSettings settings)
    {
        var theme = root.TryGetProperty("theme", out var themeField) ? ReadTheme(themeField) : settings.Theme;
        var language = root.TryGetProperty("language", out var languageField) ? ReadLanguage(languageField) : settings.Language;
        var sidebarExpanded = root.TryGetProperty("isSidebarExpanded", out var sidebarField)
            ? sidebarField.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => (bool?)null }
            : settings.IsSidebarExpanded;

        // The new preferences are optional in version 1. Invalid desktop values must not affect existing preferences.
        var result = settings with
        {
            Theme = theme ?? settings.Theme,
            Language = language ?? settings.Language,
            IsSidebarExpanded = sidebarExpanded ?? settings.IsSidebarExpanded
        };
        if (theme is null || language is null || sidebarExpanded is null)
            return new SettingsLoadResult(result, SettingsLoadState.Invalid,
                new InvalidDataException("One or more desktop preferences are invalid."));

        return new SettingsLoadResult(result, SettingsLoadState.Loaded);
    }

    private static DesktopTheme? ReadTheme(JsonElement field) => field.ValueKind == JsonValueKind.String
        ? field.GetString() switch { "dark" => DesktopTheme.Dark, "light" => DesktopTheme.Light, _ => null }
        : null;

    private static string? ReadLanguage(JsonElement field)
    {
        var language = field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        return IsSupportedLanguage(language) ? language : null;
    }

    private static bool IsSupportedLanguage(string? language) =>
        language is LocalSettings.EnglishLanguage or LocalSettings.BrazilianPortugueseLanguage;

    private static void Validate(LocalSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!LocalSettings.RefreshIntervals.Contains(settings.AutoRefreshMinutes))
            throw new ArgumentOutOfRangeException(nameof(settings), "Choose a 5, 15, or 30 minute interval.");
        if (!Enum.IsDefined(settings.Theme))
            throw new ArgumentOutOfRangeException(nameof(settings), "Choose the light or dark theme.");
        if (!IsSupportedLanguage(settings.Language))
            throw new ArgumentOutOfRangeException(nameof(settings), "Choose a supported interface language.");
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

}
