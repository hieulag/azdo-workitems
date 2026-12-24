namespace Azdo.WorkItems;

public sealed record PlanOptions(
    string RepoDir,
    string Agent = "copilot",
    string? Model = null,
    string Language = "Vietnamese",
    string? OrgOverride = null,
    string? StructureDir = null,
    bool Force = false,
    bool Refresh = false,
    string? Note = null,
    bool AllDocs = false);

// Before is the plan fingerprint taken before the agent ran, to tell whether it wrote anything.
public sealed record PreparedPlan(ImplementationPlanPaths Paths, string Before);

public static class ImplementationPlanWorkflow
{
    public static async Task<int> CreateAsync(
        WorkItemReference reference, PlanOptions options, CancellationToken ct = default)
    {
        var paths = Prepare(reference, options);
        var command = AgentRunner.BuildRestricted(
            AgentRunner.ResolveAgent(options.Agent), paths.Prompt, paths.Directory, options.Model, paths.RepoDir);
        var prepared = await PrepareCreateAsync(reference, options, ct);

        var exitCode = await AgentRunner.RunAsync(command, paths.RepoDir, ct);
        if (exitCode != 0)
            return exitCode;
        if (!await CompleteAsync(prepared, ct))
        {
            Console.Error.WriteLine("The agent finished but wrote no implementation plan. Check the agent output above.");
            return 1;
        }

        Console.Error.WriteLine($"Implementation plan (Draft): {paths.Plan}");
        Console.Error.WriteLine("Next: answer the open questions and edit the plan, optionally run 'azdo-wi suggest-revise' to apply your answers,");
        Console.Error.WriteLine("then change the first line to 'Status: Approved' and run 'azdo-wi run' (or 'fix').");
        return 0;
    }

    // Everything up to the agent step: export, context selection and the prompt file.
    public static async Task<PreparedPlan> PrepareCreateAsync(
        WorkItemReference reference, PlanOptions options, CancellationToken ct = default)
    {
        var paths = Prepare(reference, options);
        if (File.Exists(paths.Plan) && !options.Force)
            throw new InvalidOperationException(
                $"An implementation plan already exists: {paths.Plan}. Use 'azdo-wi suggest-revise' to refine it, or --force to start over.");

        Directory.CreateDirectory(paths.Directory);
        BackupExisting(paths);
        var markdown = await ExportAsync(reference, options, paths, refresh: true, ct);
        await File.WriteAllTextAsync(paths.Attachments,
            WorkItemDecompositionWorkflow.RenderAttachmentIndex(paths.WorkDir, paths.RepoDir, markdown, reference.Id), ct);
        var structureDocs = ImplementationPlan.StructureDocs(paths.RepoDir, options.StructureDir);
        WarnWithoutStructure(structureDocs);
        structureDocs = StructureDocSelector.Select(paths.RepoDir, structureDocs, paths.Markdown, options.AllDocs);
        if (await DomainContext.WriteAsync(paths.RepoDir, options.StructureDir, paths.Markdown,
                Path.Combine(paths.Directory, "domain-context.md"), ct) is { } domainContext)
            structureDocs = [.. structureDocs, domainContext];
        var prior = File.Exists(paths.PriorSuggestion) ? Relative(paths, paths.PriorSuggestion) : null;
        await File.WriteAllTextAsync(paths.Prompt, ImplementationPlanPrompt.Create(
            reference.Id, Relative(paths, paths.Markdown), Relative(paths, paths.Attachments), structureDocs, prior,
            Relative(paths, paths.Plan), options.Language), ct);

        return new(paths, ImplementationPlan.Fingerprint(paths.Plan));
    }

    public static async Task<int> ReviseAsync(
        WorkItemReference reference, PlanOptions options, CancellationToken ct = default)
    {
        var paths = Prepare(reference, options);
        var command = AgentRunner.BuildRestricted(
            AgentRunner.ResolveAgent(options.Agent), paths.Prompt, paths.Directory, options.Model, paths.RepoDir);
        var prepared = await PrepareReviseAsync(reference, options, ct);

        var exitCode = await AgentRunner.RunAsync(command, paths.RepoDir, ct);
        if (exitCode != 0)
            return exitCode;
        if (!await CompleteAsync(prepared, ct))
        {
            Console.Error.WriteLine("The agent finished but did not change the plan. Check the agent output above.");
            return 1;
        }

        Console.Error.WriteLine($"Revised plan (Draft): {paths.Plan}");
        Console.Error.WriteLine($"Previous version kept in {paths.History}. Re-approve with 'Status: Approved' when satisfied.");
        return 0;
    }

