using Azdo.WorkItems;

const string Usage = """
    azdo-wi - fetch Azure DevOps work items and let an AI agent fix, test and report them

    Usage:
      azdo-wi get <url|id> [--out <dir>] [--org <url>] [--quiet]
      azdo-wi mine [--org <url>] [--project <name>]

      azdo-wi implement <url|id> [flow options]  get the task, then let the agent implement it (alias: fix)
      azdo-wi verify <url|id> --app-url <url> [flow options]
                                                 agent builds/runs the app, tests it in Edge, records video/screenshots
      azdo-wi review <url|id> [--repo <dir>] [--run-id <id>]
                                                 write the local review (explanation + evidence + diff)
      azdo-wi post   <url|id> [--repo <dir>] [--run-id <id>] [--preview | --clean-local]
                                                 publish one run's evidence and test report, with one comment
      azdo-wi repair <url|id> [--run-id <id>] [flow options]
                                                 analyse why a verify run FAILED and fix the code (refuses BLOCKED/PASS runs); run 'verify' again after
      azdo-wi run    <url|id> --app-url <url> [--post] [--skip-verify] [--no-repair] [flow options]
                                                 get -> implement -> verify (-> repair -> verify once on FAIL, never on BLOCKED) -> review (-> post);
                                                 --skip-verify for changes without UI, --no-repair to stop after a failed verify
      azdo-wi usage  <url|id> [--repo <dir>] [--json]
                                                 show measured token usage by step, run and task
      azdo-wi login  --url <url>                 sign in once (MFA) in the browser profile used by 'verify'

    Project structure and work-item decomposition (run in the target application repository):
      azdo-wi structure [--repo <dir>] [--out <dir>] [--force]
                                                 inventory source files and generate linked architecture Markdown docs
      azdo-wi structure --check [--out <dir>]    report repository paths quoted in the structure docs that no longer exist (drift; exit 1 if any)
      azdo-wi decompose <work-item-url|id> [--repo <dir>] [--structure-dir <dir>]
                                                 read work item + attachments and project docs; write a Draft task plan only
      azdo-wi decompose <work-item-url|id> --create --parent <story-id>
                                                 create Tasks under the reviewed Story (requires Work Items Read & Write)
      azdo-wi suggest-fix <work-item-url|id> [--repo <dir>] [--structure-dir <dir>] [--force]
                                                 read the task + project docs/code and write a read-only fix proposal (changes no code)
      azdo-wi suggest-implement <work-item-url|id> [--repo <dir>] [--structure-dir <dir>] [--force]
                                                 write a reviewable implementation plan (.workitems/<id>/plan/implementation-plan.md, Status: Draft)
      azdo-wi suggest-revise <work-item-url|id> [--note "<text>"] [--refresh]
                                                 re-read your edits/answers in the plan and rewrite it (previous version kept in plan/history)
      azdo-wi walkthrough [<work-item-url|id>] [--repo <dir>] [--base <git-ref>] [--structure-dir <dir>]
                                                 explain ALL code changes (before/after, examples, affected classes, risks) in
                                                 .workitems/<id|local>/walkthrough/walkthrough.md so you can review AI work quickly (changes no code)
      (set the plan's first line to 'Status: Approved'; fix/verify/run then follow it, skip 'get', and accept --no-plan / --refresh)

    Domain knowledge (docs/project-structure/terms.json and flows/<id>.json; written by 'structure', reviewed by you):
      azdo-wi terms list|check [--repo <dir>] [--structure-dir <dir>]
                                                 phrases people write in tickets -> code symbols; 'check' fails when a symbol no longer exists
      azdo-wi flows list|show <id>|check|touched [--base <git-ref>] [--repo <dir>]
                                                 business flows (entry, logic, events, UI, tests); 'check' detects drift, 'touched' lists flows hit by your diff
      (implement/suggest-*/decompose automatically give the agent the terms and flows matching the work item; 'review' lists touched flows)

    Discover -> Spec -> Build (for ideas without a requirement yet; run in the app repo):
      azdo-wi explore --app-url <url> [--scope <module>]
                                                 map screens, click flows, UI conventions and code into .system-map/
      azdo-wi spec   "<idea|file>" [--name <slug>]
                                                 propose a requirement in .features/<slug>/spec.md (Status: Draft)
      azdo-wi design <slug> [--app-url <url>] [--figma <url>]
                                                 UI/UX proposal + HTML wireframe; optional Figma/Figma Make input
      azdo-wi build  <slug> [--force]            implement the spec once its first line is 'Status: Approved'
      (flow options --repo --agent --model --lang --headless apply; 'login' also covers explore/design)

    Flow options:
      --repo <dir>       repository to work in (default: current directory)
      --agent <name>     copilot (default), claude, or a custom command; env AZDO_AGENT
      --model <name>     model ID; default is Copilot Fusion ('fusion'). 'default' = Copilot's own default; 'auto' = this tool's economy/standard routing
      --fusion-tier <t>  Fusion effort level: standard (default) | high | max
      --no-assess        use local model routing only (by default ambiguous tasks may use one AI assessment)
      --app-url <url>    URL of the running app to test
      --start <command> how to build and start the app (optional hint for the agent)
      --mode <m>         video | screenshot | both (default both)
      --lang <language>  language of summary/test report (default Vietnamese)
      --headless         run the browser without a window (only when already signed in)
      --allow-dev-data   allow scoped, reversible edits to shared dev data during verify or run
      --post             post results to the work item (needs 'Work Items Read & Write')
      --no-usage         skip Copilot usage capture (for older Copilot CLI versions)
      --create           explicitly create tasks from an Approved local decomposition plan
      --parent <id>       parent User Story/PBI/Requirement ID; required with decompose --create
      --structure-dir <dir> project structure docs directory (default docs/project-structure)
      --all-docs          list every structure doc to the agent (default: only overview + docs relevant to the work item when there are many)
      --out <dir>         output directory for structure docs (default docs/project-structure)
      --force             regenerate existing local docs/plan; never creates remote work items
      --ba/--dev/--qc <user>  fill required Custom.BA/DEV/QC fields on created Tasks (email or display name)
      --assign <user>         Assigned To for created Tasks (default: the --dev user); needed for taskboards filtered by person
      --field <ref=value>     set one other required field on created Tasks, e.g. Custom.Squad=Core

    Auth: set AZDO_PAT, or run 'az login'.
    Org:  taken from the URL, else --org, else AZDO_ORG_URL. Creating tasks needs Work Items (Read & Write).
    """;

