using System.Text;

namespace Azdo.WorkItems;

// Turns the project's terms and flows into a short, work-item-specific context file for the agent, so it starts from
// the symbols the ticket really means instead of searching the whole repository.
public static class DomainContext
{
    private const int MaxFlows = 3;
    private const int MaxFilesPerSymbol = 3;

    public static string StructureDirectory(string repoDir, string? structureDir) =>
        Path.GetFullPath(Path.Combine(repoDir, structureDir ?? Path.Combine("docs", "project-structure")));

    public static async Task<string?> BuildAsync(
        string repoDir, string? structureDir, string workItemText, CancellationToken ct = default)
    {
        IReadOnlyList<TermEntry> terms;
        FlowLoadResult flows;
        try
        {
            terms = ProjectTerms.Load(repoDir, structureDir);
            flows = BusinessFlows.Load(repoDir, structureDir);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException or IOException)
        {
            Console.Error.WriteLine($"Warning: ignoring invalid terms/flows ({ex.Message}).");
            return null;
        }

        var matchedTerms = ProjectTerms.Match(terms, workItemText);
        var relevantFlows = BusinessFlows.Relevant(flows.Flows, matchedTerms, workItemText).Take(MaxFlows).ToList();
        if (matchedTerms.Count == 0 && relevantFlows.Count == 0)
            return null;

        var source = await SourceSnapshot.LoadAsync(repoDir, ct);
        var sb = new StringBuilder();
        sb.AppendLine("# Domain context for this work item").AppendLine();
        sb.AppendLine("Generated from the team's declared terms and business flows. Verify against the real code before relying on it.").AppendLine();
        if (matchedTerms.Count > 0)
        {
            sb.AppendLine("## Terms found in the work item").AppendLine();
            foreach (var term in matchedTerms)
            {
                sb.AppendLine($"- \"{term.Phrase}\" means:");
                foreach (var name in term.Names)
                {
                    var resolution = source.Resolve(name);
                    var where = resolution.Status == SymbolStatus.Missing
                        ? "NOT FOUND in the repository (declaration may be stale)"
                        : string.Join(", ", resolution.Files.Take(MaxFilesPerSymbol).Select(file => $"`{file}`"));
                    sb.AppendLine($"  - `{name}` - {where}");
                }
            }

            sb.AppendLine();
        }

        if (relevantFlows.Count > 0)
        {
            sb.AppendLine("## Business flows this work item touches").AppendLine();
            foreach (var flow in relevantFlows)
                sb.AppendLine(RenderFlow(flow, BusinessFlows.Check(flow, source))).AppendLine();
        }

        return sb.ToString();
    }

    // Writes the context next to the agent's other inputs and returns its repository-relative path, or null when
    // nothing in the work item matched.
    public static async Task<string?> WriteAsync(
        string repoDir, string? structureDir, string workItemMarkdownPath, string outputFile, CancellationToken ct = default)
    {
        if (!File.Exists(workItemMarkdownPath))
            return null;
        var text = await File.ReadAllTextAsync(workItemMarkdownPath, ct);
        var context = await BuildAsync(repoDir, structureDir, text, ct);
        if (context is null)
            return null;
        Directory.CreateDirectory(Path.GetDirectoryName(outputFile)!);
        await File.WriteAllTextAsync(outputFile, context, ct);
        return Path.GetRelativePath(repoDir, outputFile).Replace('\\', '/');
    }

    public static string RenderFlow(BusinessFlow flow, IReadOnlyList<StepCheck>? checks = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"### {flow.Title} (`{flow.Id}`)");
        sb.AppendLine(flow.Description);
        for (var i = 0; i < flow.Steps.Count; i++)
        {
            var step = flow.Steps[i];
            var target = string.Join(" in ", new[] { step.Symbol is null ? null : $"`{step.Symbol}`", step.File is null ? null : $"`{step.File}`" }.Where(x => x is not null));
            var line = $"{i + 1}. [{step.Role}] {target}";
            if (step.Via is not null)
                line += $" - via {step.Via}";
            if (checks is not null && checks[i].Resolution.Status != SymbolStatus.Ok)
                line += $" - {checks[i].Resolution.Status.ToString().ToLowerInvariant()}" +
                    (checks[i].Resolution.Files.Count > 0 ? $": {string.Join(", ", checks[i].Resolution.Files.Take(MaxFilesPerSymbol))}" : "");
            sb.AppendLine(line);
            if (step.Note is not null)
                sb.AppendLine($"   - Note: {step.Note}");
        }

        return sb.ToString().TrimEnd();
    }
}
