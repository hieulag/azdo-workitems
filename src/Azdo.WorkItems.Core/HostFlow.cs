using System.Text.Json;

namespace Azdo.WorkItems;

public sealed record HostRunOptions(
    string RepoDir,
    string Language = "Vietnamese",
    string? AppUrl = null,
    string? StartCommand = null,
    EvidenceMode Mode = EvidenceMode.Both,
    bool Headless = false,
    bool AllowDevData = false,
    string? OrgOverride = null,
    bool NoPlan = false,
    bool Refresh = false,
    bool SkipVerify = false,
    bool NoRepair = false);

// The host agent drives one step at a time. All transitions are decided here so an IDE does not have to
// reproduce the CLI's implement/verify/repair policy in a prompt.
public static class HostFlow
{
    private sealed record State(
        string Phase, string? RunId = null, bool RepairAttempted = false, string? Summary = null,
        HostRunOptions? Options = null, bool StepCompleted = false);

    public static async Task<string> NextAsync(
        WorkItemReference reference, HostRunOptions options, CancellationToken ct = default)
    {
        var repo = Path.GetFullPath(options.RepoDir);
        if (!Directory.Exists(repo))
            throw new DirectoryNotFoundException($"Project directory not found: {repo}");
        options = options with { RepoDir = repo };

        var stateFile = StateFile(repo, reference.Id);
        var paths = new WorkspacePaths(repo, reference.Id);
        var state = await ReadStateAsync(stateFile, ct);
        if (state?.Phase == "complete")
            return state.Summary!;

        if (state is not null)
        {
            options = Merge(options, state.Options);
            if (!state.StepCompleted)
            {
                await HostSteps.CompleteAsync(state.Phase, reference.Id, repo, ct: ct);
                state = state with { StepCompleted = true, Options = options };
                await SaveStateAsync(stateFile, state, ct);
            }
            state = await TransitionAsync(reference, options, state, paths, ct);
        }
        else
        {
            state = await PrepareAsync(HostSteps.Implement, reference, options, paths, null, repairAttempted: false, ct);
        }

        state = state with { Options = options };
        await SaveStateAsync(stateFile, state, ct);
        return state.Summary ?? throw new InvalidOperationException("The run did not produce instructions.");
    }

    private static async Task<State> TransitionAsync(
        WorkItemReference reference, HostRunOptions options, State current, WorkspacePaths paths,
        CancellationToken ct)
    {
        if (current.Phase == HostSteps.Implement)
        {
            if (options.SkipVerify)
                return await FinishAsync(paths, paths.CreateRun(), "Verification skipped by the caller.", ct);
            return await PrepareAsync(HostSteps.Verify, reference, options, paths, null,
                current.RepairAttempted, ct);
        }

        if (current.Phase == HostSteps.Verify)
        {
            var run = paths.ResolveRun(current.RunId, required: true);
            var result = Workflow.ReadResult(run);
            var action = RunFlowPolicy.AfterVerify(result, options.NoRepair, current.RepairAttempted);
            if (action == RunNextAction.Repair)
                return await PrepareAsync(HostSteps.Repair, reference, options, paths, run.RunId,
                    repairAttempted: true, ct);
            return await FinishAsync(paths, run,
                action == RunNextAction.ReviewBlocked ? $"Verification is {result}." : $"Verification is {result}.", ct);
        }

        if (current.Phase == HostSteps.Repair)
        {
            var run = paths.ResolveRun(current.RunId, required: true);
            var outcome = Workflow.ReadRepairOutcome(run);
            return RunFlowPolicy.AfterRepair(outcome) == RunNextAction.Verify
                ? await PrepareAsync(HostSteps.Verify, reference, options, paths, null, true, ct)
                : await FinishAsync(paths, run, $"Repair outcome: {outcome}.", ct);
        }

        throw new InvalidOperationException($"Unknown run phase '{current.Phase}'.");
    }