try
{
    var options = ParseOptions(args.Skip(1).ToArray());
    var command = args.FirstOrDefault();
    if (command == "fix")
        command = "implement";
    if (options.Flags.Contains("skip-verify") && command != "run")
        throw new ArgumentException("--skip-verify is only supported for 'run'.");
    if (options.Flags.Contains("no-repair") && command != "run")
        throw new ArgumentException("--no-repair is only supported for 'run'.");
    if (options.Flags.Contains("allow-dev-data") && command is not ("verify" or "run"))
        throw new ArgumentException("--allow-dev-data is only supported for verify or run.");
    if (options.Flags.Contains("create") && command != "decompose")
        throw new ArgumentException("--create is only supported for 'decompose'.");
    if (options.Get("parent") is not null && command != "decompose")
        throw new ArgumentException("--parent is only supported for 'decompose --create'.");
    if (command != "decompose" && new[] { "ba", "dev", "qc", "field", "assign" }.Any(key => options.Get(key) is not null))
        throw new ArgumentException("--ba, --dev, --qc, --assign and --field are only supported for 'decompose --create'.");
    if (options.Get("structure-dir") is not null && command is not ("decompose" or "suggest-fix" or "suggest-implement" or "suggest-revise" or "walkthrough" or "terms" or "flows"))
        throw new ArgumentException("--structure-dir is only supported for 'decompose', 'suggest-fix', 'suggest-implement', 'suggest-revise', 'walkthrough', 'terms' and 'flows'.");
    if (options.Get("base") is not null && command is not ("walkthrough" or "flows"))
        throw new ArgumentException("--base is only supported for 'walkthrough' and 'flows touched'.");
    if (options.Get("note") is not null && command != "suggest-revise")
        throw new ArgumentException("--note is only supported for 'suggest-revise'.");
    if (options.Flags.Contains("check") && command != "structure")
        throw new ArgumentException("--check is only supported for 'structure'.");
    if (options.Flags.Contains("all-docs") && command is not ("suggest-fix" or "suggest-implement" or "suggest-revise"))
        throw new ArgumentException("--all-docs is only supported for 'suggest-fix', 'suggest-implement' and 'suggest-revise'.");
    if (options.Flags.Contains("assess") && command is not ("implement" or "verify" or "run"))
        throw new ArgumentException("--assess is only supported for implement, verify, or run with automatic Copilot routing.");
    switch (command)
    {
        case "get" when options.Positional.Count == 1:
            return await GetAsync(options);
        case "mine" when options.Positional.Count == 0:
            return await MineAsync(options);
        case "implement" or "verify" or "review" or "post" or "run" or "repair" when options.Positional.Count == 1:
            return await FlowCommands.RunAsync(command, options);
        case "explore" when options.Positional.Count == 0:
        case "spec" or "design" or "build" when options.Positional.Count == 1:
            return await DiscoverCommands.RunAsync(command, options);
        case "walkthrough" when options.Positional.Count <= 1:
        case "structure" when options.Positional.Count == 0:
        case "decompose" or "suggest-fix" or "suggest-implement" or "suggest-revise" when options.Positional.Count == 1:
            return await ProjectCommands.RunAsync(command, options);
        case "terms" when options.Positional.Count == 1:
        case "flows" when options.Positional.Count is 1 or 2:
            return await DomainCommands.RunAsync(command, options);
        case "usage" when options.Positional.Count == 1:
            return UsageCommands.Show(options);
        case "login" when options.Positional.Count == 0:
            return await FlowCommands.LoginAsync(options);
        default:
            Console.Error.WriteLine(Usage);
            return 2;
    }
}
catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or HttpRequestException
    or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}
