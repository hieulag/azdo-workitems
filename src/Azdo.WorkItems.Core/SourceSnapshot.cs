using System.Text;
using System.Text.RegularExpressions;

namespace Azdo.WorkItems;

public enum SymbolStatus
{
    Ok,
    Moved,
    Ambiguous,
    Missing,
}

public sealed record SymbolResolution(SymbolStatus Status, IReadOnlyList<string> Files);

// A read-only, lightweight view of the repository's source text. It replaces a persistent code index: symbols are
// located by declaration-like lines (falling back to plain mentions), which is enough to verify that terms and flows
// still point at real code.
public sealed class SourceSnapshot
{
    private const long MaxFileBytes = 1 << 20;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".vb", ".fs", ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs", ".vue", ".svelte", ".py", ".java", ".kt",
        ".go", ".rs", ".rb", ".php", ".swift", ".scala", ".cshtml", ".razor", ".html", ".sql", ".xaml", ".cpp", ".cc",
        ".c", ".h", ".hpp", ".dart", ".sh", ".ps1",
    };

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".workitems", "node_modules", "bin", "obj", "dist", "build", "target", "packages", ".venv",
    };

    private const string TypeWords = "class|interface|struct|record|enum|trait|object|type|def|func|function|fn|fun";

    private const string MemberWords =
        "const|let|var|void|public|private|protected|internal|static|async|export|override|abstract|virtual";

    private readonly Dictionary<string, string?> _text = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<string>> _cache = new(StringComparer.Ordinal);

    private SourceSnapshot(string repoDir, IReadOnlyList<string> files)
    {
        RepoDir = repoDir;
        Files = files;
    }

    public string RepoDir { get; }
    public IReadOnlyList<string> Files { get; }

    public static async Task<SourceSnapshot> LoadAsync(string repoDir, CancellationToken ct = default)
    {
        var repo = Path.GetFullPath(repoDir);
        IReadOnlyList<string> files;
        try
        {
            var listed = await ReviewBuilder.GitAsync(
                repo, ["-c", "core.quotepath=false", "ls-files", "--cached", "--others", "--exclude-standard"], ct);
            files = listed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(path => !IsSkipped(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            files = Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(repo, file).Replace('\\', '/'))
                .Where(path => !IsSkipped(path))
                .ToList();
        }

        return new SourceSnapshot(repo, files);
    }

    public bool FileExists(string relativePath) =>
        Files.Contains(Normalize(relativePath), StringComparer.OrdinalIgnoreCase) ||
        File.Exists(Path.Combine(RepoDir, Normalize(relativePath)));

    public SymbolResolution Resolve(string symbol, string? declaredFile = null)
    {
        var files = Find(symbol);
        if (files.Count == 0)
            return new SymbolResolution(SymbolStatus.Missing, files);
        if (declaredFile is null)
            return new SymbolResolution(files.Count == 1 ? SymbolStatus.Ok : SymbolStatus.Ambiguous, files);
        if (files.Contains(Normalize(declaredFile), StringComparer.OrdinalIgnoreCase))
            return new SymbolResolution(SymbolStatus.Ok, files);
        return new SymbolResolution(files.Count == 1 ? SymbolStatus.Moved : SymbolStatus.Ambiguous, files);
    }

    // "Class.member" only matches member inside files that define Class.
    public IReadOnlyList<string> Find(string symbol)
    {
        if (_cache.TryGetValue(symbol, out var cached))
            return cached;
        var parts = symbol.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IReadOnlyList<string> result = [];
        if (parts.Length > 0)
        {
            IReadOnlyList<string> scope = Files.Where(IsSourceFile).ToList();
            for (var i = Math.Max(0, parts.Length - 2); i < parts.Length && scope.Count > 0; i++)
                scope = Locate(parts[i], scope);
            result = scope;
        }

        return _cache[symbol] = result;
    }

    private List<string> Locate(string name, IReadOnlyList<string> scope)
    {
        var escaped = Regex.Escape(name);
        // A type/function keyword right before the name, or a modifier/return type followed by the name and a declaration delimiter.
        var declaration = new Regex(
            $@"\b(?:{TypeWords})\s+{escaped}(?![\w$])|\b(?:{MemberWords})\b[^\r\n(;=]*?[\s>\]?]{escaped}\s*(?:[(<=:{{;]|\r?$)",
            RegexOptions.CultureInvariant | RegexOptions.Multiline, TimeSpan.FromSeconds(2));
        var mention = new Regex($@"(?<![\w$]){escaped}(?![\w$])", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        var declared = new List<string>();
        var mentioned = new List<string>();
        foreach (var file in scope)
        {
            var text = ReadText(file);
            if (text is null)
                continue;
            try
            {
                if (declaration.IsMatch(text) || Path.GetFileNameWithoutExtension(file).Equals(name, StringComparison.Ordinal))
                    declared.Add(file);
                else if (mention.IsMatch(text))
                    mentioned.Add(file);
            }
            catch (RegexMatchTimeoutException)
            {
            }
        }

        return declared.Count > 0 ? declared : mentioned;
    }

    private string? ReadText(string relativePath)
    {
        if (_text.TryGetValue(relativePath, out var cached))
            return cached;
        var full = Path.Combine(RepoDir, relativePath);
        string? text = null;
        try
        {
            if (File.Exists(full) && new FileInfo(full).Length <= MaxFileBytes)
                text = File.ReadAllText(full, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        _text[relativePath] = text;
        return text;
    }

    private static bool IsSourceFile(string path) => TextExtensions.Contains(Path.GetExtension(path));

    private static bool IsSkipped(string path) =>
        path.Replace('\\', '/').Split('/').SkipLast(1).Any(SkippedDirectories.Contains);

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');
}
