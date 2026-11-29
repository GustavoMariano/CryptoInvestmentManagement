using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using CryptoInvestmentManagement.Desktop.Converters;

namespace CryptoInvestmentManagement.Desktop.Controls;

public sealed class FinancialDataGridColumn : DataGridBoundColumn
{
    private string _valuePath = "";

    public string ValuePath
    {
        get => _valuePath;
        set
        {
            _valuePath = value;
            SortMemberPath = value;
            Binding = new Binding(value) { Mode = BindingMode.OneWay };
        }
    }

    public PortfolioNumberKind NumberKind { get; set; }

    public bool ColorBySign { get; set; }

    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        var text = new TextBlock
        {
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);
        text.SetBinding(TextBlock.TextProperty, PortfolioNumberConverter.CreateBinding(ValuePath, NumberKind));
        var tooltip = new ToolTip();
        tooltip.SetResourceReference(FrameworkElement.StyleProperty, "CimToolTip");
        tooltip.SetBinding(FrameworkElement.DataContextProperty, new Binding(nameof(FrameworkElement.DataContext)) { Source = text });
        tooltip.SetBinding(ContentControl.ContentProperty,
            PortfolioNumberConverter.CreateBinding(ValuePath, NumberKind, fullPrecision: true));
        text.ToolTip = tooltip;
        if (ColorBySign)
        {
            text.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
            text.SetBinding(FinancialTone.AmountProperty, new Binding(ValuePath));
        }
        return text;
    }

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) =>
        GenerateElement(cell, dataItem);
}

public static class FinancialTone
{
    public static readonly DependencyProperty AmountProperty = DependencyProperty.RegisterAttached(
        "Amount", typeof(decimal?), typeof(FinancialTone), new PropertyMetadata(null, OnAmountChanged));

    public static decimal? GetAmount(DependencyObject element) => (decimal?)element.GetValue(AmountProperty);

    public static void SetAmount(DependencyObject element, decimal? value) => element.SetValue(AmountProperty, value);

    private static void OnAmountChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is TextBlock text)
        {
            var resource = args.NewValue switch
            {
                decimal number when number > 0 => "PositiveBrush",
                decimal number when number < 0 => "NegativeBrush",
                decimal => "PrimaryTextBrush",
                _ => "SecondaryTextBrush"
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, resource);
        }
    }
}
