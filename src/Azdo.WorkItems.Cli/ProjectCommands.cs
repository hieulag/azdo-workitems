using Azdo.WorkItems;

internal static class ProjectCommands
{
    public static async Task<int> RunAsync(string command, Options options)
    {
        var repo = Path.GetFullPath(options.Get("repo") ?? Directory.GetCurrentDirectory());
        var agent = AgentRunner.ResolveAgent(options.Get("agent"));
        var model = options.ModelSpec is "default" ? null : options.ModelSpec;
        var language = options.Get("lang") ?? "Vietnamese";
        var force = options.Flags.Contains("force");

        if (command == "structure")
        {
            if (options.Flags.Contains("check"))
            {
                var stale = StructureDrift.Check(repo, options.Get("out"));
                foreach (var item in stale)
                    Console.WriteLine($"stale  {item.Doc}: `{item.Path}` no longer exists");
                Console.WriteLine($"{stale.Count} stale reference(s).");
                return stale.Count == 0 ? 0 : 1;
            }

            if (options.Flags.Contains("create") || options.Get("parent") is not null)
                throw new ArgumentException("'structure' does not accept --create or --parent.");
            var exitCode = await ProjectStructureWorkflow.RunAsync(new StructureOptions(
                repo, options.Get("out"), agent, model, force));
            PrintExit("structure", exitCode);
            return exitCode;
        }

        if (command == "walkthrough")
        {
            var source = options.Positional.Count == 1 ? WorkItemReference.Parse(options.Positional[0]) : null;
            var walkExit = await ChangeWalkthroughWorkflow.RunAsync(source, new WalkthroughOptions(
                repo, agent, model, language, options.Get("structure-dir"), options.Get("base") ?? "HEAD"));
            PrintExit("walkthrough", walkExit);
            return walkExit;
        }

        var reference = WorkItemReference.Parse(options.Positional[0]);
        if (command == "suggest-fix")
        {
            var suggestExit = await SuggestFixWorkflow.RunAsync(reference, new SuggestFixOptions(
                repo, agent, model, language, options.Get("org"), options.Get("structure-dir"), force, options.Flags.Contains("all-docs")));
            PrintExit("suggest-fix", suggestExit);
        }
        if (command is "suggest-implement" or "suggest-revise")
        {
            var planOptions = new PlanOptions(
                repo, agent, model, language, options.Get("org"), options.Get("structure-dir"), force,
                options.Flags.Contains("refresh"), options.Get("note"), options.Flags.Contains("all-docs"));
            var planExit = command == "suggest-implement"
                ? await ImplementationPlanWorkflow.CreateAsync(reference, planOptions)
                : await ImplementationPlanWorkflow.ReviseAsync(reference, planOptions);
            PrintExit(command, planExit);
            return planExit;
        }
        var create = options.Flags.Contains("create");
        var parentValue = options.Get("parent");
        if (create && (parentValue is null || !int.TryParse(parentValue, out var parentId) || parentId <= 0))
            throw new ArgumentException("'decompose --create' requires a positive --parent <story-id>.");
        if (!create && parentValue is not null)
            throw new ArgumentException("'--parent' is only used with 'decompose --create'.");
        if (create && force)
            throw new ArgumentException("Do not combine '--create' with '--force'; create from the reviewed local plan.");

        var decompositionOptions = new DecompositionOptions(
            repo, agent, model, language, options.Get("org"), options.Get("structure-dir"), force,
            ParseExtraFields(options));
        if (!create)
        {
            var exitCode = await WorkItemDecompositionWorkflow.GeneratePlanAsync(reference, decompositionOptions);
            PrintExit("decompose", exitCode);
            return exitCode;
        }

        var created = await WorkItemDecompositionWorkflow.CreateTasksAsync(
            reference, int.Parse(parentValue!), decompositionOptions);
        Console.WriteLine($"Created or previously created {created.Count} child task(s):");
        foreach (var task in created)
            Console.WriteLine($"  #{task.WorkItemId} [{task.Key}] {task.Title}");
        return 0;
    }

    // --ba/--dev/--qc map to the Custom.* fields some processes require on Task; --field sets any other field.
    private static Dictionary<string, string> ParseExtraFields(Options options)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (flag, reference) in new[] { ("ba", "Custom.BA"), ("dev", "Custom.DEV"), ("qc", "Custom.QC") })
            if (options.Get(flag) is { Length: > 0 } value)
                fields[reference] = value;
        if (options.Get("assign") is { Length: > 0 } assignee)
            fields["System.AssignedTo"] = assignee;
        else if (fields.TryGetValue("Custom.DEV", out var developer))
            fields["System.AssignedTo"] = developer;
        if (options.Get("field") is { Length: > 0 } custom)
        {
            var separator = custom.IndexOf('=');
            var name = separator > 0 ? custom[..separator].Trim() : "";
            if (name.Length == 0 || separator == custom.Length - 1 ||
                !System.Text.RegularExpressions.Regex.IsMatch(name, @"^[A-Za-z][A-Za-z0-9_.]*$"))
                throw new ArgumentException("--field must look like <FieldReferenceName>=<value>, e.g. Custom.Squad=Core.");
            fields[name] = custom[(separator + 1)..];
        }

        return fields;
    }

    private static void PrintExit(string step, int code)
    {
        if (code != 0)
            Console.Error.WriteLine($"Step '{step}' exited with code {code}.");
    }
}
