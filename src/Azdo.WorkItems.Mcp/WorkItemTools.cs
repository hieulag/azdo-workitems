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
        + "the instructions to follow. Steps: suggest-implement (write an implementation plan), suggest-revise (revise it "
        + "from the user's edits and notes), implement (change the code, following the approved plan if there is one). "
        + "Call complete_step when you have finished the instructions.")]
    public static async Task<string> PrepareStep(
        [Description("suggest-implement, suggest-revise or implement.")] string step,
        [Description("Work item URL or numeric id.")] string urlOrId,
        [Description("Absolute path of the application repository.")] string repoDir,
        [Description("Language of the written documents.")] string language = "Vietnamese",
        [Description("suggest-revise: the user's requested change.")] string? note = null,
        [Description("suggest-implement: replace an existing plan, only when the user asks.")] bool force = false,
        [Description("suggest-revise and implement: fetch the work item again.")] bool refresh = false,
        [Description("implement: ignore the implementation plan, only when the user asks.")] bool noPlan = false,
        [Description("Plan steps: folder of project structure docs. Defaults to docs/project-structure.")] string? structureDir = null,
        [Description("Plan steps: list every structure doc instead of the relevant ones.")] bool allDocs = false,
        CancellationToken ct = default)
    {
        try
        {
            var options = new PlanOptions(repoDir, Language: language, StructureDir: structureDir,
                Force: force, Refresh: refresh, Note: note, AllDocs: allDocs);
            return await HostSteps.PrepareAsync(step, WorkItemReference.Parse(urlOrId), options, noPlan, ct);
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
        [Description("Numeric work item id.")] int id,
        [Description("The repoDir passed to prepare_step.")] string repoDir,
        CancellationToken ct = default)
    {
        try
        {
            return await HostSteps.CompleteAsync(step, id, repoDir, ct);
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
