using CryptoInvestmentManagement.Mobile.ViewModels;
using static CryptoInvestmentManagement.Mobile.Views.ImportMobileControls;

namespace CryptoInvestmentManagement.Mobile.Views;

internal sealed class MobileManualQuotePage : ContentPage
{
    private readonly ManualQuoteViewModel _editor;

    public MobileManualQuotePage(MobilePreferences texts, ManualQuoteViewModel editor)
    {
        _editor = editor;
        Title = texts["ManualTitle"];
        var notice = ImportMobileControls.Label("", "ValidationText");
        var body = new VerticalStackLayout { Padding = 16, Spacing = 12, Children =
        {
            ImportMobileControls.Label(editor.Symbol, "PageTitle"),
            ImportMobileControls.Label($"{editor.CurrentMode} · {editor.Support}\n{editor.ManualAvailability}", "Caption"),
            ImportMobileControls.Label($"{texts["ManualAffected"]} {editor.PositionIds}"),
            Field(texts["ManualPrice"], editor.Price, value => editor.Price = value, true, "ManualPrice"),
            Field(texts["ManualDate"], editor.QuotedAt, value => editor.QuotedAt = value, id: "ManualDate"),
            Field(texts["ImportSource"], editor.Source, value => editor.Source = value, id: "ManualSource"),
            Check(texts["ManualAuthorize"], editor.Authorized, value => editor.Authorized = value, "ManualAuthorization"),
            notice,
            Button(texts["ManualSave"], () => editor.SaveCommand.Execute(null), "SaveManualQuote", true)
        } };
        if (editor.CanClear)
            body.Add(Button(texts["ManualClear"], () => editor.ClearCommand.Execute(null), "ClearManualQuote"));
        if (editor.CanReactivate)
            body.Add(Button(texts["ManualReactivate"], () => editor.ReactivateCommand.Execute(null), "ReactivateQuotes"));
        Content = new ScrollView { Content = body };
        editor.PropertyChanged += (_, _) =>
        {
            body.IsEnabled = editor.IsIdle;
            notice.Text = editor.Notice ?? "";
            notice.IsVisible = !string.IsNullOrEmpty(notice.Text);
            if (editor.Saved && editor.IsIdle && Navigation.NavigationStack.LastOrDefault() == this)
                _ = Navigation.NavigationStack.Count > 1 ? Navigation.PopAsync() : Navigation.PopModalAsync();
        };
    }

    protected override bool OnBackButtonPressed() => _editor.IsBusy || base.OnBackButtonPressed();
}
