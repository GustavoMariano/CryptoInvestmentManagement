using System.Globalization;
using System.Text;
using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Infra.Files;
using CryptoInvestmentManagement.Services.Export;
using CryptoInvestmentManagement.Services.Portfolio;
using CryptoInvestmentManagement.Tests.MarketData;
using CryptoInvestmentManagement.Tests.Storage;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using Microsoft.VisualBasic.FileIO;
using Xunit;

namespace CryptoInvestmentManagement.Tests.Export;

public sealed class PortfolioExportTests
{
    [Fact]
    public void XlsxUsesNumericMoneyPercentAndUtcDateWithoutRecalculatingTheSnapshot()
    {
        using var test = new ExportFixture();
        var id = test.Add("BTC", 3m, 6m, 0m);
        test.Price("BTC", 2.25m);
        var snapshot = test.Portfolio.Load();
        var before = TemporaryWallet.Fingerprint(test.Files.DatabasePath);
        var path = test.Export("portfolio.xlsx", snapshot);
        using var workbook = SpreadsheetDocument.Open(path, false);
        AssertValidWorkbook(workbook);

        var positions = Sheet(workbook, "Positions");
        var totals = Sheet(workbook, "Summary");
        Assert.Equal("N2", positions.GetFirstChild<AutoFilter>()!.Reference!.Value!.Split(':')[1]);
        var frozen = positions.Descendants<Pane>().Single();
        Assert.Equal(PaneStateValues.Frozen, frozen.State!.Value);
        Assert.Equal("A2", frozen.TopLeftCell!.Value);
        Assert.All(positions.Descendants<Column>(), column => Assert.True(column.Width!.Value > 10d));

        Assert.Equal("BTC", Cell(positions, "A2").InnerText);
        Assert.Equal(3m, Number(positions, "B2"));
        Assert.Equal(snapshot.Summary.Positions.Single().AveragePurchaseValue, Number(positions, "C2"));
        Assert.Equal(2.25m, Number(positions, "D2"));
        Assert.Equal(6m, Number(positions, "E2"));
        Assert.Equal(6.75m, Number(positions, "F2"));
        Assert.Equal(0.75m, Number(positions, "G2"));
        Assert.Equal(0.125m, Number(positions, "H2"));
        Assert.Equal(1m, Number(positions, "I2"));
        Assert.Equal(1m, Number(positions, "J2"));
        Assert.Equal(0m, Number(positions, "K2"));
        Assert.Equal("Cached", Cell(positions, "L2").InnerText);
        Assert.Equal((decimal)test.Now.UtcDateTime.ToOADate(), Number(positions, "M2"), precision: 8);
        Assert.Equal("Binance", Cell(positions, "N2").InnerText);
        Assert.Contains("USD", NumberFormat(workbook, Cell(positions, "E2")));
        Assert.EndsWith("%", NumberFormat(workbook, Cell(positions, "H2")));
        Assert.Contains("UTC", NumberFormat(workbook, Cell(positions, "M2")));

        Assert.Equal("Complete", Cell(totals, "B2").InnerText);
        Assert.Equal(snapshot.Summary.TotalInvested, Number(totals, "B3"));
        Assert.Equal(snapshot.Summary.CurrentValue, Number(totals, "B4"));
        Assert.Equal(snapshot.Summary.TotalProfit, Number(totals, "B6"));
        Assert.Equal(0.125m, Number(totals, "B7"));
        Assert.Empty(workbook.WorkbookPart!.WorksheetParts.SelectMany(part => part.Worksheet!.Descendants<CellFormula>()));
        Assert.Equal(6m, test.Files.Service.GetCoinById(id)!.AmountInvested);
        Assert.Equal(before, TemporaryWallet.Fingerprint(test.Files.DatabasePath));
        Assert.Empty(test.Http.Requests);
    }

