using CommunityToolkit.Mvvm.Input;
using CryptoInvestmentManagement.Domain.Finance;
using CryptoInvestmentManagement.Domain.Goals;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Mobile.ViewModels;
using CryptoInvestmentManagement.Services.Goals;
using CryptoInvestmentManagement.Services.Presentation;

namespace CryptoInvestmentManagement.Mobile.Views;

internal sealed class GoalsPage : FinancialPage
{
    private readonly MobileServices _services;
    private readonly PortfolioState _state;
    private readonly Button _add;
    private readonly Picker _filter = Choice("", "GoalScopeFilter");
    private readonly VerticalStackLayout _list = Stack();
    private readonly GoalScope[] _scopes = Enum.GetValues<GoalScope>();
    private GoalScope? _scope;
    private IReadOnlyList<GoalEvaluation> _evaluations = [];
    private bool _loading;
    private bool _pending;

    public GoalsPage(MobilePreferences preferences, MobileServices services, PortfolioState state) : base(preferences, "Goals", state)
    {
        _services = services;
        _state = state;
        _add = Action("", "GoalAdd", new AsyncRelayCommand(() => Navigation.PushAsync(new GoalEditorPage(preferences, services, state))), true);
        _filter.SelectedIndexChanged += (_, _) =>
        {
            if (_filter.SelectedIndex < 0)
                return;
            _scope = _filter.SelectedIndex == 0 ? null : _scopes[_filter.SelectedIndex - 1];
            Present();
        };
        Body.Add(_add);
        Body.Add(_filter);
        Body.Add(_list);
    }

    protected override void OnLocaleChanged()
    {
        _add.Text = T("GoalAdd");
        _filter.Title = T("GoalScopeAll");
        SemanticProperties.SetDescription(_filter, T("GoalScopeFilter"));
        var selected = _scope is GoalScope scope ? Array.IndexOf(_scopes, scope) + 1 : 0;
        _filter.ItemsSource = new[] { T("GoalScopeAll") }.Concat(_scopes.Select(value => T("GoalScope" + value))).ToArray();
        _filter.SelectedIndex = selected;
    }
    protected override void OnPortfolioChanged()
    {
        _add.IsEnabled = _state.Snapshot is not null;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _pending = true;
        if (_loading)
            return;
        _loading = true;
        try
        {
            while (_pending && IsActive)
            {
                _pending = false;
                var snapshot = _state.Snapshot;
                if (snapshot is null)
                {
                    _filter.IsEnabled = false;
                    _list.Clear();
                    _list.Add(LabelFor(T(_state.IsLoading ? "FinanceLoading" : "FinanceReadError"), "MutedText"));
                    continue;
                }
                try
                {
                    var evaluations = await Task.Run(() => _services.ReadLocalAsync(
                        () => FinancialGoalService.Evaluate(_services.Goals.GetAll(), snapshot)));
                    if (!IsActive || _pending)
                        continue;
                    _evaluations = evaluations;
                    Present();
                    _filter.IsEnabled = true;
                }
                catch (Exception error)
                {
                    _services.Diagnostics.TryWrite(DiagnosticEvent.GoalRead, error);
                    if (IsActive)
                    {
                        _list.Clear();
                        _filter.IsEnabled = false;
                        _list.Add(LabelFor(T("FinanceReadError"), "ValidationText"));
                    }
                }
            }
        }
        finally { _loading = false; }
    }

    private void Present()
    {
        _list.Clear();
        foreach (var entry in _evaluations.Where(entry => _scope is null || entry.Goal.Definition.Scope == _scope))
            _list.Add(CreateCard(entry));
        if (_list.Children.Count == 0)
            _list.Add(LabelFor(T(_scope is null ? "GoalEmpty" : "GoalFilterEmpty"), "MutedText", "GoalsEmpty"));
    }

