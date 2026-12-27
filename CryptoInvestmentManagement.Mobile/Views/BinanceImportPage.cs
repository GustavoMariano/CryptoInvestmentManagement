using System.ComponentModel;
using CryptoInvestmentManagement.Mobile.Services;
using CryptoInvestmentManagement.Mobile.ViewModels;
using CryptoInvestmentManagement.Services.Import;
using static CryptoInvestmentManagement.Mobile.Views.ImportMobileControls;

namespace CryptoInvestmentManagement.Mobile.Views;

internal sealed class BinanceImportPage : ContentPage
{
    private readonly MobilePreferences _texts;
    private readonly ImportWizardViewModel _model;
    private readonly VerticalStackLayout _body = new() { Padding = 16, Spacing = 12 };
    private readonly Label _notice;
    private readonly Button _cancel;
    private readonly ScrollView _scroll;
    private bool _picking;
    private int _page;
    private int _recordPage;
    private const int PerPage = 20;

    public BinanceImportPage(MobilePreferences texts, MobileServices services,
        Func<Task<SelectedDocument?>>? select = null)
    {
        _texts = texts;
        _model = new ImportWizardViewModel(services.Import, texts, () => null,
            () => services.ReloadImportedAsync().GetAwaiter().GetResult(),
            apply: (approval, evidence, refs, token) => services.ApplyImportAsync(approval, evidence, refs, token).GetAwaiter().GetResult(),
            foreground: () => services.ImportForeground);
        Select = select ?? (() => PlatformDocuments.PickAsync(texts["ImportTitle"]));
        Title = texts["ImportTitle"];
        _notice = ImportMobileControls.Label("", "ValidationText");
        _cancel = Button(texts["ImportCancelWork"], () => _model.CancelCommand.Execute(null), "CancelImport");
        _scroll = new ScrollView { Content = _body };
        var frame = new Grid { RowDefinitions = [new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto)], Padding = 0 };
        frame.Add(_scroll);
        frame.Add(new VerticalStackLayout { Padding = new Thickness(16, 0, 16, 8), Spacing = 6,
            Children = { _notice, _cancel } }, 0, 1);
        Content = frame;
        _model.PropertyChanged += OnChanged;
        Render();
        UpdateControls();
    }

    private Func<Task<SelectedDocument?>> Select { get; }
    internal ImportWizardViewModel Model => _model;

    protected override void OnDisappearing()
    {
        // The document picker is an OS activity, not an import operation.
        _model.Cancel();
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed()
    {
        if (_model.IsBusy)
        {
            _model.Cancel();
            return true;
        }
        if (_model.Step != ImportStep.Source && _model.CanBack)
        {
            _model.BackCommand.Execute(null);
            return true;
        }
        return base.OnBackButtonPressed();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ImportWizardViewModel.Step))
        {
            _page = _recordPage = 0;
            Render();
            _ = _scroll.ScrollToAsync(0, 0, false);
        }
        else if (e.PropertyName == nameof(ImportWizardViewModel.Rows) && _model.IsReview ||
                 e.PropertyName == nameof(ImportWizardViewModel.FileName) ||
                 e.PropertyName == nameof(ImportWizardViewModel.CanRetryReload) && _model.IsResult)
            Render();
        UpdateControls();
    }

    private void UpdateControls()
    {
        _notice.Text = _model.Notice ?? "";
        _notice.IsVisible = !string.IsNullOrEmpty(_notice.Text);
        _cancel.IsVisible = _model.IsBusy;
        _body.IsEnabled = !_model.IsBusy && !_picking;
    }

    private void Render()
    {
        _body.Children.Clear();
        _body.Add(ImportMobileControls.Label(_model.StageTitle, "PageTitle"));
        switch (_model.Step)
        {
            case ImportStep.Source: Source(); break;
            case ImportStep.Review: Review(); break;
            case ImportStep.Confirm: Confirm(); break;
            case ImportStep.Result: Result(); break;
        }
        if (_model.CanBack || !_model.IsSource && !_model.Committed)
            _body.Add(Action("ImportBack", () => _model.BackCommand.Execute(null)));
    }

    private void Source()
    {
        _body.Add(Action("ImportChooseFile", async () => await Choose(), "ChooseImport"));
        _body.Add(ImportMobileControls.Label(_model.FileName, "MutedText"));
        var zones = _model.TimeZones.ToArray();
        if (!zones.Contains(TimeZoneInfo.Utc))
            zones = [TimeZoneInfo.Utc, .. zones];
        _body.Add(Picker(_texts["ImportZone"], zones, _model.Zone, zone => zone.DisplayName, value => _model.Zone = value, "ImportZone"));
        _body.Add(Field(_texts["ImportStart"], _model.StartText, value => _model.StartText = value, id: "ImportStart"));
        _body.Add(Field(_texts["ImportEnd"], _model.EndText, value => _model.EndText = value, id: "ImportEnd"));
        _body.Add(ImportMobileControls.Label(_texts["ImportDateFormat"], "Caption"));
        _body.Add(Picker(_texts["ImportCoverage"], _model.Coverages, _model.Coverage, item => item.Label, value => _model.Coverage = value, "ImportCoverage"));
        _body.Add(Evidence("ImportOpeningTab", "ImportOpeningHelp", _model.Fields.Openings, Opening));
        _body.Add(Evidence("ImportHistoryTab", "ImportHistoryHelp", _model.Fields.History, Historical));
        _body.Add(Evidence("ImportReferencesTab", "ImportReferencesHelp", _model.Fields.References, Reference));
        _body.Add(Action("ImportAnalyze", () => _model.AnalyzeCommand.Execute(null), "AnalyzeImport", true));
    }

    private async Task Choose()
    {
        if (_picking || _model.IsBusy)
            return;
        _picking = true;
        _model.Notice = null;
        UpdateControls();
        try
        {
            if (await Select() is { } document)
                _model.SelectDocument(document.Name, document.OpenAsync);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        { _model.Notice = _texts.Describe(global::CryptoInvestmentManagement.Services.Diagnostics.OperationFailure.FromException(error).Kind); }
        finally { _picking = false; UpdateControls(); }
    }

    private View Evidence<T>(string title, string help, IList<T> items, Func<T, VerticalStackLayout> editor) where T : new()
    {
        var list = new VerticalStackLayout { Spacing = 12 };
        void Populate()
        {
            list.Children.Clear();
            list.Add(ImportMobileControls.Label(_texts[help], "Caption"));
            foreach (var item in items)
            {
                var form = editor(item);
                form.Add(Action("ImportRemoveEvidence", () => { items.Remove(item); Populate(); }));
                list.Add(form);
            }
            list.Add(Action("ImportAddEvidence", () => { items.Add(new T()); Populate(); }));
        }
        Populate();
        return Expand(_texts[title], list);
    }

    private VerticalStackLayout Opening(ImportOpeningRow row) => new()
    {
        Spacing = 6, Children =
        {
            Field(_texts["ImportAccount"], row.Account, value => row.Account = value),
            Field(_texts["ImportAssetShort"], row.Asset, value => row.Asset = value),
            Field(_texts["ImportCoverageSource"], row.CoverageSource, value => row.CoverageSource = value),
            Check(_texts["ImportInception"], row.FromInception, value => row.FromInception = value),
            Field(_texts["ImportQuantityShort"], row.Quantity, value => row.Quantity = value, true),
            Field(_texts["ImportCapital"], row.Capital, value => row.Capital = value, true),
            Field(_texts["ImportOpeningSource"], row.OpeningSource, value => row.OpeningSource = value)
        }
    };

    private VerticalStackLayout Historical(ImportHistoricalRow row) => new()
    {
        Spacing = 6, Children =
        {
            Field(_texts["ImportRecord"], row.Record, value => row.Record = value, true),
            Field(_texts["ImportHistoricalUsd"], row.Amount, value => row.Amount = value, true),
            Field(_texts["ImportSource"], row.Source, value => row.Source = value),
            Check(_texts["ImportFee"], row.Fee, value => row.Fee = value),
            Field(_texts["ImportContinuity"], row.Continuity, value => row.Continuity = value),
            Field(_texts["ImportSettlement"], row.Settlement, value => row.Settlement = value),
            Picker(_texts["ImportTradeSide"], _model.TradeSides, _model.TradeSides.First(item => item.Value == row.TradeSide),
                item => item.Label, item => row.TradeSide = item?.Value)
        }
    };

    private VerticalStackLayout Reference(ImportReferenceRow row) => new()
    {
        Spacing = 6, Children =
        {
            Field(_texts["ImportRecord"], row.Record, value => row.Record = value, true),
            Field(_texts["ImportReferenceScope"], row.Scope, value => row.Scope = value),
            Field(_texts["ImportReferenceId"], row.Identity, value => row.Identity = value)
        }
    };

    private void Review()
    {
        _body.Add(Picker(_texts["ImportCorrection"], _model.Corrections, _model.Correction, item => item.Label, item => _model.Correction = item));
        _body.Add(Pages(_model.Rows, _page, page => { _page = page; Render(); }, item =>
            Expand($"{item.Asset} · {item.Action}", AssetCard(item))));
        var records = new VerticalStackLayout { Spacing = 6 };
        void DisplayRecords()
        {
            records.Children.Clear();
            if (!string.IsNullOrWhiteSpace(_model.Diagnostics))
                records.Add(ImportMobileControls.Label(_model.Diagnostics));
            records.Add(Pages(_model.EvidenceRecords, _recordPage, page => { _recordPage = page; DisplayRecords(); },
                row => ImportMobileControls.Label($"{_texts["ImportRecord"]} {row.Record} · {_texts["ImportLine"]} {row.Line} · " +
                    $"{_texts["ImportGroupRecord"]} {row.GroupRecord} · {row.Asset} · {row.Operation} · {row.GroupStatus}")));
        }
        DisplayRecords();
        _body.Add(Expand(_texts["ImportRecordsTab"], records));
        _body.Add(Action("ImportUpdatePreview", () => _model.UpdatePreviewCommand.Execute(null)));
        _body.Add(Action("ImportContinue", () => _model.ContinueCommand.Execute(null), "ReviewImport", true));
    }

    private View AssetCard(ImportReviewRow item)
    {
        var card = new VerticalStackLayout { Spacing = 6, Children =
        {
            ImportMobileControls.Label(item.Support, "Caption"),
            ImportMobileControls.Label($"{_texts["ImportBefore"]}: {item.Before}"),
            ImportMobileControls.Label($"{_texts["ImportAfter"]}: {item.After}"),
            ImportMobileControls.Label($"{_texts["ImportReconstructed"]}: {item.Reconstructed}", "Caption"),
            Check(_texts["ImportSelect"], item.Selected, value => item.Selected = value, $"Select_{item.Asset}")
        } };
        if (!string.IsNullOrEmpty(item.Issues))
            card.Add(ImportMobileControls.Label(item.Issues, "MutedText"));
        if (item.PositionIds.Length > 0)
        {
            card.Add(ImportMobileControls.Label(item.Positions, "Caption"));
            card.Add(Check(_texts["ImportScopeMatch"], item.MatchScope, value => item.MatchScope = value, $"Scope_{item.Asset}"));
        }
        if (item.PositionIds.Length > 1)
            card.Add(Picker(_texts["ImportSurvivor"], item.PositionIds.Select(value => (int?)value), item.Survivor, value => $"#{value}",
                value => item.Survivor = value));
        foreach (var goal in item.Goals)
        {
            card.Add(ImportMobileControls.Label($"{goal.Name} · {goal.Effect}", "Caption"));
            card.Add(Check(_texts["ImportReviewGoal"], goal.Reviewed, value => goal.Reviewed = value));
            if (goal.CanMove)
                card.Add(Check(_texts["ImportMoveGoal"], goal.Move, value => goal.Move = value));
        }
        return card;
    }

    private void Confirm()
    {
        _body.Add(Pages(_model.SelectedChanges, _page, page => { _page = page; Render(); }, item =>
            Expand($"{item.Asset} · {item.Action}", ImportMobileControls.Label(
                $"{_texts["ImportBefore"]}: {item.Before}\n{_texts["ImportAfter"]}: {item.After}\n{item.Support}\n{item.Actions}"), open: true)));
        _body.Add(Check(_texts["ImportConfirmChanges"], _model.Confirmed, value => _model.Confirmed = value, "ConfirmImport"));
        if (_model.HasRemovals)
            _body.Add(Check($"{_texts["ImportConfirmRemovals"]} {_model.RemovalText}", _model.RemovalsConfirmed,
                value => _model.RemovalsConfirmed = value, "ConfirmImportRemovals"));
        var apply = Action("ImportApply", () => { }, "ApplyImport", true);
        apply.Command = _model.ApplyCommand;
        _body.Add(apply);
    }

    private void Result()
    {
        if (_model.BatchId is { } id)
            _body.Add(ImportMobileControls.Label($"{_texts["ImportBatch"]}\n{id}"));
        if (_model.BackupPath is { } backup)
            _body.Add(ImportMobileControls.Label($"{_texts["ImportBackup"]}\n{backup}"));
        if (_model.CanRetryReload)
            _body.Add(Action("ImportReload", () => _model.RetryReloadCommand.Execute(null)));
    }

    private View Pages<T>(IReadOnlyList<T> list, int page, Action<int> change, Func<T, View> item)
    {
        var stack = new VerticalStackLayout { Spacing = 7 };
        int last = Math.Max(0, (list.Count - 1) / PerPage);
        page = Math.Clamp(page, 0, last);
        foreach (var entry in list.Skip(page * PerPage).Take(PerPage))
            stack.Add(item(entry));
        if (last > 0)
        {
            stack.Add(ImportMobileControls.Label($"{page + 1} / {last + 1}", "Caption"));
            if (page > 0)
                stack.Add(Action("ImportPreviousPage", () => change(page - 1)));
            if (page < last)
                stack.Add(Action("ImportNextPage", () => change(page + 1)));
        }
        return stack;
    }

    private Button Action(string key, Action action, string? id = null, bool primary = false) =>
        Button(_texts[key], action, id, primary);
}
