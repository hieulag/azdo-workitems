using System.Text.RegularExpressions;

namespace Azdo.WorkItems;

// The approved plan lists the files it expects to change; files changed outside that list are reported, not blocked.
public static partial class PlanScope
{
    private const string Heading = "Files to change";

    public static IReadOnlyList<string> PlannedFiles(string planPath)
    {
        if (!File.Exists(planPath))
            return [];
        var files = new List<string>();
        var inSection = false;
        foreach (var line in File.ReadLines(planPath))
        {
            if (line.TrimStart().StartsWith('#'))
            {
                if (inSection)
                    break;
                inSection = line.Contains(Heading, StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inSection)
                continue;
            foreach (Match match in BacktickedPath().Matches(line))
                files.Add(Normalize(match.Groups[1].Value));
        }

        return files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IReadOnlyList<string> OutsidePlan(IEnumerable<string> changedFiles, IReadOnlyList<string> planned) =>
        planned.Count == 0
            ? []
            : changedFiles.Select(Normalize).Where(file => !planned.Any(entry => Covers(entry, file))).ToList();

    public static async Task<IReadOnlyList<string>> ChangedFilesAsync(string repo, CancellationToken ct = default)
    {
        string[] exclude = [":(exclude).workitems"];
        var tracked = await ReviewBuilder.GitAsync(repo, ["diff", "HEAD", "--name-only", "--", ".", .. exclude], ct);
        var untracked = await ReviewBuilder.GitAsync(repo, ["ls-files", "--others", "--exclude-standard", "--", ".", .. exclude], ct);
        return (tracked + "\n" + untracked).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // A planned entry covers a changed file when it is the same path, a path suffix, or a directory containing it.
    private static bool Covers(string entry, string file) =>
        file.Equals(entry, StringComparison.OrdinalIgnoreCase)
        || file.EndsWith("/" + entry, StringComparison.OrdinalIgnoreCase)
        || entry.EndsWith('/') && file.Contains(entry, StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string path)
    {
        path = path.Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal))
            path = path[2..];
        return path.TrimStart('/');
    }

    [GeneratedRegex(@"`([^`\s]*[/.][^`\s]*)`")]
    private static partial Regex BacktickedPath();
}
