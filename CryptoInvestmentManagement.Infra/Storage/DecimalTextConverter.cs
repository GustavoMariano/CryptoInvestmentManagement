using System.Globalization;
using CryptoInvestmentManagement.Domain.Finance;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CryptoInvestmentManagement.Infra.Storage;

internal sealed class DecimalTextConverter() : ValueConverter<decimal, string>(
    value => Format(value), text => ReadCanonical(text))
{
    internal static string Format(decimal value) => value == 0m
        ? "0"
        : DecimalInput.Format(value, CultureInfo.InvariantCulture);

    internal static decimal ReadCanonical(string text)
    {
        if (!DecimalInput.TryParse(text, CultureInfo.InvariantCulture, out var value) ||
            !string.Equals(text, Format(value), StringComparison.Ordinal))
            throw new InvalidDataException("The wallet contains an invalid canonical decimal.");

        return value;
    }

    internal static decimal ReadLegacy(object stored)
    {
        if (stored is long integer)
            return integer;

        if (stored is string text &&
            DecimalInput.TryParse(text, CultureInfo.InvariantCulture, out var textualValue))
            return textualValue;

        // SQLite REAL has already lost decimal precision. Preserve its shortest round-trip representation.
        if (stored is double real && double.IsFinite(real) &&
            decimal.TryParse(real.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var recovered) &&
            double.Parse(Format(recovered), CultureInfo.InvariantCulture) == real)
            return recovered;

        throw new InvalidDataException("A legacy financial value cannot be represented by a decimal.");
    }
}
