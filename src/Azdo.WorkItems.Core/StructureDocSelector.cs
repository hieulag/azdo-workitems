namespace Azdo.WorkItems;

// Keeps agent prompts lean: with many structure docs, only the overview docs and the docs that share vocabulary with
// the work item (and its domain context) are listed. 'decompose' still lists everything because it must prove coverage.
public static class StructureDocSelector
{
    private const int AlwaysListBelow = 12;
    private const int MaxMatchedDocs = 8;
    private const int MinWordLength = 4;

    private static readonly string[] OverviewDocs = ["README.md", "architecture.md"];

    public static IReadOnlyList<string> Select(
        string repoDir, IReadOnlyList<string> docs, string workItemMarkdownPath, bool allDocs = false)
    {
        if (allDocs || docs.Count <= AlwaysListBelow || !File.Exists(workItemMarkdownPath))
            return docs;

        var wanted = Words(File.ReadAllText(workItemMarkdownPath));
        if (wanted.Count == 0)
            return docs;

        var scored = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var doc in docs)
        {
            if (IsOverview(doc))
                continue;
            var full = Path.Combine(repoDir, doc);
            if (!File.Exists(full))
                continue;
            var words = Words(File.ReadAllText(full) + " " + doc);
            var score = wanted.Count(words.Contains);
            if (score > 0)
                scored[doc] = score;
        }

        var keep = scored.OrderByDescending(pair => pair.Value).Take(MaxMatchedDocs).Select(pair => pair.Key)
            .Concat(docs.Where(IsOverview)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = docs.Where(keep.Contains).ToList();
        Console.Error.WriteLine($"Structure docs: listing {selected.Count} of {docs.Count} relevant to this work item (use --all-docs for all).");
        return selected;
    }

    private static bool IsOverview(string doc) =>
        OverviewDocs.Any(name => string.Equals(Path.GetFileName(doc), name, StringComparison.OrdinalIgnoreCase));

    private static HashSet<string> Words(string text) =>
        TextNormalizer.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(word => word.Length >= MinWordLength).ToHashSet(StringComparer.Ordinal);
}
