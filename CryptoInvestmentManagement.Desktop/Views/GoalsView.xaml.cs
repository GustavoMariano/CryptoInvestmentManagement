using System.Windows.Controls;

namespace CryptoInvestmentManagement.Desktop.Views;

public partial class GoalsView : UserControl
{
    public GoalsView()
    {
        InitializeComponent();
        SizeChanged += (_, change) => GoalList.Tag = change.NewSize.Width switch
        {
            >= 1210 => 3,
            >= 760 => 2,
            _ => 1
        };
    }
}
