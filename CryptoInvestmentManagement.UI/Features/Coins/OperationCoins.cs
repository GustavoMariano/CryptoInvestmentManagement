using CryptoInvestmentManagement.Services.CoinModule;
using CryptoInvestmentManagement.UI.Features.Coins;

namespace CryptoInvestmentManagement.UI.Feature.Coins;

internal enum PositionChange { Unchanged, Changed, Missing }

internal sealed class OperationCoins(CoinAppService coins, IWin32Window owner)
{
    internal TableCoinsControl Table { get; } = new();

    internal PositionChange AddCoin()
    {
        using var form = new AddCoin("Add Coin");
        if (form.ShowDialog(owner) != DialogResult.OK || form.Coin is not { } coin)
            return PositionChange.Unchanged;
        if (!coins.InsertCoin(coin))
            throw new InvalidOperationException("The position could not be saved.");
        return PositionChange.Changed;
    }

    internal PositionChange UpdateCoin()
    {
        const string title = "Update Crypto";
        var id = Table.GetSelectedId();
        if (id == 0)
            return AskForSelection(title);
        if (coins.GetCoinById(id) is not { } existing)
            return ReportMissing(title);

        using var form = new AddCoin(title, existing);
        if (form.ShowDialog(owner) != DialogResult.OK || form.Coin is not { } coin)
            return PositionChange.Unchanged;

        return coins.UpdateCoin(id, coin) ? PositionChange.Changed : ReportMissing(title);
    }

    internal PositionChange DeleteCoin()
    {
        const string title = "Remove Crypto";
        var id = Table.GetSelectedId();
        if (id == 0)
            return AskForSelection(title);
        if (coins.GetCoinById(id) is not { } existing)
            return ReportMissing(title);

        if (MessageBox.Show(owner, $"Are you sure you want to remove the crypto [{existing.Symbol}]?",
                title, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            return PositionChange.Unchanged;

        return coins.DeleteCoin(id) ? PositionChange.Changed : ReportMissing(title);
    }

    private PositionChange AskForSelection(string title)
    {
        MessageBox.Show(owner, "Select a position first.", title, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
        return PositionChange.Unchanged;
    }

    private PositionChange ReportMissing(string title)
    {
        MessageBox.Show(owner, "The selected position no longer exists.", title);
        return PositionChange.Missing;
    }
}
