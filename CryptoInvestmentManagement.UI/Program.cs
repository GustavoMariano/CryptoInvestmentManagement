using CryptoInvestmentManagement.Infra.Features;
using CryptoInvestmentManagement.Infra.Cache;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.Services.MarketData;
using Microsoft.Data.Sqlite;

namespace CryptoInvestmentManagement.UI;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        CoinAppService service;
        try
        {
            var wallet = new WalletDatabase(WalletDatabase.DefaultPath);
            if (!PrepareWallet(wallet))
                return;
            service = new CoinAppService(new CoinORM(wallet));
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                                               or SqliteException or InvalidOperationException or ArgumentException)
        {
            var detail = exception switch
            {
                InvalidDataException => exception.Message,
                SqliteException { SqliteErrorCode: SQLitePCL.raw.SQLITE_CORRUPT or SQLitePCL.raw.SQLITE_NOTADB }
                    => "SQLite reported an invalid or damaged wallet file.",
                _ => "Check the file and folder permissions and close other applications using the wallet."
            };
            MessageBox.Show($"CIM could not open the wallet. {detail}",
                "CIM wallet", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var cachePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CryptoInvestmentManagement", "Cache", "market-binance-v1.db");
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
        Application.Run(new MainForm(service, new MarketQuoteService(http, new MarketQuoteCache(cachePath))));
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
