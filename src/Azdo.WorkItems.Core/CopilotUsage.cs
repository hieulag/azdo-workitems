using System.Text.Json;

namespace Azdo.WorkItems;

public record TokenUsage(long Input, long Output, long CacheRead, long CacheWrite, long Reasoning, decimal? AiCredits)
{
    public long TotalTokens => Input + Output;

    public static TokenUsage? Sum(IEnumerable<TokenUsage> items)
    {
        var rows = items.ToArray();
        return rows.Length == 0 ? null : new(
            rows.Sum(r => r.Input), rows.Sum(r => r.Output), rows.Sum(r => r.CacheRead),
            rows.Sum(r => r.CacheWrite), rows.Sum(r => r.Reasoning),
            rows.Any(r => r.AiCredits is null) ? null : rows.Sum(r => r.AiCredits));
    }
}

public record UsageStep(string Name, TokenUsage? Usage, string? Unavailable,
    ModelDecision? Selection, IReadOnlyList<string> ActualModels);

public record UsageRun(string Id, string Flow, IReadOnlyList<UsageStep> Steps)
{
    public bool Complete => Steps.All(s => s.Usage is not null);
    public TokenUsage? Measured => TokenUsage.Sum(Steps.Select(s => s.Usage).OfType<TokenUsage>());
}

public static class CopilotUsage
{
    public static TokenUsage Read(Stream json) => ReadWithModels(json).Usage;

    private static (TokenUsage Usage, string[] Models) ReadWithModels(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("modelMetrics", out var models)
            || models.ValueKind != JsonValueKind.Object || !models.EnumerateObject().Any())
        {
            throw new JsonException("Copilot did not report per-model token usage.");
        }

        // modelMetrics already includes the agents' usage; agentMetrics would double-count it.
        var totals = TokenUsage.Sum(models.EnumerateObject().Select(model =>
        {
            if (model.Value.ValueKind != JsonValueKind.Object
                || !model.Value.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException($"No token usage for model '{model.Name}'.");
            }

            return new TokenUsage(Count(usage, "inputTokens"), Count(usage, "outputTokens"),
                Count(usage, "cacheReadTokens"), Count(usage, "cacheWriteTokens"),
                Count(usage, "reasoningTokens"), null);
        }))!;

        var withCredits = totals with
        {
            AiCredits = root.TryGetProperty("aiCreditsStatus", out var status)
                && status.ValueKind == JsonValueKind.String && status.GetString() == "complete"
                && root.TryGetProperty("totalNanoAiu", out var credits) && credits.ValueKind == JsonValueKind.Number
                && credits.TryGetDecimal(out var value) && value >= 0
                    ? value / 1_000_000_000m : null,
        };
        return (withCredits, models.EnumerateObject().Select(model => model.Name).ToArray());
    }

    public static UsageRun ReadRun(string directory, string flow)
    {
        string[] stages = flow is "run" or "implement" ? flow == "run" ? ["fix", "verify"] : ["fix"] : [flow];
        if (flow == "run" && !File.Exists(Path.Combine(directory, "verify.json")) && !File.Exists(Path.Combine(directory, "verify.model.json")))
            stages = ["fix"];
        if (flow == "run")
        {
            foreach (var extra in new[] { "repair", "reverify" })
                if (File.Exists(Path.Combine(directory, $"{extra}.json")) || File.Exists(Path.Combine(directory, $"{extra}.model.json")))
                    stages = [.. stages, extra];
        }
        if (File.Exists(Path.Combine(directory, "assess.model.json")) || File.Exists(Path.Combine(directory, "assess.json")))
            stages = ["assess", .. stages];
        return new(Path.GetFileName(directory), flow, stages.Select(stage =>
        {
            var file = Path.Combine(directory, $"{stage}.json");
            ModelDecision? selection = null;
            var decisionFile = Path.Combine(directory, $"{stage}.model.json");
            if (File.Exists(decisionFile))
            {
                try
                {
                    selection = JsonSerializer.Deserialize<ModelDecision>(File.ReadAllText(decisionFile));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    selection = new(null, $"Could not read model selection: {ex.Message}");
                }
            }
            try
            {
                using var stream = File.OpenRead(file);
                var (usage, models) = ReadWithModels(stream);
                return new UsageStep(stage, usage, null, selection, models);
            }
            catch (FileNotFoundException)
            {
                return new UsageStep(stage, null, "No usage file (step not run or session did not report usage).", selection, []);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or OverflowException)
            {
                return new UsageStep(stage, null, $"Could not read usage: {ex.Message}", selection, []);
            }
        }).ToArray());
    }

    private static long Count(JsonElement usage, string key) =>
        usage.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt64(out var count) && count >= 0
                ? count : throw new JsonException($"Missing or invalid token count '{key}'.");
}
