using CryptoInvestmentManagement.Mobile.Diagnostics;
using LiveChartsCore.SkiaSharpView.Maui;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp.Views.Maui.Controls.Hosting;

namespace CryptoInvestmentManagement.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>().UseSkiaSharp().UseLiveCharts();
        builder.Services.AddSingleton(_ => new PocRunner(CreatePrivateRoot()));
        builder.Services.AddSingleton(services => new DiagnosticPage(services.GetRequiredService<PocRunner>()));
        return builder.Build();
    }

    private static string CreatePrivateRoot()
    {
#if ANDROID
        var directory = Android.App.Application.Context.NoBackupFilesDir?.AbsolutePath
            ?? throw new IOException("The Android no-backup directory is unavailable.");
#elif IOS
        var directory = Foundation.NSSearchPath.GetDirectories(
            Foundation.NSSearchPathDirectory.ApplicationSupportDirectory, Foundation.NSSearchPathDomain.User, true).First();
#endif
        var root = Path.Combine(directory, "CIM-M002");
        Directory.CreateDirectory(root);
#if IOS
        using var url = Foundation.NSUrl.FromFilename(root);
        using var excluded = Foundation.NSNumber.FromBoolean(true);
        if (!url.SetResource(Foundation.NSUrl.IsExcludedFromBackupKey, excluded, out var error))
            throw new IOException($"The iOS wallet directory could not be excluded from backup ({error?.Code}).");
#endif
        return root;
    }
}
