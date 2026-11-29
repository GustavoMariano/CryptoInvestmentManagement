using System.IO;
using CryptoInvestmentManagement.Infra.Files;

namespace CryptoInvestmentManagement.Desktop.Services;

public sealed record DesktopLaunchOptions(string? ValidationRoot, bool ShowCharts)
{
    public static DesktopLaunchOptions Parse(IReadOnlyList<string> args)
    {
        string? root = null;
        var charts = false;
        for (var index = 0; index < args.Count; index++)
        {
            switch (args[index])
            {
                case "--validation-root" when root is null && index + 1 < args.Count:
                    root = ValidateTemporaryRoot(args[++index]);
                    break;
#if DEBUG
                case "--validate-charts" when !charts:
                    charts = true;
                    break;
#endif
                default:
                    throw new ArgumentException("The startup arguments are invalid.", nameof(args));
            }
        }

        if (charts && root is null)
            throw new ArgumentException("Chart validation requires isolated local data.", nameof(args));
        return new DesktopLaunchOptions(root, charts);
    }

    private static string ValidateTemporaryRoot(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("Use an absolute validation path.", nameof(path));

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var temporary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        var production = Path.TrimEndingDirectorySeparator(Path.GetFullPath(LocalPaths.Root));
        if (!IsBelow(root, temporary) || IsBelow(root, production) || IsBelow(production, root) ||
            string.Equals(root, production, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use a dedicated subdirectory of the local temporary folder.", nameof(path));

        RequireRegularDirectory(temporary);
        for (var directory = root; IsBelow(directory, temporary); directory = Path.GetDirectoryName(directory)!)
            RequireRegularDirectory(directory);

        foreach (var name in new[] { "Data", "Settings", "Cache", "Logs" })
            RequireRegularDirectory(Path.Combine(root, name));
        foreach (var name in new[]
        {
            "Data/CIM.db", "Data/CIM.db.cim-lock", "Data/CIM.db-wal", "Data/CIM.db-shm", "Data/CIM.db-journal",
            "Cache/market-binance-v1.db", "Cache/market-binance-v1.db-wal", "Cache/market-binance-v1.db-shm",
            "Cache/market-binance-v1.db-journal", "Settings/settings.json", "Logs/cim.lock", "Logs/cim.log",
            "Logs/cim.1.log", "Logs/cim.2.log"
        })
            RequireRegularPath(Path.Combine(root, name), directory: false);
        return root;
    }

    private static bool IsBelow(string path, string directory) =>
        path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void RequireRegularDirectory(string path) => RequireRegularPath(path, directory: true);

    private static void RequireRegularPath(string path, bool directory)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.Directory) != directory || attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new ArgumentException("Validation storage must use regular local paths.", nameof(path));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            // The application will create the dedicated directory when a preference is saved.
        }
    }
}
