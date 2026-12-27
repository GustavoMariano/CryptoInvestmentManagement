using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Mobile.Diagnostics;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Mobile.ViewModels;
using CryptoInvestmentManagement.Mobile.Views;
using CryptoInvestmentManagement.Services.Import;
using LiveChartsCore.Defaults;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Maui;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace CryptoInvestmentManagement.Mobile;

public sealed class DiagnosticPage : ContentPage
{
    private static readonly SKColor[] SeriesColors = [new(17, 118, 112), new(73, 94, 178)];
    private readonly PocRunner _runner;
    private readonly MobileStorage _storage;
    private readonly Dictionary<string, Label> _results = new(StringComparer.Ordinal);
    private readonly Label _summary = new() { Text = "NOT RUN · Automated checks", FontAttributes = FontAttributes.Bold };
    private readonly Label _lifecycle = new() { Text = "NOT RUN · Reopening previous run" };
    private readonly Label _fileStatus = new() { Text = "NOT RUN · Native file transfer" };
    private readonly Label _publicStatus = new() { Text = "NOT RUN · Public Binance check" };
    private readonly Label _chartStatus = new() { Text = "NOT RUN · Chart rendering" };
    private readonly Button _run = new() { Text = "Run synthetic checks", AutomationId = "RunSyntheticChecks" };
    private readonly VerticalStackLayout _charts = new() { Spacing = 13 };
    private PocRun? _lastRun;
    private CancellationTokenSource? _foregroundWork;
    private bool _foreground = true;
    private bool _busy;
    private ForegroundCycle? _visualCycle;
    private MobileServices? _visualServices;

    internal DiagnosticPage(MobileStorage storage)
    {
        _storage = storage;
        _runner = new PocRunner(storage.Root);
        var content = new VerticalStackLayout { Padding = new Thickness(20, 36, 20, 28), Spacing = 13 };
        content.Children.Add(new Label { Text = "CIM Mobile POC", FontSize = 28, FontAttributes = FontAttributes.Bold });
        content.Children.Add(new Label
        {
            Text = $"{DeviceInfo.Current.Platform} {DeviceInfo.Current.VersionString} · {RuntimeInformation.FrameworkDescription} " +
                $"· {RuntimeInformation.ProcessArchitecture}\n{BuildConfiguration} · {RuntimeInformation.RuntimeIdentifier}",
            FontSize = 14
        });
        _run.Clicked += async (_, _) => await ExecuteAsync();
        content.Children.Add(_run);
        content.Children.Add(_summary);
        content.Children.Add(_lifecycle);
        content.Children.Add(ActionButton("Import UI · pt-BR", () => OpenImportVisualAsync("pt-BR"), "SyntheticImportPt"));
        content.Children.Add(ActionButton("Import UI · en-US", () => OpenImportVisualAsync("en-US"), "SyntheticImportEn"));
        content.Children.Add(ActionButton("Manual quote UI", OpenManualVisualAsync, "SyntheticManual"));
        foreach (var name in PocRunner.CheckNames)
        {
            var row = new Label { Text = $"NOT RUN · {name}", FontSize = 14 };
            _results.Add(name, row);
            content.Children.Add(row);
        }
        content.Children.Add(_chartStatus);
        content.Children.Add(_charts);
        content.Children.Add(ActionButton("Import synthetic backup", ImportAsync, "ImportSyntheticBackup"));
        content.Children.Add(ActionButton("Share synthetic backup", () => ShareAsync(_lastRun?.Paths.Backup), "ShareSyntheticBackup"));
        content.Children.Add(ActionButton("Share CSV", () => ShareAsync(_lastRun?.Paths.Csv)));
        content.Children.Add(ActionButton("Share XLSX", () => ShareAsync(_lastRun?.Paths.Xlsx)));
        content.Children.Add(_fileStatus);
        content.Children.Add(ActionButton("Check public Binance", ProbePublicMarketAsync, "ProbePublicMarket"));
        content.Children.Add(_publicStatus);
        Content = new ScrollView { Content = content };
    }

