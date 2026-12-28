namespace Azdo.WorkItems;

public sealed record SuggestFixOptions(
    string RepoDir,
    string Agent = "copilot",
    string? Model = null,
    string Language = "Vietnamese",
    string? OrgOverride = null,
    string? StructureDir = null,
    bool Force = false,
    bool AllDocs = false);

public sealed record PreparedSuggestion(string Suggestion, string PromptPath, string Before);

public static class SuggestFixWorkflow
{
    public static async Task<int> RunAsync(
        WorkItemReference reference, SuggestFixOptions options, CancellationToken ct = default)
    {
        var repo = Path.GetFullPath(options.RepoDir);
        var output = Path.Combine(repo, ".workitems", reference.Id.ToString(), "suggest-fix");
        var prompt = Path.Combine(output, "prompt.md");
        var command = AgentRunner.BuildRestricted(
            AgentRunner.ResolveAgent(options.Agent), prompt, output, options.Model, repo);
        var prepared = await PrepareAsync(reference, options, ct);
        var exitCode = await AgentRunner.RunAsync(command, repo, ct);
        if (exitCode != 0)
            return exitCode;
        if (!Complete(prepared))
        {
            Console.Error.WriteLine("The agent finished but wrote no suggestion. Check the agent output above.");
            return 1;
        }
        Console.Error.WriteLine($"Fix suggestion: {prepared.Suggestion}");
        return 0;
    }

    public static async Task<PreparedSuggestion> PrepareAsync(
        WorkItemReference reference, SuggestFixOptions options, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(reference.Id);
        var repo = Path.GetFullPath(options.RepoDir);
        if (!Directory.Exists(repo))
            throw new DirectoryNotFoundException($"Project directory not found: {repo}");
        var workDir = Path.Combine(repo, ".workitems", reference.Id.ToString());
        var outputDir = Path.Combine(workDir, "suggest-fix");
        var suggestion = Path.Combine(outputDir, "suggestion.md");
        var promptPath = Path.Combine(outputDir, "prompt.md");
        var attachmentsPath = Path.Combine(outputDir, "attachments.md");
        if (File.Exists(suggestion) && !options.Force)
            throw new InvalidOperationException($"Suggestion already exists: {suggestion}. Review it or pass --force to regenerate.");
        foreach (var path in new[] { Path.Combine(repo, ".workitems"), workDir, outputDir })
            if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Suggest-fix paths cannot contain symbolic links: {path}");

        var client = AzdoClientFactory.Create(reference.OrgUrl, options.OrgOverride);
        Directory.CreateDirectory(outputDir);
        var exported = await new WorkItemExporter(client).ExportAsync(reference.Id, Path.Combine(repo, ".workitems"), ct);

        var structureDir = Path.GetFullPath(Path.Combine(repo,
            options.StructureDir ?? Path.Combine("docs", "project-structure")));
        IReadOnlyList<string> structureDocs = Directory.Exists(structureDir)
            ? Directory.EnumerateFiles(structureDir, "*.md", SearchOption.AllDirectories)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(file => Path.GetRelativePath(repo, file).Replace('\\', '/'))
                .ToList()
            : [];
        if (structureDocs.Count == 0)
            Console.Error.WriteLine(
                $"Warning: no project structure docs in '{structureDir}'. Run 'azdo-wi structure' first for a better analysis.");

        structureDocs = StructureDocSelector.Select(repo, structureDocs, exported.MarkdownPath, options.AllDocs);
        if (await DomainContext.WriteAsync(repo, options.StructureDir, exported.MarkdownPath,
                Path.Combine(outputDir, "domain-context.md"), ct) is { } domainContext)
            structureDocs = [.. structureDocs, domainContext];
        await File.WriteAllTextAsync(attachmentsPath,
            WorkItemDecompositionWorkflow.RenderAttachmentIndex(workDir, repo, exported.Markdown, reference.Id), ct);
        await File.WriteAllTextAsync(promptPath,
            SuggestFixPrompt.Build(reference.Id, exported.MarkdownPath, attachmentsPath, structureDocs, suggestion, options.Language), ct);

        return new(suggestion, promptPath, ImplementationPlan.Fingerprint(suggestion));
    }

    public static bool Complete(PreparedSuggestion prepared) =>
        File.Exists(prepared.Suggestion) &&
        ImplementationPlan.Fingerprint(prepared.Suggestion) != prepared.Before;
}
