using System.Globalization;
using System.Text;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Services.Portfolio;

namespace CryptoInvestmentManagement.Services.Export;

internal static class CsvPortfolioWriter
{
    // UTF-8 with BOM, comma delimiter, CRLF, invariant decimal points and ISO 8601 UTC timestamps.
    // Percentages are percentage points. Empty fields represent unavailable values.
    internal static void Write(Stream stream, PortfolioSnapshot snapshot)
    {
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true)
        {
            NewLine = "\r\n"
        };
        WriteRow(writer, new object?[] { "Record type" }
            .Concat(ExportTable.PositionColumns.Select(column => column.Header))
            .Concat(["Valued subtotal (USD)", "Valued positions", "Position count"]));

        var summary = snapshot.Summary;
        WriteRow(writer,
        [
            "TOTAL", null, null, null, null, summary.TotalInvested, summary.CurrentValue, summary.TotalProfit,
            summary.ReturnPercentage, null, null, summary.TotalLegacyTarget,
            ExportTable.ValuationState(snapshot), null, null, summary.ValuedSubtotal,
            summary.ValuedPositionCount, summary.Positions.Count
        ]);
        foreach (var row in ExportTable.Positions(snapshot))
            WriteRow(writer, new object?[] { "POSITION" }.Concat(row).Concat([null, null, null]));
    }

    private static void WriteRow(StreamWriter writer, IEnumerable<object?> row) =>
        writer.WriteLine(string.Join(',', row.Select(Format)));

    private static string Format(object? value) => value switch
    {
        null => "",
        decimal number => DecimalInput.Format(number, CultureInfo.InvariantCulture),
        int count => count.ToString(CultureInfo.InvariantCulture),
        DateTimeOffset date => EscapeText(date.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)),
        string text => EscapeText(text),
        _ => throw new InvalidDataException("Unsupported CSV export cell.")
    };

    private static string EscapeText(string text)
    {
        var firstMeaningful = text.AsSpan();
        while (!firstMeaningful.IsEmpty && (char.IsWhiteSpace(firstMeaningful[0]) ||
               char.IsControl(firstMeaningful[0]) || char.GetUnicodeCategory(firstMeaningful[0]) == UnicodeCategory.Format))
            firstMeaningful = firstMeaningful[1..];

        if ((!firstMeaningful.IsEmpty && firstMeaningful[0] is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠') ||
            (text.Length > 0 && text[0] is '\t' or '\r' or '\n'))
            text = "'" + text;

        return "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