    internal void SetForeground(bool active)
    {
        _foreground = active;
        if (!active)
        {
            _foregroundWork?.Cancel();
            _visualCycle?.Stop();
        }
        else
            _visualCycle?.Start();
        _run.IsEnabled = active && !_busy;
    }

    private async Task OpenImportVisualAsync(string language)
    {
        if (_visualCycle is not null)
            await _visualCycle.DisposeAsync();
        _visualServices?.Dispose();
        var services = _visualServices = new MobileServices(new MobileStorage(
            Path.Combine(_storage.Root, "visual-" + Guid.NewGuid().ToString("N")), diagnostics: true));
        SQLitePCL.Batteries_V2.Init();
        services.Wallet.InitializeNew();
        services.Coins.InsertCoin(new Coin(0, "SYNX", 1m, 9m, 0m));
        var preferences = new MobilePreferences();
        var settings = new LocalSettings(AutoRefreshEnabled: false)
        {
            Language = language, Theme = language == "pt-BR" ? DesktopTheme.Dark : DesktopTheme.Light
        };
        services.Settings.Save(settings);
        preferences.Initialize(settings);
        Application.Current!.UserAppTheme = language == "pt-BR" ? AppTheme.Dark : AppTheme.Light;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _visualCycle = new ForegroundCycle(token => services.RunForegroundAsync(_ => { }, snapshot =>
        {
            if (snapshot is not null)
                ready.TrySetResult();
        }, token), error => ready.TrySetException(error));
        _visualCycle.Start();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var view = new BinanceImportPage(preferences, services);
        var csv = Encoding.UTF8.GetBytes("User ID,Time,Account,Operation,Coin,Change,Remark\n" +
            "synthetic,2048-01-01 10:00:00,Spot,Deposit,NEW,2,\n" +
            "synthetic,2048-01-01 10:00:01,Spot,Withdraw,SYNX,-1,");
        view.Model.SelectDocument("binance-synthetic.csv", () => Task.FromResult<Stream>(new MemoryStream(csv)));
        view.Model.Zone = TimeZoneInfo.Utc;
        view.Model.StartText = "2048-01-01 00:00:00";
        view.Model.EndText = "2048-01-02 00:00:00";
        view.Model.Coverage = view.Model.Coverages.First(option => option.Value == BinanceCsvCoverage.Partial);
        view.Model.Fields.Openings.Add(new() { Asset = "NEW", FromInception = true, CoverageSource = "synthetic interval", OpeningSource = "synthetic start" });
        view.Model.Fields.Openings.Add(new() { Asset = "SYNX", Quantity = "1", Capital = "9", CoverageSource = "synthetic interval", OpeningSource = "synthetic opening" });
        view.Model.Fields.History.Add(new() { Record = "2", Amount = "14", Source = "synthetic deposit" });
        await Navigation.PushModalAsync(new NavigationPage(view));
    }

    private async Task OpenManualVisualAsync()
    {
        var services = _visualServices;
        if (services is null)
            return;
        var coin = services.Coins.GetAllCoins().FirstOrDefault();
        if (coin is null)
            return;
        var preferences = new MobilePreferences();
        preferences.Initialize(services.Settings.Load().Settings);
        var manual = services.AssetQuotes.SetManual(coin.Symbol!, new ManualUsdQuote(8m,
            DateTimeOffset.UtcNow, "synthetic valuation"), [coin.Id]);
        var editor = new ManualQuoteViewModel(services.AssetQuotes, preferences, coin.Symbol!, [coin.Id],
            manual, default, run: change => services.WriteAssetQuoteAsync(change));
        await Navigation.PushModalAsync(new NavigationPage(new MobileManualQuotePage(preferences, editor)));
    }

