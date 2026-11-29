using CommunityToolkit.Mvvm.ComponentModel;
using CryptoInvestmentManagement.Desktop.Converters;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.Services;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Services.Diagnostics;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public sealed record PageChoice<T>(T Value, string Key, LocalizationSource Texts)
{
    public string Label => Texts[Key];
}

public sealed record PositionChoice(int Id, string? Symbol)
{
    public string Label => $"{Symbol} · #{Id}";
}

public sealed record ResultValue(string Label, decimal? Value, PortfolioNumberKind Kind, LocalizationSource Texts)
{
    public bool IsPrimary { get; init; }
    public string Display => PortfolioNumberConverter.Format(Value, Kind, Texts.Culture);
    public string Exact => PortfolioNumberConverter.Format(Value, Kind, Texts.Culture, fullPrecision: true);
}

public abstract partial class FeaturePage(LocalizationSource texts, DesktopServices services) : ObservableObject
{
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _message;
    private string? _messageKey;
    private OperationError? _messageError;

    public LocalizationSource Texts { get; } = texts;
    public bool IsReady => !IsBusy;
    protected DesktopServices Services { get; } = services;

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsReady));

    protected void ShowPageMessage(string? key, OperationError? error = null)
    {
        _messageKey = key;
        _messageError = error;
        RelocalizeMessage();
    }

    protected void RelocalizeMessage() => Message = _messageError is { } error
        ? Texts.Describe(error) : _messageKey is { } key ? Texts[key] : null;

    protected async Task RunAsync(DiagnosticEvent operation, Func<CancellationToken, Task> action)
    {
        if (IsBusy || Services.ShutdownToken.IsCancellationRequested)
            return;

        IsBusy = true;
        ShowPageMessage(null);
        try
        {
            await action(Services.ShutdownToken);
        }
        catch (OperationCanceledException) when (Services.ShutdownToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!Services.ShutdownToken.IsCancellationRequested)
            {
                var failure = OperationFailure.FromException(error);
                Services.Diagnostics.TryWrite(operation, error, reason: (int)failure.Kind);
                ShowPageMessage(null, error is WalletOperationBusyException ? OperationError.Busy : failure.Kind);
            }
        }
        finally { IsBusy = false; }
    }
}
