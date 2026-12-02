using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Mobile.ViewModels;

namespace CryptoInvestmentManagement.Mobile.Views;

internal enum ErasureChoice { Cancel, Backup, Continue }

internal sealed class PrivateDataWarningPage : FinancialPage
{
    private readonly TaskCompletionSource<ErasureChoice> _choice =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _closing;

    private PrivateDataWarningPage(MobilePreferences preferences, bool canBackUp)
        : base(preferences, "DataReset", parentKey: "Settings")
    {
        Body.Add(Card(LabelFor(T("DataEraseWarning"), id: "PrivateDataWarning")));
        if (canBackUp)
            Body.Add(ChoiceButton("DataBackupFirst", "ErasureBackup", ErasureChoice.Backup));
        Body.Add(ChoiceButton("DataContinueErase", "ErasureContinue", ErasureChoice.Continue));
        Body.Add(ChoiceButton("PositionCancel", "ErasureCancel", ErasureChoice.Cancel));
    }

    public static async Task<ErasureChoice> ShowAsync(Page owner, MobilePreferences preferences, bool canBackUp)
    {
        var page = new PrivateDataWarningPage(preferences, canBackUp);
        await owner.Navigation.PushModalAsync(page);
        return await page._choice.Task;
    }

    private Button ChoiceButton(string key, string id, ErasureChoice choice) =>
        Action(T(key), id, new AsyncRelayCommand(() => CloseAsync(choice)));

    private async Task CloseAsync(ErasureChoice choice)
    {
        if (_closing)
            return;
        _closing = true;
        try
        {
            if (Navigation.ModalStack.LastOrDefault() == this)
                await Navigation.PopModalAsync();
            _choice.TrySetResult(choice);
        }
        catch
        {
            _closing = false;
            _choice.TrySetResult(ErasureChoice.Cancel);
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (!_closing)
            _choice.TrySetResult(ErasureChoice.Cancel);
    }
}
