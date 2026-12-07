using Azdo.WorkItems;

internal static class DiscoverCommands
{
    public static async Task<int> RunAsync(string command, Options options)
    {
        var o = new DiscoveryOptions(
            Path.GetFullPath(options.Get("repo") ?? Directory.GetCurrentDirectory()),
            AgentRunner.ResolveAgent(options.Get("agent")),
            options.Get("model") is "default" ? null : options.Get("model"),
            options.Get("lang") ?? "Vietnamese",
            options.Get("app-url"),
            options.Get("scope"),
            options.Get("figma"),
            options.Flags.Contains("headless"),
            options.Flags.Contains("force"));

        switch (command)
        {
            case "explore":
                Console.Error.WriteLine($"== explore == (map: {new DiscoveryPaths(o.RepoDir).SystemDir})");
                return await Done("explore", await Discovery.ExploreAsync(o));
            case "spec":
                var idea = ResolveIdea(options.Positional[0]);
                var paths = await Discovery.WriteIdeaAsync(idea, options.Get("name"), o);
                Console.Error.WriteLine($"== spec == feature '{paths.Slug}'");
                var code = await Discovery.SpecAsync(paths, o);
                if (code == 0)
                    Console.Error.WriteLine($"Review and edit {paths.Spec}, then set the first line to '{DiscoveryPaths.ApprovedLine}'.");
                return await Done("spec", code);
            case "design":
                Console.Error.WriteLine("== design ==");
                return await Done("design", await Discovery.DesignAsync(Feature(o, options), o));
            default:
                Console.Error.WriteLine("== build ==");
                return await Done("build", await Discovery.BuildAsync(Feature(o, options), o));
        }
    }

    private static DiscoveryPaths Feature(DiscoveryOptions o, Options options)
    {
        var slug = options.Positional[0];
        if (DiscoveryPaths.Slugify(slug) != slug)
            throw new ArgumentException($"'{slug}' is not a feature name; use the folder name under .features.");
        return new(o.RepoDir, slug);
    }

    private static Task<int> Done(string step, int code)
    {
        if (code != 0)
            Console.Error.WriteLine($"Step '{step}' exited with code {code}.");
        return Task.FromResult(code);
    }

    // The idea may be given inline or as a path to a text/markdown file.
    private static string ResolveIdea(string value) =>
        File.Exists(value) ? File.ReadAllText(value) : value;
}
