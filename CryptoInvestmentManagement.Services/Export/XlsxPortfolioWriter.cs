using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Services.Portfolio;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace CryptoInvestmentManagement.Services.Export;

internal static class XlsxPortfolioWriter
{
    private const uint HeaderStyle = 1, UsdStyle = 2, PercentStyle = 3, DateStyle = 4, ExactTextStyle = 5,
        SmallUsdStyle = 6, SmallPercentStyle = 7;
    private static readonly DateTime ExcelEpoch = new(1900, 1, 1);
    private static readonly DateTime ExcelLeapAdjustment = new(1900, 3, 1);

    internal static void Write(Stream stream, PortfolioSnapshot snapshot)
    {
        if (snapshot.Summary.Positions.Count >= 1_048_576)
            throw new InvalidDataException("This portfolio exceeds the row limit of an Excel worksheet. Choose CSV.");

        using var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook);
        var workbook = document.AddWorkbookPart();
        workbook.Workbook = new Workbook(new BookViews(new WorkbookView()), new Sheets());
        workbook.AddNewPart<WorkbookStylesPart>().Stylesheet = CreateStyles();

        var summary = snapshot.Summary;
        AddSheet(workbook, "Summary", [new("Portfolio total", ColumnKind.Text, 31), new("Value", ColumnKind.Text, 52)],
        [
            new("Valuation state", ExportTable.ValuationState(snapshot)),
            new("Invested (USD)", summary.TotalInvested, ColumnKind.Usd),
            new("Current value (USD)", summary.CurrentValue, ColumnKind.Usd),
            new("Valued subtotal (USD)", summary.ValuedSubtotal, ColumnKind.Usd),
            new("Profit or loss (USD)", summary.TotalProfit, ColumnKind.Usd),
            new("Return (%)", summary.ReturnPercentage, ColumnKind.Percent),
            new("Legacy target (USD)", summary.TotalLegacyTarget, ColumnKind.Usd),
            new("Valued positions", summary.ValuedPositionCount),
            new("Position count", summary.Positions.Count),
            new("Precision", "Amber cells preserve exact decimal values as text.")
        ]);
        AddSheet(workbook, "Positions", ExportTable.PositionColumns,
            ExportTable.Positions(snapshot).Select(row => new SheetRow(row)), filter: true);
    }

    private static void AddSheet(WorkbookPart workbook, string name, ExportColumn[] columns,
        IEnumerable<SheetRow> rows, bool filter = false)
    {
        var part = workbook.AddNewPart<WorksheetPart>();
        var widths = new Columns(columns.Select((column, index) => new Column
        {
            Min = (uint)index + 1, Max = (uint)index + 1, Width = column.Width, CustomWidth = true
        }));
        var data = new SheetData();
        data.AppendChild(new Row(columns.Select((column, index) =>
            TextCell(column.Header, HeaderStyle, CellAddress(index, 1)))) { RowIndex = 1 });

        uint rowNumber = 1;
        foreach (var row in rows)
        {
            rowNumber++;
            data.AppendChild(new Row(row.Values.Select((value, index) =>
                CreateCell(value, index == 1 && row.ValueKind is { } kind ? kind : columns[index].Kind,
                    CellAddress(index, rowNumber)))) { RowIndex = rowNumber });
        }

        part.Worksheet = new Worksheet(
            new SheetViews(new SheetView(new Pane
            {
                VerticalSplit = 1, TopLeftCell = "A2", ActivePane = PaneValues.BottomLeft, State = PaneStateValues.Frozen
            }) { WorkbookViewId = 0 }),
            widths, data);
        if (filter)
            part.Worksheet.Append(new AutoFilter { Reference = $"A1:{CellAddress(columns.Length - 1, rowNumber)}" });

        var sheets = workbook.Workbook!.GetFirstChild<Sheets>()!;
        sheets.AppendChild(new Sheet { Id = workbook.GetIdOfPart(part), SheetId = (uint)sheets.ChildElements.Count + 1, Name = name });
    }

    private static Cell CreateCell(object? value, ColumnKind kind, string address) => value switch
    {
        null => new Cell { CellReference = address },
        decimal number => DecimalCell(number, kind, address),
        int count => NumericCell(count.ToString(CultureInfo.InvariantCulture), 0, address),
        DateTimeOffset time => DateCell(time, address),
        string text => TextCell(text, 0, address),
        _ => throw new InvalidDataException("Unsupported Excel export cell.")
    };

    private static Cell DecimalCell(decimal value, ColumnKind kind, string address)
    {
        var exact = DecimalInput.Format(value, CultureInfo.InvariantCulture);
        var digits = string.Concat(exact.Where(char.IsAsciiDigit)).TrimStart('0').TrimEnd('0');
        if (digits.Length > 15)
            return TextCell(kind == ColumnKind.Percent ? exact + "%" : exact, ExactTextStyle, address);

        var small = Math.Abs(value) is > 0m and < 0.00000001m;
        return kind switch
        {
            // The calculator returns percentage points. Scaling in the cell value preserves the full decimal range.
            ColumnKind.Percent => NumericCell(exact + "E-2", small ? SmallPercentStyle : PercentStyle, address),
            ColumnKind.Usd => NumericCell(exact, small ? SmallUsdStyle : UsdStyle, address),
            _ => NumericCell(exact, 0, address)
        };
    }

    private static Cell DateCell(DateTimeOffset time, string address)
    {
        var utc = time.UtcDateTime;
        if (utc < ExcelEpoch)
            return TextCell(utc.ToString("O", CultureInfo.InvariantCulture), 0, address);

        var serial = utc.ToOADate() - (utc < ExcelLeapAdjustment ? 1 : 0);
        return NumericCell(serial.ToString("R", CultureInfo.InvariantCulture), DateStyle, address);
    }

    private static Cell TextCell(string value, uint style, string address)
    {
        if (value.Length > 32767)
            throw new InvalidDataException("A text value exceeds the Excel cell limit. Choose CSV.");

        // Encode XML-forbidden characters and protect literal SpreadsheetML escape sequences.
        var escaped = Regex.Replace(value, @"_(?=[xX][0-9a-fA-F]{4}_)", "_x005F_");
        escaped = Regex.Replace(escaped, @"[\x00-\x08\x0B\x0C\x0E-\x1F\uFFFE\uFFFF]",
            match => $"_x{(int)match.Value[0]:X4}_");
        XmlConvert.VerifyXmlChars(escaped);
        return new Cell(new InlineString(new Text(escaped) { Space = SpaceProcessingModeValues.Preserve }))
        {
            CellReference = address, DataType = CellValues.InlineString, StyleIndex = style
        };
    }

    private static Cell NumericCell(string value, uint style, string address) =>
        new(new CellValue(value)) { CellReference = address, DataType = CellValues.Number, StyleIndex = style };

    // The portfolio sheets use only the first fourteen columns.
    private static string CellAddress(int index, uint row) =>
        ((char)('A' + index)).ToString() + row.ToString(CultureInfo.InvariantCulture);

    private static Stylesheet CreateStyles() =>
        new(
            new NumberingFormats(
                Format(164, "\"USD \"#,##0.00##############"),
                Format(165, "0.00##############%"),
                Format(166, "yyyy-mm-dd hh:mm:ss \"UTC\""),
                Format(167, "\"USD \"0.##############E+00"),
                Format(168, "0.##############E+00%")) { Count = 5 },
            new Fonts(
                new Font(new FontSize { Val = 11 }, new FontName { Val = "Calibri" }),
                new Font(new Bold(), new FontSize { Val = 11 }, new Color { Rgb = "FFFFFFFF" },
                    new FontName { Val = "Calibri" })) { Count = 2 },
            new Fills(new Fill(new PatternFill { PatternType = PatternValues.None }),
                new Fill(new PatternFill { PatternType = PatternValues.Gray125 }),
                SolidFill("FF20354B"), SolidFill("FFFFE2A6")) { Count = 4 },
            new Borders(new Border()) { Count = 1 },
            new CellStyleFormats(new CellFormat()) { Count = 1 },
            new CellFormats(new CellFormat(),
                new CellFormat { FontId = 1, FillId = 2, ApplyFont = true, ApplyFill = true },
                NumberStyle(164), NumberStyle(165), NumberStyle(166),
                new CellFormat { FillId = 3, ApplyFill = true },
                NumberStyle(167), NumberStyle(168)) { Count = 8 },
            new CellStyles(new CellStyle { Name = "Normal", FormatId = 0, BuiltinId = 0 }) { Count = 1 });

    private static NumberingFormat Format(uint id, string code) => new() { NumberFormatId = id, FormatCode = code };
    private static CellFormat NumberStyle(uint id) => new() { NumberFormatId = id, ApplyNumberFormat = true };
    private static Fill SolidFill(string color) =>
        new(new PatternFill(new ForegroundColor { Rgb = color }, new BackgroundColor { Indexed = 64 })
            { PatternType = PatternValues.Solid });

    private sealed record SheetRow(object?[] Values, ColumnKind? ValueKind = null)
    {
        internal SheetRow(string label, object? value, ColumnKind? kind = null) : this([label, value], kind)
        {
        }
    }
}
