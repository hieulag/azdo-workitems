namespace Azdo.WorkItems;

public sealed record CatalogModel(string Id, string? Policy, double? InputPrice, double? OutputPrice,
    long? BatchSize, double? Multiplier, bool Reasoning, long ContextWindow);

public sealed record ModelTiers(string Economy, string Standard, string Basis);

public static class ModelCatalog
{
    public static ModelTiers Select(IEnumerable<CatalogModel> models, string? economyOverride, string? standardOverride)
    {
        var available = models.Where(m => ModelRouter.IsConcreteModelId(m.Id)
            && (string.IsNullOrEmpty(m.Policy) || m.Policy.Equals("enabled", StringComparison.OrdinalIgnoreCase)))
            .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToArray();

        CatalogModel? FindOverride(string? id, string variable)
        {
            if (id is null)
                return null;
            return available.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"{variable} model '{id}' is not enabled in the current Copilot catalog.");
        }

        var economy = FindOverride(economyOverride, ModelRouter.EconomyVariable);
        var standard = FindOverride(standardOverride, ModelRouter.StandardVariable);
        if (available.Length == 0)
            throw new InvalidOperationException("No enabled models in the current Copilot catalog. Check your organization policy.");
        if (economy is not null && standard is not null)
            return new(economy.Id, standard.Id, "environment overrides validated against the catalog");
        if (available.Length == 1)
            return new(available[0].Id, available[0].Id, "only one enabled model in the catalog");

        var priced = available.Where(m => IsPrice(m.InputPrice) && IsPrice(m.OutputPrice) && m.BatchSize > 0).ToArray();
        var byToken = priced.Length > 0;
        var comparable = byToken ? priced : available.Where(m => IsPrice(m.Multiplier)).ToArray();
        if (comparable.Length == 0)
            throw new InvalidOperationException("No comparable prices in the Copilot model catalog. Use --model <id> or --model default.");

        // A fixed input-heavy ratio makes this a ranking estimate, not a cost forecast.
        var ranked = comparable.OrderBy(m => byToken
                ? 4 * (m.InputPrice!.Value / m.BatchSize!.Value) + (m.OutputPrice!.Value / m.BatchSize!.Value)
                : m.Multiplier!.Value)
            .ThenByDescending(m => m.Reasoning)
            .ThenByDescending(m => m.ContextWindow)
            .ThenBy(m => m.Id, StringComparer.Ordinal)
            .ToArray();
        economy ??= ranked[0];
        standard ??= ranked.FirstOrDefault(m => m.Reasoning && m.ContextWindow >= economy.ContextWindow
            && (!economy.Reasoning || m.ContextWindow > economy.ContextWindow))
            ?? ranked.FirstOrDefault(m => m.Reasoning && m.Id != economy.Id && m.ContextWindow >= economy.ContextWindow)
            ?? economy;
        var basis = byToken ? "catalog token prices (estimated 4:1 input/output)" : "catalog billing multipliers";
        if (economyOverride is not null || standardOverride is not null)
            basis += " plus an environment override";
        return new(economy.Id, standard.Id, basis);
    }

    private static bool IsPrice(double? price) => price is { } n && double.IsFinite(n) && n >= 0;
}
