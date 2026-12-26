using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Domain.Simulations;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Mobile.ViewModels;
using CryptoInvestmentManagement.Services.Presentation;

namespace CryptoInvestmentManagement.Mobile.Views;

internal sealed class SimulatorsPage : FinancialPage
{
    private readonly VerticalStackLayout _tools = Stack();

    public SimulatorsPage(MobilePreferences preferences, PortfolioState state) : base(preferences, "Simulators")
    {
        Body.Add(Card(_tools));
        foreach (var tool in Enum.GetValues<SimulatorTool>())
            _tools.Add(Action("", "Tool" + tool, new AsyncRelayCommand(() => Navigation.PushAsync(new SimulatorPage(preferences, state, tool)))));
    }

    protected override void OnLocaleChanged()
    {
        var index = 0;
        foreach (var tool in Enum.GetValues<SimulatorTool>())
            ((Button)_tools[index++]).Text = T("Tool" + tool);
    }
}

internal sealed class SimulatorPage : FinancialPage
{
    private readonly SimulatorForm _form;
    private readonly VerticalStackLayout _selectors = Stack();
    private readonly VerticalStackLayout _fields = Stack();
    private readonly VerticalStackLayout _result = Stack();
    private int? _selected;
    private bool _exact;
    private bool _rendered;
    private PortfolioSimulationPosition? _lastLinked;
    private Button? _calculate;
    private Button? _clear;

