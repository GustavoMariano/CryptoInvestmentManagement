namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal sealed record Destination(string Key, string Route)
{
    public string Icon => $"tab_{Route}.png";
}

internal static class Destinations
{
    public static IReadOnlyList<Destination> All { get; } = Array.AsReadOnly(new Destination[]
    {
        new("Portfolio", "portfolio"),
        new("Simulators", "simulators"),
        new("Goals", "goals"),
        new("History", "history"),
        new("Settings", "settings")
    });

    public static Destination Initial => All[0];
}
