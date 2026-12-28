using System.ComponentModel;
using Azdo.WorkItems;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Azdo.WorkItems.Mcp;

[McpServerToolType]
public class WorkItemTools
{
    [McpServerTool(Name = "get_work_item", ReadOnly = true)]
    [Description(
        "Fetch an Azure DevOps work item (description, acceptance criteria, repro steps, comments, "
        + "parent/child/related links, attachments and images) as Markdown. "
        + "Also saves it to <outputDir>/<id>.md with images under <outputDir>/<id>/.")]
    public static async Task<string> GetWorkItem(
        [Description("Work item URL (board, taskboard or _workitems/edit URL) or a numeric id.")] string urlOrId,
        [Description("Folder to save the Markdown and images to. Defaults to .workitems in the working directory.")]
        string? outputDir = null,
        CancellationToken ct = default)
    {
        var reference = WorkItemReference.Parse(urlOrId);
        var client = AzdoClientFactory.Create(reference.OrgUrl);
        var export = await new WorkItemExporter(client).ExportAsync(reference.Id, outputDir ?? ".workitems", ct);
        return $"Saved to: {export.MarkdownPath}{Environment.NewLine}{Environment.NewLine}{export.Markdown}";
    }

    [McpServerTool(Name = "build_review_package")]
    [Description(
        "Build the local review for the chosen (or latest) verification run from summary.md and test-report.md, "
        + "the browser evidence (videos, screenshots) and the git diff of the repository. "
        + "Write summary.md (root cause, what changed, how to test) before calling this.")]
    public static async Task<string> BuildReviewPackage(
        [Description("Numeric work item id.")] int id,
        [Description("Repository directory. Defaults to the working directory.")] string? repoDir = null,
        [Description("Verification run ID. Defaults to the latest run.")] string? runId = null,
        CancellationToken ct = default)
    {
        var paths = new WorkspacePaths(Path.GetFullPath(repoDir ?? "."), id).ResolveRun(runId, required: false);
        var options = new WorkflowOptions(paths.RepoDir, "copilot", RunId: paths.RunId);
        await Workflow.ReviewAsync(id, options, ct);
        return $"Review written to: {paths.Review}";
    }

    [McpServerTool(Name = "prepare_review_run", Destructive = false)]
    [Description("Create an isolated verification directory. Save step-N-description screenshots and video in its evidence directory, "
        + "plus a test-report.md beginning with Result: PASS/FAIL/BLOCKED, Summary:, Not tested:, and Test data: lines.")]
    public static string PrepareReviewRun(
        [Description("Positive work item id.")] int id,
        [Description("Repository directory. Defaults to the working directory.")] string? repoDir = null,
        [Description("Enable only if the user explicitly permits scoped, reversible edits to shared development data for this run.")] bool allowDevData = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        var paths = new WorkspacePaths(Path.GetFullPath(repoDir ?? "."), id).CreateRun();
        return $"Run ID: {paths.RunId}\nTest report: {paths.TestReport}\nEvidence: {paths.Evidence}\n\n"
            + PromptBuilder.VerifyDataSetup(paths, allowDevData);
    }

    [McpServerTool(Name = "preview_review_post", ReadOnly = true)]
    [Description("Preview the comment and attachments for an isolated run. Does not upload or delete anything.")]
    public static string PreviewReview(
        [Description("Work item URL or numeric id.")] string urlOrId,
        [Description("Verification run ID.")] string runId,
        [Description("Repository directory. Defaults to the working directory.")] string? repoDir = null)
    {
        var reference = WorkItemReference.Parse(urlOrId);
        var client = AzdoClientFactory.Create(reference.OrgUrl);
        var paths = new WorkspacePaths(Path.GetFullPath(repoDir ?? "."), reference.Id).ResolveRun(runId, required: true);
        return ReviewPoster.Preview(paths, client.OrgUrl);
    }

