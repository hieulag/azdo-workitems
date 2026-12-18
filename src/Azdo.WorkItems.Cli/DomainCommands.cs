using Azdo.WorkItems;

// 'terms' and 'flows' keep the team's vocabulary and business flows (docs/project-structure/terms.json, flows/*.json) honest.
internal static class DomainCommands
{
    public static async Task<int> RunAsync(string command, Options options)
    {
        var repo = Path.GetFullPath(options.Get("repo") ?? Directory.GetCurrentDirectory());
        var structureDir = options.Get("structure-dir");
        var action = options.Positional[0];
        return command == "terms"
            ? await TermsAsync(action, repo, structureDir)
            : await FlowsAsync(action, options.Positional.Skip(1).FirstOrDefault(), repo, structureDir, options.Get("base") ?? "HEAD");
    }

    private static async Task<int> TermsAsync(string action, string repo, string? structureDir)
    {
        var terms = ProjectTerms.Load(repo, structureDir);
        if (action == "list")
        {
            foreach (var term in terms)
                Console.WriteLine($"\"{term.Phrase}\" -> {string.Join(", ", term.Names)}");
            return 0;
        }

        if (action != "check")
            throw new ArgumentException("Usage: azdo-wi terms list|check [--repo <dir>] [--structure-dir <dir>]");
        if (terms.Count == 0)
        {
            Console.Error.WriteLine($"No terms declared. Expected {ProjectTerms.PathFor(repo, structureDir)}.");
            return 1;
        }

        var source = await SourceSnapshot.LoadAsync(repo);
        var checks = ProjectTerms.Check(terms, source);
        foreach (var check in checks)
            Console.WriteLine($"{Label(check.Resolution.Status),-9} \"{check.Phrase}\" -> {check.Name}  {Where(check.Resolution)}");
        var missing = checks.Count(check => check.Resolution.Status == SymbolStatus.Missing);
        Console.WriteLine($"{checks.Count} symbol(s), {missing} missing.");
        return missing == 0 ? 0 : 1;
    }

    private static async Task<int> FlowsAsync(string action, string? id, string repo, string? structureDir, string baseRef)
    {
        var load = BusinessFlows.Load(repo, structureDir);
        foreach (var error in load.Errors)
            Console.Error.WriteLine($"Invalid flow {error}");

        switch (action)
        {
            case "list":
                foreach (var flow in load.Flows)
                    Console.WriteLine($"{flow.Id}  {flow.Title}  ({flow.Steps.Count} steps)");
                return load.Errors.Count == 0 ? 0 : 1;
            case "show" when id is not null:
                var shown = load.Flows.FirstOrDefault(flow => flow.Id == id)
                    ?? throw new ArgumentException($"No flow '{id}'.");
                var showSource = await SourceSnapshot.LoadAsync(repo);
                Console.WriteLine(DomainContext.RenderFlow(shown, BusinessFlows.Check(shown, showSource)));
                return 0;
            case "check":
                var source = await SourceSnapshot.LoadAsync(repo);
                var failures = load.Errors.Count;
                foreach (var flow in load.Flows)
                {
                    Console.WriteLine($"{flow.Id}");
                    foreach (var check in BusinessFlows.Check(flow, source))
                    {
                        Console.WriteLine($"  {Label(check.Resolution.Status),-9} [{check.Step.Role}] {check.Step.Symbol ?? check.Step.File}  {Where(check.Resolution)}");
                        if (check.Resolution.Status == SymbolStatus.Missing)
                            failures++;
                    }
                }

                Console.WriteLine($"{load.Flows.Count} flow(s), {failures} problem(s).");
                return failures == 0 && load.Flows.Count > 0 ? 0 : 1;
            case "touched":
                var touchedSource = await SourceSnapshot.LoadAsync(repo);
                var changed = await BusinessFlows.ChangedFilesAsync(repo, baseRef);
                var touched = BusinessFlows.Touched(load.Flows, touchedSource, changed);
                foreach (var flow in touched)
                    Console.WriteLine($"{flow.Id}  {flow.Title}");
                if (touched.Count == 0)
                    Console.WriteLine($"No declared flow is touched by changes since {baseRef}.");
                return 0;
            default:
                throw new ArgumentException("Usage: azdo-wi flows list|show <id>|check|touched [--base <git-ref>] [--repo <dir>] [--structure-dir <dir>]");
        }
    }

    private static string Label(SymbolStatus status) => status.ToString().ToLowerInvariant();

    private static string Where(SymbolResolution resolution) =>
        resolution.Files.Count == 0 ? "" : string.Join(", ", resolution.Files.Take(3));
}
