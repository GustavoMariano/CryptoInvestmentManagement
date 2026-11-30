using System.Windows;
using System.Windows.Controls;

namespace CryptoInvestmentManagement.Desktop.Views;

public partial class SimulatorsView : UserControl
{
    public SimulatorsView()
    {
        InitializeComponent();
        SizeChanged += (_, change) => ArrangeCards(change.NewSize.Width);
    }

    private void ArrangeCards(double width)
    {
        var wide = width >= 850;
        FormColumn.Width = wide ? new GridLength(Math.Min(490, width * 0.42)) : new GridLength(1, GridUnitType.Star);
        ResultsColumn.Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(ResultsCards, wide ? 1 : 0);
        Grid.SetRow(ResultsCards, wide ? 0 : 1);
        FormCard.Margin = new Thickness(0, 0, wide ? 14 : 0, 12);
    }
}