    public SimulatorPage(MobilePreferences preferences, PortfolioState state, SimulatorTool tool)
        : base(preferences, "Tool" + tool, state, "Simulators")
    {
        _form = new SimulatorForm(tool, preferences.Culture, T, () => state.Snapshot);
        Body.Add(Card(Stack(_selectors, _fields)));
        var actions = new Grid { ColumnSpacing = 8, ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star)] };
        _calculate = Action(T("SimCalculate"), "SimCalculate", new AsyncRelayCommand(CalculateAsync), primary: true);
        _clear = Action(T("SimReset"), "SimReset", new RelayCommand(Reset));
        actions.Add(_calculate);
        actions.Add(_clear, 1);
        Body.Add(actions);
        Body.Add(_result);
    }

    protected override void OnLocaleChanged()
    {
        _calculate!.Text = T("SimCalculate");
        _clear!.Text = T("SimReset");
        RenderForm(force: true);
        Present();
    }

    protected override void OnPortfolioChanged()
    {
        var row = _form.Positions.FirstOrDefault(item => item.Id == _selected);
        var changed = _lastLinked?.Amounts != row?.Amounts;
        _lastLinked = row;
        if (changed && row is not null)
            _form.UsePosition(row);
        if (changed)
            ClearResult();
        var projectionChanged = _form.Tool == SimulatorTool.Projection && _form.Outcome is not null;
        if (projectionChanged)
            ClearResult();
        RenderForm(changed);
    }

    private void RenderForm(bool force, bool reset = false)
    {
        var changed = _form.RefreshFields(Preferences.Culture, _form.Alternative, reset);
        RenderSelectors();
        if (changed || force || !_rendered)
            RenderFields();
    }

    private void RenderSelectors()
    {
        _selectors.Clear();
        var choices = SimulatorForm.AlternativeChoices(_form.Tool);
        if (choices.Length > 0)
        {
            var mode = Choice(T("FinanceMode"), "SimMode");
            mode.ItemsSource = choices.Select(option => T("SimMode" + option)).ToArray();
            mode.SelectedIndex = Array.IndexOf(choices, _form.Alternative);
            mode.SelectedIndexChanged += (_, _) =>
            {
                if (mode.SelectedIndex < 0)
                    return;
                _form.RefreshFields(Preferences.Culture, choices[mode.SelectedIndex]);
                RenderFields();
                ClearResult();
            };
            _selectors.Add(FormField(T("FinanceMode"), mode));
        }
        if (_form.Tool == SimulatorTool.Projection)
            return;

        var rows = _form.Positions.ToArray();
        var positions = Choice(T("FinanceSource"), "SimulatorPosition");
        var index = Array.FindIndex(rows, row => row.Id == _selected);
        var missing = _selected.HasValue && index < 0;
        var options = new[] { T("FinanceManual") }.Concat(rows.Select(row => $"{row.Symbol} · #{row.Id}"));
        positions.ItemsSource = (missing ? options.Append(T("PositionMissing")) : options).ToArray();
        positions.SelectedIndex = missing ? rows.Length + 1 : index + 1;
        _selectors.Add(FormField(T("FinanceSource"), positions));

        if (missing)
            _selectors.Add(LabelFor(T("PositionMissing"), "ValidationText"));
        if (index >= 0 && _form.Tool != SimulatorTool.ProfitTarget && rows[index].ReferencePriceUsd is decimal quote)
            _selectors.Add(Action($"{T("SimUseQuote")} · {Number(quote, FinancialNumberKind.UnitUsd)}", "SimUseQuote",
                new RelayCommand(() => { _form.UseQuote(quote); RenderFields(); _result.Clear(); })));

        positions.SelectedIndexChanged += (_, _) =>
        {
            if (positions.SelectedIndex < 0 || positions.SelectedIndex > rows.Length)
                return;
            var selected = positions.SelectedIndex - 1;
            _selected = selected >= 0 ? rows[selected].Id : null;
            _lastLinked = selected >= 0 ? rows[selected] : null;
            if (selected >= 0)
                _form.UsePosition(rows[selected]);
            RenderForm(force: true);
            ClearResult();
        };
    }

    private void RenderFields()
    {
        _rendered = true;
        _fields.Clear();
        if (_form.Fields.Count == 0)
            _fields.Add(LabelFor(T("FinanceNoPositions"), "MutedText"));
        foreach (var field in _form.Fields)
        {
            var input = DecimalInputField(field.Label, field.Key, field.Input);
            input.TextChanged += (_, args) =>
            {
                field.Input = args.NewTextValue ?? "";
                if (!input.IsNormalizing)
                    ClearResult();
            };
            _fields.Add(FormField(field.Label, input));
        }
    }

    private static View FormField(string label, View input) =>
        new VerticalStackLayout { Spacing = 2, Children = { LabelFor(label, "Caption"), input } };

    private void Reset()
    {
        _selected = null;
        _lastLinked = null;
        _exact = false;
        RenderForm(force: true, reset: true);
        ClearResult();
    }

    private void ClearResult()
    {
        _form.ClearResult();
        _result.Clear();
    }

    private async Task CalculateAsync()
    {
        if (_selected is int id && !_form.Positions.Any(row => row.Id == id))
        {
            _result.Clear();
            _result.Add(LabelFor(T("PositionMissing"), "ValidationText"));
        }
        else
        {
            _form.Calculate();
            Present();
        }
        await Scroller.ScrollToAsync(_result, ScrollToPosition.Start, true);
    }

    private void Present()
    {
        _result.Clear();
        if (_form.Error is { } error)
            _result.Add(LabelFor(error, "ValidationText", "SimError"));
        if (_form.Outcome is null)
            return;

        var result = Stack(LabelFor(T("SimResult"), "SectionTitle", "SimResult"),
            Action(T(_exact ? "CompactValues" : "ExactValues"), "SimPrecisionToggle", new RelayCommand(() => { _exact = !_exact; Present(); })));
        if (_form.Summary() is { } summary)
            result.Add(LabelFor(summary, "MutedText"));
        foreach (var value in _form.ResultValues())
            result.Add(Value(T(value.Key), Number(value.Value, value.Kind, _exact)));
        _result.Add(Card(result));

        if (_form.Outcome is not PortfolioProjectionOutcome projection)
            return;
        foreach (var row in projection.Positions)
        {
            var values = Stack(LabelFor($"{row.Position.Symbol} · #{row.Position.Id}", "SectionTitle"),
                Value(T("SimReferenceValue"), Number(row.ReferenceValueUsd, exact: _exact)),
                Value(T("SimFuturePrice"), Number(row.ProjectedPriceUsd, FinancialNumberKind.UnitUsd, _exact)),
                Value(T("SimProjectedValue"), Number(row.ProjectedValueUsd, exact: _exact)),
                Value(T("SimProfit"), Number(row.ProjectedProfitUsd, exact: _exact)),
                Value(T("SimReturn"), Number(row.ProjectedReturnPercentage, FinancialNumberKind.Percent, _exact)),
                Value(T("PositionAssetWeight"), Number(row.ProjectedAssetWeightPercentage, FinancialNumberKind.Percent, _exact)));
            if (row.ProjectionPrecisionLimited || row.ReferencePrecisionLimited)
                values.Add(LabelFor(T("SimPrecision"), "MutedText"));
            _result.Add(Card(values));
        }
    }
}