    private View CreateCard(GoalEvaluation entry)
    {
        var goal = entry.Goal;
        var definition = goal.Definition;
        var type = T("GoalType" + definition.Type);
        var caption = definition.Scope switch
        {
            GoalScope.Asset => definition.AssetSymbol,
            GoalScope.Position => PortfolioPresentation.Find(_state.Snapshot, definition.PositionId!.Value) is { } row
                ? $"{row.Symbol} · #{row.Id}" : string.Format(Preferences.Culture, T("GoalPositionMissing"), definition.PositionId),
            _ => T("GoalScopePortfolio")
        };
        var kind = GoalPresentation.AmountKind(definition.Type);
        var totals = new Grid { ColumnSpacing = 8, ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star)] };
        var current = LabelFor(Number(entry.Current, kind));
        var desired = LabelFor(Number(entry.Desired, kind));
        totals.Add(Field(T("GoalCurrent"), current));
        totals.Add(Field(T("GoalDesired"), desired), 1);

        var card = Stack(LabelFor(definition.Name ?? type, "SectionTitle", "GoalType" + definition.Type),
            LabelFor(definition.Name is null ? caption : $"{type} · {caption}", "Caption"),
            totals, LabelFor($"{T("GoalState" + entry.State)} · {T(GoalPresentation.Quality(entry, _state.Snapshot?.Summary))}", "Caption"));
        if (goal.IsLegacy)
            card.Add(LabelFor(T("GoalLegacy"), "Caption"));
        if (entry.AbsoluteDistance is decimal distance)
            card.Add(LabelFor(T(entry.State == GoalState.Achieved ? "GoalSurplus" : "GoalDistance") + " · " + Number(distance, kind), "Caption"));
        if (entry.VisualProgressPercentage is decimal progress)
        {
            var text = string.Format(Preferences.Culture, T("GoalProgress"), Number(entry.RawProgressPercentage, FinancialNumberKind.Percent));
            card.Add(LabelFor(text, "Caption"));
            var bar = new ProgressBar { Progress = (double)(progress / 100m), HeightRequest = 8 };
            SemanticProperties.SetDescription(bar, text);
            bar.SetAppThemeColor(ProgressBar.ProgressColorProperty, ColorFor("LightPrimary"), ColorFor("DarkPrimary"));
            card.Add(bar);
        }
        if (definition.Type == GoalType.AssetAveragePrice)
            card.Add(LabelFor(T("GoalDecrease"), "Caption"));
        card.Add(Action(T("GoalEdit"), "GoalEdit", new AsyncRelayCommand(
            () => Navigation.PushAsync(new GoalEditorPage(Preferences, _services, _state, goal)))));
        return Card(card);
    }
}

internal sealed class GoalEditorPage : FinancialPage
{
    private readonly MobileServices _services;
    private readonly PortfolioState _state;
    private readonly FinancialGoal? _original;
    private readonly GoalType[] _types = Enum.GetValues<GoalType>();
    private readonly VerticalStackLayout _form = Stack();
    private readonly VerticalStackLayout _association = Stack();
    private readonly Label _error = LabelFor(null, "ValidationText", "GoalError");
    private GoalType _type;
    private string? _name;
    private string? _symbol;
    private string? _amount;
    private int? _positionId;
    private bool _busy;
    private Button? _save;
    private Button? _delete;

    public GoalEditorPage(MobilePreferences preferences, MobileServices services, PortfolioState state, FinancialGoal? original = null)
        : base(preferences, original is null ? "GoalAdd" : "GoalEdit", state, "Goals")
    {
        _services = services;
        _state = state;
        _original = original;
        var definition = original?.Definition;
        _type = definition?.Type ?? GoalType.PortfolioValue;
        _name = definition?.Name;
        _symbol = definition?.AssetSymbol;
        _positionId = definition?.PositionId;
        _amount = definition is null ? null : DecimalInput.Format(definition.Desired, preferences.Culture);
        Body.Add(Card(_form));
        Body.Add(_error);
        _save = Action("", "GoalSave", new AsyncRelayCommand(() => WriteAsync(delete: false)), true);
        Body.Add(_save);
        if (original is not null)
        {
            _delete = Action("", "GoalDelete", new AsyncRelayCommand(() => WriteAsync(delete: true)));
            Body.Add(_delete);
        }
    }

    protected override void OnLocaleChanged()
    {
        _save!.Text = T("GoalSave");
        if (_delete is not null)
            _delete.Text = T("GoalDelete");
        RenderForm();
    }

    protected override void OnPortfolioChanged()
    {
        if (new GoalDraft(_type, 1m).Scope == GoalScope.Position && !_busy)
            RenderAssociation();
    }

    private void RenderForm()
    {
        _form.Clear();
        if (_amount is { } text)
            _amount = DecimalInput.NormalizeUser(text, Preferences.Culture);
        var type = Choice(T("GoalTypeLabel"), "GoalType");
        type.ItemsSource = _types.Select(item => T("GoalType" + item)).ToArray();
        type.SelectedIndex = Array.IndexOf(_types, _type);
        type.SelectedIndexChanged += (_, _) =>
        {
            if (type.SelectedIndex >= 0)
            {
                _type = _types[type.SelectedIndex];
                RenderAssociation();
                _error.Text = null;
            }
        };
        var name = Input(T("GoalName"), "GoalName", _name);
        name.TextChanged += (_, args) => _name = args.NewTextValue;
        _form.Add(Field(T("GoalTypeLabel"), type));
        _form.Add(Field(T("GoalName"), name));
        _form.Add(_association);
        RenderAssociation();
    }

