namespace Azdo.WorkItems;

public sealed record DecompositionOptions(
    string RepoDir,
    string Agent = "copilot",
    string? Model = null,
    string Language = "Vietnamese",
    string? OrgOverride = null,
    string? StructureDir = null,
    bool Force = false,
    IReadOnlyDictionary<string, string>? ExtraFields = null);

public sealed record PreparedDecomposition(DecompositionPaths Paths, int SourceId);

public static class WorkItemDecompositionWorkflow
{
    public static async Task<int> GeneratePlanAsync(
        WorkItemReference reference, DecompositionOptions options, CancellationToken ct = default)
    {
        var paths = new DecompositionPaths(Path.GetFullPath(options.RepoDir), reference.Id);
        var command = AgentRunner.BuildRestricted(
            AgentRunner.ResolveAgent(options.Agent), paths.Prompt,
            paths.Directory, options.Model, paths.RepoDir);
        var prepared = await PreparePlanAsync(reference, options, ct);
        var exitCode = await AgentRunner.RunAsync(command, prepared.Paths.RepoDir, ct);
        if (exitCode != 0)
            return exitCode;
        var plan = await CompletePlanAsync(prepared, ct);
        Console.Error.WriteLine($"Draft task plan: {prepared.Paths.Readme}");
        Console.Error.WriteLine($"Source review: {prepared.Paths.SourceReview}");
        Console.Error.WriteLine($"Edit {prepared.Paths.Plan} and set \"status\": \"Approved\" only after reviewing the plan and source coverage.");
        return 0;
    }

    public static async Task<PreparedDecomposition> PreparePlanAsync(
        WorkItemReference reference, DecompositionOptions options, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(reference.Id);
        var paths = new DecompositionPaths(Path.GetFullPath(options.RepoDir), reference.Id);
        if (!System.IO.Directory.Exists(paths.RepoDir))
            throw new DirectoryNotFoundException($"Project directory not found: {paths.RepoDir}");
        var client = AzdoClientFactory.Create(reference.OrgUrl, options.OrgOverride);
        if (File.Exists(paths.Plan) && !options.Force)
            throw new InvalidOperationException($"Task plan already exists: {paths.Plan}. Review it or pass --force to regenerate.");

        Directory.CreateDirectory(paths.Directory);
        var exported = await new WorkItemExporter(client).ExportAsync(reference.Id,
            Path.Combine(paths.RepoDir, ".workitems"), ct);
        var structureDir = Path.GetFullPath(Path.Combine(paths.RepoDir,
            options.StructureDir ?? Path.Combine("docs", "project-structure")));
        var structureDocs = Directory.Exists(structureDir)
            ? Directory.EnumerateFiles(structureDir, "*.md", SearchOption.AllDirectories)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(file => Path.GetRelativePath(paths.RepoDir, file).Replace('\\', '/'))
                .ToList()
            : [];
        if (!structureDocs.Any(path => path.EndsWith("/README.md", StringComparison.OrdinalIgnoreCase)) ||
            !structureDocs.Any(path => path.EndsWith("/file-inventory.md", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                $"Project structure docs are incomplete in '{structureDir}'. Run 'azdo-wi structure' first.");

        if (await DomainContext.WriteAsync(paths.RepoDir, options.StructureDir, exported.MarkdownPath,
                Path.Combine(paths.Directory, "domain-context.md"), ct) is { } domainContext)
            structureDocs = [.. structureDocs, domainContext];
        await File.WriteAllTextAsync(paths.Attachments,
            RenderAttachmentIndex(Path.Combine(paths.RepoDir, ".workitems", reference.Id.ToString()),
                paths.RepoDir, exported.Markdown, reference.Id),
            ct);
        var prompt = WorkItemDecompositionPrompt.Build(reference.Id, exported.MarkdownPath, paths.Attachments,
            structureDocs, paths.Plan, paths.SourceReview, options.Language);
        await File.WriteAllTextAsync(paths.Prompt, prompt, ct);
        return new(paths, reference.Id);
    }

    public static async Task<DecompositionPlan> CompletePlanAsync(
        PreparedDecomposition prepared, CancellationToken ct = default)
    {
        var paths = prepared.Paths;
        if (!File.Exists(paths.Plan) || !File.Exists(paths.SourceReview))
            throw new InvalidDataException("Agent did not produce both tasks.json and source-review.md.");
        var plan = WorkItemDecomposition.ReadAndValidate(paths.Plan, prepared.SourceId, requireApproval: false);
        if (!plan.Status.Equals("Draft", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The generated plan must remain in Draft status; review it before approving.");
        await File.WriteAllTextAsync(paths.Readme,
            WorkItemDecomposition.RenderPlan(plan) + $"\nSource review: [{Path.GetFileName(paths.SourceReview)}]({Path.GetFileName(paths.SourceReview)})\n",
            ct);
        return plan;
    }

    public static async Task<IReadOnlyList<CreatedTask>> CreateTasksAsync(
        WorkItemReference reference, int parentId, DecompositionOptions options, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(reference.Id);
        var client = AzdoClientFactory.Create(reference.OrgUrl, options.OrgOverride);
        var paths = new DecompositionPaths(Path.GetFullPath(options.RepoDir), reference.Id);
        EnsureNoReparsePoints(paths);
        if (!File.Exists(paths.Plan))
            throw new InvalidOperationException($"Draft plan not found: {paths.Plan}. Run 'azdo-wi decompose <url>' first.");
        return await WorkItemDecomposition.CreateTasksAsync(client, reference.Id, parentId, paths.Receipt, paths.Plan,
            options.ExtraFields, ct);
    }

    private static void EnsureNoReparsePoints(DecompositionPaths paths)
    {
        var candidates = new[]
        {
            Path.Combine(paths.RepoDir, ".workitems"),
            Path.Combine(paths.RepoDir, ".workitems", paths.SourceId.ToString()),
            paths.Directory, paths.Plan, paths.Receipt,
        };
        foreach (var path in candidates)
            if ((Directory.Exists(path) || File.Exists(path)) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Task-plan paths cannot contain symbolic links: {path}");
    }

    internal static string RenderAttachmentIndex(string attachmentDirectory, string repoDir, string markdown, int sourceId)
    {
        var builder = new System.Text.StringBuilder("# Downloaded work item files\n\n");
        if (!Directory.Exists(attachmentDirectory))
        {
            builder.AppendLine("No attachment folder was created.");
            return builder.ToString();
        }

        var prefix = $"{sourceId}/";
        var files = System.Text.RegularExpressions.Regex.Matches(markdown, @"\]\((?<path>" +
                System.Text.RegularExpressions.Regex.Escape(prefix) + @"[^)]+)\)")
            .Select(match => match.Groups["path"].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => Path.GetFullPath(Path.Combine(repoDir, ".workitems", path.Replace('/', Path.DirectorySeparatorChar))))
            .Where(path => path.StartsWith(Path.GetFullPath(attachmentDirectory) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) && File.Exists(path))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (files.Count == 0)
        {
            builder.AppendLine("No downloaded attachments or embedded images were found.");
            return builder.ToString();
        }

        foreach (var file in files)
        {
            var relative = Path.GetRelativePath(repoDir, file).Replace('\\', '/');
            builder.AppendLine($"- `{relative}` ({new FileInfo(file).Length:N0} bytes)");
        }
        return builder.ToString();
    }
}
