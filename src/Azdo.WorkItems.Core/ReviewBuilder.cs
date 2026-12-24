using System.Diagnostics;
using System.Text;

namespace Azdo.WorkItems;

// Combines the agent's explanation, the browser test report, the evidence files and the git diff into one review.md.
public static class ReviewBuilder
{
    private const int MaxDiffChars = 200_000;
    private static readonly string[] Excluded = [":(exclude).workitems"];

    public static async Task<string> BuildAsync(WorkspacePaths p, CancellationToken ct = default)
    {
        var stat = await GitAsync(p.RepoDir, ["diff", "HEAD", "--stat", "--", ".", .. Excluded], ct);
        var diff = await GitAsync(p.RepoDir, ["diff", "HEAD", "--", ".", .. Excluded], ct);
        var untracked = await GitAsync(
            p.RepoDir, ["ls-files", "--others", "--exclude-standard", "--", ".", .. Excluded], ct);

        var sb = new StringBuilder();
        sb.AppendLine($"# Review - work item #{p.Id}").AppendLine();
        AppendFile(sb, "Explanation", p.Summary, "_No summary.md was written by the agent._");
        AppendFile(sb, "Browser test report", p.TestReport, "_No browser test was run._");

        sb.AppendLine("## Evidence").AppendLine();
        var evidence = ListEvidence(p);
        if (evidence.Count == 0)
        {
            sb.AppendLine("_No videos or screenshots._");
        }

        foreach (var file in evidence)
        {
            var rel = Path.GetRelativePath(p.RunDir, file).Replace('\\', '/');
            sb.AppendLine(IsImage(file) ? $"![{Path.GetFileName(file)}]({rel})" : $"- [{rel}]({rel})");
        }

        sb.AppendLine().AppendLine("## Changed files").AppendLine();
        sb.AppendLine(stat.Trim().Length == 0 && untracked.Trim().Length == 0
            ? "_No changes in the working tree._"
            : "```").Append(stat.Trim().Length == 0 ? "" : stat);
        if (untracked.Trim().Length > 0)
        {
            sb.AppendLine("New (untracked) files:").Append(untracked);
        }

        if (stat.Trim().Length > 0 || untracked.Trim().Length > 0)
        {
            sb.AppendLine("```");
        }

        await AppendTouchedFlowsAsync(sb, p, ct);
        await AppendOutsidePlanAsync(sb, p, ct);

        sb.AppendLine().AppendLine("## Diff").AppendLine().AppendLine("```diff");
        sb.AppendLine(diff.Length > MaxDiffChars ? diff[..MaxDiffChars] + "\n... (truncated)" : diff.TrimEnd());
        sb.AppendLine("```");

        Directory.CreateDirectory(p.RunDir);
        await File.WriteAllTextAsync(p.Review, sb.ToString(), ct);
        return sb.ToString();
    }

    // Flags changes outside the approved plan's "Files to change" so the reviewer checks them as deviations.
    private static async Task AppendOutsidePlanAsync(StringBuilder sb, WorkspacePaths p, CancellationToken ct)
    {
        try
        {
            var plan = new ImplementationPlanPaths(p.RepoDir, p.Id).Plan;
            if (!string.Equals(ImplementationPlan.ReadStatus(plan), ImplementationPlan.Approved, StringComparison.OrdinalIgnoreCase))
                return;
            var planned = PlanScope.PlannedFiles(plan);
            var outside = PlanScope.OutsidePlan(await PlanScope.ChangedFilesAsync(p.RepoDir, ct), planned);
            if (outside.Count == 0)
                return;
            sb.AppendLine().AppendLine("## Files outside the approved plan").AppendLine();
            foreach (var file in outside)
                sb.AppendLine($"- `{file}`");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            sb.AppendLine().AppendLine($"_Plan scope could not be evaluated: {ex.Message}_");
        }
    }

    // Lists the declared business flows whose steps live in changed files, so a reviewer sees the affected behaviours.
    private static async Task AppendTouchedFlowsAsync(StringBuilder sb, WorkspacePaths p, CancellationToken ct)
    {
        try
        {
            var flows = BusinessFlows.Load(p.RepoDir, null).Flows;
            if (flows.Count == 0)
                return;
            var changed = await BusinessFlows.ChangedFilesAsync(p.RepoDir, "HEAD", ct);
            var source = await SourceSnapshot.LoadAsync(p.RepoDir, ct);
            var touched = BusinessFlows.Touched(flows, source, changed);
            if (touched.Count == 0)
                return;
            sb.AppendLine().AppendLine("## Business flows touched").AppendLine();
            foreach (var flow in touched)
                sb.AppendLine($"- **{flow.Title}** (`{flow.Id}`): {flow.Description}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            sb.AppendLine().AppendLine($"_Business flows could not be evaluated: {ex.Message}_");
        }
    }

    public static IReadOnlyList<string> ListEvidence(WorkspacePaths p) =>
        Directory.Exists(p.Evidence)
            ? Directory.EnumerateFiles(p.Evidence, "*", SearchOption.AllDirectories)
                .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".webm" or ".mp4" or ".png" or ".jpg" or ".jpeg")
                .Order().ToList()
            : [];

    private static bool IsImage(string file) =>
        Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";

    private static void AppendFile(StringBuilder sb, string title, string path, string fallback)
    {
        sb.AppendLine($"## {title}").AppendLine();
        sb.AppendLine(File.Exists(path) ? File.ReadAllText(path).Trim() : fallback).AppendLine();
    }

    internal static async Task<string> GitAsync(string repo, IEnumerable<string> args, CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = repo,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start git.");
        // Git must not inherit the MCP server's stdin pipe: on Windows it hangs while the server is reading it.
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', args.Take(2))} failed: {(await error).Trim()}");
        }

        return await output;
    }
}
