using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Views;

namespace CryptoInvestmentManagement.Mobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode |
        ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public sealed class MainActivity : MauiAppCompatActivity
{
    private const int SelectDocumentRequest = 4107;
    private TaskCompletionSource<Android.Net.Uri?>? _destination;

    internal Task<Android.Net.Uri?> SelectDocumentAsync(string? name = null, string mime = "*/*")
    {
        if (_destination is not null)
            throw new InvalidOperationException("A document picker is already active.");

        using var intent = new Intent(name is null ? Intent.ActionOpenDocument : Intent.ActionCreateDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType(mime);
        if (name is not null)
            intent.PutExtra(Intent.ExtraTitle, name);
        var pending = new TaskCompletionSource<Android.Net.Uri?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _destination = pending;
        try { StartActivityForResult(intent, SelectDocumentRequest); }
        catch
        {
            _destination = null;
            throw;
        }
        return pending.Task;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != SelectDocumentRequest)
            return;
        var pending = _destination;
        _destination = null;
        pending?.TrySetResult(resultCode == Result.Ok ? data?.Data : null);
    }

    protected override void OnDestroy()
    {
        _destination?.TrySetCanceled();
        _destination = null;
        base.OnDestroy();
    }
}
