using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Services.Diagnostics;
using CryptoInvestmentManagement.Services.MarketData;

namespace CryptoInvestmentManagement.ImportPresentation;

public sealed partial class ManualQuoteViewModel : ObservableObject
{
    private readonly AssetQuoteService _service;
    private readonly IImportTexts _texts;
    private readonly int[] _ids;
    private readonly CancellationToken _stop;
    private readonly AssetQuoteMode _mode;
    private readonly bool _hasManualQuote;
    private readonly LocalMarketSupport _support;

    private readonly Func<Func<AssetQuoteSettings>, Task<AssetQuoteSettings>> _run;

    public ManualQuoteViewModel(AssetQuoteService service, IImportTexts texts, string symbol,
        IEnumerable<int> ids, AssetQuoteSettings? settings, LocalMarketSupport support, CancellationToken stop = default,
        Func<Func<AssetQuoteSettings>, Task<AssetQuoteSettings>>? run = null)
    {
        _service = service;
        _texts = texts;
        Symbol = symbol;
        _ids = ids.Order().ToArray();
        _hasManualQuote = settings is { Mode: AssetQuoteMode.ManualOnly, ManualQuote: not null };
        _mode = _hasManualQuote || support.Availability == MarketSupport.Unsupported
            ? AssetQuoteMode.ManualOnly : AssetQuoteMode.Automatic;
        _support = support;
        _stop = stop;
        _run = run ?? (change => Task.Run(change, _stop));
        ManualAvailability = texts[settings?.ManualQuote is null ? "PortfolioQuoteUnavailable" : "ManualPriceAvailable"];
        if (settings?.ManualQuote is { } quote)
        {
            Price = DecimalInput.Format(quote.PriceUsd, texts.Culture);
            QuotedAt = quote.QuotedAtUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            Source = quote.Source;
        }
        else
            QuotedAt = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    public string Symbol { get; }
    public string PositionIds => string.Join(", ", _ids.Select(id => $"#{id}"));
    public string CurrentMode => _texts[_mode == AssetQuoteMode.ManualOnly ? "ImportModeManualOnly" : "ImportModeAutomaticAllowed"];
    public string Support => _texts[$"ImportSupport{_support.Availability}"];
    public string ManualAvailability { get; }
    public bool CanReactivate => _hasManualQuote && _support.Availability == MarketSupport.Supported;
    public bool CanClear => _hasManualQuote;
    public bool IsIdle => !IsBusy;

    [ObservableProperty] public partial string Price { get; set; } = "";
    [ObservableProperty] public partial string QuotedAt { get; set; }
    [ObservableProperty] public partial string Source { get; set; } = "";
    [ObservableProperty] public partial bool Authorized { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial bool Saved { get; set; }
    [ObservableProperty] public partial string? Notice { get; set; }

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsIdle));

    [RelayCommand]
    private Task SaveAsync() => SaveChangeAsync(() =>
    {
        if (!DecimalInput.TryParseUser(Price, out var amount) || amount <= 0m ||
            !DateTimeOffset.TryParseExact(QuotedAt.Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) || string.IsNullOrWhiteSpace(Source))
            throw new FormatException();
        return _service.SetManual(Symbol, new ManualUsdQuote(amount, at, Source), _ids);
    });

    [RelayCommand]
    private Task ClearAsync() => !CanClear ? Task.CompletedTask
        : SaveChangeAsync(() => _service.SetManual(Symbol, null, _ids));

    [RelayCommand]
    private Task ReactivateAsync() => !CanReactivate ? Task.CompletedTask
        : SaveChangeAsync(() => _service.ReactivateAutomatic(Symbol, _ids, confirmed: true));

    private async Task SaveChangeAsync(Func<AssetQuoteSettings> change)
    {
        if (IsBusy || Saved)
            return;
        if (!Authorized)
        {
            Notice = _texts["ManualAuthorize"];
            return;
        }
        IsBusy = true;
        Notice = null;
        try
        {
            await _run(change);
            Saved = true;
        }
        catch (Exception error)
        {
            Notice = error is FormatException or ArgumentException ? _texts["ManualInvalid"]
                : error is InvalidOperationException && CanReactivate ? _texts["ManualSupportChanged"]
                : _texts.Describe(OperationFailure.FromException(error).Kind);
        }
        finally { IsBusy = false; }
    }
}
