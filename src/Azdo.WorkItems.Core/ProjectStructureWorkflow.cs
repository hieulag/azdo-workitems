namespace Azdo.WorkItems;

public sealed record StructureOptions(
    string RepoDir,
    string? OutputDir = null,
    string Agent = "copilot",
    string? Model = null,
    bool Force = false);

public sealed record PreparedStructure(string Output, string PromptPath, string[] Before);

public static class ProjectStructureWorkflow
{
    public static async Task<int> RunAsync(StructureOptions options, CancellationToken ct = default)
    {
        var repo = Path.GetFullPath(options.RepoDir);
        var output = Path.GetFullPath(Path.Combine(
            repo, options.OutputDir ?? Path.Combine("docs", "project-structure")));
        var prompt = Path.Combine(repo, ".workitems", "structure", "prompt.md");
        var command = AgentRunner.BuildRestricted(
            AgentRunner.ResolveAgent(options.Agent), prompt, output,
            options.Model, repo);
        var prepared = await PrepareAsync(options, ct);
        var exitCode = await AgentRunner.RunAsync(command, repo, ct);
        if (exitCode == 0 && !Complete(prepared))
        {
            Console.Error.WriteLine(
                "The agent finished but changed no structure docs (they are still empty templates). " +
                "Check the agent output above, e.g. tool names or permissions.");
            return 1;
        }
        if (exitCode == 0)
            Console.Error.WriteLine(
                $"Project structure docs: {prepared.Output} ({ProjectStructure.Scan(repo, excludedDirectory: Path.GetRelativePath(repo, prepared.Output)).Files.Count} files inventoried).");
        return exitCode;
    }

    public static async Task<PreparedStructure> PrepareAsync(
        StructureOptions options, CancellationToken ct = default)
    {
        var repo = Path.GetFullPath(options.RepoDir);
        var output = Path.GetFullPath(Path.Combine(repo, options.OutputDir ?? Path.Combine("docs", "project-structure")));
        EnsureInsideRepo(repo, output);
        var promptPath = Path.Combine(repo, ".workitems", "structure", "prompt.md");
        var indexPath = Path.Combine(output, "README.md");
        var knownFiles = new[]
        {
            indexPath, Path.Combine(output, "architecture.md"), Path.Combine(output, "file-inventory.md"),
            Path.Combine(output, "inventory.json"), Path.Combine(output, "backend", "overview.md"),
            Path.Combine(output, "backend", "modules", "README.md"),
            Path.Combine(output, "frontend", "overview.md"), Path.Combine(output, "frontend", "routes.md"),
            Path.Combine(output, "frontend", "components.md"), Path.Combine(output, "frontend", "state-data.md"),
            Path.Combine(output, "api-contracts.md"), Path.Combine(output, "data-model.md"),
            Path.Combine(output, "config-deployment.md"), Path.Combine(output, "tests.md"),
            Path.Combine(output, "dependencies.md"), Path.Combine(output, "templates", "module.md"),
            Path.Combine(output, "templates", "endpoint.md"), Path.Combine(output, "templates", "screen.md"),
            Path.Combine(output, "templates", "entity.md"),
        };
        if (!options.Force && knownFiles.Any(File.Exists))
            throw new InvalidOperationException($"Structure docs already exist in '{output}'. Review them or pass --force to regenerate.");

        var excludedOutput = Path.GetRelativePath(repo, output);
        var inventory = ProjectStructure.Scan(repo, excludedDirectory: excludedOutput);
        Directory.CreateDirectory(output);
        Directory.CreateDirectory(Path.Combine(output, "backend", "modules"));
        Directory.CreateDirectory(Path.Combine(output, "frontend"));
        Directory.CreateDirectory(Path.Combine(output, "templates"));
        await File.WriteAllTextAsync(Path.Combine(output, "file-inventory.md"), ProjectStructure.RenderInventory(inventory), ct);
        await File.WriteAllTextAsync(Path.Combine(output, "inventory.json"), ProjectStructure.RenderManifest(inventory), ct);
        await WriteTemplateAsync(indexPath, ProjectStructureTemplates.Index, ct);
        await WriteTemplateAsync(Path.Combine(output, "architecture.md"), ProjectStructureTemplates.Architecture, ct);
        await WriteTemplateAsync(Path.Combine(output, "backend", "overview.md"), ProjectStructureTemplates.Backend, ct);
        await WriteTemplateAsync(Path.Combine(output, "backend", "modules", "README.md"), ProjectStructureTemplates.ModuleIndex, ct);
        await WriteTemplateAsync(Path.Combine(output, "frontend", "overview.md"), ProjectStructureTemplates.Frontend, ct);
        await WriteTemplateAsync(Path.Combine(output, "frontend", "routes.md"), ProjectStructureTemplates.FrontendRoutes, ct);
        await WriteTemplateAsync(Path.Combine(output, "frontend", "components.md"), ProjectStructureTemplates.FrontendComponents, ct);
        await WriteTemplateAsync(Path.Combine(output, "frontend", "state-data.md"), ProjectStructureTemplates.FrontendStateData, ct);
        await WriteTemplateAsync(Path.Combine(output, "api-contracts.md"), ProjectStructureTemplates.ApiContracts, ct);
        await WriteTemplateAsync(Path.Combine(output, "data-model.md"), ProjectStructureTemplates.DataModel, ct);
        await WriteTemplateAsync(Path.Combine(output, "config-deployment.md"), ProjectStructureTemplates.ConfigDeployment, ct);
        await WriteTemplateAsync(Path.Combine(output, "tests.md"), ProjectStructureTemplates.Tests, ct);
        await WriteTemplateAsync(Path.Combine(output, "dependencies.md"), ProjectStructureTemplates.Dependencies, ct);
        await WriteTemplateAsync(Path.Combine(output, "templates", "module.md"), ProjectStructureTemplates.ModuleTemplate, ct);
        await WriteTemplateAsync(Path.Combine(output, "templates", "endpoint.md"), ProjectStructureTemplates.EndpointTemplate, ct);
        await WriteTemplateAsync(Path.Combine(output, "templates", "screen.md"), ProjectStructureTemplates.ScreenTemplate, ct);
        await WriteTemplateAsync(Path.Combine(output, "templates", "entity.md"), ProjectStructureTemplates.EntityTemplate, ct);

        Directory.CreateDirectory(Path.GetDirectoryName(promptPath)!);
        await File.WriteAllTextAsync(promptPath,
            ProjectStructurePrompt.Build(repo, output, inventory), ct);
        return new(output, promptPath, Snapshot(output));
    }

    public static bool Complete(PreparedStructure prepared) =>
        !Snapshot(prepared.Output).SequenceEqual(prepared.Before);

    private static string[] Snapshot(string output) =>
        Directory.EnumerateFiles(output, "*.md", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(f => $"{f}|{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))}")
            .ToArray();

    private static async Task WriteTemplateAsync(string path, string content, CancellationToken ct) =>
        await File.WriteAllTextAsync(path, content, ct);

    private static void EnsureInsideRepo(string repo, string output)
    {
        var relative = Path.GetRelativePath(repo, output);
        if (relative == "." || relative == ".." ||
            relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
            Path.IsPathRooted(relative))
            throw new ArgumentException("Structure output must be a subdirectory inside the target repository.");
    }
}