    private void RenderAssociation()
    {
        _association.Clear();
        var scope = new GoalDraft(_type, 1m).Scope;
        if (scope == GoalScope.Asset)
        {
            var symbol = Input(T("HistoryAssetSymbol"), "GoalAsset", _symbol);
            symbol.TextChanged += (_, args) => _symbol = args.NewTextValue;
            _association.Add(Field(T("HistoryAssetSymbol"), symbol));
            var symbols = _state.Snapshot?.Summary.Positions.Select(row => MarketPrice.NormalizeSymbol(row.Symbol))
                .OfType<string>().Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray() ?? [];
            if (symbols.Length > 0)
            {
                var assets = Choice(T("GoalChooseAsset"), "GoalAssetPicker");
                assets.ItemsSource = symbols;
                assets.SelectedIndexChanged += (_, _) => { if (assets.SelectedItem is string item) symbol.Text = item; };
                _association.Add(assets);
            }
        }
        if (scope == GoalScope.Position)
        {
            var rows = _state.Snapshot?.Summary.Positions.Select(row => (row.Id, Label: $"{row.Symbol} · #{row.Id}")).ToList() ?? [];
            if (_original?.Definition.PositionId is int id && rows.All(row => row.Id != id))
                rows.Add((id, string.Format(Preferences.Culture, T("GoalPositionMissing"), id)));
            var position = Choice(T("GoalScopePosition"), "GoalPosition");
            position.ItemsSource = rows.Select(row => row.Label).ToArray();
            position.SelectedIndex = rows.FindIndex(row => row.Id == _positionId);
            position.SelectedIndexChanged += (_, _) => _positionId = position.SelectedIndex < 0 ? null : rows[position.SelectedIndex].Id;
            _association.Add(Field(T("GoalScopePosition"), position));
        }

        var amountKey = GoalPresentation.AmountKind(_type) switch
        {
            FinancialNumberKind.Quantity => "GoalDesiredQuantity",
            FinancialNumberKind.Percent => "GoalDesiredPercent",
            _ => "GoalDesiredUsd"
        };
        var amount = DecimalInputField(T(amountKey), "GoalAmount", _amount);
        amount.TextChanged += (_, args) => _amount = args.NewTextValue;
        _association.Add(Field(T(amountKey), amount));
    }

    private async Task WriteAsync(bool delete)
    {
        if (_busy)
            return;
        _busy = true;
        _form.IsEnabled = _save!.IsEnabled = false;
        if (_delete is not null)
            _delete.IsEnabled = false;

        try
        {
            PositionWriteResult result;
            if (delete && _original is { } existing)
            {
                if (!await DisplayAlertAsync(T("GoalDelete"), T("GoalConfirmDelete"), T("GoalDelete"), T("PositionCancel")))
                    return;
                result = await Task.Run(() => _services.DeleteGoalAsync(existing.Id));
            }
            else
            {
                var scope = new GoalDraft(_type, 1m).Scope;
                var (draft, error) = GoalPresentation.ReadDraft(_type, _amount, scope == GoalScope.Asset ? _symbol : null,
                    scope == GoalScope.Position ? _positionId : null, _name);
                if (draft is null)
                {
                    _error.Text = T(error!);
                    return;
                }
                if (draft.PositionId is int id && _original?.Definition.PositionId != id &&
                    PortfolioPresentation.Find(_state.Snapshot, id) is null)
                {
                    _error.Text = T("GoalInvalidPosition");
                    return;
                }
                result = await Task.Run(() => _services.SaveGoalAsync(_original?.Id, draft));
            }

            if (result is PositionWriteResult.Saved or PositionWriteResult.SavedReloadFailed)
            {
                if (result == PositionWriteResult.SavedReloadFailed)
                    await DisplayAlertAsync(Title, T("GoalReloadError"), T("FinanceOk"));
                if (Navigation.NavigationStack.LastOrDefault() == this)
                    await Navigation.PopAsync();
            }
            else
                _error.Text = T(result == PositionWriteResult.Missing ? "GoalMissing" : "GoalWriteError");
        }
        finally
        {
            _busy = false;
            _form.IsEnabled = _save.IsEnabled = true;
            if (_delete is not null)
                _delete.IsEnabled = true;
        }
    }
}
