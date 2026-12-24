using System.Text.Json;

namespace Azdo.WorkItems;

// Runs a CLI step when the AI work is done by the host IDE's agent: Prepare returns the same prompt the CLI
// gives its agent, and Complete applies the same checks after the agent has finished.
public static class HostSteps
{
    public const string SuggestImplement = "suggest-implement";
    public const string SuggestRevise = "suggest-revise";
    public const string Implement = "implement";

    private sealed record State(string Before, string? PlanFile, Dictionary<string, string>? Sources);

    public static async Task<string> PrepareAsync(
        string step, WorkItemReference reference, PlanOptions options, bool noPlan = false, CancellationToken ct = default)
    {
        step = Normalize(step);
        var repo = Path.GetFullPath(options.RepoDir);
        if (!Directory.Exists(repo))
            throw new DirectoryNotFoundException($"Project directory not found: {repo}");
        options = options with { RepoDir = repo };

        string promptFile;
        State state;
        if (step == Implement)
        {
            var paths = new WorkspacePaths(repo, reference.Id);
            var planFile = noPlan ? null : ImplementationPlan.ResolveApproved(paths);
            var workflow = new WorkflowOptions(repo, "host", Language: options.Language,
                OrgOverride: options.OrgOverride, PlanFile: planFile);
            if (planFile is null || options.Refresh || !File.Exists(paths.Markdown))
                await Workflow.GetAsync(reference, workflow, ct);
            promptFile = await Workflow.PrepareFixAsync(reference.Id, workflow, ct);
            state = new(ImplementationPlan.Fingerprint(paths.Summary), planFile, null);
        }
        else
        {
            var prepared = step == SuggestImplement
                ? await ImplementationPlanWorkflow.PrepareCreateAsync(reference, options, ct)
                : await ImplementationPlanWorkflow.PrepareReviseAsync(reference, options, ct);
            promptFile = prepared.Paths.Prompt;
            state = new(prepared.Before, null, await SnapshotAsync(repo, ct));
        }

        var stateFile = StateFile(repo, reference.Id, step);
        Directory.CreateDirectory(Path.GetDirectoryName(stateFile)!);
        await File.WriteAllTextAsync(stateFile, JsonSerializer.Serialize(state), ct);

        return $"""
            Carry out the instructions below yourself. Relative paths are relative to the repository: {repo}
            When finished, call complete_step with step "{step}", id {reference.Id} and the same repoDir.

            ---

            {await File.ReadAllTextAsync(promptFile, ct)}
            """;
    }

    public static async Task<string> CompleteAsync(string step, int id, string repoDir, CancellationToken ct = default)
    {
        step = Normalize(step);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        var repo = Path.GetFullPath(repoDir);
        var stateFile = StateFile(repo, id, step);
        if (!File.Exists(stateFile))
            throw new InvalidOperationException($"Step '{step}' of work item {id} is not prepared. Call prepare_step first.");
        var state = JsonSerializer.Deserialize<State>(await File.ReadAllTextAsync(stateFile, ct))!;

        var report = new List<string>();
        if (step == Implement)
        {
            var paths = new WorkspacePaths(repo, id);
            if (!File.Exists(paths.Summary) || ImplementationPlan.Fingerprint(paths.Summary) == state.Before)
                throw new InvalidOperationException($"Not complete: write {paths.Summary} as instructed, then call complete_step again.");
            report.Add($"Implementation recorded: {paths.Summary}");
            if (state.PlanFile is not null && await Workflow.OutsidePlanWarningAsync(repo, state.PlanFile, ct) is { } warning)
                report.Add(warning);
        }
        else
        {
            var plan = new ImplementationPlanPaths(repo, id);
            if (!await ImplementationPlanWorkflow.CompleteAsync(new PreparedPlan(plan, state.Before), ct))
                throw new InvalidOperationException($"Not complete: {plan.Plan} was not written or changed. Write it, then call complete_step again.");
            report.Add($"Implementation plan (Draft): {plan.Plan}");
            report.Add("Only the user may approve it, by changing the first line to 'Status: Approved'.");
            var edited = await EditedSourcesAsync(repo, state.Sources, ct);
            if (edited.Count > 0)
                report.Add($"Warning: this step must only write the plan, but these files changed: {string.Join(", ", edited)}");
        }

        File.Delete(stateFile);
        return string.Join(Environment.NewLine, report);
    }

    private static string Normalize(string step) => step.Trim().ToLowerInvariant() switch
    {
        SuggestImplement => SuggestImplement,
        SuggestRevise => SuggestRevise,
        Implement => Implement,
        _ => throw new ArgumentException($"Unknown step '{step}'. Use {SuggestImplement}, {SuggestRevise} or {Implement}."),
    };

    private static string StateFile(string repo, int id, string step) =>
        Path.Combine(new WorkspacePaths(repo, id).Dir, "host-steps", $"{step}.json");

    // Hashes of the files git reports as changed, or null when the directory is not a usable git repository.
    private static async Task<Dictionary<string, string>?> SnapshotAsync(string repo, CancellationToken ct)
    {
        try
        {
            return (await PlanScope.ChangedFilesAsync(repo, ct)).ToDictionary(
                file => file, file => ImplementationPlan.Fingerprint(Path.Combine(repo, file)), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static async Task<IReadOnlyList<string>> EditedSourcesAsync(
        string repo, Dictionary<string, string>? before, CancellationToken ct)
    {
        if (before is null || await SnapshotAsync(repo, ct) is not { } after)
            return [];
        return before.Keys.Union(after.Keys, StringComparer.OrdinalIgnoreCase)
            .Where(file => !before.TryGetValue(file, out var hash) ||
                           hash != ImplementationPlan.Fingerprint(Path.Combine(repo, file)))
            .ToList();
    }
}
