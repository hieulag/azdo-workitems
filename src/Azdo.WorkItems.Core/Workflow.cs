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
        var paths = new WorkspacePaths(o.RepoDir, id);
        EnsureExported(paths);
        var promptFile = WritePrompt(paths, "fix.md", PromptBuilder.Fix(paths, o.Language, o.PlanFile));
        var command = AgentRunner.Build(AgentRunner.ResolveAgent(o.Agent), promptFile, null, o.Model, o.UsageOutputFile);
        return await AgentRunner.RunAsync(command, o.RepoDir, ct);
    }

    public static async Task<int> VerifyAsync(int id, WorkflowOptions o, CancellationToken ct = default)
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
        var playwrightConfig = Path.Combine(paths.PromptsDir, "playwright.config.json");
        var mcpConfig = Path.Combine(paths.PromptsDir, "mcp.json");
        Directory.CreateDirectory(paths.PromptsDir);
        await File.WriteAllTextAsync(playwrightConfig, BrowserSession.BuildPlaywrightConfig(paths, o.Mode, o.Headless), ct);
        await File.WriteAllTextAsync(mcpConfig,
            BrowserSession.BuildMcpConfig(playwrightConfig, agent.Equals("copilot", StringComparison.OrdinalIgnoreCase)), ct);

        var promptFile = WritePrompt(paths, "verify.md",
            PromptBuilder.Verify(paths, o.AppUrl, o.StartCommand, o.Mode, o.Language, o.AllowDevData, o.PlanFile));
        var command = AgentRunner.Build(agent, promptFile, mcpConfig, o.Model, o.UsageOutputFile);
        var exitCode = await AgentRunner.RunAsync(command, o.RepoDir, ct);
        if (exitCode != 0)
            return exitCode;

        var result = File.Exists(paths.TestReport) ? File.ReadLines(paths.TestReport).FirstOrDefault()?.Trim() : null;
        if (result == "Result: PASS")
            return 0;
        Console.Error.WriteLine(result is "Result: FAIL" or "Result: BLOCKED"
            ? $"Verification {result[8..]}. See: {paths.TestReport}"
            : $"Verification did not produce a test report with a valid Result line: {paths.TestReport}");
        return 1;
    }

    public static Task<string> ReviewAsync(int id, WorkflowOptions o, CancellationToken ct = default) =>
        ReviewBuilder.BuildAsync(new WorkspacePaths(o.RepoDir, id).ResolveRun(o.RunId, required: false), ct);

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
