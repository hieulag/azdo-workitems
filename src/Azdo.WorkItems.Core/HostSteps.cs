using System.Text.Json;

namespace Azdo.WorkItems;

// Runs a CLI step when the AI work is done by the host IDE's agent: Prepare returns the same prompt the CLI
// gives its agent, and Complete applies the same checks after the agent has finished.
public static class HostSteps
{
    public const string SuggestImplement = "suggest-implement";
    public const string SuggestRevise = "suggest-revise";
    public const string Implement = "implement";
    public const string Verify = "verify";
    public const string Repair = "repair";
    public const string Structure = "structure";
    public const string SuggestFix = "suggest-fix";
    public const string Decompose = "decompose";
    public const string Walkthrough = "walkthrough";
    public const string Explore = "explore";
    public const string Spec = "spec";
    public const string Design = "design";
    public const string Build = "build";

    private sealed record State(
        string Before, string? PlanFile, Dictionary<string, string>? Sources, string? RunId = null,
        string? Payload = null, string? AllowedPrefix = null);

    public static async Task<string> PrepareAsync(
        string step, WorkItemReference? reference, PlanOptions options, bool noPlan = false,
        WorkflowOptions? flowOptions = null, HostProjectOptions? projectOptions = null,
        CancellationToken ct = default)
    {
        step = Normalize(step);
        var repo = Path.GetFullPath(options.RepoDir);
        if (!Directory.Exists(repo))
            throw new DirectoryNotFoundException($"Project directory not found: {repo}");
        options = options with { RepoDir = repo };

        string promptFile;
        State state;
        if (step is Explore or Spec or Design or Build)
        {
            var discovery = new DiscoveryOptions(
                repo, "host", Language: options.Language, AppUrl: projectOptions?.AppUrl,
                Scope: projectOptions?.Scope, Figma: projectOptions?.Figma,
                Headless: projectOptions?.Headless ?? false, Force: options.Force);
            DiscoveryPaths paths;
            PreparedDiscovery prepared;
            if (step == Explore)
            {
                paths = new DiscoveryPaths(repo);
                prepared = await Discovery.PrepareExploreAsync(discovery, ct);
            }
            else
            {
                var featureName = step == Spec
                    ? projectOptions?.Feature ?? DiscoveryPaths.Slugify(
                        projectOptions?.Name ?? Required(projectOptions?.Idea, "idea"))
                    : Required(projectOptions?.Feature, "feature");
                paths = await DiscoveryFeatureAsync(repo, featureName, step == Spec,
                    projectOptions?.Idea, discovery, ct);
                prepared = step switch
                {
                    Spec => await Discovery.PrepareSpecAsync(paths, discovery, ct),
                    Design => await Discovery.PrepareDesignAsync(paths, discovery, ct),
                    _ => await Discovery.PrepareBuildAsync(paths, discovery, ct),
                };
            }
            promptFile = prepared.PromptFile;
            if (step is Explore or Design)
                await AppendBrowserSetupAsync(
                    promptFile, BrowserSession.IdeConfig(repo),
                    step == Design && !string.IsNullOrWhiteSpace(projectOptions?.Figma), ct);
            state = new("", null, await SnapshotAsync(repo, ct),
                Payload: JsonSerializer.Serialize(prepared),
                AllowedPrefix: step == Explore
                    ? RelativePrefix(repo, paths.SystemDir)
                    : step is Spec or Design
                        ? RelativePrefix(repo, paths.FeatureDir)
                        : null);
        }
        else if (step == Structure)
        {
            var prepared = await ProjectStructureWorkflow.PrepareAsync(
                new StructureOptions(repo, projectOptions?.OutputDir, "host", Force: options.Force), ct);
            promptFile = prepared.PromptPath;
            state = new("", null, await SnapshotAsync(repo, ct),
                Payload: JsonSerializer.Serialize(prepared),
                AllowedPrefix: RelativePrefix(repo, prepared.Output));
        }
        else if (step is SuggestFix or Decompose or Walkthrough)
        {
            if (reference is null && step != Walkthrough)
                throw new ArgumentException($"urlOrId is required for {step}.");
            if (step == SuggestFix)
            {
                var prepared = await SuggestFixWorkflow.PrepareAsync(reference!, new SuggestFixOptions(
                    repo, "host", Language: options.Language, OrgOverride: options.OrgOverride,
                    StructureDir: options.StructureDir, Force: options.Force, AllDocs: options.AllDocs), ct);
                promptFile = prepared.PromptPath;
                state = new(prepared.Before, null, await SnapshotAsync(repo, ct),
                    Payload: JsonSerializer.Serialize(prepared),
                    AllowedPrefix: RelativePrefix(
                        repo, Path.GetDirectoryName(prepared.Suggestion)!));
            }
            else if (step == Decompose)
            {
                var prepared = await WorkItemDecompositionWorkflow.PreparePlanAsync(reference!,
                    new DecompositionOptions(repo, "host", Language: options.Language,
                        OrgOverride: options.OrgOverride, StructureDir: options.StructureDir,
                        Force: options.Force), ct);
                promptFile = prepared.Paths.Prompt;
                state = new("", null, await SnapshotAsync(repo, ct),
                    Payload: JsonSerializer.Serialize(prepared),
                    AllowedPrefix: RelativePrefix(repo, prepared.Paths.Directory));
            }
            else
            {
                var prepared = await ChangeWalkthroughWorkflow.PrepareAsync(reference,
                    new WalkthroughOptions(repo, "host", Language: options.Language,
                        StructureDir: options.StructureDir,
                        BaseRef: projectOptions?.BaseRef ?? "HEAD"), ct);
                if (prepared is null)
                    throw new InvalidOperationException("No source changes to explain.");
                promptFile = prepared.PromptPath;
                state = new("", null, await SnapshotAsync(repo, ct),
                    Payload: JsonSerializer.Serialize(prepared),
                    AllowedPrefix: RelativePrefix(
                        repo, Path.GetDirectoryName(prepared.Walkthrough)!));
            }
        }
        else if (step is Implement or Verify or Repair)
        {
            if (reference is null)
                throw new ArgumentException($"urlOrId is required for {step}.");
            var paths = new WorkspacePaths(repo, reference.Id);
            var planFile = noPlan
                ? null
                : flowOptions?.PlanFile ?? ImplementationPlan.ResolveApproved(paths);
            var workflow = (flowOptions ?? new WorkflowOptions(repo, "host")) with
            {
                RepoDir = repo,
                Agent = "host",
                Language = options.Language,
                OrgOverride = options.OrgOverride,
                PlanFile = planFile,
            };
            if (step == Implement && (planFile is null || options.Refresh || !File.Exists(paths.Markdown)))
                await Workflow.GetAsync(reference, workflow, ct);

            if (step == Implement)
            {
                promptFile = await Workflow.PrepareFixAsync(reference.Id, workflow, ct);
                state = new(ImplementationPlan.Fingerprint(paths.Summary), planFile, null);
            }
            else if (step == Verify)
            {
                var prepared = await Workflow.PrepareVerifyAsync(reference.Id, workflow, ct);
                promptFile = prepared.PromptFile;
                await AppendBrowserSetupAsync(
                    promptFile, BrowserSession.IdeConfig(repo), ct: ct);
                state = new(ImplementationPlan.Fingerprint(prepared.Run.TestReport), planFile, null,
                    prepared.Run.RunId);
            }
            else
            {
                if (workflow.RunId is null)
                    throw new ArgumentException("runId is required for repair.");
                var prepared = await Workflow.PrepareRepairAsync(reference.Id, workflow, ct);
                promptFile = prepared.PromptFile;
                state = new(ImplementationPlan.Fingerprint(prepared.Run.Repair), planFile, null,
                    prepared.Run.RunId);
            }
        }
        else
        {
            if (reference is null)
                throw new ArgumentException($"urlOrId is required for {step}.");
            var prepared = step == SuggestImplement
                ? await ImplementationPlanWorkflow.PrepareCreateAsync(reference, options, ct)
                : await ImplementationPlanWorkflow.PrepareReviseAsync(reference, options, ct);
            promptFile = prepared.Paths.Prompt;
            state = new(prepared.Before, null, await SnapshotAsync(repo, ct),
                AllowedPrefix: RelativePrefix(
                    repo, Path.GetDirectoryName(prepared.Paths.Plan)!));
        }

        var feature = step is Spec or Design or Build ? ReadPreparedFeature(state) : null;
        var stateFile = StateFile(repo, reference?.Id ?? 0, step, feature);
        Directory.CreateDirectory(Path.GetDirectoryName(stateFile)!);
        await File.WriteAllTextAsync(stateFile, JsonSerializer.Serialize(state), ct);

        return $"""
            Carry out the instructions below yourself. Relative paths are relative to the repository: {repo}
            When finished, call complete_step with step "{step}", id {reference?.Id ?? 0}{(feature is null ? "" : $", feature \"{feature}\"")} and the same repoDir.

            ---

            {await File.ReadAllTextAsync(promptFile, ct)}
            """;
    }

