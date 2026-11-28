namespace CryptoInvestmentManagement.Infra.Files;

public static class LocalPaths
{
    public static string Root
    {
        get
        {
            var directory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(directory))
                throw new InvalidOperationException("Local application data is not available.");
            return Path.Combine(directory, "CryptoInvestmentManagement");
        }
    }
}
