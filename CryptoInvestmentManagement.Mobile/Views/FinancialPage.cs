using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Mobile.Controls;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Mobile.ViewModels;
using CryptoInvestmentManagement.Services.Presentation;

namespace CryptoInvestmentManagement.Mobile.Views;

internal abstract class FinancialPage : ContentPage
{
    protected MobilePreferences Preferences { get; }
    protected VerticalStackLayout Body { get; } = new() { Padding = new Thickness(20, 14, 20, 24), Spacing = 10, MaximumWidthRequest = 650 };
    protected ScrollView Scroller { get; }
    protected Label Heading { get; }
    private readonly string _titleKey;
    private readonly string? _parentKey;
    private readonly PortfolioState? _portfolio;
    private readonly KeyboardInsets _keyboard;
    private bool _active;
    private string? _language;

    protected FinancialPage(MobilePreferences preferences, string titleKey, PortfolioState? portfolio = null, string? parentKey = null)
    {
        Preferences = preferences;
        _titleKey = titleKey;
        _parentKey = parentKey;
        _portfolio = portfolio;
        SafeAreaEdges = SafeAreaEdges.All;
        Shell.SetNavBarIsVisible(this, parentKey is not null);
        Shell.SetTabBarIsVisible(this, parentKey is null);
        if (parentKey is null)
            Body.Add(new BrandHeader());
        Heading = LabelFor("", "PageTitle", titleKey + "Title");
        SemanticProperties.SetHeadingLevel(Heading, SemanticHeadingLevel.Level1);
        Body.Add(Heading);
        Scroller = new ScrollView { Content = Body, AutomationId = titleKey + "Scroll" };
        var layout = new Grid { SafeAreaEdges = SafeAreaEdges.All, Children = { Scroller } };
        _keyboard = new KeyboardInsets(layout);
        Content = layout;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _keyboard.Attach();
        _active = true;
        Preferences.PropertyChanged += PreferencesChanged;
        if (_portfolio is not null)
            _portfolio.PropertyChanged += PortfolioChanged;
        PreferencesChanged(this, new(string.Empty));
        OnPortfolioChanged();
    }

    protected override void OnDisappearing()
    {
        _keyboard.Detach();
        _active = false;
        Preferences.PropertyChanged -= PreferencesChanged;
        if (_portfolio is not null)
            _portfolio.PropertyChanged -= PortfolioChanged;
        base.OnDisappearing();
    }

    protected bool IsActive => _active;
    protected virtual void OnLocaleChanged() { }
    protected virtual void OnPortfolioChanged() { }
    private void PortfolioChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => OnPortfolioChanged();
    private void PreferencesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        var language = Preferences.Culture.Name;
        if (_language != language)
        {
            _language = language;
            Heading.Text = T(_titleKey);
            Title = T(_parentKey ?? _titleKey);
            OnLocaleChanged();
        }
    }

    protected string T(string key) => Preferences.Text(key);
    protected static Style StyleFor(string key) => Resource<Style>(key);
    protected static Color ColorFor(string key) => Resource<Color>(key);
    private static TResource Resource<TResource>(string key) =>
        Application.Current!.Resources.TryGetValue(key, out var value) && value is TResource resource
            ? resource : throw new InvalidOperationException($"Required mobile resource '{key}' is missing.");
    protected static Label LabelFor(string? text, string? style = null, string? id = null) => new()
    {
        Text = text, Style = style is null ? null : StyleFor(style), AutomationId = id, LineBreakMode = LineBreakMode.CharacterWrap
    };

    protected static Button Action(string text, string id, IRelayCommand command, bool primary = false) => new()
    {
        Text = text, AutomationId = id, Command = command, Style = StyleFor(primary ? "PrimaryButton" : "ChoiceButton"),
        LineBreakMode = LineBreakMode.WordWrap
    };

    protected static Border Card(View content) => new() { Style = StyleFor("Card"), Padding = 12, Content = content };

    protected static VerticalStackLayout Stack(params View[] children)
    {
        var stack = new VerticalStackLayout { Spacing = 6 };
        foreach (var child in children)
            stack.Add(child);
        return stack;
    }

    protected static Picker Choice(string label, string id) => new()
    {
        Title = label, AutomationId = id, Style = StyleFor("FinancialSelector")
    };

    protected DecimalEntry DecimalInputField(string label, string id, string? value) =>
        ConfigureInput(new DecimalEntry { Culture = Preferences.Culture }, label, id, value);

    protected static Entry Input(string label, string id, string? value = null, bool numeric = false) =>
        ConfigureInput(new Entry { Keyboard = numeric ? Keyboard.Numeric : Keyboard.Text }, label, id, value);

    private static TInput ConfigureInput<TInput>(TInput entry, string label, string id, string? value)
        where TInput : Entry
    {
        entry.Text = value;
        entry.AutomationId = id;
        entry.Style = StyleFor("FinancialInput");
        SemanticProperties.SetDescription(entry, label);
        return entry;
    }

    protected static View Field(string text, View control) => Stack(LabelFor(text, "Caption"), control);
    protected View Value(string label, string value) => Field(label, LabelFor(value));

    protected string Number(decimal? value, FinancialNumberKind kind = FinancialNumberKind.Usd, bool exact = false) => kind switch
    {
        FinancialNumberKind.Quantity => PortfolioPresentation.Quantity(value, Preferences.Culture, exact),
        FinancialNumberKind.UnitUsd => PortfolioPresentation.Unit(value, Preferences.Culture, exact),
        FinancialNumberKind.Percent => PortfolioPresentation.Percent(value, Preferences.Culture, !exact),
        _ => PortfolioPresentation.Money(value, Preferences.Culture, exact)
    };
}