    public static async Task<string> CompleteAsync(
        string step, int id, string repoDir, string? feature = null, CancellationToken ct = default)
    {
        step = Normalize(step);
        if (id < 0 || (id == 0 && step is not (Structure or Walkthrough or Explore or Spec or Design or Build)))
            throw new ArgumentOutOfRangeException(nameof(id), "A positive work item id is required for this step.");
        var repo = Path.GetFullPath(repoDir);
        var stateFile = StateFile(repo, id, step, feature);
        if (!File.Exists(stateFile))
            throw new InvalidOperationException($"Step '{step}' of work item {id} is not prepared. Call prepare_step first.");
        var state = JsonSerializer.Deserialize<State>(await File.ReadAllTextAsync(stateFile, ct))!;

        var report = new List<string>();
        if (step == Explore)
        {
            var prepared = JsonSerializer.Deserialize<PreparedDiscovery>(RequiredPayload(state, step))!;
            if (!Discovery.CompleteExplore(prepared))
                throw new InvalidOperationException(
                    $"Not complete: write {prepared.Paths.Flows}, {prepared.Paths.UiConventions} and {prepared.Paths.CodeMap}.");
            report.Add($"System map: {prepared.Paths.SystemDir}");
            AddScopeWarning(report, state.Sources,
                await EditedSourcesAsync(repo, state.Sources, state.AllowedPrefix, ct));
        }
        else if (step == Spec)
        {
            var prepared = JsonSerializer.Deserialize<PreparedDiscovery>(RequiredPayload(state, step))!;
            await Discovery.CompleteSpecAsync(prepared, ct);
            report.Add($"Feature spec (Draft): {prepared.Paths.Spec}");
            report.Add($"Feature: {prepared.Paths.Slug}");
            AddScopeWarning(report, state.Sources,
                await EditedSourcesAsync(repo, state.Sources, state.AllowedPrefix, ct));
        }
        else if (step == Design)
        {
            var prepared = JsonSerializer.Deserialize<PreparedDiscovery>(RequiredPayload(state, step))!;
            Discovery.CompleteDesign(prepared);
            report.Add($"Feature design: {prepared.Paths.Design}");
            report.Add($"Wireframe: {prepared.Paths.Wireframe}");
            AddScopeWarning(report, state.Sources,
                await EditedSourcesAsync(repo, state.Sources, state.AllowedPrefix, ct));
        }
        else if (step == Build)
        {
            var prepared = JsonSerializer.Deserialize<PreparedDiscovery>(RequiredPayload(state, step))!;
            Discovery.CompleteBuild(prepared);
            report.Add($"Feature build: {prepared.Paths.Summary}");
        }
        else if (step == Structure)
        {
            var prepared = JsonSerializer.Deserialize<PreparedStructure>(RequiredPayload(state, step))!;
            if (!ProjectStructureWorkflow.Complete(prepared))
                throw new InvalidOperationException(
                    "Not complete: the structure docs still contain only the generated templates.");
            report.Add($"Project structure docs: {prepared.Output}");
            AddScopeWarning(report, state.Sources,
                await EditedSourcesAsync(repo, state.Sources, state.AllowedPrefix, ct));
        }
        else if (step == Implement)
        {
            var paths = new WorkspacePaths(repo, id);
            if (!File.Exists(paths.Summary) || ImplementationPlan.Fingerprint(paths.Summary) == state.Before)
                throw new InvalidOperationException($"Not complete: write {paths.Summary} as instructed, then call complete_step again.");
            report.Add($"Implementation recorded: {paths.Summary}");
            if (state.PlanFile is not null && await Workflow.OutsidePlanWarningAsync(repo, state.PlanFile, ct) is { } warning)
                report.Add(warning);
        }
        else if (step == Verify)
        {
            if (state.RunId is null)
                throw new InvalidOperationException("Verification state has no run ID.");
            var run = new WorkspacePaths(repo, id).WithRun(state.RunId);
            var result = Workflow.ReadResult(run);
            if (result is null || !File.Exists(run.TestReport) ||
                ImplementationPlan.Fingerprint(run.TestReport) == state.Before)
                throw new InvalidOperationException(
                    $"Not complete: write {run.TestReport} with Result: PASS, FAIL or BLOCKED.");
            report.Add($"Verification {result}: {run.TestReport}");
            report.Add($"Run ID: {run.RunId}");
            var videos = BrowserSession.CollectIdeVideos(run);
            if (videos.Count > 0)
                report.Add($"Moved {videos.Count} browser video(s) into: {run.Videos}");
        }
        else if (step == Repair)
        {
            if (state.RunId is null)
                throw new InvalidOperationException("Repair state has no run ID.");
            var run = new WorkspacePaths(repo, id).WithRun(state.RunId);
            var outcome = Workflow.ReadRepairOutcome(run);
            if (outcome is null || !File.Exists(run.Repair) ||
                ImplementationPlan.Fingerprint(run.Repair) == state.Before)
                throw new InvalidOperationException(
                    $"Not complete: write {run.Repair} with Repair: FIXED or Repair: NO-CODE-CHANGE.");
            report.Add($"Repair {outcome}: {run.Repair}");
            report.Add($"Run ID: {run.RunId}");
        }
        else if (step == SuggestFix)
        {
            var prepared = JsonSerializer.Deserialize<PreparedSuggestion>(RequiredPayload(state, step))!;
            if (!SuggestFixWorkflow.Complete(prepared))
                throw new InvalidOperationException($"Not complete: write {prepared.Suggestion}.");
            report.Add($"Fix suggestion: {prepared.Suggestion}");
            AddScopeWarning(report, state.Sources,
                await EditedSourcesAsync(repo, state.Sources, state.AllowedPrefix, ct));
        }
        else if (step == Decompose)
        {
            var prepared = JsonSerializer.Deserialize<PreparedDecomposition>(RequiredPayload(state, step))!;
            var plan = await WorkItemDecompositionWorkflow.CompletePlanAsync(prepared, ct);
            report.Add($"Draft task plan: {prepared.Paths.Readme}");
            report.Add($"Tasks: {plan.Tasks.Count}; status: {plan.Status}");
            AddScopeWarning(report, state.Sources,
                await EditedSourcesAsync(repo, state.Sources, state.AllowedPrefix, ct));
        }
        else if (step == Walkthrough)
        {
            var prepared = JsonSerializer.Deserialize<PreparedWalkthrough>(RequiredPayload(state, step))!;
            if (!ChangeWalkthroughWorkflow.Complete(prepared))
                throw new InvalidOperationException($"Not complete: write {prepared.Walkthrough}.");
            report.Add($"Change walkthrough: {prepared.Walkthrough}");
            AddScopeWarning(report, state.Sources,
                await EditedSourcesAsync(repo, state.Sources, state.AllowedPrefix, ct));
        }
        else
        {
            var plan = new ImplementationPlanPaths(repo, id);
            if (!await ImplementationPlanWorkflow.CompleteAsync(new PreparedPlan(plan, state.Before), ct))
                throw new InvalidOperationException($"Not complete: {plan.Plan} was not written or changed. Write it, then call complete_step again.");
            report.Add($"Implementation plan (Draft): {plan.Plan}");
            report.Add("Only the user may approve it, by changing the first line to 'Status: Approved'.");
            var edited = await EditedSourcesAsync(
                repo, state.Sources, state.AllowedPrefix, ct);
            AddScopeWarning(report, state.Sources, edited);
        }

        File.Delete(stateFile);
        return string.Join(Environment.NewLine, report);
    }

