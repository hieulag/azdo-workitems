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
        if (string.IsNullOrWhiteSpace(o.AppUrl))
            throw new ArgumentException("--app-url is required to explore the running app.");
        var p = new DiscoveryPaths(o.RepoDir);
        Directory.CreateDirectory(p.Screens);
        var prompt = DiscoveryPrompts.Explore(p, o.AppUrl, o.Scope, o.Language);
        return await RunAgentAsync(p.SystemPrompts, "explore.md", prompt, o, browser: true, figma: false, ct);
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
        EnsureSystemMap(p);
        if (!File.Exists(p.Idea))
            throw new InvalidOperationException($"{p.Idea} not found. Run 'azdo-wi spec \"<idea>\"' first.");
        var idea = await File.ReadAllTextAsync(p.Idea, ct);
        var prompt = DiscoveryPrompts.Spec(p, idea, o.Language);
        return await RunAgentAsync(p.PromptsDir, "spec.md", prompt, o, browser: false, figma: false, ct);
    }

    public static async Task<int> DesignAsync(DiscoveryPaths p, DiscoveryOptions o, CancellationToken ct = default)
    {
        EnsureSystemMap(p);
        EnsureSpec(p, o.Force);
        Directory.CreateDirectory(p.DesignDir);
        var prompt = DiscoveryPrompts.Design(p, o.AppUrl, o.Figma, o.Language);
        return await RunAgentAsync(p.PromptsDir, "design.md", prompt, o, browser: true, figma: !string.IsNullOrWhiteSpace(o.Figma), ct);
    }

    public static async Task<int> BuildAsync(DiscoveryPaths p, DiscoveryOptions o, CancellationToken ct = default)
    {
        EnsureSystemMap(p);
        if (!o.Force && !DiscoveryPaths.IsApproved(p.Spec))
        {
            throw new InvalidOperationException(
                $"{p.Spec} is not approved. Review it, change the first line to '{DiscoveryPaths.ApprovedLine}', or pass --force.");
        }

        var prompt = DiscoveryPrompts.Build(p, o.Language);
        return await RunAgentAsync(p.PromptsDir, "build.md", prompt, o, browser: false, figma: false, ct);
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

    private static async Task<int> RunAgentAsync(string promptsDir, string promptName, string prompt,
        DiscoveryOptions o, bool browser, bool figma, CancellationToken ct)
    {
        Directory.CreateDirectory(promptsDir);
        var promptFile = Path.Combine(promptsDir, promptName);
        await File.WriteAllTextAsync(promptFile, prompt, ct);
        var agent = AgentRunner.ResolveAgent(o.Agent);
        string? mcpConfig = null;
        if (browser)
        {
            Directory.CreateDirectory(BrowserSession.ProfileDir);
            var output = Path.Combine(promptsDir, "playwright-output");
            Directory.CreateDirectory(output);
            var playwrightConfig = Path.Combine(promptsDir, "playwright.config.json");
            mcpConfig = Path.Combine(promptsDir, "mcp.json");
            await File.WriteAllTextAsync(playwrightConfig, BrowserSession.BuildPlaywrightConfig(output, null, o.Headless), ct);
            await File.WriteAllTextAsync(mcpConfig, BrowserSession.BuildMcpConfig(
                playwrightConfig, agent.Equals("copilot", StringComparison.OrdinalIgnoreCase), figma), ct);
        }

        var command = AgentRunner.Build(agent, promptFile, mcpConfig, o.Model, null);
        return await AgentRunner.RunAsync(command, o.RepoDir, ct);
    }
}