    [McpServerTool(Name = "post_review_to_work_item", Destructive = true)]
    [Description(
        "Upload selected evidence and test report for one run and add a structured Azure DevOps comment. "
        + "Always preview and obtain user approval first. Delete local uploaded files only if the user requests cleanLocal.")]
    public static async Task<string> PostReview(
        [Description("Work item URL or numeric id.")] string urlOrId,
        [Description("Verification run ID from the preview.")] string runId,
        [Description("Repository directory. Defaults to the working directory.")] string? repoDir = null,
        [Description("Remove uploaded local files only after confirming the remote comment and attachments.")] bool cleanLocal = false,
        CancellationToken ct = default)
    {
        var options = new WorkflowOptions(Path.GetFullPath(repoDir ?? "."), "copilot", RunId: runId);
        var result = await Workflow.PostAsync(WorkItemReference.Parse(urlOrId), options, cleanLocal, ct);
        return $"Comment #{result.CommentId}, {result.Attachments} attachment(s), run {result.RunId}, "
            + $"{result.FilesRemoved} local file(s) removed.";
    }

    [McpServerTool(Name = "prepare_step", Destructive = false)]
    [Description(
        "Start a CLI step to be carried out by you, the host agent: does the same preparation as azdo-wi and returns "
        + "the instructions to follow. Steps: suggest-implement, suggest-revise, implement, verify, repair, "
        + "structure, suggest-fix, decompose, walkthrough, explore, spec, design and build. "
        + "Use next_step for the complete implement/verify/repair/review policy. "
        + "Call complete_step when you have finished the instructions.")]
    public static async Task<string> PrepareStep(
        [Description("CLI step name.")] string step,
        [Description("Absolute path of the application repository.")] string repoDir,
        [Description("Work item URL or numeric id. Omit for structure or work-item-free walkthrough.")] string? urlOrId = null,
        [Description("Language of the written documents.")] string language = "Vietnamese",
        [Description("suggest-revise: the user's requested change.")] string? note = null,
        [Description("Optional organization URL override for numeric work item IDs.")] string? orgUrl = null,
        [Description("suggest-implement: replace an existing plan, only when the user asks.")] bool force = false,
        [Description("suggest-revise and implement: fetch the work item again.")] bool refresh = false,
        [Description("implement: ignore the implementation plan, only when the user asks.")] bool noPlan = false,
        [Description("Plan steps: folder of project structure docs. Defaults to docs/project-structure.")] string? structureDir = null,
        [Description("Plan steps: list every structure doc instead of the relevant ones.")] bool allDocs = false,
        [Description("verify: application URL.")] string? appUrl = null,
        [Description("verify: exact command that starts the application.")] string? startCommand = null,
        [Description("verify: evidence mode (Both, Screenshot or Video).")] EvidenceMode mode = EvidenceMode.Both,
        [Description("verify: run the browser without a visible window.")] bool headless = false,
        [Description("verify: explicit permission for scoped shared development-data writes.")] bool allowDevData = false,
        [Description("verify/repair: use a specific verification Run ID; verify creates one when omitted.")] string? runId = null,
        [Description("structure: output folder inside the repository.")] string? outputDir = null,
        [Description("walkthrough: base git ref. Defaults to HEAD.")] string baseRef = "HEAD",
        [Description("spec: raw feature idea, or a file path is resolved by the caller.")] string? idea = null,
        [Description("spec: optional feature folder name; otherwise derived from the idea.")] string? name = null,
        [Description("spec/design/build: feature folder name under .features.")] string? feature = null,
        [Description("explore/design: optional application URL. Required by explore.")] string? discoveryAppUrl = null,
        [Description("explore: module or scope to map.")] string? scope = null,
        [Description("design: optional Figma/Figma Make URL.")] string? figma = null,
        [Description("explore/design: run the browser without a visible window.")] bool discoveryHeadless = false,
        CancellationToken ct = default)
    {
        try
        {
            var options = new PlanOptions(repoDir, Language: language, StructureDir: structureDir,
                Force: force, Refresh: refresh, Note: note, AllDocs: allDocs, OrgOverride: orgUrl);
            var flow = new WorkflowOptions(
                repoDir, "host", Language: language, AppUrl: appUrl, StartCommand: startCommand,
                Mode: mode, Headless: headless, RunId: runId, AllowDevData: allowDevData);
            WorkItemReference? reference = string.IsNullOrWhiteSpace(urlOrId)
                ? null
                : WorkItemReference.Parse(urlOrId);
            return await HostSteps.PrepareAsync(
                step, reference, options, noPlan, flow,
                new HostProjectOptions(
                    outputDir, baseRef, idea, name, feature, discoveryAppUrl, scope, figma,
                    discoveryHeadless), ct);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "complete_step", Destructive = false)]
    [Description(
        "Finish a step started with prepare_step: checks that the expected file was written, puts a plan back to Draft "
        + "and reports changes outside the allowed scope. Show any warning to the user.")]
    public static async Task<string> CompleteStep(
        [Description("The step passed to prepare_step.")] string step,
        [Description("The repoDir passed to prepare_step.")] string repoDir,
        [Description("Numeric work item id, or 0 for project/discovery steps.")] int id = 0,
        [Description("Feature folder name for spec, design or build. Returned in the prepare prompt.")] string? feature = null,
        CancellationToken ct = default)
    {
        try
        {
            return await HostSteps.CompleteAsync(step, id, repoDir, feature, ct);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "next_step", Destructive = false)]
    [Description(
        "Run the whole host-agent flow one step at a time. First call starts implement; later calls validate the "
        + "previous step and return the next prompt. The policy is implement -> verify -> at most one repair on "
        + "FAIL -> reverify -> local review. BLOCKED is not repaired and nothing is posted to Azure DevOps.")]
    public static async Task<string> NextStep(
        [Description("Work item URL or numeric id.")] string urlOrId,
        [Description("Absolute path of the application repository.")] string repoDir,
        [Description("Language of the written documents.")] string language = "Vietnamese",
        [Description("Application URL. Required when verification is reached.")] string? appUrl = null,
        [Description("Exact command to start the application.")] string? startCommand = null,
        [Description("Evidence mode (Both, Screenshot or Video).")] EvidenceMode mode = EvidenceMode.Both,
        [Description("Run the browser without a visible window.")] bool headless = false,
        [Description("Explicitly permit scoped writes to shared development data.")] bool allowDevData = false,
        [Description("Ignore an implementation plan only when the user explicitly asks.")] bool noPlan = false,
        [Description("Refresh the work item before implementing.")] bool refresh = false,
        [Description("Backend-only work: skip browser verification.")] bool skipVerify = false,
        [Description("Stop after a failed verification instead of repairing once.")] bool noRepair = false,
        [Description("Optional organization URL override for numeric work item IDs.")] string? orgUrl = null,
        CancellationToken ct = default)
    {
        try
        {
            return await HostFlow.NextAsync(
                WorkItemReference.Parse(urlOrId),
                new HostRunOptions(repoDir, Language: language, AppUrl: appUrl, StartCommand: startCommand, Mode: mode,
                    Headless: headless, AllowDevData: allowDevData, NoPlan: noPlan, Refresh: refresh,
                    SkipVerify: skipVerify, NoRepair: noRepair, OrgOverride: orgUrl), ct);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "get_browser_setup", Destructive = false)]
    [Description(
        "Return the exact Playwright MCP workspace configuration for Kiro, VS Code or another MCP IDE. "
        + "The configuration uses the run-local browser profile/output config created by verify or discovery. "
        + "This does not silently modify IDE settings; add the returned snippet and reconnect the browser server.")]
    public static async Task<string> GetBrowserSetup(
        [Description("Absolute path of the application repository.")] string repoDir,
        [Description("IDE config format: kiro, vscode or generic.")] string ide = "kiro",
        [Description("Verification run ID. Omit to use the latest run.")] string? runId = null,
        [Description("Numeric work item id. Required for verification config.")] int id = 0,
        [Description("Use the discovery prompt config instead of a work-item verification run.")] bool discovery = false,
        [Description("Discovery feature name for a design config. Omit for explore.")] string? feature = null,
        [Description("Include the Figma MCP server in the snippet.")] bool includeFigma = false,
        CancellationToken ct = default)
    {
        try
        {
            var repo = Path.GetFullPath(repoDir);
            string playwrightConfig;
            if (discovery)
            {
                var dir = feature is null
                    ? Path.Combine(repo, ".system-map", ".prompts")
                    : Path.Combine(repo, ".features", feature, "prompts");
                playwrightConfig = Path.Combine(dir, "playwright.config.json");
                if (!File.Exists(playwrightConfig))
                {
                    Directory.CreateDirectory(dir);
                    await File.WriteAllTextAsync(
                        playwrightConfig,
                        BrowserSession.BuildPlaywrightConfig(
                            Path.Combine(dir, "playwright-output"), null, headless: false), ct);
                }
            }
            else
            {
                if (id <= 0)
                    throw new ArgumentException("id is required for a verification browser setup.");
                var run = new WorkspacePaths(repo, id).ResolveRun(runId, required: true);
                playwrightConfig = Path.Combine(run.PromptsDir, "playwright.config.json");
                if (!File.Exists(playwrightConfig))
                    throw new InvalidOperationException(
                        $"Playwright config not found: {playwrightConfig}. Prepare verify or the next verification step first.");
            }

            var snippet = BrowserSession.BuildIdeWorkspaceSnippet(
                playwrightConfig, ide, includeFigma);
            return $"""
                Add the following server entry to the {ide} workspace MCP configuration, merge it with existing servers, and reconnect the browser server.
                Do not replace the azdo-workitems entry or another existing MCP server.
                Playwright config: {playwrightConfig}

                {snippet}
                """;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "check_project", ReadOnly = true)]
    [Description(
        "Run deterministic project checks without an AI agent: structure drift, declared term symbols, "
        + "business-flow symbols, or flows touched by a git base ref.")]
    public static async Task<string> CheckProject(
        [Description("check type: structure, terms, flows or touched.")] string kind,
        [Description("Absolute path of the application repository.")] string repoDir,
        [Description("Optional custom project-structure directory.")] string? structureDir = null,
        [Description("Git base ref for touched flow analysis. Defaults to HEAD.")] string baseRef = "HEAD",
        CancellationToken ct = default)
    {
        try
        {
            var repo = Path.GetFullPath(repoDir);
            if (!Directory.Exists(repo))
                throw new DirectoryNotFoundException($"Project directory not found: {repo}");
            var source = await SourceSnapshot.LoadAsync(repo, ct);
            var lines = new List<string>();
            switch (kind.Trim().ToLowerInvariant())
            {
            case "structure":
                var stale = StructureDrift.Check(repo, structureDir);
                lines.AddRange(stale.Select(item =>
                    $"stale  {item.Doc}: `{item.Path}` no longer exists"));
                lines.Add($"{stale.Count} stale reference(s).");
                break;
            case "terms":
                var terms = ProjectTerms.Load(repo, structureDir);
                if (terms.Count == 0)
                    return $"No terms declared. Expected {ProjectTerms.PathFor(repo, structureDir)}.";
                var termChecks = ProjectTerms.Check(terms, source);
                lines.AddRange(termChecks.Select(check =>
                    $"{check.Resolution.Status.ToString().ToLowerInvariant(),-9} \"{check.Phrase}\" -> {check.Name}  {string.Join(", ", check.Resolution.Files.Take(3))}"));
                var missingTerms = termChecks.Count(check =>
                    check.Resolution.Status == SymbolStatus.Missing);
                lines.Add($"{termChecks.Count} symbol(s), {missingTerms} missing.");
                break;
            case "flows":
                var flowLoad = BusinessFlows.Load(repo, structureDir);
                lines.AddRange(flowLoad.Errors.Select(error => $"invalid {error}"));
                var flowProblems = flowLoad.Errors.Count;
                foreach (var flow in flowLoad.Flows)
                {
                    lines.Add(flow.Id);
                    foreach (var check in BusinessFlows.Check(flow, source))
                    {
                        lines.Add($"  {check.Resolution.Status.ToString().ToLowerInvariant(),-9} [{check.Step.Role}] {check.Step.Symbol ?? check.Step.File}  {string.Join(", ", check.Resolution.Files.Take(3))}");
                        if (check.Resolution.Status == SymbolStatus.Missing)
                            flowProblems++;
                    }
                }
                lines.Add($"{flowLoad.Flows.Count} flow(s), {flowProblems} problem(s).");
                break;
            case "touched":
                var touchedLoad = BusinessFlows.Load(repo, structureDir);
                lines.AddRange(touchedLoad.Errors.Select(error => $"invalid {error}"));
                var changed = await BusinessFlows.ChangedFilesAsync(repo, baseRef, ct);
                var touched = BusinessFlows.Touched(touchedLoad.Flows, source, changed);
                lines.AddRange(touched.Select(flow => $"{flow.Id}  {flow.Title}"));
                if (touched.Count == 0)
                    lines.Add($"No declared flow is touched by changes since {baseRef}.");
                break;
            default:
                throw new ArgumentException("kind must be structure, terms, flows or touched.");
            }
            return string.Join(Environment.NewLine, lines);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            throw new McpException(ex.Message);
        }
    }