    [Fact]
    public void XlsxKeepsExactHighPrecisionAsMarkedTextAndTinyNumbersAsNumbers()
    {
        using var test = new ExportFixture();
        const decimal exact = 9007199254740993.123456789m;
        const decimal tiny = 0.0000000000000000000000000001m;
        test.Add("EXACT", 1m, exact, 0m);
        test.Add("TINY", tiny, tiny, 0m);
        test.Price("TINY", tiny);
        var path = test.Export("precision.xlsx");

        using var workbook = SpreadsheetDocument.Open(path, false);
        AssertValidWorkbook(workbook);
        var positions = Sheet(workbook, "Positions");
        var amount = Cell(positions, "E2");
        Assert.Equal(CellValues.InlineString, amount.DataType!.Value);
        Assert.Equal("9007199254740993.123456789", amount.InnerText);
        var formats = workbook.WorkbookPart!.WorkbookStylesPart!.Stylesheet!.CellFormats!;
        var style = Assert.IsType<CellFormat>(formats.ChildElements[(int)amount.StyleIndex!.Value]);
        Assert.True(style.ApplyFill!.Value);
        Assert.Contains("exact decimal values as text", Cell(Sheet(workbook, "Summary"), "B11").InnerText);
        Assert.Equal(tiny, Number(positions, "B3"));
        Assert.Equal(tiny, Number(positions, "D3"));
        Assert.Contains("E+00", NumberFormat(workbook, Cell(positions, "D3")));
    }

    [Fact]
    public void XlsxMarksHighPrecisionPercentWithoutShiftingItsDecimalDigits()
    {
        using var test = new ExportFixture();
        test.Add("BTC", 1m, 3m, 0m);
        test.Price("BTC", 4m);
        var snapshot = test.Portfolio.Load();
        var path = test.Export("percentage.xlsx", snapshot);
        using var workbook = SpreadsheetDocument.Open(path, false);
        var row = Cell(Sheet(workbook, "Positions"), "H2");
        Assert.Equal(CellValues.InlineString, row.DataType!.Value);
        Assert.Equal(DecimalInput.Format(snapshot.Summary.ReturnPercentage!.Value, CultureInfo.InvariantCulture) + "%", row.InnerText);
    }

    [Fact]
    public void PartialAndStaleValuationsAreExplicitInBothFormats()
    {
        using var test = new ExportFixture();
        test.Add("BTC", 2m, 5m, 0m);
        test.Add("UNLISTED", 3m, 6m, -2m);
        test.Price("BTC", 4m, TimeSpan.FromMinutes(11));
        var snapshot = test.Portfolio.Load();

        using var workbook = SpreadsheetDocument.Open(test.Export("partial.xlsx", snapshot), false);
        var positions = Sheet(workbook, "Positions");
        var totals = Sheet(workbook, "Summary");
        Assert.Equal("Stale", Cell(positions, "L2").InnerText);
        Assert.Equal("Unavailable", Cell(positions, "L3").InnerText);
        Assert.Null(Cell(positions, "D3").CellValue);
        Assert.Null(Cell(positions, "M3").CellValue);
        Assert.Equal(0m, Number(positions, "K2"));
        Assert.Equal("Partial (includes stale quotes)", Cell(totals, "B2").InnerText);
        Assert.Equal(11m, Number(totals, "B3"));
        Assert.Null(Cell(totals, "B4").CellValue);
        Assert.Equal(8m, Number(totals, "B5"));
        Assert.Equal(1m, Number(totals, "B9"));

        var csv = ReadCsv(test.Export("partial.csv", snapshot));
        Assert.Equal("Partial (includes stale quotes)", csv[1][12]);
        Assert.Equal("11", csv[1][5]);
        Assert.Empty(csv[1][6]);
        Assert.Equal("8", csv[1][15]);
        Assert.Equal("Stale", csv[2][12]);
        Assert.Equal("Unavailable", csv[3][12]);
        Assert.Empty(csv[3][4]);
    }

    [Fact]
    public void EmptyPortfolioHasHeadersAndZeroTotalsInBothFormats()
    {
        using var test = new ExportFixture();
        using var workbook = SpreadsheetDocument.Open(test.Export("empty.xlsx"), false);
        AssertValidWorkbook(workbook);
        Assert.Single(Sheet(workbook, "Positions").Descendants<Row>());
        Assert.Equal("Empty", Cell(Sheet(workbook, "Summary"), "B2").InnerText);
        Assert.Equal(0m, Number(Sheet(workbook, "Summary"), "B3"));
        var csv = ReadCsv(test.Export("empty.csv"));
        Assert.Equal(2, csv.Count);
        Assert.Equal("TOTAL", csv[1][0]);
        Assert.Equal("Empty", csv[1][12]);
        Assert.Equal("0", csv[1][17]);
    }

