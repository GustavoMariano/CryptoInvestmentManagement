using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace CryptoInvestmentManagement.Desktop.Converters;

public sealed class AllocationColorConverter : IValueConverter
{
    // Category colors are independent from the gain/loss palette and stay stable across themes.
    private static readonly SolidColorBrush[] Palette = new[]
    {
        "#5689E4", "#9975DD", "#32A9BD", "#D9A654", "#C580B3", "#737BD9",
        "#527CB1", "#D18D76", "#65A6D6", "#A891CF", "#7A8DAB", "#B88E64"
    }.Select(CreateBrush).ToArray();

    public static Color GetColor(int index) => GetBrush(index).Color;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is int index ? GetBrush(index) : GetBrush(0);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;

    private static SolidColorBrush GetBrush(int index) => Palette[unchecked((uint)index) % Palette.Length];

    private static SolidColorBrush CreateBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
