namespace CryptoInvestmentManagement.Mobile.Services;

internal sealed class MobileStorage(string privateDirectory, bool diagnostics = false)
{
    public string Root { get; } = Path.Combine(Path.GetFullPath(privateDirectory), diagnostics ? "CIM-M002" : "CIM");
    public string Wallet => Path.Combine(Root, "Data", "CIM.db");
    public string Settings => Path.Combine(Root, "Settings", "settings.json");
    public string Quotes => Path.Combine(Root, "Cache", "market-binance-v1.db");
    public string Logs => Path.Combine(Root, "Logs");
}
