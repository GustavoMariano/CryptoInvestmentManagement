using System.Collections.Immutable;
using CryptoInvestmentManagement.Services.Presentation;
using CryptoInvestmentManagement.Services.Import;

namespace CryptoInvestmentManagement.ImportPresentation;

public sealed class ImportReviewRow
{
    private readonly IImportTexts _texts;

    public ImportReviewRow(ImportAssetPlan plan, IImportTexts texts, ImportAssetSelection? choice)
    {
        Plan = plan;
        _texts = texts;
        Selected = choice?.Selected == true;
        MatchScope = choice?.ConfirmScopeMatch == true;
        Survivor = choice?.SurvivorId;
        Goals = plan.GoalImpacts.Where(item => item.Goal.Definition.PositionId.HasValue)
            .Select(item => new ImportGoalReview(item, texts, choice?.GoalReviews?.GetValueOrDefault(item.Goal.Id),
                choice?.GoalReviews?.ContainsKey(item.Goal.Id) == true)).ToArray();
    }

    public ImportAssetPlan Plan { get; }
    public string Asset => Plan.Asset;
    public bool Selected { get; set; }
    public bool MatchScope { get; set; }
    public int? Survivor { get; set; }
    public int[] PositionIds => Plan.BeforePositions.Select(item => item.Position.Id).ToArray();
    public IReadOnlyList<ImportGoalReview> Goals { get; }
    public string Action => _texts[$"ImportAction{Plan.Action}"];
    public string Support => $"{_texts[$"ImportSupport{Plan.MarketSupport.Availability}"]} · {_texts[$"ImportMode{Plan.QuoteMode}"]}";
    public string Before => Values(Plan.Before);
    public string After => Values(Plan.After);
    public string Reconstructed => Values(Plan.Reconstructed);
    public string Positions => string.Join(Environment.NewLine, Plan.BeforePositions.Select(position =>
        $"#{position.Position.Id} · {Values(position.Values)} · {_texts["ImportHistoryEntries"]} {position.Position.HistoricalEntries}"));
    public string Issues => string.Join(" · ", Enum.GetValues<ImportPlanIssue>()
        .Where(issue => issue != ImportPlanIssue.None && Plan.Issues.HasFlag(issue)).Select(issue => _texts[$"ImportIssue{issue}"])
        .Concat(Enum.GetValues<ReconstructionIssue>().Where(issue => issue != ReconstructionIssue.None &&
            Plan.ReconstructionIssues.HasFlag(issue)).Select(issue => _texts[$"ImportReconstruction{issue}"])));
    public string Actions => string.Join(Environment.NewLine,
        (Plan.SurvivingPositionId is int id ? new[] { $"{_texts["ImportSurvivor"]} #{id}" } : [])
        .Concat(Plan.RemovedPositionIds.Select(removed => $"{_texts["ImportActionRemove"]} #{removed}"))
        .Concat(Goals.Select(goal => $"{goal.Name} · {goal.Effect}")));

    public ImportAssetSelection ReadChoice() => new(Selected, MatchScope, Survivor, Goals.Where(goal => goal.Reviewed)
        .ToImmutableDictionary(goal => goal.Id, goal => goal.Move ? GoalReviewDecision.MoveToSurvivor : GoalReviewDecision.KeepAssociation));

    private string Values(ImportPositionValues values) => string.Join(" / ",
        FinancialNumber.Format(values.Quantity, FinancialNumberKind.Quantity, _texts.Culture, true),
        FinancialNumber.Format(values.CapitalUsd, FinancialNumberKind.Usd, _texts.Culture, true),
        FinancialNumber.Format(values.AverageUsd, FinancialNumberKind.UnitUsd, _texts.Culture, true));
}

public sealed class ImportRecordDisplay(ImportEvidenceRecord row, IImportTexts texts)
{
    public int Record => row.Record;
    public int Line => row.Line;
    public int GroupRecord => row.GroupRecord;
    public string? Asset => row.Asset;
    public string Operation => texts[$"ImportOperation{row.Operation}"];
    public string GroupStatus => texts[$"ImportGroup{row.GroupStatus}"];
}

public sealed class ImportGoalReview(ImportGoalImpact impact, IImportTexts texts, GoalReviewDecision? choice, bool reviewed)
{
    public Guid Id => impact.Goal.Id;
    public string Name => $"{impact.Goal.Definition.Name ?? texts[$"GoalType{impact.Goal.Definition.Type}"]} · #{impact.Goal.Definition.PositionId}";
    public string Effect => texts[$"ImportGoal{impact.Kind}"];
    public bool Reviewed { get; set; } = reviewed;
    public bool Move { get; set; } = choice == GoalReviewDecision.MoveToSurvivor;
    public bool CanMove => !impact.Goal.IsLegacy;
}
