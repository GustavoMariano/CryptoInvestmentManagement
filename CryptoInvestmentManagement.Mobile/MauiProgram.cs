using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Mobile.ViewModels;
using LiveChartsCore.SkiaSharpView.Maui;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp.Views.Maui.Controls.Hosting;

namespace CryptoInvestmentManagement.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseSkiaSharp().UseLiveCharts();
#if CIM_DIAGNOSTICS
        builder.UseMauiApp<DiagnosticApp>();
        builder.Services.AddSingleton(_ => PlatformStorage.Locate(diagnostics: true));
        builder.Services.AddSingleton(services => new DiagnosticPage(services.GetRequiredService<MobileStorage>()));
#else
        builder.UseMauiApp<App>();
#if ANDROID
        builder.ConfigureMauiHandlers(handlers => handlers.AddHandler<AppShell, MobileShellRenderer>());
#endif
        builder.Services.AddScoped(_ => PlatformStorage.Locate());
        builder.Services.AddScoped(services => new MobileServices(services.GetRequiredService<MobileStorage>(),
            prepareStorage: PlatformStorage.Prepare));
        builder.Services.AddScoped(_ => new MobilePreferences());
        builder.Services.AddScoped(_ => new PortfolioState());
        builder.Services.AddScoped(services => new AppShell(services.GetRequiredService<MobilePreferences>(),
            services.GetRequiredService<MobileServices>(), services.GetRequiredService<PortfolioState>()));
#endif
        return builder.Build();
    }
}
