using CryptoInvestmentManagement.Mobile.ViewModels;

namespace CryptoInvestmentManagement.Mobile.Views;

public partial class AllocationPage : ContentPage
{
    internal AllocationPage(string title, IReadOnlyList<AllocationItem> items)
    {
        InitializeComponent();
        Title = title;
        Assets.ItemsSource = items;
    }
}
