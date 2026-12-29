using System.IO;
using System.Windows;
using System.Windows.Markup;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.ViewModels;
using CryptoInvestmentManagement.Desktop.Views;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Services.MarketData;
using Microsoft.Win32;

namespace CryptoInvestmentManagement.Desktop.Services;

public interface IPortfolioDialogs
{
    Coin? EditPosition(Coin? existing, Func<string?, QuoteStatus> quoteForSymbol);
    bool ConfirmDelete(Coin position);
    ExportDestination? ChooseExportDestination();
}

public sealed record ExportDestination(string Path, bool Overwrite);

public interface IPortfolioImportDialogs
{
    string? ChooseImportSource();
    void ShowImport(ImportWizardViewModel workflow);
    void EditManualQuote(ManualQuoteViewModel editor);
}

public sealed class PortfolioDialogs(Func<Window?> owner, LocalizationSource localization,
    string? exportInitialDirectory = null) : IPortfolioDialogs, IPortfolioImportDialogs
{
    public string? ChooseImportSource()
    {
        var picker = new OpenFileDialog
        {
            Title = localization["ImportTitle"], Filter = localization["ImportCsvFilter"], CheckFileExists = true,
            InitialDirectory = exportInitialDirectory ?? ""
        };
        return (owner() is { } window ? picker.ShowDialog(window) : picker.ShowDialog()) == true ? picker.FileName : null;
    }

    public void ShowImport(ImportWizardViewModel workflow) => Prepare(new ImportWizardWindow(workflow)).ShowDialog();

    public void EditManualQuote(ManualQuoteViewModel editor) => Prepare(new ManualQuoteWindow(editor)).ShowDialog();

    public Coin? EditPosition(Coin? existing, Func<string?, QuoteStatus> quoteForSymbol)
    {
        var editor = new PositionEditorViewModel(localization, quoteForSymbol, existing);
        var dialog = Prepare(new PositionEditorWindow(editor));
        return dialog.ShowDialog() == true ? editor.Result : null;
    }

    public bool ConfirmDelete(Coin position)
    {
        var quantity = DecimalInput.Format(position.Quantity, localization.Culture);
        var details = string.Format(localization.Culture, localization["PositionDeleteDetails"],
            position.Symbol?.Trim(), position.Id, quantity);
        return Confirm("PositionDeleteTitle", details, "PositionDeleteNotice", "PositionDeleteAction", "PositionDeleteDialog");
    }

    public ExportDestination? ChooseExportDestination()
    {
        var xlsx = localization["PositionExportExcel"];
        var csv = localization["PositionExportCsv"];
        var picker = new SaveFileDialog
        {
            Title = localization["PositionExportTitle"],
            FileName = localization["Portfolio"],
            Filter = $"{xlsx}|*.xlsx|{csv}|*.csv",
            InitialDirectory = exportInitialDirectory ?? string.Empty,
            AddExtension = true,
            CheckPathExists = true,
            OverwritePrompt = false
        };
        var selected = owner() is { } window ? picker.ShowDialog(window) : picker.ShowDialog();
        if (selected != true)
            return null;

        var path = picker.FileName;
        if (Path.GetExtension(path).ToLowerInvariant() is not (".xlsx" or ".csv"))
            path = Path.ChangeExtension(path, picker.FilterIndex == 2 ? ".csv" : ".xlsx");

        // Grant overwrite only for the exact path the user explicitly confirmed. If a file appears
        // after a new destination was selected, the atomic writer must still refuse to replace it.
        if (!File.Exists(path))
            return new ExportDestination(path, Overwrite: false);

        return Confirm("PositionOverwriteTitle", Path.GetFileName(path), "PositionOverwriteNotice",
            "PositionOverwriteAction", "PositionOverwriteDialog")
                ? new ExportDestination(path, Overwrite: true)
                : null;
    }

    private bool Confirm(string title, string details, string notice, string action, string automationId)
    {
        var dialog = Prepare(new PositionConfirmationWindow(
            localization[title], details, localization[notice], localization[action], automationId));
        return dialog.ShowDialog() == true;
    }

    private T Prepare<T>(T dialog) where T : Window
    {
        dialog.Language = XmlLanguage.GetLanguage(localization.Culture.IetfLanguageTag);
        if (owner() is { IsVisible: true } window)
        {
            dialog.Owner = window;
            dialog.MaxHeight = Math.Min(dialog.MaxHeight, Math.Max(270, window.ActualHeight - 16));
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        return dialog;
    }
}
