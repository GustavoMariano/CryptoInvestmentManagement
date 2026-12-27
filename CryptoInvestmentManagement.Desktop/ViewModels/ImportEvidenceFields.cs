using System.Collections.ObjectModel;
using System.Globalization;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Services.Import;

namespace CryptoInvestmentManagement.Desktop.ViewModels;

public sealed class ImportOpeningRow
{
    public string Account { get; set; } = "Spot";
    public string Asset { get; set; } = "";
    public string CoverageSource { get; set; } = "";
    public bool FromInception { get; set; }
    public string Quantity { get; set; } = "";
    public string Capital { get; set; } = "";
    public string OpeningSource { get; set; } = "";
}

public sealed class ImportHistoricalRow
{
    public string Record { get; set; } = "";
    public string Amount { get; set; } = "";
    public string Source { get; set; } = "";
    public bool Fee { get; set; }
    public string Continuity { get; set; } = "";
    public string Settlement { get; set; } = "";
    public string TradeSide { get; set; } = "";
}

public sealed class ImportReferenceRow
{
    public string Record { get; set; } = "";
    public string Scope { get; set; } = "";
    public string Identity { get; set; } = "";
}

public sealed class ImportEvidenceFields(LocalizationSource texts)
{
    public ObservableCollection<ImportOpeningRow> Openings { get; } = [];
    public ObservableCollection<ImportHistoricalRow> History { get; } = [];
    public ObservableCollection<ImportReferenceRow> References { get; } = [];

    public (PositionReconstructionEvidence Evidence, Dictionary<int, BinanceMovementReference> References) Read(DateTimeOffset start)
    {
        var coverage = new Dictionary<InventoryKey, InventoryCoverage>();
        var operations = new Dictionary<int, HistoricalOperationEvidence>();
        var fees = new Dictionary<int, HistoricUsdAmount>();
        var references = new Dictionary<int, BinanceMovementReference>();
        foreach (var row in Openings)
        {
            var key = new InventoryKey(Required(row.Account), Required(row.Asset));
            var source = new LocalImportEvidence(Required(row.CoverageSource));
            var openingSource = new LocalImportEvidence(Required(row.OpeningSource));
            if (row.FromInception && (!string.IsNullOrWhiteSpace(row.Quantity) || !string.IsNullOrWhiteSpace(row.Capital)))
                throw new FormatException();
            var value = row.FromInception
                ? new InventoryCoverage(source, ZeroFromInception: openingSource)
                : new InventoryCoverage(source, new InventoryOpening(start, NonNegative(row.Quantity),
                    string.IsNullOrWhiteSpace(row.Capital) ? null : NonNegative(row.Capital), openingSource));
            if (!coverage.TryAdd(key, value))
                throw new FormatException();
        }
        foreach (var row in History)
        {
            int record = RecordNumber(row.Record);
            var amount = string.IsNullOrWhiteSpace(row.Amount) ? null :
                new HistoricUsdAmount(NonNegative(row.Amount), new LocalImportEvidence(Required(row.Source)));
            var continuity = Optional(row.Continuity);
            var settlement = Optional(row.Settlement);
            var side = row.TradeSide.Trim().ToUpperInvariant() switch
            {
                "" => (HistoricalTradeSide?)null,
                "1" => HistoricalTradeSide.Purchase,
                "2" => HistoricalTradeSide.Sale,
                _ => throw new FormatException()
            };
            if (row.Fee)
            {
                if (amount is null || continuity is not null || settlement is not null || side is not null || !fees.TryAdd(record, amount))
                    throw new FormatException();
            }
            else if (amount is null && continuity is null && settlement is null && side is null ||
                     !operations.TryAdd(record, new(amount, continuity, settlement, side)))
                throw new FormatException();
        }
        foreach (var row in References)
        {
            if (!references.TryAdd(RecordNumber(row.Record), new(Required(row.Scope), Required(row.Identity))))
                throw new FormatException();
        }
        return (new PositionReconstructionEvidence(coverage, operations, fees), references);
    }

    private decimal NonNegative(string value) => texts.TryParseDecimal(value, out var result) && result >= 0
        ? result : throw new FormatException();
    private static int RecordNumber(string value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var record)
        && record >= 2 ? record : throw new FormatException();
    private static string Required(string value) => string.IsNullOrWhiteSpace(value) ? throw new FormatException() : value.Trim();
    private static LocalImportEvidence? Optional(string value) => string.IsNullOrWhiteSpace(value) ? null : new(value.Trim());
}
