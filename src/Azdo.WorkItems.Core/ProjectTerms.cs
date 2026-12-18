using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Azdo.WorkItems;

public sealed record TermEntry(string Phrase, IReadOnlyList<string> Names);

public sealed record TermCheck(string Phrase, string Name, SymbolResolution Resolution);

// Maps phrases used in tickets (often Vietnamese or domain jargon) to the code symbols that implement them.
// <structure-dir>/terms.json: { "terms": { "phrase": "Symbol" | ["Class.method", ...] } }. Read on every call.
public static class ProjectTerms
{
    public const string FileName = "terms.json";
    private const long MaxFileBytes = 1 << 20;

    public static string PathFor(string repoDir, string? structureDir) =>
        Path.Combine(DomainContext.StructureDirectory(repoDir, structureDir), FileName);

    public static IReadOnlyList<TermEntry> Load(string repoDir, string? structureDir)
    {
        var path = PathFor(repoDir, structureDir);
        if (!File.Exists(path))
            return [];
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"{path} must not be a symbolic link.");
        if (new FileInfo(path).Length > MaxFileBytes)
            throw new InvalidDataException($"{path} is larger than 1 MiB.");

        using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            document.RootElement.EnumerateObject().Any(p => p.Name != "terms") ||
            !document.RootElement.TryGetProperty("terms", out var terms) || terms.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{path} must be an object with a single \"terms\" object.");

        var entries = new List<TermEntry>();
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in terms.EnumerateObject())
        {
            var key = TextNormalizer.Normalize(property.Name);
            if (key.Length == 0)
                throw new InvalidDataException($"{path}: phrase \"{property.Name}\" has no letters or digits.");
            if (seen.TryGetValue(key, out var other))
                throw new InvalidDataException($"{path}: phrases \"{other}\" and \"{property.Name}\" normalize to the same key.");
            seen[key] = property.Name;

            var names = property.Value.ValueKind switch
            {
                JsonValueKind.String => [property.Value.GetString()!],
                JsonValueKind.Array => property.Value.EnumerateArray()
                    .Select(item => item.ValueKind == JsonValueKind.String ? item.GetString()! : "").ToList(),
                _ => [],
            };
            names = names.Select(name => name.Trim()).ToList();
            if (names.Count == 0 || names.Any(name => name.Length == 0))
                throw new InvalidDataException($"{path}: phrase \"{property.Name}\" needs a symbol name or an array of symbol names.");
            entries.Add(new TermEntry(property.Name, names));
        }

        return entries;
    }

    // Longest phrases first; a phrase matches only as whole words, ignoring case and diacritics.
    public static IReadOnlyList<TermEntry> Match(IReadOnlyList<TermEntry> terms, string text)
    {
        var haystack = $" {TextNormalizer.Normalize(text)} ";
        return terms
            .Where(term => haystack.Contains($" {TextNormalizer.Normalize(term.Phrase)} ", StringComparison.Ordinal))
            .OrderByDescending(term => term.Phrase.Length)
            .ToList();
    }

    public static IReadOnlyList<TermCheck> Check(IReadOnlyList<TermEntry> terms, SourceSnapshot source) =>
        terms.SelectMany(term => term.Names.Select(name => new TermCheck(term.Phrase, name, source.Resolve(name)))).ToList();
}

public static class TextNormalizer
{
    public static string Normalize(string text)
    {
        var decomposed = text.ToLowerInvariant().Replace('đ', 'd').Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var pendingSpace = false;
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            if (char.IsLetterOrDigit(c))
            {
                if (pendingSpace && builder.Length > 0)
                    builder.Append(' ');
                pendingSpace = false;
                builder.Append(c);
            }
            else
            {
                pendingSpace = true;
            }
        }

        return builder.ToString();
    }
}