static async Task<int> GetAsync(Options options)
{
    var reference = WorkItemReference.Parse(options.Positional[0]);
    var client = AzdoClientFactory.Create(reference.OrgUrl, options.Get("org"));
    var export = await new WorkItemExporter(client).ExportAsync(
        reference.Id, options.Get("out") ?? ".workitems");
    Console.Error.WriteLine($"Saved: {export.MarkdownPath}");
    if (!options.Flags.Contains("quiet"))
    {
        Console.WriteLine(export.Markdown);
    }

    return 0;
}

static async Task<int> MineAsync(Options options)
{
    var client = AzdoClientFactory.Create(null, options.Get("org"));
    var lines = await client.ListAssignedToMeAsync(options.Get("project"));
    Console.WriteLine(lines.Count == 0 ? "No open work items assigned to you." : string.Join(Environment.NewLine, lines));
    return 0;
}

static Options ParseOptions(string[] args)
{
    var options = new Options();
    for (var i = 0; i < args.Length; i++)
    {
        if (!args[i].StartsWith("--", StringComparison.Ordinal))
        {
            options.Positional.Add(args[i]);
        }
        else if (args[i] is "--quiet" or "--json" or "--no-usage" or "--headless" or "--post" or "--preview" or "--clean-local" or "--assess" or "--no-assess" or "--allow-dev-data" or "--force" or "--create" or "--no-plan" or "--refresh" or "--skip-verify" or "--no-repair" or "--all-docs" or "--check")
        {
            options.Flags.Add(args[i][2..]);
        }
        else if (i + 1 < args.Length)
        {
            options.Values[args[i][2..]] = args[++i];
        }
        else
        {
            throw new ArgumentException($"Option {args[i]} needs a value.");
        }
    }

    return options;
}

internal class Options
{
    public List<string> Positional { get; } = [];
    public Dictionary<string, string> Values { get; } = [];
    public HashSet<string> Flags { get; } = [];

    public string? Get(string key) => Values.GetValueOrDefault(key);

    // Copilot Fusion is the default for the copilot agent; --model overrides it ('default' = Copilot's own default).
    public string? ModelSpec
    {
        get
        {
            var model = Get("model");
            if (model is null && AgentRunner.ResolveAgent(Get("agent")).Trim().Equals("copilot", StringComparison.OrdinalIgnoreCase))
                model = AgentRunner.FusionModel;
            return AgentRunner.ApplyFusionTier(model, Get("fusion-tier"));
        }
    }
}
