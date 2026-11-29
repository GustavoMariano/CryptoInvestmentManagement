using CryptoInvestmentManagement.Infra.Cache;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Files;
using CryptoInvestmentManagement.Infra.Settings;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.Services.Export;
using CryptoInvestmentManagement.Services.History;
using CryptoInvestmentManagement.Services.MarketData;
using CryptoInvestmentManagement.Services.Portfolio;
using CryptoInvestmentManagement.UI.Shared;

namespace CryptoInvestmentManagement.UI;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        LocalDiagnosticLog? diagnostics = null;
        try
        {
            if (ApplicationActivity.IsMaintenanceInProgress())
            {
                MessageBox.Show("Wait for CIM setup or uninstall to finish, then open CIM again.", "CIM",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var root = LocalPaths.Root;
            diagnostics = new LocalDiagnosticLog(Path.Combine(root, "Logs"));
            var wallet = new WalletDatabase(WalletDatabase.DefaultPath, diagnostics);
            if (!PrepareWallet(wallet))
                return;

            var coins = new CoinAppService(new CoinORM(wallet));
            var cache = new MarketQuoteCache(Path.Combine(root, "Cache", "market-binance-v1.db"));
            var settings = new LocalSettingsStore(Path.Combine(root, "Settings", "settings.json"));
            using var http = new HttpClient(new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                AllowAutoRedirect = false,
                AutomaticDecompression = System.Net.DecompressionMethods.All
            })
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("CryptoInvestmentManagement/2.0");
            var history = new PortfolioHistoryService(new HistoryStore(wallet), settings, diagnostics: diagnostics);
            var portfolio = new PortfolioService(coins, new MarketQuoteService(http, cache), history);
            Application.Run(new MainForm(coins, portfolio, new PortfolioExporter(), settings, diagnostics));
        }
        catch (Exception error)
        {
            ErrorDialog.Show(null, "CIM could not start", error, diagnostics, DiagnosticEvent.WalletStartup);
        }
    }

    private static bool PrepareWallet(WalletDatabase wallet)
    {
        if (wallet.Exists)
        {
            wallet.ValidateOrUpgrade();
            return true;
        }

        var choice = MessageBox.Show(
            "CIM stores your wallet in your local application data. On first use, choose how to set it up.\n\n" +
            "Yes: choose the legacy wallet you want to import. If you have several copies, confirm which one you used.\n" +
            "No: create an empty wallet.\nCancel: exit without setting up a wallet.",
            "Set up CIM wallet", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button3);

        if (choice == DialogResult.No)
        {
            wallet.InitializeNew();
            return true;
        }

        if (choice != DialogResult.Yes)
            return false;

        using var dialog = new OpenFileDialog
        {
            Title = "Choose the legacy CIM wallet",
            Filter = "SQLite wallet (*.db)|*.db|All files (*.*)|*.*",
            InitialDirectory = AppContext.BaseDirectory,
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog() != DialogResult.OK)
            return false;

        wallet.ImportLegacy(dialog.FileName);
        return true;
    }
}
