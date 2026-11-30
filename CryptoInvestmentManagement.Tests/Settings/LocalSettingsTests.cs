using System.Text.Json;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Services.Diagnostics;
using CryptoInvestmentManagement.Tests.Storage;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Settings;

public sealed class LocalSettingsTests
{
    [Fact]
    public void MissingFileLoadsDefaultsWithoutCreatingIt()
    {
        using var files = new TemporaryWallet();
        var path = files.PathFor("settings.json");
        var result = new LocalSettingsStore(path).Load();
        Assert.Equal(SettingsLoadState.Missing, result.State);
        Assert.Equal(new LocalSettings(true, 5), result.Settings);
        Assert.Equal(DesktopTheme.Dark, result.Settings.Theme);
        Assert.Equal(LocalSettings.EnglishLanguage, result.Settings.Language);
        Assert.True(result.Settings.IsSidebarExpanded);
        Assert.Equal([5, 15, 30], LocalSettings.RefreshIntervals);
        Assert.Null(result.Cause);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(false, 5)]
    [InlineData(true, 15)]
    [InlineData(false, 30)]
    public void PreferencesPersistAcrossStoreInstancesWithOnlySupportedFields(bool enabled, int minutes)
    {
        using var files = new TemporaryWallet();
        var path = files.PathFor("settings.json");
        var store = new LocalSettingsStore(path);
        store.Save(new LocalSettings());
        store.Save(new LocalSettings(enabled, minutes));

        var reopened = new LocalSettingsStore(path).Load();
        Assert.Equal(SettingsLoadState.Loaded, reopened.State);
        Assert.Equal(new LocalSettings(enabled, minutes), reopened.Settings);
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(1, json.RootElement.GetProperty("version").GetInt32());
        Assert.False(json.RootElement.GetProperty("portfolioHistoryEnabled").GetBoolean());
        Assert.Equal(new[] { "autoRefreshEnabled", "autoRefreshMinutes", "isSidebarExpanded", "language",
                "portfolioHistoryEnabled", "theme", "version" },
            json.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Empty(files.StagingFiles);
    }

    [Fact]
    public void EarlierVersionOneFilesPreserveExistingValuesAndLoadDefaultDesktopPreferences()
    {
        using var files = new TemporaryWallet();
        var path = files.PathFor("settings.json");
        var content = """{"version":1,"autoRefreshEnabled":false,"autoRefreshMinutes":30,"portfolioHistoryEnabled":true}""";
        File.WriteAllText(path, content);

        var result = new LocalSettingsStore(path).Load();

        Assert.Equal(SettingsLoadState.Loaded, result.State);
        Assert.Equal(new LocalSettings(false, 30, true), result.Settings);
        Assert.Equal(content, File.ReadAllText(path));
    }

    [Fact]
    public void DesktopAndLegacyPreferencesRoundTripTogether()
    {
        using var files = new TemporaryWallet();
        var path = files.PathFor("settings.json");
        var store = new LocalSettingsStore(path);
        var desktop = new LocalSettings(false, 30, true) with
        {
            Theme = DesktopTheme.Light,
            Language = LocalSettings.BrazilianPortugueseLanguage,
            IsSidebarExpanded = false
        };

        store.Save(desktop);

        var loaded = new LocalSettingsStore(path).Load();
        Assert.Equal(SettingsLoadState.Loaded, loaded.State);
        Assert.Equal(desktop, loaded.Settings);
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal("light", json.RootElement.GetProperty("theme").GetString());
        Assert.Equal("pt-BR", json.RootElement.GetProperty("language").GetString());
        Assert.False(json.RootElement.GetProperty("isSidebarExpanded").GetBoolean());
        Assert.Empty(files.StagingFiles);
    }

    [Theory]
    [InlineData("\"high-contrast\",\"language\":\"pt-BR\",\"isSidebarExpanded\":false", DesktopTheme.Dark, "pt-BR", false)]
    [InlineData("\"light\",\"language\":\"fr-FR\",\"isSidebarExpanded\":false", DesktopTheme.Light, "en-US", false)]
    [InlineData("\"light\",\"language\":\"pt-BR\",\"isSidebarExpanded\":null", DesktopTheme.Light, "pt-BR", true)]
    [InlineData("4,\"language\":[],\"isSidebarExpanded\":\"false\"", DesktopTheme.Dark, "en-US", true)]
    public void InvalidDesktopPreferencesRecoverIndividually(string desktopValues, DesktopTheme theme, string language, bool expanded)
    {
        using var files = new TemporaryWallet();
        var path = files.PathFor("settings.json");
        var content = $$"""{"version":1,"autoRefreshEnabled":false,"autoRefreshMinutes":30,"portfolioHistoryEnabled":true,"theme":{{desktopValues}}}""";
        File.WriteAllText(path, content);
        var store = new LocalSettingsStore(path);

        var result = store.Load();

        Assert.Equal(SettingsLoadState.Invalid, result.State);
        Assert.IsType<InvalidDataException>(result.Cause);
        var recovered = new LocalSettings(false, 30, true) { Theme = theme, Language = language, IsSidebarExpanded = expanded };
        Assert.Equal(recovered, result.Settings);
        Assert.Equal(content, File.ReadAllText(path));

        Assert.Equal(recovered, store.Update(current => current));
        Assert.Equal(SettingsLoadState.Loaded, store.Load().State);
    }

    [Theory]
    [InlineData((DesktopTheme)18, "en-US")]
    [InlineData(DesktopTheme.Dark, "fr-FR")]
    [InlineData(DesktopTheme.Dark, null)]
    public void InvalidDesktopWritesKeepThePreviousDocument(DesktopTheme theme, string? language)
    {
        using var files = new TemporaryWallet();
        var path = files.PathFor("settings.json");
        var store = new LocalSettingsStore(path);
        store.Save(new LocalSettings(false, 30));
        var before = TemporaryWallet.Fingerprint(path);

        Assert.Throws<ArgumentOutOfRangeException>(() => store.Update(current => current with { Theme = theme, Language = language! }));

        Assert.Equal(before, TemporaryWallet.Fingerprint(path));
        Assert.Empty(files.StagingFiles);
    }

    [Fact]
    public async Task ConcurrentDesktopAndLegacyUpdatesKeepBothSetsOfChanges()
    {
        using var files = new TemporaryWallet();
        var path = files.PathFor("settings.json");
        var store = new LocalSettingsStore(path);
        var token = TestContext.Current.CancellationToken;

        await Task.WhenAll(
            Task.Run(() => store.Update(current => current with { Theme = DesktopTheme.Light }), token),
            Task.Run(() => new LocalSettingsStore(path).Update(current => current with
            {
                AutoRefreshEnabled = false,
                AutoRefreshMinutes = 15,
                PortfolioHistoryEnabled = true
            }), token),
            Task.Run(() => new LocalSettingsStore(path).Update(current => current with
            {
                Language = LocalSettings.BrazilianPortugueseLanguage,
                IsSidebarExpanded = false
            }), token));

        Assert.Equal(new LocalSettings(false, 15, true)
        {
            Theme = DesktopTheme.Light,
            Language = LocalSettings.BrazilianPortugueseLanguage,
            IsSidebarExpanded = false
        }, store.Load().Settings);
        Assert.Empty(files.StagingFiles);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"version":0,"autoRefreshEnabled":true,"autoRefreshMinutes":5}""")]
    [InlineData("""{"version":1,"autoRefreshMinutes":5}""")]
    [InlineData("""{"version":1,"autoRefreshEnabled":true,"autoRefreshMinutes":7}""")]
    [InlineData("""{"version":1,"autoRefreshEnabled":true,"autoRefreshMinutes":"15"}""")]
    public void InvalidJsonOrPreferencesUseDefaultsAndCanBeReplacedByAnExplicitSave(string content)
    {
        using var files = new TemporaryWallet();
        var path = files.PathFor("settings.json");
        File.WriteAllText(path, content);
        var store = new LocalSettingsStore(path);
        var result = store.Load();

        Assert.Equal(SettingsLoadState.Invalid, result.State);
        Assert.Equal(new LocalSettings(), result.Settings);
        Assert.NotNull(result.Cause);
        Assert.Equal(content, File.ReadAllText(path));
        Assert.Equal(OperationError.InvalidData, OperationFailure.FromException(result.Cause).Kind);

        store.Save(new LocalSettings(true, 30));
        Assert.Equal(new LocalSettings(true, 30), new LocalSettingsStore(path).Load().Settings);
        Assert.Empty(files.StagingFiles);
    }

    [Theory]
    [InlineData("""{"version":2,"autoRefreshEnabled":false,"autoRefreshMinutes":15,"extra":[]}""")]
    [InlineData("""{"version":2,"autoRefreshEnabled":{"schedule":"daily"},"autoRefreshMinutes":{}}""")]
    public void FutureSettingsVersionIsPreservedAfterBothLoadAndAttemptedSave(string content)
    {
        using var files = new TemporaryWallet();
        var path = files.PathFor("settings.json");
        File.WriteAllText(path, content);
        var store = new LocalSettingsStore(path);
        var before = TemporaryWallet.Fingerprint(path);

        var result = store.Load();
        Assert.Equal(SettingsLoadState.Unsupported, result.State);
        Assert.Equal(new LocalSettings(), result.Settings);
        Assert.Throws<InvalidDataException>(() => store.Save(new LocalSettings(false, 15)));
        Assert.Throws<InvalidDataException>(() => store.Update(current => current with { Theme = DesktopTheme.Light }));
        Assert.Equal(before, TemporaryWallet.Fingerprint(path));
        Assert.Empty(files.StagingFiles);
    }

    [Fact]
    public void LargerOrUnsupportedInputsLeaveExistingSettingsInPlace()
    {
        using var files = new TemporaryWallet();
        var path = files.PathFor("settings.json");
        File.WriteAllText(path, new string('x', 17 * 1024));
        var store = new LocalSettingsStore(path);
        Assert.Equal(SettingsLoadState.Invalid, store.Load().State);
        var before = TemporaryWallet.Fingerprint(path);
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Save(new LocalSettings(true, 1)));
        Assert.Throws<ArgumentException>(() => new LocalSettingsStore("relative.json"));
        Assert.Equal(before, TemporaryWallet.Fingerprint(path));
    }

    [Fact]
    public void LockedSettingsSurfaceTheCauseAndStayIntact()
    {
        using var files = new TemporaryWallet();
        var path = files.PathFor("settings.json");
        var store = new LocalSettingsStore(path);
        store.Save(new LocalSettings(false, 30));
        var before = TemporaryWallet.Fingerprint(path);

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = store.Load();
            Assert.Equal(SettingsLoadState.Unavailable, result.State);
            Assert.IsAssignableFrom<IOException>(result.Cause);
            var error = Assert.Throws<IOException>(() => store.Save(new LocalSettings(true, 15)));
            Assert.IsAssignableFrom<IOException>(error.InnerException);
        }

        Assert.Equal(before, TemporaryWallet.Fingerprint(path));
        Assert.Equal(new LocalSettings(false, 30), store.Load().Settings);
        Assert.Empty(files.StagingFiles);
    }
}
