using System.Text.Json;
using Azdo.WorkItems;

internal static class UsageCommands
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static int Show(Options options)
    {
        var id = WorkItemReference.Parse(options.Positional[0]).Id;
        var paths = new WorkspacePaths(Path.GetFullPath(options.Get("repo") ?? "."), id);
        var runs = new List<UsageRun>();
        if (Directory.Exists(paths.UsageDir))
        {
            foreach (var directory in Directory.EnumerateDirectories(paths.UsageDir).Order(StringComparer.Ordinal))
            {
                var flow = Path.GetFileName(directory).Split('-')[^1];
                if (flow is "implement" or "fix" or "verify" or "run")
                    runs.Add(CopilotUsage.ReadRun(directory, flow));
            }
        }

        var measured = TokenUsage.Sum(runs.Select(r => r.Measured).OfType<TokenUsage>());
        var complete = runs.Count > 0 && runs.All(r => r.Complete);
        if (options.Flags.Contains("json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(new { workItemId = id, runs, measured, complete }, JsonOptions));
            return 0;
        }

        if (runs.Count == 0)
        {
            Console.WriteLine($"No Copilot CLI usage recorded for work item #{id} in this repository.");
            return 0;
        }

        foreach (var run in runs)
            PrintRun(Console.Out, run);
        Console.WriteLine($"Work item #{id}{(complete ? "" : " (partial)")} total: {Format(measured)}");
        return 0;
    }

    public static void PrintRun(TextWriter output, UsageRun run)
    {
        output.WriteLine($"Usage [{run.Id}]");
        foreach (var step in run.Steps)
        {
            output.WriteLine($"  {step.Name}: {(step.Usage is null ? step.Unavailable : Format(step.Usage))}");
            if (step.Selection is { } selection)
                output.WriteLine($"    Requested model: {selection.RequestedModel ?? "(none)"}; {selection.Reason}");
            output.WriteLine($"    Actual models: {(step.ActualModels.Count > 0 ? string.Join(", ", step.ActualModels) : "unavailable")}");
        }
        if (run.Flow == "run")
            output.WriteLine($"  run{(run.Complete ? "" : " (partial)")}: {Format(run.Measured)}");
        else if (run.Steps.Count > 1)
            output.WriteLine($"  {run.Flow} incl. assessment{(run.Complete ? "" : " (partial)")}: {Format(run.Measured)}");
    }

    private static string Format(TokenUsage? usage) => usage is null
        ? "unavailable"
        : $"{usage.TotalTokens:N0} tokens (input {usage.Input:N0}, output {usage.Output:N0}; "
            + $"cache read {usage.CacheRead:N0}, cache write {usage.CacheWrite:N0}, reasoning {usage.Reasoning:N0}); "
            + $"AI credits: {usage.AiCredits?.ToString("0.#########") ?? "unavailable"}";
}
