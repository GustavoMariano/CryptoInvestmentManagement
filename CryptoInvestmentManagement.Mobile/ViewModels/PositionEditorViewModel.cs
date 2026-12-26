using System.Globalization;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Mobile.Resources.Localization;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal sealed class PositionEditorViewModel : ObservableObject
{
    private readonly CultureInfo _culture;
    private readonly Coin? _original;
    private readonly MobileServices _services;
    private readonly PortfolioSnapshot _expected;
    private readonly Func<Task> _close;
    private string _symbol = "", _quantity = "", _invested = "", _average = "", _target = "";
    private string? _operationError;
    private PositionAmounts? _amounts;
    private PositionDraft _draft = null!;
    private bool _submitted;
    private bool _committed;
    private int _modeIndex;

    public PositionEditorViewModel(MobilePreferences preferences, MobileServices services, PortfolioSnapshot expected,
        Coin? original, Func<Task> close)
    {
        _culture = preferences.Culture;
        _services = services;
        _expected = expected;
        _original = original;
        _close = close;
        if (original is not null)
        {
            _symbol = original.Symbol ?? "";
            _quantity = Format(original.Quantity);
            _invested = Format(original.AmountInvested);
            _target = original.TargetProfitPrice == 0m ? "" : Format(original.TargetProfitPrice);
        }

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => !_committed);
        Recalculate();
    }

    public IAsyncRelayCommand SaveCommand { get; }
    public CultureInfo InputCulture => _culture;
    public string Title => Text(_original is null ? "PositionAdd" : "PositionEdit");
    public string ModeLabel => Text("PositionInputMode");
    public string SymbolLabel => Text("PositionSymbol");
    public string QuantityLabel => Text("PositionQuantity");
    public string InvestedLabel => Text("PositionInvested") + " · USD";
    public string AverageLabel => Text("PositionAverage") + " · USD";
    public string TargetLabel => Text("PositionTargetOptional") + " · USD";
    public string SaveLabel => Text("PositionSave");
    public string CalculatedLabel => Text("PositionCalculated");
    public string? SymbolError => Error(_draft.SymbolError);
    public string? QuantityError => Error(_draft.QuantityError);
    public string? InvestedError => Error(_draft.InvestedError);
    public string? AverageError => Error(_draft.AverageError);
    public string? TargetError => Error(_draft.TargetError);
    public string? OperationError => Error(_operationError);
    public bool HasSymbolError => _draft.SymbolError is not null;
    public bool HasQuantityError => _draft.QuantityError is not null;
    public bool HasInvestedError => _draft.InvestedError is not null;
    public bool HasAverageError => _draft.AverageError is not null;
    public bool HasTargetError => _draft.TargetError is not null;
    public bool HasOperationError => _operationError is not null;
    public bool CalculatesQuantity => Mode == PositionEntryMode.CalculateQuantity;
    public bool CalculatesInvested => Mode == PositionEntryMode.CalculateInvested;
    public bool CalculatesAverage => Mode == PositionEntryMode.CalculateAverage;
    public bool EntersQuantity => !CalculatesQuantity;
    public bool EntersInvested => !CalculatesInvested;
    public bool EntersAverage => !CalculatesAverage;
    public IReadOnlyList<string> ModeLabels => [Text("PositionModeAverage"), Text("PositionModeInvested"), Text("PositionModeQuantity")];
    public int ModeIndex
    {
        get => _modeIndex;
        set
        {
            if (value is >= 0 and <= 2 && SetProperty(ref _modeIndex, value))
            {
                Recalculate();
                OnPropertyChanged(nameof(CalculatesQuantity));
                OnPropertyChanged(nameof(CalculatesInvested));
                OnPropertyChanged(nameof(CalculatesAverage));
                OnPropertyChanged(nameof(EntersQuantity));
                OnPropertyChanged(nameof(EntersInvested));
                OnPropertyChanged(nameof(EntersAverage));
            }
        }
    }

    public string Symbol { get => _symbol; set => Change(ref _symbol, value); }
    public string Quantity { get => _quantity; set { if (EntersQuantity) Change(ref _quantity, value); } }
    public string Invested { get => _invested; set { if (EntersInvested) Change(ref _invested, value); } }
    public string Average { get => _average; set { if (EntersAverage) Change(ref _average, value); } }
    public string Target { get => _target; set => Change(ref _target, value); }

    private PositionEntryMode Mode => (PositionEntryMode)ModeIndex;
    private string Text(string key) => MobileText.Get(key, _culture);
    private string? Error(string? key) => key is null ? null : Text(key);
    private string Format(decimal? value) => value is decimal number ? DecimalInput.Format(number, _culture) : "";

    private void Change(ref string field, string? value, [CallerMemberName] string? property = null)
    {
        if (SetProperty(ref field, value ?? "", property))
            Recalculate();
    }

    private void Recalculate()
    {
        _draft = PositionDraft.Read(Mode, Symbol, Quantity, Invested, Average, Target, _original, _amounts, _submitted);
        _amounts = _draft.Amounts ?? _amounts;
        var result = Format(_draft.Calculated);
        if (CalculatesQuantity)
            SetProperty(ref _quantity, result, nameof(Quantity));
        if (CalculatesInvested)
            SetProperty(ref _invested, result, nameof(Invested));
        if (CalculatesAverage)
            SetProperty(ref _average, result, nameof(Average));
        OnPropertyChanged(nameof(SymbolError));
        OnPropertyChanged(nameof(QuantityError));
        OnPropertyChanged(nameof(InvestedError));
        OnPropertyChanged(nameof(AverageError));
        OnPropertyChanged(nameof(TargetError));
        OnPropertyChanged(nameof(HasSymbolError));
        OnPropertyChanged(nameof(HasQuantityError));
        OnPropertyChanged(nameof(HasInvestedError));
        OnPropertyChanged(nameof(HasAverageError));
        OnPropertyChanged(nameof(HasTargetError));
    }

    private async Task SaveAsync()
    {
        _submitted = true;
        SetError(null);
        Recalculate();
        if (_draft.Coin is not { } position)
            return;

        var outcome = await Task.Run(() => _services.SavePositionAsync(position, _expected));
        _committed = outcome is PositionWriteResult.Saved or PositionWriteResult.SavedReloadFailed;
        SaveCommand.NotifyCanExecuteChanged();
        if (outcome == PositionWriteResult.Saved)
            await _close();
        else
            SetError(PortfolioPresentation.WriteMessage(outcome));
    }

    private void SetError(string? key)
    {
        _operationError = key;
        OnPropertyChanged(nameof(OperationError));
        OnPropertyChanged(nameof(HasOperationError));
    }
}
