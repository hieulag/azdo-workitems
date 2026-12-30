using System.Text.Json.Serialization;

namespace Azdo.WorkItems;

public record DiscoveryOptions(
    string RepoDir,
    string Agent,
    string? Model = null,
    string Language = "Vietnamese",
    string? AppUrl = null,
    string? Scope = null,
    string? Figma = null,
    bool Headless = false,
    bool Force = false);

// explore -> spec -> design -> build, for ideas that do not have a requirement yet.
public static class Discovery
{
    public static async Task<int> ExploreAsync(DiscoveryOptions o, CancellationToken ct = default)
    {
        var prepared = await PrepareExploreAsync(o, ct);
        var code = await RunAgentAsync(prepared.PromptFile, o, prepared.Paths,
            browser: true, figma: false, ct);
        if (code == 0 && !CompleteExplore(prepared))
            throw new InvalidOperationException(
                $"The agent did not produce the system map files under {prepared.Paths.SystemDir}.");
        return code;
    }

    public static async Task<DiscoveryPaths> WriteIdeaAsync(string idea, string? name, DiscoveryOptions o, CancellationToken ct = default)
    {
        var slug = DiscoveryPaths.Slugify(name ?? idea);
        var p = new DiscoveryPaths(o.RepoDir, slug);
        Directory.CreateDirectory(p.FeatureDir);
        await File.WriteAllTextAsync(p.Idea, idea, ct);
        return p;
    }

    public static async Task<int> SpecAsync(DiscoveryPaths p, DiscoveryOptions o, CancellationToken ct = default)
    {
        var prepared = await PrepareSpecAsync(p, o, ct);
        var code = await RunAgentAsync(prepared.PromptFile, o, p, browser: false, figma: false, ct);
        if (code == 0)
            await CompleteSpecAsync(prepared, ct);
        return code;
    }

    public static async Task<int> DesignAsync(DiscoveryPaths p, DiscoveryOptions o, CancellationToken ct = default)
    {
        var prepared = await PrepareDesignAsync(p, o, ct);
        var code = await RunAgentAsync(prepared.PromptFile, o, p, browser: true,
            figma: !string.IsNullOrWhiteSpace(o.Figma), ct);
        if (code == 0)
            CompleteDesign(prepared);
        return code;
    }

    public static async Task<int> BuildAsync(DiscoveryPaths p, DiscoveryOptions o, CancellationToken ct = default)
    {
        var prepared = await PrepareBuildAsync(p, o, ct);
        var code = await RunAgentAsync(prepared.PromptFile, o, p, browser: false, figma: false, ct);
        if (code == 0)
            CompleteBuild(prepared);
        return code;
    }

