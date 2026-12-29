using System.ComponentModel;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Mobile.ViewModels;
using static CryptoInvestmentManagement.Mobile.Views.ImportMobileControls;

namespace CryptoInvestmentManagement.Mobile.Views;

internal sealed class BinanceImportPage : ContentPage
{
    private readonly MobilePreferences _texts;
    private readonly ImportWizardViewModel _model;
    private readonly Button _choose;
    private readonly Button _cancel;
    private readonly Button _reload;
    private readonly Label _file;
    private readonly Label _notice;
    private readonly Label _backup;
    private readonly VerticalStackLayout _summary = new() { Spacing = 6 };
    private bool _picking;

    public BinanceImportPage(MobilePreferences texts, MobileServices services)
    {
        _texts = texts;
        _model = new ImportWizardViewModel(services.Import, texts, () => null,
            () => services.ReloadImportedAsync().GetAwaiter().GetResult(),
            apply: services.ApplyAutomaticImportAsync, foreground: () => services.ImportForeground,
            waitForForeground: services.WaitForImportForegroundAsync);
        Title = texts["ImportTitle"];
        _choose = Button(texts["ImportChooseFile"], async () => await ChooseAsync(), "ChooseImport", true);
        _cancel = Button(texts["ImportCancelWork"], () => _model.Cancel(), "CancelImport");
        _reload = Button(texts["ImportReload"], () => _model.RetryReloadCommand.Execute(null), "ReloadImport");
        _file = Label("", "MutedText");
        _notice = Label("", "SectionTitle");
        _backup = Label("", "Caption");
        var content = new VerticalStackLayout { Padding = 16, Spacing = 12, Children =
        {
            Label(Title, "PageTitle"), Label(texts["ImportCsvHelp"], "MutedText"),
            _choose, _file, _cancel, _notice, _summary, _backup, _reload
        } };
        Content = new ScrollView { Content = content };
        _model.PropertyChanged += OnChanged;
        UpdateControls();
    }

    protected override void OnDisappearing()
    {
        _model.Cancel();
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed()
    {
        if (!_model.IsBusy)
            return base.OnBackButtonPressed();
        _model.Cancel();
        return true;
    }

    private async Task ChooseAsync()
    {
        if (_picking || _model.IsBusy)
            return;
        _picking = true;
        UpdateControls();
        try
        {
            if (await PlatformDocuments.PickAsync(Title) is { } document)
                await _model.ImportDocumentAsync(document.Name, document.OpenAsync);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _model.Notice = _texts.Describe(global::CryptoInvestmentManagement.Services.Diagnostics.OperationFailure.FromException(error).Kind);
        }
        finally
        {
            _picking = false;
            UpdateControls();
        }
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ImportWizardViewModel.Summary))
        {
            _summary.Children.Clear();
            foreach (var line in _model.Summary)
                _summary.Add(Label(line));
        }
        UpdateControls();
    }

    private void UpdateControls()
    {
        _choose.IsEnabled = !_picking && _model.IsIdle;
        _cancel.IsVisible = _model.IsBusy;
        _reload.IsVisible = _model.CanRetryReload;
        _file.Text = _model.FileName;
        _notice.Text = _model.Notice ?? "";
        _notice.IsVisible = _notice.Text.Length != 0;
        _backup.IsVisible = _model.HasBackup;
        _backup.Text = _model.HasBackup ? $"{_texts["ImportBackup"]}\n{_model.BackupPath}" : "";
    }
}