    private static string Normalize(string step) => step.Trim().ToLowerInvariant() switch
    {
        SuggestImplement => SuggestImplement,
        SuggestRevise => SuggestRevise,
        Implement => Implement,
        Verify => Verify,
        Repair => Repair,
        Structure => Structure,
        SuggestFix => SuggestFix,
        Decompose => Decompose,
        Walkthrough => Walkthrough,
        Explore => Explore,
        Spec => Spec,
        Design => Design,
        Build => Build,
        _ => throw new ArgumentException(
            $"Unknown step '{step}'. Use {SuggestImplement}, {SuggestRevise}, {Implement}, {Verify}, " +
            $"{Repair}, {Structure}, {SuggestFix}, {Decompose}, {Walkthrough}, {Explore}, {Spec}, {Design} or {Build}."),
    };

    private static string StateFile(string repo, int id, string step, string? feature = null) =>
        step switch
        {
            Structure => Path.Combine(repo, ".workitems", "structure", "host-step.json"),
            Explore => Path.Combine(repo, ".system-map", ".host-steps", "explore.json"),
            Spec or Design or Build => Path.Combine(
                repo, ".features", Required(feature, "feature"), "host-steps", $"{step}.json"),
            _ => Path.Combine(new WorkspacePaths(repo, id).Dir, "host-steps", $"{step}.json"),
        };

