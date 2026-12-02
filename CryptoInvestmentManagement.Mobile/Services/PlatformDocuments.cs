namespace CryptoInvestmentManagement.Mobile.Services;

internal sealed record SelectedDocument(string Name, Func<Task<Stream>> OpenAsync);

internal static class PlatformDocuments
{
    public static async Task<SelectedDocument?> PickAsync(string title)
    {
#if ANDROID
        var activity = CurrentActivity();
        var source = await activity.SelectDocumentAsync();
        if (source is null)
            return null;
        var resolver = activity.ContentResolver ?? throw new IOException("The document provider is unavailable.");
        var name = await Task.Run(() =>
        {
            using var cursor = resolver.Query(source, [Android.Provider.IOpenableColumns.DisplayName], null, null, null);
            return cursor is not null && cursor.MoveToFirst() ? cursor.GetString(0) : null;
        });
        return new SelectedDocument(name ?? "wallet.db", () => Task.FromResult(
            resolver.OpenInputStream(source) ?? throw new IOException("The selected document could not be read.")));
#else
        var picked = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = title });
        return picked is null ? null : new SelectedDocument(picked.FileName, picked.OpenReadAsync);
#endif
    }

    public static async Task<DocumentDelivery> DeliverAsync(string path, string title, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
#if ANDROID
        var activity = CurrentActivity();
        var destination = await activity.SelectDocumentAsync(Path.GetFileName(path), MimeType(path));
        if (destination is null)
            return DocumentDelivery.Canceled;

        await Task.Run(async () =>
        {
            var resolver = activity.ContentResolver ?? throw new IOException("The document provider is unavailable.");
            try
            {
                await using var source = File.OpenRead(path);
                await using var target = resolver.OpenOutputStream(destination, "w")
                    ?? throw new IOException("The selected document could not be opened for writing.");
                await source.CopyToAsync(target, cancellation).ConfigureAwait(false);
                await target.FlushAsync(cancellation).ConfigureAwait(false);
            }
            catch
            {
                // ACTION_CREATE_DOCUMENT grants access to the newly created document only.
                try { Android.Provider.DocumentsContract.DeleteDocument(resolver, destination); }
                catch (Java.Lang.Exception) { }
                throw;
            }
        });
        return DocumentDelivery.Saved;
#else
        await Share.Default.RequestAsync(new ShareFileRequest(title, new ShareFile(path, MimeType(path))));
        return DocumentDelivery.Shared;
#endif
    }

#if ANDROID
    private static MainActivity CurrentActivity() =>
        Microsoft.Maui.ApplicationModel.Platform.CurrentActivity as MainActivity
            ?? throw new IOException("The document picker requires an active window.");
#endif

    private static string MimeType(string path) => Path.GetExtension(path) switch
    {
        ".csv" => "text/csv",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        _ => "application/octet-stream"
    };
}
