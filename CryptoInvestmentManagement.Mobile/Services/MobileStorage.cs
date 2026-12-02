namespace CryptoInvestmentManagement.Mobile.Services;

internal sealed class MobileStorage(string privateDirectory, bool diagnostics = false)
{
    public string Root { get; } = Path.Combine(Path.GetFullPath(privateDirectory), diagnostics ? "CIM-M002" : "CIM");
    public string Wallet => Path.Combine(Root, "Data", "CIM.db");
    public string Settings => Path.Combine(Root, "Settings", "settings.json");
    public string Quotes => Path.Combine(Root, "Cache", "market-binance-v1.db");
    public string Logs => Path.Combine(Root, "Logs");
    public string Transfers => Path.Combine(Root, "Transfers");
    public string RecoveryBackups => Path.Combine(Root, "Backups");
    internal string PendingErasure => Root + ".erase";

    public bool BeginErasure()
    {
        if (ExistsDirectory(PendingErasure))
            return false;
        if (!ExistsDirectory(Root))
            return false;
        Directory.Move(Root, PendingErasure);
        return true;
    }

    public void FinishErasure()
    {
        if (ExistsDirectory(PendingErasure))
            DeleteOwnedTree(PendingErasure);
    }

    internal static void DeleteOwnedTree(string path)
    {
        var attributes = File.GetAttributes(path);
        if (!attributes.HasFlag(FileAttributes.Directory))
        {
            File.Delete(path);
            return;
        }
        if (!attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            foreach (var child in Directory.EnumerateFileSystemEntries(path))
                DeleteOwnedTree(child);
        }
        Directory.Delete(path, recursive: false);
    }

    private static bool ExistsDirectory(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("The private storage root is not a regular directory.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}