    private static string RequiredPayload(State state, string step) =>
        state.Payload ?? throw new InvalidOperationException($"Prepared state for '{step}' is invalid.");

    private static void AddScopeWarning(
        ICollection<string> report, Dictionary<string, string>? sources, IReadOnlyList<string> edited)
    {
        if (sources is not null && edited.Count > 0)
            report.Add($"Warning: this step wrote files outside its own output: {string.Join(", ", edited)}");
    }

    private static async Task<DiscoveryPaths> DiscoveryFeatureAsync(
        string repo, string feature, bool createIdea, string? idea, DiscoveryOptions options,
        CancellationToken ct)
    {
        if (DiscoveryPaths.Slugify(feature) != feature)
            throw new ArgumentException($"'{feature}' is not a feature name; use a safe kebab-case folder name.");
        var paths = new DiscoveryPaths(repo, feature);
        if (createIdea)
            await Discovery.WriteIdeaAsync(
                Required(idea, "idea"), feature, options, ct);
        return paths;
    }

    private static string ReadPreparedFeature(State state) =>
        JsonSerializer.Deserialize<PreparedDiscovery>(RequiredPayload(state, "discovery"))!.Paths.Slug
        ?? throw new InvalidOperationException("Prepared discovery state has no feature name.");

    private static async Task AppendBrowserSetupAsync(
        string promptFile, string configPath, bool includeFigma = false, CancellationToken ct = default)
    {
        var setup = File.Exists(configPath)
            ? BrowserSession.BuildIdeWorkspaceSnippet(configPath, "kiro", includeFigma)
            : "Playwright config was not generated; report BLOCKED.";
        await File.AppendAllTextAsync(promptFile, $"""

            ## Browser MCP setup for the host IDE
            The host IDE does not automatically receive the CLI's MCP configuration. Before using browser tools:
            1. Ensure a Playwright MCP server is connected in the IDE.
            2. Configure this once for the repository by merging the following Kiro workspace entry, then reconnect the server:
            ```json
            {setup}
            ```
            3. Keep this config path unchanged for later runs. If this server is already connected to the same path, do nothing.
               Reconnect it only after initial setup or after changing headless/browser/profile options.
               Do not reconnect for every verification run.
            For VS Code or another IDE, call get_browser_setup with the same config context and ide "vscode" or "generic".
            """, ct);
    }

    private static string Required(string? value, string name) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException($"{name} is required.")
            : value;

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
        string repo, Dictionary<string, string>? before, string? allowedPrefix,
        CancellationToken ct)
    {
        if (before is null || await SnapshotAsync(repo, ct) is not { } after)
            return [];
        return before.Keys.Union(after.Keys, StringComparer.OrdinalIgnoreCase)
            .Where(file => !before.TryGetValue(file, out var hash) ||
                           hash != ImplementationPlan.Fingerprint(Path.Combine(repo, file)))
            .Where(file => allowedPrefix is null || !file.StartsWith(
                allowedPrefix, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private static string RelativePrefix(string repo, string path) =>
        Path.GetRelativePath(repo, path).Replace('\\', '/').TrimEnd('/') + "/";
}

public sealed record HostProjectOptions(
    string? OutputDir = null, string BaseRef = "HEAD", string? Idea = null, string? Name = null,
    string? Feature = null, string? AppUrl = null, string? Scope = null, string? Figma = null,
    bool Headless = false);
