namespace CryptoInvestmentManagement.Mobile.Services;

internal static class PlatformStorage
{
    public static MobileStorage Locate(bool diagnostics = false)
    {
#if ANDROID
        var directory = Android.App.Application.Context.NoBackupFilesDir?.AbsolutePath
            ?? throw new IOException("The Android no-backup directory is unavailable.");
#elif IOS
        var directory = Foundation.NSSearchPath.GetDirectories(
            Foundation.NSSearchPathDirectory.ApplicationSupportDirectory, Foundation.NSSearchPathDomain.User, true).First();
#endif
        return new MobileStorage(directory, diagnostics);
    }

    public static void Prepare(MobileStorage storage)
    {
        Directory.CreateDirectory(storage.Root);
#if IOS
        using var url = Foundation.NSUrl.FromFilename(storage.Root);
        using var excluded = Foundation.NSNumber.FromBoolean(true);
        if (!url.SetResource(Foundation.NSUrl.IsExcludedFromBackupKey, excluded, out var error))
        {
            throw new IOException($"The iOS wallet directory could not be excluded from backup ({error?.Code}).");
        }
#endif
    }
}
