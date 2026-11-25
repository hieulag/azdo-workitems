using System.Text.RegularExpressions;

namespace Azdo.WorkItems;

public record ModelDecision(string? RequestedModel, string Reason);

public sealed record ModelRoute(ModelDecision Decision, bool CanAssess);

public sealed class ModelRouter
{
    public const string EconomyVariable = "AZDO_MODEL_ECONOMY";
    public const string StandardVariable = "AZDO_MODEL_STANDARD";

    private static readonly Regex RiskTerms = new(
        @"\b(quota|budgets?|billing|payments?|migrations?|schema|security|authentication|authorization|permissions?|concurrency|tenant|synchroni[sz]\w*|hạn mức|ngân sách|thanh toán|phân quyền|xác thực|đồng bộ)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TestHeading = new(
        @"^## (Acceptance Criteria|Repro Steps)[ \t]*\r?$\s*(?!#)(?=\S)",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ExtraSections = new(
        @"^## (Related work items|Attachments|Comments)[ \t]*\r?$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex PresentationTerms = new(
        @"\b(typo|label|layout|spacing|css|translation|documentation|chính tả|nhãn|giao diện)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly string _economy;
    private readonly string _standard;

    public ModelRouter(string? economy, string? standard)
    {
        _economy = Validate(economy, EconomyVariable);
        _standard = Validate(standard, StandardVariable);
    }

    public ModelDecision Choose(string step, string markdown, string? startCommand)
        => Route(step, markdown, startCommand).Decision;

    public ModelDecision AssessmentModel => new(_economy, "Auto: economy model for one routing assessment.");

    public ModelRoute Route(string step, string markdown, string? startCommand)
    {
        if (step is not ("fix" or "verify"))
            throw new ArgumentException($"Cannot select a model for step '{step}'.", nameof(step));

        var scope = Scope(markdown);
        var hasTestScope = TestHeading.IsMatch(scope);

        if (!hasTestScope)
            return new(new(_standard, "Auto: task has no explicit acceptance criteria or reproduction steps."),
                scope.Length is > 0 and <= 4_000 && !RiskTerms.IsMatch(scope)
                && (step == "fix" || !string.IsNullOrWhiteSpace(startCommand)));
        if (scope.Length > 4_000)
            return new(new(_standard, "Auto: task scope is long or detailed."), false);
        if (step == "verify")
            return !string.IsNullOrWhiteSpace(startCommand)
                ? new(new(_economy, "Auto: verification has explicit test scope and a startup command."), false)
                : new(new(_standard, "Auto: verification must discover how to start the app."), false);
        if (RiskTerms.IsMatch(scope))
            return new(new(_standard, "Auto: fix touches potentially sensitive or cross-component logic."), false);
        return new(new(_economy, "Auto: fix has short, explicit scope with no elevated-risk signals."), false);
    }

    public string AssessmentPrompt(string markdown, bool assessFix, bool assessVerify)
    {
        var scope = Scope(markdown);
        var size = scope.Length <= 500 ? "small" : scope.Length <= 1500 ? "medium" : "large";
        var presentation = PresentationTerms.IsMatch(scope) ? "present" : "absent";
        return $"Classify model tiers using only these work item signals. Scope size {size}. "
            + $"Presentation or documentation keywords {presentation}. No explicit test steps or acceptance criteria. "
            + $"Fix eligible {assessFix}. Browser verification with known startup eligible {assessVerify}. "
            + "Prefer standard under uncertainty. Use economy only for a likely narrow change or simple check. "
            + "Return exactly two lowercase words, fix tier then verify tier, each economy or standard. No other text.";
    }

    public ModelDecision ApplyAssessment(ModelRoute route, string? tier) => (route.CanAssess, tier) switch
    {
        (true, "economy") => new(_economy, "Auto: assessment recommended economy for this step."),
        (true, "standard") => new(_standard, "Auto: assessment recommended standard for this step."),
        _ => route.Decision,
    };

    private static string Scope(string markdown)
    {
        var extra = ExtraSections.Match(markdown);
        return extra.Success ? markdown[..extra.Index].Trim() : markdown.Trim();
    }

    public static bool IsConcreteModelId(string? model) =>
        !string.IsNullOrEmpty(model) && !model.Equals("auto", StringComparison.OrdinalIgnoreCase)
        && !model.Equals("default", StringComparison.OrdinalIgnoreCase)
        && Regex.IsMatch(model, @"\A[A-Za-z0-9][A-Za-z0-9._:/-]*\z", RegexOptions.CultureInvariant);

    private static string Validate(string? value, string variable)
    {
        var model = value?.Trim();
        if (!IsConcreteModelId(model))
            throw new ArgumentException($"Set {variable} to a concrete model ID available in Copilot CLI (/model).");
        return model!;
    }
}
