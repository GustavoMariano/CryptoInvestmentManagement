using CryptoInvestmentManagement.Infra.Files;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Services.Export;

public sealed class PortfolioExporter
{
    public void Export(string path, PortfolioSnapshot snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(snapshot);

        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".xlsx":
                AtomicFile.Write(path, stream => XlsxPortfolioWriter.Write(stream, snapshot));
                break;
            case ".csv":
                AtomicFile.Write(path, stream => CsvPortfolioWriter.Write(stream, snapshot));
                break;
            default:
                throw new ArgumentException("Choose an .xlsx or .csv destination.", nameof(path));
        }
    }
}