    internal async void CheckPreviousRun()
    {
        try
        {
            var result = await Task.Run(() =>
            {
                PlatformStorage.Prepare(_storage);
                return _runner.CheckPreviousWallet();
            });
            _lifecycle.Text = result.StartsWith("Previous", StringComparison.Ordinal)
                ? $"PASS · {result}" : $"NOT RUN · {result}";
        }
        catch (Exception error)
        {
            _lifecycle.Text = $"FAIL · {PocRunner.Describe(error)}";
        }
    }

    private async Task ExecuteAsync()
    {
        if (_busy || !_foreground)
            return;
        Begin();
        _lastRun = null;
        _charts.Children.Clear();
        _chartStatus.Text = "NOT RUN · Chart rendering";
        foreach (var (name, label) in _results)
            label.Text = $"NOT RUN · {name}";
        using var cancellation = new CancellationTokenSource();
        _foregroundWork = cancellation;
        var clock = Stopwatch.StartNew();
        try
        {
            var run = await Task.Run(() =>
            {
                PlatformStorage.Prepare(_storage);
                return _runner.ExecuteAsync(check => Dispatcher.Dispatch(() => Present(check)), cancellation.Token);
            });
            _lastRun = run;
            foreach (var check in run.Checks)
                Present(check);
            if (run.Charts is not null && !cancellation.IsCancellationRequested)
            {
                try
                {
                    BindCharts(run.Charts);
                    _chartStatus.Text = "PASS · Chart series bound. Verify the rendered controls.";
                }
                catch (Exception error)
                {
                    _chartStatus.Text = $"FAIL · Chart initialization: {PocRunner.Describe(error)}";
                }
            }
            _summary.Text = $"{run.Checks.Count(check => check.Status == PocStatus.Pass)} PASS · " +
                $"{run.Checks.Count(check => check.Status == PocStatus.Fail)} FAIL · " +
                $"{run.Checks.Count(check => check.Status == PocStatus.NotRun)} NOT RUN · {clock.Elapsed.TotalSeconds:F2}s";
        }
        catch (Exception error)
        {
            _summary.Text = $"FAIL · {PocRunner.Describe(error)}";
        }
        finally
        {
            _foregroundWork = null;
            Finish();
        }
    }

    private void Present(PocCheck check)
    {
        var status = check.Status == PocStatus.NotRun ? "NOT RUN" : check.Status.ToString().ToUpperInvariant();
        _results[check.Name].Text = $"{status} · {check.Name} · {check.Elapsed.TotalMilliseconds:F0} ms\n{check.Detail}";
        _results[check.Name].TextColor = check.Status switch
        {
            PocStatus.Pass => Color.FromArgb("#126B54"),
            PocStatus.Fail => Color.FromArgb("#A2242A"),
            _ => Color.FromArgb("#626A7A")
        };
    }

    private void BindCharts(PocCharts charts)
    {
        var allocation = new PieChart { HeightRequest = 220, LegendPosition = LegendPosition.Bottom };
        allocation.Series = charts.Allocation.Select((entry, index) => new PieSeries<double>
        {
            Name = entry.Name, Values = [(double)entry.Value], InnerRadius = 44,
            Fill = new SolidColorPaint(SeriesColors[index % SeriesColors.Length]),
            DataLabelsPaint = new SolidColorPaint(SKColors.White), DataLabelsSize = 12
        }).ToArray();
        var history = new CartesianChart { HeightRequest = 225, LegendPosition = LegendPosition.Bottom };
        history.XAxes = [new Axis { Labels = ["Jan 01", "Jan 02", "Jan 03", "Jan 04"], MinStep = 1, ForceStepToMin = true }];
        history.Series =
        [
            new LineSeries<ObservablePoint?>
            {
                Name = "Portfolio value",
                Values = charts.History.Select((value, index) => value is decimal amount
                    ? new ObservablePoint(index, (double)amount) : null).ToArray(),
                Fill = null, Stroke = new SolidColorPaint(SeriesColors[0], 3), GeometrySize = 10
            }
        ];
        _charts.Children.Add(new Label { Text = "Distribution (USD)", FontSize = 18, FontAttributes = FontAttributes.Bold });
        _charts.Children.Add(allocation);
        _charts.Children.Add(new Label { Text = "History (USD)", FontSize = 18, FontAttributes = FontAttributes.Bold });
        _charts.Children.Add(history);
    }