    [Fact]
    public void CsvUsesUtf8InvariantDecimalsEscapedTextAndExactValues()
    {
        using var test = new ExportFixture();
        const string symbol = "AÇÃO, \"special\"\r\nÉTER";
        const decimal exact = 9007199254740993.123456789m;
        test.Add(symbol, 1m, exact, -0.001m);
        test.Add("BTC", 2m, 4m, 0m);
        test.Price("BTC", 3m);
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pt-BR");
        string path;
        try { path = test.Export("precise.csv"); }
        finally { CultureInfo.CurrentCulture = before; }

        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        var csv = ReadCsv(path);
        Assert.All(csv, row => Assert.Equal(18, row.Length));
        Assert.Equal(symbol, csv[2][1]);
        Assert.Equal("9007199254740993.123456789", csv[2][5]);
        Assert.Equal("-0.001", csv[2][11]);
        Assert.Equal("50", csv[3][8]);
        Assert.Equal(test.Now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture), csv[3][13]);
        Assert.Equal("Binance", csv[3][14]);
    }

    [Theory]
    [InlineData("=1+1")]
    [InlineData(" +1")]
    [InlineData("-1")]
    [InlineData("@test")]
    [InlineData("\tlabel")]
    [InlineData("\r\nlabel")]
    [InlineData("\uFEFF=label")]
    [InlineData("＝label")]
    public void CsvProtectsFormulaLikeTextAndXlsxWritesSymbolsAsInlineStrings(string symbol)
    {
        using var test = new ExportFixture();
        test.Add(symbol, 1m, 1m, 0m);
        Assert.Equal("'" + symbol, ReadCsv(test.Export("protected.csv"))[2][1]);
        using var workbook = SpreadsheetDocument.Open(test.Export("protected.xlsx"), false);
        var cell = Cell(Sheet(workbook, "Positions"), "A2");
        Assert.Equal(CellValues.InlineString, cell.DataType!.Value);
        Assert.Null(cell.CellFormula);
    }

    [Fact]
    public void XlsxProtectsLiteralEscapeTokensAndIllegalXmlCharacters()
    {
        using var test = new ExportFixture();
        test.Add("A_x0042_\u0001Z", 1m, 1m, 0m);
        using var workbook = SpreadsheetDocument.Open(test.Export("xml.xlsx"), false);
        AssertValidWorkbook(workbook);
        Assert.Equal("A_x005F_x0042__x0001_Z", Cell(Sheet(workbook, "Positions"), "A2").InnerText);
    }

    [Theory]
    [InlineData("xlsx")]
    [InlineData("csv")]
    public void ExistingDestinationIsPreservedEvenWhenOpen(string extension)
    {
        using var test = new ExportFixture();
        var path = test.Files.PathFor("existing." + extension);
        File.WriteAllText(path, "existing content");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<DestinationExistsException>(() => test.Export(Path.GetFileName(path)));
        Assert.Equal("existing content", File.ReadAllText(path));
        Assert.Empty(test.Files.StagingFiles);
    }

    [Fact]
    public void InvalidPathsAndExcelCellLimitsLeaveNoPartialFile()
    {
        using var test = new ExportFixture();
        test.Add(new string('A', 32768), 1m, 1m, 0m);
        Assert.Throws<InvalidDataException>(() => test.Export("too-long.xlsx"));
        Assert.False(File.Exists(test.Files.PathFor("too-long.xlsx")));
        Assert.Throws<ArgumentException>(() => test.Export("unsupported.txt"));
        Assert.Throws<DirectoryNotFoundException>(() => test.Export("missing/failure.csv"));
        Assert.Equal(32768, ReadCsv(test.Export("exact.csv"))[2][1].Length);
        Assert.Empty(test.Files.StagingFiles);
    }

    [Fact]
    public void AtomicPublicationPreservesDestinationCreatedByAConcurrentWriter()
    {
        using var files = new TemporaryWallet();
        var path = files.PathFor("race.csv");
        var failure = Assert.Throws<DestinationExistsException>(() => AtomicFile.Write(path, stream =>
        {
            stream.WriteByte(65);
            File.WriteAllText(path, "other writer");
        }));
        Assert.IsAssignableFrom<IOException>(failure.InnerException);
        Assert.Equal("other writer", File.ReadAllText(path));
        Assert.Empty(files.StagingFiles);
    }

    [Fact]
    public void AtomicWriterPreservesOriginalExceptionAndRemovesStaging()
    {
        using var files = new TemporaryWallet();
        var path = files.PathFor("aborted.csv");
        var original = new IOException("Synthetic disk failure.");
        Assert.Same(original, Assert.Throws<IOException>(() => AtomicFile.Write(path, stream =>
        {
            stream.WriteByte(65);
            throw original;
        })));
        Assert.False(File.Exists(path));
        Assert.Empty(files.StagingFiles);
    }

    private static void AssertValidWorkbook(SpreadsheetDocument workbook)
    {
        var errors = new OpenXmlValidator().Validate(workbook, TestContext.Current.CancellationToken)
            .Select(error => $"{error.Path?.XPath} {error.Description}").ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors));
    }

    private static Worksheet Sheet(SpreadsheetDocument workbook, string name)
    {
        var part = workbook.WorkbookPart!;
        var sheet = part.Workbook!.Descendants<Sheet>().Single(sheet => sheet.Name!.Value == name);
        return ((WorksheetPart)part.GetPartById(sheet.Id!.Value!)).Worksheet!;
    }

    private static Cell Cell(Worksheet sheet, string address) =>
        sheet.Descendants<Cell>().Single(cell => cell.CellReference!.Value == address);

    private static decimal Number(Worksheet sheet, string address)
    {
        var cell = Cell(sheet, address);
        Assert.Equal(CellValues.Number, cell.DataType!.Value);
        return decimal.Parse(cell.InnerText, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private static string NumberFormat(SpreadsheetDocument workbook, Cell cell)
    {
        var styles = workbook.WorkbookPart!.WorkbookStylesPart!.Stylesheet!;
        var format = Assert.IsType<CellFormat>(styles.CellFormats!.ChildElements[(int)cell.StyleIndex!.Value]);
        return styles.NumberingFormats!.OfType<NumberingFormat>()
            .Single(numberFormat => numberFormat.NumberFormatId!.Value == format.NumberFormatId!.Value).FormatCode!.Value!;
    }

    private static List<string[]> ReadCsv(string path)
    {
        using var parser = new TextFieldParser(path, Encoding.UTF8)
        {
            TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false
        };
        parser.SetDelimiters(",");
        var rows = new List<string[]>();
        while (!parser.EndOfData)
            rows.Add(parser.ReadFields()!);
        return rows;
    }

    private sealed class ExportFixture : IDisposable
    {
        private readonly MarketTestContext _market = new();

        internal ExportFixture()
        {
            Files.Database.InitializeNew();
            Portfolio = new PortfolioService(Files.Service, _market.Service(
                _ => throw new InvalidOperationException("No HTTP request is expected during export."), out var http));
            Http = http;
        }

        internal TemporaryWallet Files { get; } = new();
        internal ScriptedHandler Http { get; }
        internal PortfolioService Portfolio { get; }
        internal DateTimeOffset Now => _market.Clock.GetUtcNow();

        internal int Add(string symbol, decimal quantity, decimal invested, decimal target)
        {
            var position = new Coin(0, symbol, quantity, invested, target);
            Files.Service.InsertCoin(position);
            return position.Id;
        }

        internal void Price(string symbol, decimal value, TimeSpan age = default)
        {
            var moment = Now - age;
            _market.Cache.Save([new MarketPrice(symbol, symbol + "USD", value, moment, moment)]);
        }

        internal string Export(string name, PortfolioSnapshot? snapshot = null)
        {
            var path = Files.PathFor(name);
            new PortfolioExporter().Export(path, snapshot ?? Portfolio.Load());
            return path;
        }

        public void Dispose()
        {
            _market.Dispose();
            Files.Dispose();
        }
    }
}
