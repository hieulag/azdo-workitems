using System.Text.Json;
using System.Text.RegularExpressions;

namespace Azdo.WorkItems;

public sealed record FlowStep(string Role, string? Symbol, string? File, string? Kind, string? Via, string? Note);

public sealed record BusinessFlow(
    string Id, string Title, string Description, IReadOnlyList<string> Phrases, IReadOnlyList<string> Related,
    IReadOnlyList<FlowStep> Steps);

public sealed record FlowLoadResult(IReadOnlyList<BusinessFlow> Flows, IReadOnlyList<string> Errors);

public sealed record StepCheck(FlowStep Step, SymbolResolution Resolution);

// One JSON file per business behaviour in <structure-dir>/flows/<id>.json. It records the landmarks (entry, logic,
// events, UI, config, tests) that static reading cannot connect, so the next change extends the flow instead of
// duplicating it. Schema follows the Business Flows idea of rem-graph.
public static partial class BusinessFlows
{
    public const string DirectoryName = "flows";

    private static readonly HashSet<string> TopLevelKeys =
        ["id", "title", "description", "phrases", "related", "steps"];

    private static readonly HashSet<string> StepKeys = ["role", "symbol", "file", "kind", "via", "note"];

    public static string DirectoryFor(string repoDir, string? structureDir) =>
        Path.Combine(DomainContext.StructureDirectory(repoDir, structureDir), DirectoryName);

    public static FlowLoadResult Load(string repoDir, string? structureDir)
    {
        var dir = DirectoryFor(repoDir, structureDir);
        var flows = new List<BusinessFlow>();
        var errors = new List<string>();
        if (!Directory.Exists(dir))
            return new FlowLoadResult(flows, errors);

        foreach (var file in Directory.EnumerateFiles(dir, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(file);
            try
            {
                flows.Add(Parse(File.ReadAllText(file), Path.GetFileNameWithoutExtension(file)));
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
            {
                errors.Add($"{name}: {ex.Message}");
            }
        }

        return new FlowLoadResult(flows, errors);
    }

    public static BusinessFlow Parse(string json, string expectedId)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("flow must be a JSON object.");
        foreach (var property in root.EnumerateObject().Where(p => !TopLevelKeys.Contains(p.Name)))
            throw new InvalidDataException($"unknown key \"{property.Name}\".");

        var id = Text(root, "id") ?? throw new InvalidDataException("\"id\" is required.");
        if (!IdPattern().IsMatch(id) || id.StartsWith('.'))
            throw new InvalidDataException($"\"id\" '{id}' may only contain letters, digits, '-', '_' and '.', and must not start with '.'.");
        if (!id.Equals(expectedId, StringComparison.Ordinal))
            throw new InvalidDataException($"\"id\" '{id}' must match the file name '{expectedId}'.");
        var title = Text(root, "title") ?? throw new InvalidDataException("\"title\" is required.");
        var description = Text(root, "description") ?? throw new InvalidDataException("\"description\" is required.");
        if (!root.TryGetProperty("steps", out var stepsElement) || stepsElement.ValueKind != JsonValueKind.Array ||
            stepsElement.GetArrayLength() == 0)
            throw new InvalidDataException("\"steps\" must be a non-empty array.");

        var steps = new List<FlowStep>();
        foreach (var element in stepsElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("every step must be an object.");
            foreach (var property in element.EnumerateObject().Where(p => !StepKeys.Contains(p.Name)))
                throw new InvalidDataException($"unknown step key \"{property.Name}\".");
            var role = Text(element, "role") ?? throw new InvalidDataException("every step needs a \"role\".");
            var symbol = Text(element, "symbol");
            var file = Text(element, "file");
            if (symbol is null && file is null)
                throw new InvalidDataException($"step '{role}' needs a \"symbol\" or a \"file\".");
            if (file is not null && (Path.IsPathRooted(file) || file.Replace('\\', '/').Split('/').Contains("..")))
                throw new InvalidDataException($"step file '{file}' must be a relative path inside the repository.");
            steps.Add(new FlowStep(role, symbol, file?.Replace('\\', '/'), Text(element, "kind"), Text(element, "via"), Text(element, "note")));
        }

        return new BusinessFlow(id, title, description, Strings(root, "phrases"), Strings(root, "related"), steps);
    }

    public static IReadOnlyList<StepCheck> Check(BusinessFlow flow, SourceSnapshot source) =>
        flow.Steps.Select(step => new StepCheck(step, ResolveStep(step, source))).ToList();

    public static SymbolResolution ResolveStep(FlowStep step, SourceSnapshot source)
    {
        if (step.Symbol is not null)
            return source.Resolve(step.Symbol, step.File);
        return source.FileExists(step.File!)
            ? new SymbolResolution(SymbolStatus.Ok, [step.File!])
            : new SymbolResolution(SymbolStatus.Missing, []);
    }

    // Flows whose declared or resolved step files are among the changed files.
    public static IReadOnlyList<BusinessFlow> Touched(
        IReadOnlyList<BusinessFlow> flows, SourceSnapshot source, IReadOnlySet<string> changedFiles) =>
        flows.Where(flow => flow.Steps.Any(step =>
            (step.File is not null && changedFiles.Contains(step.File)) ||
            ResolveStep(step, source).Files.Any(changedFiles.Contains))).ToList();

    // Flows a work item names by phrase, plus flows containing a symbol that a matched term points to.
    public static IReadOnlyList<BusinessFlow> Relevant(
        IReadOnlyList<BusinessFlow> flows, IReadOnlyList<TermEntry> matchedTerms, string text)
    {
        var haystack = $" {TextNormalizer.Normalize(text)} ";
        var names = matchedTerms.SelectMany(term => term.Names).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return flows
            .Select(flow => (flow, score: flow.Phrases.Any(phrase =>
                    haystack.Contains($" {TextNormalizer.Normalize(phrase)} ", StringComparison.Ordinal)) ? 2
                : flow.Steps.Any(step => step.Symbol is not null && names.Contains(step.Symbol)) ? 1 : 0))
            .Where(item => item.score > 0)
            .OrderByDescending(item => item.score)
            .Select(item => item.flow)
            .ToList();
    }

    public static async Task<IReadOnlySet<string>> ChangedFilesAsync(string repoDir, string baseRef, CancellationToken ct = default)
    {
        string[] excluded = [":(exclude).workitems"];
        var changed = await ReviewBuilder.GitAsync(
            repoDir, ["-c", "core.quotepath=false", "diff", "--name-only", baseRef, "--", ".", .. excluded], ct);
        var untracked = await ReviewBuilder.GitAsync(
            repoDir, ["-c", "core.quotepath=false", "ls-files", "--others", "--exclude-standard", "--", ".", .. excluded], ct);
        return (changed + "\n" + untracked)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim()
            : null;

    private static IReadOnlyList<string> Strings(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()!.Trim()).Where(text => text.Length > 0).ToList()
            : [];

    [GeneratedRegex(@"^[A-Za-z0-9._-]+$")]
    private static partial Regex IdPattern();
}
