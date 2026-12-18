using System.Text.RegularExpressions;

namespace Azdo.WorkItems;

public sealed record StaleReference(string Doc, string Path);

// Finds repository paths quoted in the generated structure docs that no longer exist, so stale docs are noticed.
public static partial class StructureDrift
{
    public static IReadOnlyList<StaleReference> Check(string repoDir, string? structureDir)
    {
        var dir = DomainContext.StructureDirectory(repoDir, structureDir);
        if (!Directory.Exists(dir))
            throw new DirectoryNotFoundException($"Structure docs not found: {dir}. Run 'azdo-wi structure' first.");

        var stale = new List<StaleReference>();
        foreach (var doc in Directory.EnumerateFiles(dir, "*.md", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            var relativeDoc = Path.GetRelativePath(repoDir, doc).Replace('\\', '/');
            if (relativeDoc.EndsWith("/file-inventory.md", StringComparison.OrdinalIgnoreCase))
                continue;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match match in QuotedPath().Matches(File.ReadAllText(doc)))
            {
                var path = match.Groups[1].Value.Replace('\\', '/').TrimStart('/');
                if (!seen.Add(path) || path.Contains("..") || path.Contains('*') || path.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    continue;
                var full = Path.Combine(repoDir, path);
                if (!File.Exists(full) && !Directory.Exists(full))
                    stale.Add(new StaleReference(relativeDoc, path));
            }
        }

        return stale;
    }

    // `src/Foo/Bar.cs`, `src/Foo/Bar.cs:42` or `src/Foo/Bar.cs#L10`: backticked, with a directory part and a file extension.
    [GeneratedRegex(@"`((?:[\w.\-]+/)+[\w.\-]+\.\w{1,6})(?:[:#][\w\-]+)?`")]
    private static partial Regex QuotedPath();
}