    private async Task ImportAsync()
    {
        if (_busy || _lastRun is not { } run)
            return;
        Begin();
        var source = Path.Combine(run.Paths.Staging, $"incoming-{Guid.NewGuid():N}.db");
        try
        {
            var picked = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Select a synthetic M002 backup" });
            if (picked is null || !await DisplayAlertAsync("Synthetic backup", "Restore the selected fixture into a separate test wallet?",
                "Restore", "Cancel"))
            {
                _fileStatus.Text = "NOT RUN · Import canceled before restore.";
                return;
            }
            if (!picked.FileName.StartsWith("CIM-M002-", StringComparison.OrdinalIgnoreCase) ||
                !picked.FileName.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Select a CIM-M002-*.db fixture.");
            await using (var input = await picked.OpenReadAsync())
            await using (var staging = File.Open(source, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[8192];
                while (await input.ReadAsync(buffer) is var count && count > 0)
                {
                    if (staging.Length + count > 16 * 1024 * 1024)
                        throw new InvalidDataException("The file exceeds the synthetic fixture size limit.");
                    await staging.WriteAsync(buffer.AsMemory(0, count));
                }
            }
            await Task.Run(() => PocScenario.RestoreFixture(source, Path.Combine(run.Paths.Staging, "transferred.db")));
            _fileStatus.Text = "PASS · Native selection, staged restore and content comparison.";
        }
        catch (Exception error) { _fileStatus.Text = $"FAIL · {PocRunner.Describe(error)}"; }
        finally
        {
            try { File.Delete(source); }
            catch (IOException) { }
            finally { Finish(); }
        }
    }

    private async Task ShareAsync(string? source)
    {
        if (_busy || source is null || !File.Exists(source))
            return;
        Begin();
        try
        {
            var folder = Path.Combine(FileSystem.CacheDirectory, "cim-m002-shared");
            Directory.CreateDirectory(folder);
            var destination = Path.Combine(folder, Path.GetFileName(source));
            File.Copy(source, destination, overwrite: true);
            await Share.Default.RequestAsync(new ShareFileRequest("Share synthetic fixture", new ShareFile(destination)));
            _fileStatus.Text = "PASS · Native share sheet requested. Check the destination to confirm delivery.";
        }
        catch (Exception error) { _fileStatus.Text = $"FAIL · {PocRunner.Describe(error)}"; }
        finally { Finish(); }
    }

    private async Task ProbePublicMarketAsync()
    {
        if (_busy || !_foreground || _lastRun is not { } run)
            return;
        Begin();
        using var cancellation = new CancellationTokenSource();
        _foregroundWork = cancellation;
        try
        {
            _publicStatus.Text = $"PASS · {await PocScenario.CheckPublicMarketAsync(run.Paths.Staging, cancellation.Token)}";
        }
        catch (OperationCanceledException) { _publicStatus.Text = "NOT RUN · Public request canceled."; }
        catch (Exception error) { _publicStatus.Text = $"FAIL · {PocRunner.Describe(error)}"; }
        finally
        {
            _foregroundWork = null;
            Finish();
        }
    }

    private void Begin()
    {
        _busy = true;
        _run.IsEnabled = false;
    }

    private void Finish()
    {
        _busy = false;
        _run.IsEnabled = _foreground;
    }

    private static Button ActionButton(string text, Func<Task> action, string? automationId = null)
    {
        var button = new Button { Text = text, AutomationId = automationId };
        button.Clicked += async (_, _) => await action();
        return button;
    }

#if DEBUG
    private const string BuildConfiguration = "Debug";
#else
    private const string BuildConfiguration = "Release";
#endif
}
