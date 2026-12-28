namespace Azdo.WorkItems;

public sealed record WalkthroughOptions(
    string RepoDir,
    string Agent = "copilot",
    string? Model = null,
    string Language = "Vietnamese",
    string? StructureDir = null,
    string BaseRef = "HEAD");

public sealed record PreparedWalkthrough(string Walkthrough, string PromptPath);

public static class ChangeWalkthroughWorkflow
{
    private static readonly string[] Excluded = [":(exclude).workitems"];

    public static async Task<int> RunAsync(
        WorkItemReference? reference, WalkthroughOptions options, CancellationToken ct = default)
    {
        var repo = Path.GetFullPath(options.RepoDir);
        var workDir = Path.Combine(repo, ".workitems", reference?.Id.ToString() ?? "local");
        var output = Path.Combine(workDir, "walkthrough");
        var command = AgentRunner.BuildRestricted(
            AgentRunner.ResolveAgent(options.Agent), Path.Combine(output, "prompt.md"),
            output, options.Model, repo);
        var prepared = await PrepareAsync(reference, options, ct);
        if (prepared is null)
            return 1;
        var exitCode = await AgentRunner.RunAsync(command, repo, ct);
        if (exitCode != 0)
            return exitCode;
        if (!Complete(prepared))
        {
            Console.Error.WriteLine("The agent finished but wrote no walkthrough. Check the agent output above.");
            return 1;
        }
        Console.Error.WriteLine($"Change walkthrough: {prepared.Walkthrough}");
        return 0;
    }

    public static async Task<PreparedWalkthrough?> PrepareAsync(
        WorkItemReference? reference, WalkthroughOptions options, CancellationToken ct = default)
    {
        var repo = Path.GetFullPath(options.RepoDir);
        if (!Directory.Exists(repo))
            throw new DirectoryNotFoundException($"Project directory not found: {repo}");
        if (options.BaseRef.StartsWith('-') || options.BaseRef.Any(char.IsWhiteSpace))
            throw new ArgumentException($"Invalid --base value: '{options.BaseRef}'.");

        var workDir = Path.Combine(repo, ".workitems", reference?.Id.ToString() ?? "local");
        var outputDir = Path.Combine(workDir, "walkthrough");
        var walkthrough = Path.Combine(outputDir, "walkthrough.md");
        var changedPath = Path.Combine(outputDir, "changed-files.txt");
        var diffPath = Path.Combine(outputDir, "changes.diff");
        var promptPath = Path.Combine(outputDir, "prompt.md");
        foreach (var path in new[] { Path.Combine(repo, ".workitems"), workDir, outputDir })
            if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Walkthrough paths cannot contain symbolic links: {path}");

        var changed = await ReviewBuilder.GitAsync(repo, ["diff", options.BaseRef, "--name-status", "--", ".", .. Excluded], ct);
        var untrackedOutput = await ReviewBuilder.GitAsync(
            repo, ["ls-files", "--others", "--exclude-standard", "--", ".", .. Excluded], ct);
        var untracked = untrackedOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (changed.Trim().Length == 0 && untracked.Count == 0)
        {
            Console.Error.WriteLine($"No changes compared with '{options.BaseRef}'; nothing to explain.");
            return null;
        }

        var diff = await ReviewBuilder.GitAsync(repo, ["diff", options.BaseRef, "--", ".", .. Excluded], ct);
        Directory.CreateDirectory(outputDir);
        if (File.Exists(walkthrough))
            File.Delete(walkthrough);
        await File.WriteAllTextAsync(changedPath, changed, ct);
        await File.WriteAllTextAsync(diffPath, diff, ct);

        string? workItemMarkdown = null;
        if (reference is not null)
        {
            var saved = new WorkspacePaths(repo, reference.Id).Markdown;
            if (File.Exists(saved))
                workItemMarkdown = saved;
            else
                Console.Error.WriteLine($"Note: {saved} not found; run 'azdo-wi get' first to give the explanation the requirement.");
        }

        var structureDir = Path.GetFullPath(Path.Combine(repo,
            options.StructureDir ?? Path.Combine("docs", "project-structure")));
        var structureDocs = Directory.Exists(structureDir)
            ? Directory.EnumerateFiles(structureDir, "*.md", SearchOption.AllDirectories)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(file => Path.GetRelativePath(repo, file).Replace('\\', '/'))
                .ToList()
            : [];

        await File.WriteAllTextAsync(promptPath, ChangeWalkthroughPrompt.Build(
            options.BaseRef, workItemMarkdown, reference?.Id.ToString(), changedPath, diffPath,
            untracked, structureDocs, walkthrough, options.Language), ct);
        return new(walkthrough, promptPath);
    }

    public static bool Complete(PreparedWalkthrough prepared) =>
        File.Exists(prepared.Walkthrough);
}
