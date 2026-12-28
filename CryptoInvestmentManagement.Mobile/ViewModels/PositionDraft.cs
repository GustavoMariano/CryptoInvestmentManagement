using CryptoInvestmentManagement.Domain.Coins;
using CryptoInvestmentManagement.Domain.Finance;

namespace CryptoInvestmentManagement.Mobile.ViewModels;

internal enum PositionEntryMode { CalculateAverage, CalculateInvested, CalculateQuantity }

internal sealed record PositionAmounts(decimal Quantity, decimal Invested, decimal Average);
internal sealed record PositionDraft(Coin? Coin, PositionAmounts? Amounts, decimal? Calculated,
    string? SymbolError, string? QuantityError, string? InvestedError, string? AverageError, string? TargetError)
{
    public static PositionDraft Read(PositionEntryMode mode, string symbolText, string quantityText, string investedText,
        string averageText, string targetText, Coin? original, PositionAmounts? previous, bool submitted)
    {
        string? symbolError = null, quantityError = null, investedError = null, averageError = null, targetError = null;
        var symbol = string.IsNullOrWhiteSpace(symbolText) ? null :
            symbolText == original?.Symbol && !symbolText.Contains('\0') ? symbolText :
            MarketPrice.NormalizeSymbol(symbolText);
        if (symbol is null && (submitted || !string.IsNullOrWhiteSpace(symbolText)))
            symbolError = string.IsNullOrWhiteSpace(symbolText) ? "FieldRequired" : "FieldSymbol";

        var target = 0m;
        if (!string.IsNullOrWhiteSpace(targetText))
        {
            if (!DecimalInput.TryParseUser(targetText, out target))
                targetError = "FieldNumber";
            else if (target < 0m && target != original?.TargetProfitPrice)
                targetError = "FieldNonnegative";
        }

        var quantity = mode == PositionEntryMode.CalculateQuantity ? null : Positive(quantityText, out quantityError);
        var invested = mode == PositionEntryMode.CalculateInvested ? null : Positive(investedText, out investedError);
        var average = mode == PositionEntryMode.CalculateAverage ? null : Positive(averageText, out averageError);
        decimal? calculated = null;
        switch (mode)
        {
            case PositionEntryMode.CalculateAverage when quantity is decimal units && invested is decimal capital:
                average = calculated = previous is { } oldAverage && oldAverage.Quantity == units && oldAverage.Invested == capital
                    ? oldAverage.Average : Coin.CalculateAveragePurchaseValue(units, capital);
                if (average is null)
                    averageError = "FieldPrecision";
                break;
            case PositionEntryMode.CalculateInvested when quantity is decimal units && average is decimal cost:
                invested = calculated = previous is { } oldInvested && oldInvested.Quantity == units && oldInvested.Average == cost
                    ? oldInvested.Invested : Coin.CalculateInvestedAmount(units, cost);
                if (invested is null)
                    investedError = "FieldPrecision";
                break;
            case PositionEntryMode.CalculateQuantity when invested is decimal capital && average is decimal cost:
                quantity = calculated = previous is { } oldQuantity && oldQuantity.Invested == capital && oldQuantity.Average == cost
                    ? oldQuantity.Quantity : Coin.CalculateQuantity(capital, cost);
                if (quantity is null)
                    quantityError = "FieldPrecision";
                break;
        }

        PositionAmounts? amounts = null;
        Coin? coin = null;
        if (original is { AmountInvested: null } && mode == PositionEntryMode.CalculateAverage &&
            string.IsNullOrWhiteSpace(investedText) && quantity is decimal knownQuantity)
        {
            investedError = null;
            if (symbol is not null && targetError is null)
                coin = new Coin(original.Id, symbol, knownQuantity, null, target);
        }
        if (quantity is decimal finalQuantity && invested is decimal finalInvested && average is decimal finalAverage)
        {
            if (mode != PositionEntryMode.CalculateAverage && Coin.CalculateAveragePurchaseValue(finalQuantity, finalInvested) is null)
                averageError = "FieldPrecision";
            else
            {
                amounts = new PositionAmounts(finalQuantity, finalInvested, finalAverage);
                if (symbol is not null && targetError is null)
                    coin = new Coin(original?.Id ?? 0, symbol, finalQuantity, finalInvested, target);
            }
        }

        return new PositionDraft(coin, amounts, calculated, symbolError, quantityError, investedError, averageError, targetError);

        decimal? Positive(string text, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                if (submitted)
                    error = "FieldRequired";
                return null;
            }
            if (!DecimalInput.TryParseUser(text, out var value))
                error = "FieldNumber";
            else if (value <= 0m)
                error = "FieldPositive";
            return error is null ? value : null;
        }
    }
}