    public static async Task<PreparedPlan> PrepareReviseAsync(
        WorkItemReference reference, PlanOptions options, CancellationToken ct = default)
    {
        var paths = Prepare(reference, options);
        if (!File.Exists(paths.Plan))
            throw new InvalidOperationException($"No implementation plan at {paths.Plan}. Run 'azdo-wi suggest-implement' first.");

        BackupExisting(paths);
        if (!string.IsNullOrWhiteSpace(options.Note))
            await File.AppendAllTextAsync(paths.Notes,
                $"{(File.Exists(paths.Notes) ? Environment.NewLine : "")}## {DateTimeOffset.Now:yyyy-MM-dd HH:mm}{Environment.NewLine}{Environment.NewLine}{options.Note.Trim()}{Environment.NewLine}", ct);
        await ExportAsync(reference, options, paths, options.Refresh, ct);
        var structureDocs = ImplementationPlan.StructureDocs(paths.RepoDir, options.StructureDir);
        WarnWithoutStructure(structureDocs);
        structureDocs = StructureDocSelector.Select(paths.RepoDir, structureDocs, paths.Markdown, options.AllDocs);
        if (await DomainContext.WriteAsync(paths.RepoDir, options.StructureDir, paths.Markdown,
                Path.Combine(paths.Directory, "domain-context.md"), ct) is { } domainContext)
            structureDocs = [.. structureDocs, domainContext];
        await File.WriteAllTextAsync(paths.Prompt, ImplementationPlanPrompt.Revise(
            reference.Id, Relative(paths, paths.Markdown), structureDocs, Relative(paths, paths.Plan),
            Relative(paths, paths.Notes), File.Exists(paths.Notes), options.Language), ct);

        return new(paths, ImplementationPlan.Fingerprint(paths.Plan));
    }

    // False when the agent wrote or changed nothing; otherwise the plan is put back to Draft.
    public static async Task<bool> CompleteAsync(PreparedPlan prepared, CancellationToken ct = default)
    {
        var plan = prepared.Paths.Plan;
        if (!File.Exists(plan) || ImplementationPlan.Fingerprint(plan) == prepared.Before)
            return false;
        await ImplementationPlan.ForceDraftAsync(plan, ct);
        return true;
    }

    private static ImplementationPlanPaths Prepare(WorkItemReference reference, PlanOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(reference.Id);
        var paths = new ImplementationPlanPaths(Path.GetFullPath(options.RepoDir), reference.Id);
        if (!System.IO.Directory.Exists(paths.RepoDir))
            throw new DirectoryNotFoundException($"Project directory not found: {paths.RepoDir}");
        foreach (var path in new[] { Path.Combine(paths.RepoDir, ".workitems"), paths.WorkDir, paths.Directory, paths.History })
            if ((System.IO.Directory.Exists(path) || File.Exists(path)) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Plan paths cannot contain symbolic links: {path}");
        return paths;
    }

    // The work item is fetched once; later revisions reuse the local export unless --refresh is given.
    private static async Task<string> ExportAsync(
        WorkItemReference reference, PlanOptions options, ImplementationPlanPaths paths, bool refresh, CancellationToken ct)
    {
        if (!refresh && File.Exists(paths.Markdown))
            return await File.ReadAllTextAsync(paths.Markdown, ct);
        var client = AzdoClientFactory.Create(reference.OrgUrl, options.OrgOverride);
        var exported = await new WorkItemExporter(client).ExportAsync(
            reference.Id, Path.Combine(paths.RepoDir, ".workitems"), ct);
        return exported.Markdown;
    }

    private static void BackupExisting(ImplementationPlanPaths paths)
    {
        if (!File.Exists(paths.Plan))
            return;
        Directory.CreateDirectory(paths.History);
        var next = Directory.EnumerateFiles(paths.History, "plan-v*.md").Count() + 1;
        File.Copy(paths.Plan, Path.Combine(paths.History, $"plan-v{next}.md"), overwrite: false);
    }

    private static void WarnWithoutStructure(IReadOnlyList<string> docs)
    {
        if (docs.Count == 0)
            Console.Error.WriteLine("Warning: no project structure docs found. Run 'azdo-wi structure' first for a better plan.");
    }

    private static string Relative(ImplementationPlanPaths paths, string path) =>
        Path.GetRelativePath(paths.RepoDir, path).Replace('\\', '/');
}