    public static async Task<PreparedDiscovery> PrepareExploreAsync(
        DiscoveryOptions o, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(o.AppUrl))
            throw new ArgumentException("--app-url is required to explore the running app.");
        var paths = new DiscoveryPaths(Path.GetFullPath(o.RepoDir));
        Directory.CreateDirectory(paths.Screens);
        var promptFile = Path.Combine(paths.SystemPrompts, "explore.md");
        Directory.CreateDirectory(paths.SystemPrompts);
        await File.WriteAllTextAsync(promptFile,
            DiscoveryPrompts.Explore(paths, o.AppUrl, o.Scope, o.Language), ct);
        await PrepareBrowserConfigAsync(
            paths.SystemPrompts, paths.RepoDir, o, includeFigma: false, ct,
            AgentRunner.ResolveAgent(o.Agent));
        return new("explore", paths, promptFile, "");
    }

    public static async Task<PreparedDiscovery> PrepareSpecAsync(
        DiscoveryPaths paths, DiscoveryOptions o, CancellationToken ct = default)
    {
        EnsureSystemMap(paths);
        if (!File.Exists(paths.Idea))
            throw new InvalidOperationException($"{paths.Idea} not found. Run 'azdo-wi spec \"<idea>\"' first.");
        var promptFile = Path.Combine(paths.PromptsDir, "spec.md");
        Directory.CreateDirectory(paths.PromptsDir);
        var idea = await File.ReadAllTextAsync(paths.Idea, ct);
        await File.WriteAllTextAsync(promptFile, DiscoveryPrompts.Spec(paths, idea, o.Language), ct);
        return new("spec", paths, promptFile, ImplementationPlan.Fingerprint(paths.Spec));
    }

    public static async Task<PreparedDiscovery> PrepareDesignAsync(
        DiscoveryPaths paths, DiscoveryOptions o, CancellationToken ct = default)
    {
        EnsureSystemMap(paths);
        EnsureSpec(paths, o.Force);
        Directory.CreateDirectory(paths.DesignDir);
        Directory.CreateDirectory(paths.PromptsDir);
        var promptFile = Path.Combine(paths.PromptsDir, "design.md");
        await File.WriteAllTextAsync(
            promptFile, DiscoveryPrompts.Design(paths, o.AppUrl, o.Figma, o.Language), ct);
        await PrepareBrowserConfigAsync(paths.PromptsDir, paths.RepoDir, o,
            !string.IsNullOrWhiteSpace(o.Figma), ct, AgentRunner.ResolveAgent(o.Agent));
        return new("design", paths, promptFile, ImplementationPlan.Fingerprint(paths.Design));
    }

    public static async Task<PreparedDiscovery> PrepareBuildAsync(
        DiscoveryPaths paths, DiscoveryOptions o, CancellationToken ct = default)
    {
        EnsureSystemMap(paths);
        if (!o.Force && !DiscoveryPaths.IsApproved(paths.Spec))
            throw new InvalidOperationException(
                $"{paths.Spec} is not approved. Review it, change the first line to '{DiscoveryPaths.ApprovedLine}', or pass --force.");
        var promptFile = Path.Combine(paths.PromptsDir, "build.md");
        Directory.CreateDirectory(paths.PromptsDir);
        await File.WriteAllTextAsync(promptFile, DiscoveryPrompts.Build(paths, o.Language), ct);
        return new("build", paths, promptFile, ImplementationPlan.Fingerprint(paths.Summary));
    }

    public static bool CompleteExplore(PreparedDiscovery prepared) =>
        File.Exists(prepared.Paths.Flows) && File.Exists(prepared.Paths.UiConventions) &&
        File.Exists(prepared.Paths.CodeMap);

    public static async Task CompleteSpecAsync(PreparedDiscovery prepared, CancellationToken ct = default)
    {
        if (!File.Exists(prepared.Paths.Spec) ||
            ImplementationPlan.Fingerprint(prepared.Paths.Spec) == prepared.Before)
            throw new InvalidOperationException($"Spec was not written or changed: {prepared.Paths.Spec}.");
        await ImplementationPlan.ForceDraftAsync(prepared.Paths.Spec, ct);
    }

    public static void CompleteDesign(PreparedDiscovery prepared)
    {
        if (!File.Exists(prepared.Paths.Design) ||
            ImplementationPlan.Fingerprint(prepared.Paths.Design) == prepared.Before ||
            !File.Exists(prepared.Paths.Wireframe))
            throw new InvalidOperationException(
                $"Design requires both {prepared.Paths.Design} and {prepared.Paths.Wireframe}.");
    }

    public static void CompleteBuild(PreparedDiscovery prepared)
    {
        if (!File.Exists(prepared.Paths.Summary) ||
            ImplementationPlan.Fingerprint(prepared.Paths.Summary) == prepared.Before)
            throw new InvalidOperationException($"Build summary was not written or changed: {prepared.Paths.Summary}.");
    }

    private static void EnsureSystemMap(DiscoveryPaths p)
    {
        if (!p.SystemMapExists)
            throw new InvalidOperationException($"System map not found in {p.SystemDir}. Run 'azdo-wi explore --app-url <url>' first.");
    }

    private static void EnsureSpec(DiscoveryPaths p, bool force)
    {
        if (!File.Exists(p.Spec))
            throw new InvalidOperationException($"{p.Spec} not found. Run 'azdo-wi spec' first.");
        if (!force && !DiscoveryPaths.IsApproved(p.Spec))
        {
            throw new InvalidOperationException(
                $"{p.Spec} is not approved. Review it, change the first line to '{DiscoveryPaths.ApprovedLine}', or pass --force.");
        }
    }

    private static async Task<int> RunAgentAsync(string promptFile, DiscoveryOptions o,
        DiscoveryPaths paths, bool browser, bool figma, CancellationToken ct)
    {
        var agent = AgentRunner.ResolveAgent(o.Agent);
        string? mcpConfig = null;
        if (browser)
            mcpConfig = await PrepareBrowserConfigAsync(
                Path.GetDirectoryName(promptFile)!, paths.RepoDir, o, figma, ct, agent);

        var command = AgentRunner.Build(agent, promptFile, mcpConfig, o.Model, null);
        return await AgentRunner.RunAsync(command, o.RepoDir, ct);
    }

    private static async Task<string> PrepareBrowserConfigAsync(
        string promptsDir, string repoDir, DiscoveryOptions o, bool includeFigma, CancellationToken ct,
        string agent = "copilot")
    {
        if (agent.Equals("host", StringComparison.OrdinalIgnoreCase))
            return await BrowserSession.EnsureIdeConfigAsync(repoDir, o.Headless, ct);
        Directory.CreateDirectory(BrowserSession.ProfileDir);
        var output = Path.Combine(promptsDir, "playwright-output");
        Directory.CreateDirectory(output);
        var playwrightConfig = Path.Combine(promptsDir, "playwright.config.json");
        var mcpConfig = Path.Combine(promptsDir, "mcp.json");
        await File.WriteAllTextAsync(
            playwrightConfig, BrowserSession.BuildPlaywrightConfig(output, null, o.Headless), ct);
        await File.WriteAllTextAsync(mcpConfig, BrowserSession.BuildMcpConfig(
            playwrightConfig, agent.Equals("copilot", StringComparison.OrdinalIgnoreCase),
            includeFigma), ct);
        return mcpConfig;
    }
}

public sealed class PreparedDiscovery
{
    public PreparedDiscovery() { }

    public PreparedDiscovery(
        string step, string repoDir, string? slug, string promptFile, string before)
    {
        Step = step;
        RepoDir = repoDir;
        Slug = slug;
        PromptFile = promptFile;
        Before = before;
    }

    public PreparedDiscovery(
        string step, DiscoveryPaths paths, string promptFile, string before)
        : this(step, paths.RepoDir, paths.Slug, promptFile, before) { }

    public string Step { get; init; } = "";
    public string RepoDir { get; init; } = "";
    public string? Slug { get; init; }
    public string PromptFile { get; init; } = "";
    public string Before { get; init; } = "";

    [JsonIgnore]
    public DiscoveryPaths Paths => new(RepoDir, Slug);
}
