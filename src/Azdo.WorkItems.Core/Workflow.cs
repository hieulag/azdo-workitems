namespace Azdo.WorkItems;

public record WorkflowOptions(
    string RepoDir,
    string Agent,
    string? Model = null,
    string Language = "Vietnamese",
    string? AppUrl = null,
    string? StartCommand = null,
    EvidenceMode Mode = EvidenceMode.Both,
    bool Headless = false,
    string? OrgOverride = null,
    string? UsageOutputFile = null,
    string? RunId = null,
    bool AllowDevData = false,
    string? PlanFile = null);

// The four steps of the flow: get -> fix -> verify -> review (-> post). Each can run on its own.
public static class Workflow
{
    public static async Task<WorkItemExport> GetAsync(
        WorkItemReference reference, WorkflowOptions o, CancellationToken ct = default)
    {
        var client = AzdoClientFactory.Create(reference.OrgUrl, o.OrgOverride);
        var paths = new WorkspacePaths(o.RepoDir, reference.Id);
        return await new WorkItemExporter(client).ExportAsync(reference.Id, paths.Root, ct);
    }

    public static async Task<int> FixAsync(int id, WorkflowOptions o, CancellationToken ct = default)
    {
        var promptFile = await PrepareFixAsync(id, o, ct);
        var command = AgentRunner.Build(AgentRunner.ResolveAgent(o.Agent), promptFile, null, o.Model, o.UsageOutputFile);
        var exitCode = await AgentRunner.RunAsync(command, o.RepoDir, ct);
        if (exitCode == 0 && o.PlanFile is not null &&
            await OutsidePlanWarningAsync(o.RepoDir, o.PlanFile, ct) is { } warning)
            Console.Error.WriteLine(warning);
        return exitCode;
    }

    public static async Task<string> PrepareFixAsync(int id, WorkflowOptions o, CancellationToken ct = default)
    {
        var paths = new WorkspacePaths(o.RepoDir, id);
        EnsureExported(paths);
        var domainContext = await DomainContext.WriteAsync(
            o.RepoDir, null, paths.Markdown, Path.Combine(paths.Dir, "domain-context.md"), ct);
        return WritePrompt(paths, "fix.md", PromptBuilder.Fix(paths, o.Language, o.PlanFile, domainContext));
    }

    public static async Task<string?> OutsidePlanWarningAsync(string repo, string planFile, CancellationToken ct = default)
    {
        try
        {
            var planned = PlanScope.PlannedFiles(planFile);
            if (planned.Count == 0)
                return null;
            var outside = PlanScope.OutsidePlan(await PlanScope.ChangedFilesAsync(repo, ct), planned);
            return outside.Count == 0
                ? null
                : $"Warning: {outside.Count} changed file(s) are not in the plan's \"Files to change\": {string.Join(", ", outside)}";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            return $"Warning: scope check skipped: {ex.Message}";
        }
    }

    public static async Task<int> VerifyAsync(int id, WorkflowOptions o, CancellationToken ct = default)
    {
        var prepared = await PrepareVerifyAsync(id, o, ct);
        var command = AgentRunner.Build(AgentRunner.ResolveAgent(o.Agent), prepared.PromptFile,
            prepared.McpConfigFile, o.Model, o.UsageOutputFile);
        VerifyTimeline.Mark("prompt-prepared, agent starting");
        int exitCode;
        try
        {
            exitCode = await AgentRunner.RunAsync(command, o.RepoDir, ct);
            VerifyTimeline.Mark("agent-exited");
        }
        finally
        {
            VerifyTimeline.Complete(prepared.Run);
        }

        if (exitCode != 0)
            return exitCode;
        return CompleteVerify(prepared.Run) ? 0 : 1;
    }

    public static async Task<PreparedVerification> PrepareVerifyAsync(
        int id, WorkflowOptions o, CancellationToken ct = default)
    {
        var paths = new WorkspacePaths(o.RepoDir, id);
        EnsureExported(paths);
        if (string.IsNullOrWhiteSpace(o.AppUrl))
        {
            throw new ArgumentException("--app-url is required to verify in the browser.");
        }

        paths = o.RunId is null ? paths.CreateRun() : paths.ResolveRun(o.RunId, required: true);
        Directory.CreateDirectory(paths.Videos);
        Directory.CreateDirectory(BrowserSession.ProfileDir);
        var agent = AgentRunner.ResolveAgent(o.Agent);
        var playwrightConfig = agent.Equals("host", StringComparison.OrdinalIgnoreCase)
            ? await BrowserSession.EnsureIdeConfigAsync(paths.RepoDir, o.Headless, ct)
            : Path.Combine(paths.PromptsDir, "playwright.config.json");
        var mcpConfig = Path.Combine(paths.PromptsDir, "mcp.json");
        Directory.CreateDirectory(paths.PromptsDir);
        if (!agent.Equals("host", StringComparison.OrdinalIgnoreCase))
            await File.WriteAllTextAsync(
                playwrightConfig, BrowserSession.BuildPlaywrightConfig(paths, o.Mode, o.Headless), ct);
        await File.WriteAllTextAsync(mcpConfig,
            BrowserSession.BuildMcpConfig(playwrightConfig,
                agent.Equals("copilot", StringComparison.OrdinalIgnoreCase)), ct);

        var promptFile = WritePrompt(paths, "verify.md",
            PromptBuilder.Verify(paths, o.AppUrl, o.StartCommand, o.Mode, o.Language, o.AllowDevData, o.PlanFile));
        return new(paths, promptFile, mcpConfig);
    }

