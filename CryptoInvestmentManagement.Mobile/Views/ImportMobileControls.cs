namespace CryptoInvestmentManagement.Mobile.Views;

internal static class ImportMobileControls
{
    internal static Label Label(string text, string? style = null)
    {
        var label = new Label { Text = text, LineBreakMode = LineBreakMode.WordWrap };
        if (style is not null)
            label.SetDynamicResource(VisualElement.StyleProperty, style);
        return label;
    }

    internal static Button Button(string text, Action action, string? id = null, bool primary = false)
    {
        var button = new Button { Text = text, AutomationId = id, MinimumHeightRequest = 44 };
        button.SetDynamicResource(VisualElement.StyleProperty, primary ? "PrimaryButton" : "ChoiceButton");
        button.Clicked += (_, _) => action();
        return button;
    }

    internal static View Field(string title, string? initial, Action<string> change, bool numeric = false, string? id = null)
    {
        var entry = new Entry { Text = initial, Keyboard = numeric ? Keyboard.Numeric : Keyboard.Default,
            Placeholder = title, MinimumHeightRequest = 44, AutomationId = id };
        entry.SetDynamicResource(VisualElement.StyleProperty, "FinancialInput");
        SemanticProperties.SetDescription(entry, title);
        entry.TextChanged += (_, args) => change(args.NewTextValue ?? "");
        return new VerticalStackLayout { Spacing = 3, Children = { Label(title), entry } };
    }

    internal static View Check(string title, bool selected, Action<bool> change, string? id = null)
    {
        var check = new CheckBox { IsChecked = selected, WidthRequest = 48, HeightRequest = 48, AutomationId = id };
        SemanticProperties.SetDescription(check, title);
        check.CheckedChanged += (_, args) => change(args.Value);
        var titleLabel = Label(title);
        titleLabel.VerticalOptions = LayoutOptions.Center;
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => check.IsChecked = !check.IsChecked;
        titleLabel.GestureRecognizers.Add(tap);
        var row = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)] };
        row.Add(check);
        row.Add(titleLabel, 1);
        return row;
    }

    internal static View Picker<T>(string title, IEnumerable<T> options, T? selected, Func<T, string> label, Action<T?> change,
        string? id = null)
    {
        var values = options.ToArray();
        var picker = new Picker { Title = title, ItemsSource = values.Select(label).ToArray(),
            SelectedIndex = Array.IndexOf(values, selected), MinimumHeightRequest = 44, AutomationId = id };
        picker.SetDynamicResource(VisualElement.StyleProperty, "FinancialSelector");
        SemanticProperties.SetDescription(picker, title);
        picker.SelectedIndexChanged += (_, _) => change(picker.SelectedIndex >= 0 ? values[picker.SelectedIndex] : default);
        return new VerticalStackLayout { Spacing = 3, Children = { Label(title), picker } };
    }

    internal static View Expand(string title, View content, bool open = false)
    {
        content.IsVisible = open;
        var button = Button("", () => content.IsVisible = !content.IsVisible);
        void Update() => button.Text = (content.IsVisible ? "▾  " : "▸  ") + title;
        content.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(View.IsVisible))
                Update();
        };
        Update();
        var border = new Border { Padding = 12, Content = new VerticalStackLayout { Spacing = 10, Children = { button, content } } };
        border.SetDynamicResource(VisualElement.StyleProperty, "Card");
        return border;
    }
}
