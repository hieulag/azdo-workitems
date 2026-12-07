using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Azdo.WorkItems;

// <repo>/.workitems/<id>/plan holds the reviewable implementation plan that 'fix' and 'run' follow once approved.
public sealed record ImplementationPlanPaths(string RepoDir, int Id)
{
    public string WorkDir => Path.Combine(RepoDir, ".workitems", Id.ToString());
    public string Markdown => Path.Combine(RepoDir, ".workitems", $"{Id}.md");
    public string Directory => Path.Combine(WorkDir, "plan");
    public string Plan => Path.Combine(Directory, "implementation-plan.md");
    public string Notes => Path.Combine(Directory, "notes.md");
    public string Prompt => Path.Combine(Directory, "prompt.md");
    public string Attachments => Path.Combine(Directory, "attachments.md");
    public string History => Path.Combine(Directory, "history");
    public string PriorSuggestion => Path.Combine(WorkDir, "suggest-fix", "suggestion.md");
}

public static partial class ImplementationPlan
{
    public const string Draft = "Draft";
    public const string Approved = "Approved";

    public static string? ReadStatus(string planPath)
    {
        if (!File.Exists(planPath))
            return null;
        var first = File.ReadLines(planPath).FirstOrDefault(line => line.Trim().Length > 0)?.Trim();
        var match = first is null ? null : StatusLine().Match(first);
        return match is { Success: true } ? match.Groups[1].Value : null;
    }

    // The agent must never approve its own plan: force the first line back to Draft.
    public static async Task ForceDraftAsync(string planPath, CancellationToken ct = default)
    {
        var lines = (await File.ReadAllTextAsync(planPath, ct)).Replace("\r\n", "\n").Split('\n').ToList();
        var index = lines.FindIndex(line => line.Trim().Length > 0);
        if (index >= 0 && StatusLine().IsMatch(lines[index].Trim()))
            lines[index] = $"Status: {Draft}";
        else
            lines.Insert(Math.Max(index, 0), $"Status: {Draft}");
        await File.WriteAllTextAsync(planPath, string.Join('\n', lines), ct);
    }

    // Returns the plan to follow, or null when the work item has none. A plan that is not approved blocks the run.
    public static string? ResolveApproved(WorkspacePaths paths)
    {
        var plan = new ImplementationPlanPaths(paths.RepoDir, paths.Id).Plan;
        if (!File.Exists(plan))
            return null;
        return ReadStatus(plan)?.Equals(Approved, StringComparison.OrdinalIgnoreCase) == true
            ? plan
            : throw new InvalidOperationException(
                $"The implementation plan {plan} is not approved. Review it and change its first line to 'Status: Approved', " +
                "or pass --no-plan to ignore it.");
    }

    internal static IReadOnlyList<string> StructureDocs(string repo, string? structureDir)
    {
        var dir = Path.GetFullPath(Path.Combine(repo, structureDir ?? Path.Combine("docs", "project-structure")));
        return System.IO.Directory.Exists(dir)
            ? System.IO.Directory.EnumerateFiles(dir, "*.md", SearchOption.AllDirectories)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(file => Path.GetRelativePath(repo, file).Replace('\\', '/'))
                .ToList()
            : [];
    }

    internal static string Fingerprint(string path) =>
        File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : "";

    [GeneratedRegex(@"^Status:\s*(Draft|Approved)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex StatusLine();
}
