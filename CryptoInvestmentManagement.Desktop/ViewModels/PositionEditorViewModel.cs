using System.Globalization;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Services.MarketData;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public enum PositionEntryMode { CalculateAverage, CalculateInvested, CalculateQuantity }

public sealed record PositionEntryModeOption(PositionEntryMode Mode, string Description);

public sealed partial class PositionEditorViewModel : ObservableObject
{
    private readonly LocalizationSource _localization;
    private readonly CultureInfo _culture;
    private readonly Func<string?, QuoteStatus> _quoteForSymbol;
    private readonly int _positionId;
    private readonly string? _originalSymbol;
    private readonly decimal? _originalTarget;
    private readonly bool _originalCostUnknown;
    private string _symbolText = "";
    private string _quantityText = "";
    private string _investedText = "";
    private string _averageText = "";
    private string _targetText = "";
    private string? _symbolError;
    private string? _quantityError;
    private string? _investedError;
    private string? _averageError;
    private string? _targetError;
    private PositionEntryMode _mode;
    private QuoteStatus _quote = QuoteStatus.Unavailable;
    private decimal? _usableQuote;
    private EntryAmounts? _lastValidAmounts;
    private Coin? _draft;
    private bool _symbolEdited;
    private bool _quantityEdited;
    private bool _investedEdited;
    private bool _averageEdited;

    public PositionEditorViewModel(LocalizationSource localization, Func<string?, QuoteStatus> quoteForSymbol, Coin? existing = null)
    {
        _localization = localization;
        _culture = localization.Culture;
        _quoteForSymbol = quoteForSymbol;
        _positionId = existing?.Id ?? 0;
        _originalSymbol = existing?.Symbol;
        _originalTarget = existing?.TargetProfitPrice;
        _originalCostUnknown = existing is { AmountInvested: null };
        Title = localization[existing is null ? "PositionAddTitle" : "PositionEditTitle"];
        Modes = Array.AsReadOnly(new PositionEntryModeOption[]
        {
            new(PositionEntryMode.CalculateAverage, localization["PositionEditorModeAverage"]),
            new(PositionEntryMode.CalculateInvested, localization["PositionEditorModeInvested"]),
            new(PositionEntryMode.CalculateQuantity, localization["PositionEditorModeQuantity"])
        });

        if (existing is not null)
        {
            _symbolText = existing.Symbol ?? "";
            _quantityText = Format(existing.Quantity);
            _investedText = Format(existing.AmountInvested);
            _targetText = existing.TargetProfitPrice == 0m ? "" : Format(existing.TargetProfitPrice);
        }

        Recalculate();
        UpdateQuote();
    }

    public string Title { get; }
    public IReadOnlyList<PositionEntryModeOption> Modes { get; }
    public Coin? Result { get; private set; }
    public event EventHandler? Saved;

