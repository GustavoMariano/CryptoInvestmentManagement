using System.ComponentModel;
using System.Globalization;
using System.Resources;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Services.Diagnostics;

namespace CryptoInvestmentManagement.Desktop.Localization;

public sealed class LocalizationSource : INotifyPropertyChanged, IImportTexts
{
    private static readonly ResourceManager Resources = new(
        "CryptoInvestmentManagement.Desktop.Localization.Resources", typeof(LocalizationSource).Assembly);

    public static LocalizationSource Shared { get; } = new();

    public CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo(LocalSettings.EnglishLanguage);

    public string this[string key] => Resources.GetString(key, Culture) ?? $"[{key}]";

    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetLanguage(string language)
    {
        if (language is not (LocalSettings.EnglishLanguage or LocalSettings.BrazilianPortugueseLanguage))
            throw new ArgumentException("The language is not supported.", nameof(language));
        if (string.Equals(Culture.Name, language, StringComparison.Ordinal))
            return;

        Culture = CultureInfo.GetCultureInfo(language);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Culture)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    public string FormatUsd(decimal? amount)
    {
        if (amount is not decimal value)
            return this["UnavailableValue"];

        var format = (NumberFormatInfo)Culture.NumberFormat.Clone();
        format.CurrencySymbol = this["UsdSymbol"];
        format.CurrencyPositivePattern = Culture.Name == LocalSettings.BrazilianPortugueseLanguage ? 2 : 0;
        return value.ToString("C2", format);
    }

    public bool TryParseDecimal(string? input, out decimal value) => DecimalInput.TryParseUser(input, out value);

    public string Describe(OperationError error) => this[error switch
    {
        OperationError.Validation => "ErrorValidation",
        OperationError.MissingFile or OperationError.MissingRecord => "ErrorMissing",
        OperationError.DestinationExists => "ErrorDestinationExists",
        OperationError.AccessDenied => "ErrorAccessDenied",
        OperationError.Busy => "ErrorBusy",
        OperationError.InvalidData => "ErrorInvalidData",
        OperationError.Storage or OperationError.Io => "ErrorStorage",
        OperationError.Cancelled => "ErrorCancelled",
        OperationError.StaleSnapshot => "ErrorStaleSnapshot",
        _ => "ErrorUnexpected"
    }];
}
