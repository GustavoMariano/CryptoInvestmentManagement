using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace CryptoInvestmentManagement.Desktop.Converters;

public sealed class AllocationColorConverter : IValueConverter
{
    // Category colors are independent from the gain/loss palette and stay stable across themes.
    private static readonly SolidColorBrush[] Palette = new[]
    {
        "#3B82F6", "#E47327", "#219F77", "#CC5894", "#AE8B18", "#8963DA",
        "#078DA7", "#CF534B", "#788824", "#A47051", "#777D96", "#3E9D44"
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