    [McpServerTool(Name = "create_decomposition_tasks", Destructive = true)]
    [Description(
        "Create Azure DevOps child tasks from an Approved decomposition plan. Requires the user's explicit approval "
        + "for this write operation. Validates the source, parent, project and saved receipt; safe to retry.")]
    public static async Task<string> CreateDecompositionTasks(
        [Description("Source work item URL or numeric id.")] string urlOrId,
        [Description("Approved parent Story/User Story/PBI work item id.")] int parentId,
        [Description("Absolute path of the application repository.")] string repoDir,
        [Description("Optional organization URL override for numeric IDs.")] string? orgUrl = null,
        [Description("Optional custom BA value applied to every created task.")] string? ba = null,
        [Description("Optional custom DEV value applied to every created task. Also becomes Assigned To unless assignee is given.")] string? dev = null,
        [Description("Optional custom QC value applied to every created task.")] string? qc = null,
        [Description("Optional System.AssignedTo value applied to every created task.")] string? assignee = null,
        CancellationToken ct = default)
    {
        try
        {
            var reference = WorkItemReference.Parse(urlOrId);
            var extraFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(ba))
                extraFields["Custom.BA"] = ba;
            if (!string.IsNullOrWhiteSpace(dev))
                extraFields["Custom.DEV"] = dev;
            if (!string.IsNullOrWhiteSpace(qc))
                extraFields["Custom.QC"] = qc;
            if (!string.IsNullOrWhiteSpace(assignee))
                extraFields["System.AssignedTo"] = assignee;
            else if (!string.IsNullOrWhiteSpace(dev))
                extraFields["System.AssignedTo"] = dev;
            var created = await WorkItemDecompositionWorkflow.CreateTasksAsync(
                reference, parentId,
                new DecompositionOptions(repoDir, "host", OrgOverride: orgUrl,
                    ExtraFields: extraFields.Count == 0 ? null : extraFields), ct);
            return string.Join(
                Environment.NewLine,
                created.Select(task => $"{task.Key}: #{task.WorkItemId} {task.Title}"));
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            throw new McpException(ex.Message);
        }
    }

    // The MCP SDK hides other exception messages from the client; these are the ones the CLI prints.
    private static bool IsExpected(Exception ex) => ex is ArgumentException or InvalidOperationException
        or HttpRequestException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException;

    [McpServerTool(Name = "list_my_work_items", ReadOnly = true)]
    [Description("List open Azure DevOps work items assigned to the signed-in user (id, type, state, title, iteration).")]
    public static async Task<string> ListMyWorkItems(
        [Description("Optional project name to limit the search.")] string? project = null,
        [Description("Organization URL. Defaults to the AZDO_ORG_URL environment variable.")] string? orgUrl = null,
        CancellationToken ct = default)
    {
        var client = AzdoClientFactory.Create(null, orgUrl);
        var lines = await client.ListAssignedToMeAsync(project, ct);
        return lines.Count == 0 ? "No open work items assigned to you." : string.Join(Environment.NewLine, lines);
    }
}