    public PositionEntryMode Mode
    {
        get => _mode;
        set
        {
            if (!Enum.IsDefined(value) || !SetProperty(ref _mode, value))
                return;

            Recalculate();
            OnPropertyChanged(nameof(IsQuantityCalculated));
            OnPropertyChanged(nameof(IsInvestedCalculated));
            OnPropertyChanged(nameof(IsAverageCalculated));
            OnPropertyChanged(nameof(CanUseQuote));
            UseQuoteCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IsQuantityCalculated => Mode == PositionEntryMode.CalculateQuantity;
    public bool IsInvestedCalculated => Mode == PositionEntryMode.CalculateInvested;
    public bool IsAverageCalculated => Mode == PositionEntryMode.CalculateAverage;
    public bool CanUseQuote => !IsAverageCalculated && _usableQuote is not null;

    public string SymbolText
    {
        get => _symbolText;
        set
        {
            if (!SetProperty(ref _symbolText, value))
                return;

            _symbolEdited = true;
            Recalculate();
            UpdateQuote();
        }
    }

    public string QuantityText
    {
        get => _quantityText;
        set => ChangeInput(ref _quantityText, ref _quantityEdited, value, IsQuantityCalculated);
    }

    public string InvestedText
    {
        get => _investedText;
        set => ChangeInput(ref _investedText, ref _investedEdited, value, IsInvestedCalculated);
    }

    public string AverageText
    {
        get => _averageText;
        set => ChangeInput(ref _averageText, ref _averageEdited, value, IsAverageCalculated);
    }

    public string TargetText
    {
        get => _targetText;
        set
        {
            if (SetProperty(ref _targetText, value))
                Recalculate();
        }
    }

    public string? SymbolError => _symbolError;
    public string? QuantityError => _quantityError;
    public string? InvestedError => _investedError;
    public string? AverageError => _averageError;
    public string? TargetError => _targetError;

    public string QuoteValue
    {
        get
        {
            if (_usableQuote is not { } price)
                return _localization["UnavailableValue"];

            var space = _culture.Name == LocalSettings.BrazilianPortugueseLanguage ? " " : "";
            return _localization["UsdSymbol"] + space + Format(price);
        }
    }

    public string QuoteDetails
    {
        get
        {
            if (_usableQuote is null || _quote.QuotedAtUtc is not { } date)
                return _localization[_quote.Error == MarketError.Ambiguous ? "PositionEditorQuoteAmbiguous" : "PositionEditorQuoteMissing"];

            var status = _localization[_quote.Availability switch
            {
                QuoteAvailability.Fresh => "PositionEditorQuoteFresh",
                QuoteAvailability.Stale => "PositionEditorQuoteStale",
                QuoteAvailability.Manual => "ImportModeManualOnly",
                _ => "PositionEditorQuoteCached"
            }];
            return string.Format(_culture, _localization["PositionEditorQuoteTime"], status, date.ToLocalTime());
        }
    }

    public bool CanSave => _draft is not null;

    [RelayCommand(CanExecute = nameof(CanUseQuote))]
    private void UseQuote()
    {
        if (CanUseQuote && _usableQuote is { } price)
            AverageText = Format(price);
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        if (_draft is not { } draft)
            return;

        Result = draft;
        Saved?.Invoke(this, EventArgs.Empty);
    }

    private void ChangeInput(ref string field, ref bool edited, string value, bool calculated,
        [CallerMemberName] string propertyName = "")
    {
        if (calculated || !SetProperty(ref field, value, propertyName))
            return;

        edited = true;
        Recalculate();
    }

    private void UpdateQuote()
    {
        var normalized = MarketPrice.NormalizeSymbol(SymbolText);
        _quote = normalized is null ? QuoteStatus.Unavailable : _quoteForSymbol(normalized);
        _usableQuote = _quote is { Error: not MarketError.Ambiguous, Availability: not QuoteAvailability.Unavailable, PriceUsd: > 0m }
            ? _quote.PriceUsd : null;
        OnPropertyChanged(nameof(QuoteValue));
        OnPropertyChanged(nameof(QuoteDetails));
        OnPropertyChanged(nameof(CanUseQuote));
        UseQuoteCommand.NotifyCanExecuteChanged();
    }

    private void Recalculate()
    {
        var symbol = ReadSymbol(out var symbolError);
        var target = ReadTarget(out var targetError);
        string? quantityError = null, investedError = null, averageError = null;
        var quantity = IsQuantityCalculated ? null : ReadPositive(QuantityText, _quantityEdited, out quantityError);
        var invested = IsInvestedCalculated ? null : ReadPositive(InvestedText, _investedEdited, out investedError);
        var average = IsAverageCalculated ? null : ReadPositive(AverageText, _averageEdited, out averageError);
        var precisionError = _localization["PositionEditorPrecision"];

        // Reuse a previously resolved third value when its two inputs are unchanged. A recurring average
        // would otherwise lose the original invested amount or quantity merely by switching modes.
        var previous = _lastValidAmounts;
        if (IsAverageCalculated)
        {
            if (quantity is { } units && invested is { } capital)
            {
                average = previous is { } last && last.Quantity == units && last.Invested == capital
                    ? last.Average : Coin.CalculateAveragePurchaseValue(units, capital);
                if (average is null)
                    averageError = precisionError;
            }
            SetProperty(ref _averageText, Format(average), nameof(AverageText));
        }
        else if (IsInvestedCalculated)
        {
            if (quantity is { } units && average is { } cost)
            {
                invested = previous is { } last && last.Quantity == units && last.Average == cost
                    ? last.Invested : Coin.CalculateInvestedAmount(units, cost);
                if (invested is null)
                    investedError = precisionError;
            }
            SetProperty(ref _investedText, Format(invested), nameof(InvestedText));
        }
        else
        {
            if (invested is { } capital && average is { } cost)
            {
                quantity = previous is { } last && last.Invested == capital && last.Average == cost
                    ? last.Quantity : Coin.CalculateQuantity(capital, cost);
                if (quantity is null)
                    quantityError = precisionError;
            }
            SetProperty(ref _quantityText, Format(quantity), nameof(QuantityText));
        }

        var wasValid = CanSave;
        _draft = null;
        if (_originalCostUnknown && IsAverageCalculated && string.IsNullOrWhiteSpace(InvestedText) &&
            quantity is decimal knownQuantity && symbol is not null && target is decimal knownTarget)
        {
            investedError = null;
            _draft = new Coin(_positionId, symbol, knownQuantity, null, knownTarget);
        }
        if (quantity is decimal finalQuantity && invested is decimal finalInvested && average is decimal finalAverage)
        {
            // The persisted quantity and capital must still have a representable average after any rounding.
            if (!IsAverageCalculated && Coin.CalculateAveragePurchaseValue(finalQuantity, finalInvested) is null)
                averageError = precisionError;
            else
            {
                _lastValidAmounts = new EntryAmounts(finalQuantity, finalInvested, finalAverage);
                if (symbol is not null && target is decimal finalTarget)
                    _draft = new Coin(_positionId, symbol, finalQuantity, finalInvested, finalTarget);
            }
        }

        SetProperty(ref _symbolError, symbolError, nameof(SymbolError));
        SetProperty(ref _quantityError, quantityError, nameof(QuantityError));
        SetProperty(ref _investedError, investedError, nameof(InvestedError));
        SetProperty(ref _averageError, averageError, nameof(AverageError));
        SetProperty(ref _targetError, targetError, nameof(TargetError));
        if (wasValid != CanSave)
        {
            OnPropertyChanged(nameof(CanSave));
            SaveCommand.NotifyCanExecuteChanged();
        }
    }

    private string? ReadSymbol(out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(SymbolText))
        {
            if (_symbolEdited)
                error = _localization["PositionEditorRequired"];
            return null;
        }

        // Keep the original persisted representation when the user has not changed it.
        if (string.Equals(SymbolText, _originalSymbol, StringComparison.Ordinal) && !SymbolText.Contains('\0'))
            return SymbolText;

        var normalized = MarketPrice.NormalizeSymbol(SymbolText);
        if (normalized is null)
            error = _localization["PositionEditorInvalidSymbol"];
        return normalized;
    }

    private decimal? ReadPositive(string text, bool edited, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            if (edited)
                error = _localization["PositionEditorRequired"];
            return null;
        }

        if (!DecimalInput.TryParseUser(text, out var value))
        {
            error = _localization["PositionEditorInvalidNumber"];
            return null;
        }
        if (value <= 0m)
        {
            error = _localization["PositionEditorPositive"];
            return null;
        }
        return value;
    }

    private decimal? ReadTarget(out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(TargetText))
            return 0m;
        if (!DecimalInput.TryParseUser(TargetText, out var value))
        {
            error = _localization["PositionEditorInvalidNumber"];
            return null;
        }
        if (value < 0m && value != _originalTarget)
        {
            error = _localization["PositionEditorNonnegative"];
            return null;
        }
        return value;
    }

    private string Format(decimal? value) => value.HasValue ? DecimalInput.Format(value.Value, _culture) : "";

    private readonly record struct EntryAmounts(decimal Quantity, decimal Invested, decimal Average);
}