    public static bool CompleteVerify(WorkspacePaths run)
    {
        var result = File.Exists(run.TestReport) ? File.ReadLines(run.TestReport).FirstOrDefault()?.Trim() : null;
        if (result == "Result: PASS")
            return true;
        Console.Error.WriteLine(result is "Result: FAIL" or "Result: BLOCKED"
            ? $"Verification {result[8..]}. See: {run.TestReport}"
            : $"Verification did not produce a test report with a valid Result line: {run.TestReport}");
        return false;
    }

    // Returns PASS, FAIL or BLOCKED from the first line of the run's test report, or null when it is missing or invalid.
    public static string? ReadResult(WorkspacePaths run)
    {
        var line = File.Exists(run.TestReport) ? File.ReadLines(run.TestReport).FirstOrDefault()?.Trim() : null;
        return line is "Result: PASS" or "Result: FAIL" or "Result: BLOCKED" ? line[8..] : null;
    }

    // Returns FIXED or NO-CODE-CHANGE from the first line of repair.md, or null when the agent did not report one.
    public static string? ReadRepairOutcome(WorkspacePaths run)
    {
        var line = File.Exists(run.Repair) ? File.ReadLines(run.Repair).FirstOrDefault()?.Trim() : null;
        return line is "Repair: FIXED" or "Repair: NO-CODE-CHANGE" ? line[8..] : null;
    }

    // Only a FAIL is repaired: a BLOCKED run has an environment or access cause that a new agent run would not remove.
    public static async Task<int> RepairAsync(int id, WorkflowOptions o, CancellationToken ct = default)
    {
        var prepared = await PrepareRepairAsync(id, o, ct);
        var command = AgentRunner.Build(AgentRunner.ResolveAgent(o.Agent), prepared.PromptFile,
            null, o.Model, o.UsageOutputFile);
        return await AgentRunner.RunAsync(command, o.RepoDir, ct);
    }

    public static async Task<PreparedRepair> PrepareRepairAsync(
        int id, WorkflowOptions o, CancellationToken ct = default)
    {
        var paths = new WorkspacePaths(o.RepoDir, id);
        EnsureExported(paths);
        var run = paths.ResolveRun(o.RunId, required: true);
        var result = ReadResult(run);
        if (result != "FAIL")
        {
            throw new InvalidOperationException(
                $"Repair needs a run with 'Result: FAIL' (run {run.RunId} has: {result ?? "no valid report"}). "
                + "Find and fix the cause of a BLOCKED run first, then run 'verify' again.");
        }

        if (File.Exists(run.Repair))
            File.Delete(run.Repair);
        var promptFile = WritePrompt(run, "repair.md", PromptBuilder.Repair(run, o.Language, o.PlanFile));
        return new(run, promptFile);
    }

    public static Task<string> ReviewAsync(int id, WorkflowOptions o, CancellationToken ct = default) =>
        ReviewBuilder.BuildAsync(new WorkspacePaths(o.RepoDir, id).ResolveRun(o.RunId, required: false), ct);

    // Publishes every run that has a test report (oldest first), one comment per run, so a FAIL and its repair stay visible.
    public static async Task<IReadOnlyList<ReviewPublication>> PostAllAsync(
        WorkItemReference reference, WorkflowOptions o, bool cleanLocal = false, CancellationToken ct = default)
    {
        var root = new WorkspacePaths(o.RepoDir, reference.Id);
        var runIds = Directory.Exists(root.Runs)
            ? Directory.EnumerateDirectories(root.Runs).Select(Path.GetFileName).OfType<string>()
                .Where(id => File.Exists(root.WithRun(id).TestReport)).Order(StringComparer.Ordinal).ToArray()
            : [];
        if (runIds.Length == 0)
            throw new InvalidOperationException("No verification run with a test report. Run 'azdo-wi verify' first.");
        var results = new List<ReviewPublication>();
        foreach (var id in runIds)
            results.Add(await PostAsync(reference, o with { RunId = id }, cleanLocal, ct));
        return results;
    }

    public static async Task<ReviewPublication> PostAsync(
        WorkItemReference reference, WorkflowOptions o, bool cleanLocal = false, CancellationToken ct = default)
    {
        var client = AzdoClientFactory.Create(reference.OrgUrl, o.OrgOverride);
        var paths = new WorkspacePaths(o.RepoDir, reference.Id).ResolveRun(o.RunId, required: true);
        return await ReviewPoster.PostAsync(client, paths, cleanLocal, ct);
    }

    private static void EnsureExported(WorkspacePaths paths)
    {
        if (!File.Exists(paths.Markdown))
        {
            throw new InvalidOperationException(
                $"{paths.Markdown} not found. Run 'azdo-wi get' first, in the repository directory (or pass --repo).");
        }
    }

    private static string WritePrompt(WorkspacePaths paths, string name, string content)
    {
        Directory.CreateDirectory(paths.PromptsDir);
        var path = Path.Combine(paths.PromptsDir, name);
        File.WriteAllText(path, content);
        return path;
    }
}

public sealed record PreparedVerification(WorkspacePaths Run, string PromptFile, string McpConfigFile);
public sealed record PreparedRepair(WorkspacePaths Run, string PromptFile);