    private static async Task<State> PrepareAsync(
        string step, WorkItemReference reference, HostRunOptions options, WorkspacePaths paths,
        string? runId, bool repairAttempted, CancellationToken ct)
    {
        var plan = options.NoPlan ? null : ImplementationPlan.ResolveApproved(paths);
        var planOptions = new PlanOptions(paths.RepoDir, Language: options.Language,
            OrgOverride: options.OrgOverride, Refresh: options.Refresh);
        var workflowOptions = new WorkflowOptions(
            paths.RepoDir, "host", Language: options.Language, AppUrl: options.AppUrl,
            StartCommand: options.StartCommand, Mode: options.Mode, Headless: options.Headless,
            OrgOverride: options.OrgOverride, RunId: runId, AllowDevData: options.AllowDevData,
            PlanFile: plan);
        var instructions = await HostSteps.PrepareAsync(
            step, reference, planOptions, options.NoPlan, flowOptions: workflowOptions, ct: ct);
        instructions = instructions.Replace(
            $"When finished, call complete_step with step \"{step}\", id {reference.Id} and the same repoDir.",
            "When finished, call next_step with the same work item and repository. The server will validate the result and select the next phase.");

        if (step == HostSteps.Verify || step == HostSteps.Repair)
        {
            var stateRun = runId ?? FindLatestRun(paths);
            return new(step, stateRun, repairAttempted, instructions);
        }
        return new(step, null, repairAttempted, instructions);
    }

    private static async Task<State> FinishAsync(
        WorkspacePaths paths, WorkspacePaths run, string reason, CancellationToken ct)
    {
        await Workflow.ReviewAsync(paths.Id, new WorkflowOptions(paths.RepoDir, "host", RunId: run.RunId), ct);
        var summary = $"""
            {reason}
            Flow complete. Review: {run.Review}
            Run ID: {run.RunId}
            Next: call preview_review_post for the work item and this Run ID. Do not post without user approval.
            """;
        return new("complete", run.RunId, Summary: summary);
    }

    private static string FindLatestRun(WorkspacePaths paths) =>
        paths.ResolveRun(null, required: true).RunId
        ?? throw new InvalidOperationException("Verification did not create a run ID.");

    private static string StateFile(string repo, int id) =>
        Path.Combine(new WorkspacePaths(repo, id).Dir, "host-steps", "run.json");

    private static HostRunOptions Merge(HostRunOptions requested, HostRunOptions? saved)
    {
        if (saved is null)
            return requested;
        return saved with
        {
            RepoDir = Path.GetFullPath(requested.RepoDir),
            Language = requested.Language == "Vietnamese" ? saved.Language : requested.Language,
            AppUrl = requested.AppUrl ?? saved.AppUrl,
            StartCommand = requested.StartCommand ?? saved.StartCommand,
            Mode = requested.Mode == EvidenceMode.Both ? saved.Mode : requested.Mode,
            Headless = requested.Headless || saved.Headless,
            AllowDevData = requested.AllowDevData || saved.AllowDevData,
            OrgOverride = requested.OrgOverride ?? saved.OrgOverride,
            NoPlan = requested.NoPlan || saved.NoPlan,
            Refresh = requested.Refresh || saved.Refresh,
            SkipVerify = requested.SkipVerify || saved.SkipVerify,
            NoRepair = requested.NoRepair || saved.NoRepair,
        };
    }

    private static async Task SaveStateAsync(string path, State state, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(state), ct);
    }

    private static async Task<State?> ReadStateAsync(string path, CancellationToken ct) =>
        File.Exists(path)
            ? JsonSerializer.Deserialize<State>(await File.ReadAllTextAsync(path, ct))
            : null;
}

public enum RunNextAction
{
    Review,
    ReviewBlocked,
    Repair,
    Verify,
}

public static class RunFlowPolicy
{
    public static RunNextAction AfterVerify(string? result, bool noRepair, bool repairAttempted) =>
        result switch
        {
            "PASS" => RunNextAction.Review,
            "FAIL" when !noRepair && !repairAttempted => RunNextAction.Repair,
            "FAIL" => RunNextAction.Review,
            "BLOCKED" => RunNextAction.ReviewBlocked,
            _ => RunNextAction.Review,
        };

    public static RunNextAction AfterRepair(string? outcome) =>
        outcome switch
        {
            "FIXED" => RunNextAction.Verify,
            "NO-CODE-CHANGE" => RunNextAction.Review,
            _ => RunNextAction.Review,
        };
}
