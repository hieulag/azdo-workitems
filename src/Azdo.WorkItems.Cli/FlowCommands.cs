using System.Diagnostics;
using System.Text.Json;
using Azdo.WorkItems;

internal static class FlowCommands
{
    public static async Task<int> RunAsync(string command, Options options)
    {
        var reference = WorkItemReference.Parse(options.Positional[0]);
        var o = BuildOptions(options);
        var paths = new WorkspacePaths(o.RepoDir, reference.Id);
        var isCopilot = o.Agent.Trim().Equals("copilot", StringComparison.OrdinalIgnoreCase);
        var explicitAuto = string.Equals(o.Model, "auto", StringComparison.OrdinalIgnoreCase);
        var useAuto = command is "implement" or "verify" or "run" or "repair" && isCopilot && (o.Model is null || explicitAuto);
        var assess = !options.Flags.Contains("no-assess");
        if (options.Flags.Contains("assess") && (!useAuto || !assess))
            throw new ArgumentException("--assess requires automatic Copilot routing and cannot be combined with --no-assess.");
        if (explicitAuto && !isCopilot)
            throw new ArgumentException("--model auto is supported only with --agent copilot.");
        if (isCopilot && string.Equals(o.Model, "default", StringComparison.OrdinalIgnoreCase))
            o = o with { Model = null };
        var requestedRun = options.Get("run-id");
        var preview = options.Flags.Contains("preview");
        var cleanLocal = options.Flags.Contains("clean-local");
        if ((command != "post" && (preview || cleanLocal)) || (preview && cleanLocal))
            throw new ArgumentException("Use --preview or --clean-local with 'post', not both.");
        if (requestedRun is not null && command is not ("post" or "review"))
            throw new ArgumentException("--run-id is only for 'post' or 'review'.");
        var noPlan = options.Flags.Contains("no-plan");
        var refresh = options.Flags.Contains("refresh");
        var skipVerify = options.Flags.Contains("skip-verify");
        var noRepair = options.Flags.Contains("no-repair");
        if (noRepair && command != "run")
            throw new ArgumentException("--no-repair is only supported for 'run'.");
        if (skipVerify && command != "run")
            throw new ArgumentException("--skip-verify is only supported for 'run'.");
        if ((noPlan || refresh) && command is not ("implement" or "verify" or "run"))
            throw new ArgumentException("--no-plan and --refresh are only for 'implement', 'verify' or 'run'.");
        var planFile = command is "implement" or "verify" or "run" && !noPlan ? ImplementationPlan.ResolveApproved(paths) : null;
        if (planFile is not null)
        {
            o = o with { PlanFile = planFile };
            Console.Error.WriteLine($"Following approved implementation plan: {planFile}");
        }
        var skipGet = planFile is not null && !refresh && File.Exists(paths.Markdown);

        var usageDir = command is "implement" or "verify" or "run"
            && isCopilot
            && !options.Flags.Contains("no-usage")
                ? Path.Combine(paths.UsageDir, $"{DateTimeOffset.UtcNow:yyyyMMddTHHmmssfffZ}-{Guid.NewGuid():N}-{command}")
                : null;
        var trackingStarted = false;

        string? routingMarkdown = null;
        (string FixTier, string VerifyTier)? tiers = null;
        ModelRouter? router = null;
        ModelTiers? modelTiers = null;

        async Task<ModelDecision> SelectModelAsync(string name)
        {
            if (!useAuto)
                return new(o.Model, o.Model is null ? "Agent default." : "Explicit --model override.");

            if (routingMarkdown is null)
            {
                if (!File.Exists(paths.Markdown))
                    throw new InvalidOperationException($"{paths.Markdown} not found. Run 'azdo-wi get' first.");
                routingMarkdown = File.ReadAllText(paths.Markdown);
                modelTiers = await CopilotModelDiscovery.ResolveAsync();
                VerifyTimeline.Mark("copilot-model-discovery-done");
                router = new ModelRouter(modelTiers.Economy, modelTiers.Standard);
                Console.Error.WriteLine($"Copilot model tiers ({modelTiers.Basis}): economy={modelTiers.Economy}, standard={modelTiers.Standard}");
                var assessFix = command is not ("verify" or "repair") && router.Route("fix", routingMarkdown, o.StartCommand).CanAssess;
                                var assessVerify = command is not ("implement" or "repair") && !(command == "run" && skipVerify) && router.Route("verify", routingMarkdown, o.StartCommand).CanAssess;
                if (assess && modelTiers.Economy != modelTiers.Standard && (assessFix || assessVerify))
                {
                    var assessment = router.AssessmentModel;
                    Console.Error.WriteLine($"== assess == ({assessment.RequestedModel})");
                    try
                    {
                        tiers = await AgentRunner.AssessAsync(
                            router.AssessmentPrompt(routingMarkdown, assessFix, assessVerify),
                            assessment.RequestedModel!, Track("assess", assessment));
                    }
                    catch (Exception ex) when (ex is FormatException or InvalidOperationException or
                        IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                    {
                        Console.Error.WriteLine($"Warning: assessment failed; using local model selection. {ex.Message}");
                    }
                    VerifyTimeline.Mark("model-assessment-done");
                }
            }
            var route = router!.Route(name, routingMarkdown, o.StartCommand);
            var decision = router.ApplyAssessment(route, name == "fix" ? tiers?.FixTier : tiers?.VerifyTier);
            return decision with { Reason = $"{decision.Reason} Model tiers: {modelTiers!.Basis}." };
        }

        string? Track(string name, ModelDecision decision)
        {
            if (usageDir is null)
                return null;

            try
            {
                Directory.CreateDirectory(usageDir);
                trackingStarted = true;
                File.WriteAllText(Path.Combine(usageDir, $"{name}.model.json"), JsonSerializer.Serialize(decision));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Warning: cannot record usage in '{usageDir}': {ex.Message}");
                return null;
            }

            return Path.Combine(usageDir, $"{name}.json");
        }

        Task<int> AgentStep(string name, Func<WorkflowOptions, Task<int>> action) => Step(name, async () =>
        {
            var decision = await SelectModelAsync(name);
            if (isCopilot)
                Console.Error.WriteLine($"Model for {(name == "fix" ? "implement" : name)}: {decision.RequestedModel ?? "Copilot default"} ({decision.Reason})");
            return await action(o with { Model = decision.RequestedModel, UsageOutputFile = Track(name, decision) });
        });

        Task<int> Fix() => AgentStep("fix", stepOptions => Workflow.FixAsync(reference.Id, stepOptions));
        WorkspacePaths? verification = null;
        Task<int> Verify(string step = "verify")
        {
            if (string.IsNullOrWhiteSpace(o.AppUrl))
                throw new ArgumentException("--app-url is required to verify in the browser.");
            verification = paths.CreateRun();
            VerifyTimeline.Begin();
            Console.Error.WriteLine($"Verification run: {verification.RunId}");
            Console.Error.WriteLine($"Test report: {verification.TestReport}");
            return AgentStep(step, stepOptions => Workflow.VerifyAsync(
                reference.Id, stepOptions with { RunId = verification.RunId }));
        }

        Task<int> Repair(WorkspacePaths run) => AgentStep("repair", stepOptions => Workflow.RepairAsync(
            reference.Id, stepOptions with { RunId = run.RunId }));

        try
        {
            switch (command)
            {
                case "implement":
                    await GetStepAsync(reference, o, skipGet);
                    return await Fix();
                case "verify":
                    return await Verify();
                case "repair":
                    var failed = paths.ResolveRun(requestedRun, required: true);
                    var repairCode = await Repair(failed);
                    if (repairCode == 0)
                        Console.Error.WriteLine($"Repair: {Workflow.ReadRepairOutcome(failed) ?? "no outcome reported"} ({failed.Repair}). Run 'azdo-wi verify' to test again.");
                    return repairCode;
                case "review":
                    var review = paths.ResolveRun(requestedRun, required: false);
                    await Workflow.ReviewAsync(reference.Id, o with { RunId = review.RunId });
                    Console.Error.WriteLine($"Review: {review.Review}");
                    return 0;
                case "post":
                    if (requestedRun is null && !preview)
                        return await PostStepAsync(reference, o with { RunId = null }, cleanLocal);
                    var run = paths.ResolveRun(requestedRun, required: true);
                    if (preview)
                    {
                        var orgUrl = AzdoClientFactory.Create(reference.OrgUrl, o.OrgOverride).OrgUrl;
                        Console.WriteLine(ReviewPoster.Preview(run, orgUrl));
                        return 0;
                    }
                    return await PostStepAsync(reference, o with { RunId = run.RunId }, cleanLocal);
                default:
                    return await RunAllAsync(reference, o, options.Flags.Contains("post"), skipGet, skipVerify, noRepair, Fix, Verify, Repair, () => verification ??= paths.CreateRun());
            }
        }
        finally
        {
            if (trackingStarted && usageDir is not null)
                UsageCommands.PrintRun(Console.Error, CopilotUsage.ReadRun(usageDir, command));
        }
    }

    private static async Task<int> RunAllAsync(WorkItemReference reference,     WorkflowOptions o, bool post, bool skipGet, bool skipVerify, bool noRepair,
            Func<Task<int>> fix, Func<string, Task<int>> verify, Func<WorkspacePaths, Task<int>> repair, Func<WorkspacePaths> verification)
    {
            if (!skipVerify && string.IsNullOrWhiteSpace(o.AppUrl))
        {
                throw new ArgumentException("'run' needs --app-url (the URL of the app to test in the browser), or --skip-verify for changes without UI.");
        }

        await GetStepAsync(reference, o, skipGet);
        if (await fix() != 0)
        {
            return 1;
        }

        // A failed test run must not lose the fix: continue to the review either way.
            var verifyCode = 0;
            WorkspacePaths paths;
            if (skipVerify)
            {
                Console.Error.WriteLine("== verify == skipped (--skip-verify)");
                paths = verification();
            }
            else
            {
                verifyCode = await verify("verify");
                paths = verification();
                // Repair only a FAIL; a BLOCKED run needs its cause found by a person, not another agent run.
                if (verifyCode != 0 && !noRepair)
                {
                    var result = Workflow.ReadResult(paths);
                    var action = RunFlowPolicy.AfterVerify(result, noRepair, repairAttempted: false);
                    if (action == RunNextAction.Repair)
                    {
                        Console.Error.WriteLine("== repair == (verification FAILED; use --no-repair to skip)");
                        var failed = paths;
                        if (await repair(failed) == 0 &&
                            RunFlowPolicy.AfterRepair(Workflow.ReadRepairOutcome(failed)) == RunNextAction.Verify)
                        {
                            verifyCode = await verify("reverify");
                            paths = verification();
                        }
                    }
                    else if (action == RunNextAction.ReviewBlocked)
                    {
                        Console.Error.WriteLine($"Not repairing: verification result is {result ?? "missing"}, not FAIL.");
                    }
                }
            }

        o = o with { RunId = paths.RunId };
        await Workflow.ReviewAsync(reference.Id, o);
        Console.Error.WriteLine($"Review: {paths.Review}");
        if (post)
        {
            await PostStepAsync(reference, o with { RunId = null });
        }

        return verifyCode;
    }

    public static async Task<int> LoginAsync(Options options)
    {
        var url = options.Get("url") ?? throw new ArgumentException("--url is required.");
        var profile = BrowserSession.ProfileDir;
        Directory.CreateDirectory(profile);
        Console.Error.WriteLine($"Opening Edge with profile {profile}.");
        Console.Error.WriteLine("Sign in (approve MFA on your phone, choose 'Stay signed in'), then close the window.");
        var startInfo = new ProcessStartInfo("msedge")
        {
            UseShellExecute = true,
            ArgumentList = { $"--user-data-dir={profile}", "--no-first-run", url },
        };
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start Microsoft Edge.");
        await process.WaitForExitAsync();
        return 0;
    }

    private static async Task GetStepAsync(WorkItemReference reference, WorkflowOptions o, bool skip = false)
    {
        if (skip)
        {
            Console.Error.WriteLine("== get == skipped (using the saved work item; pass --refresh to fetch it again)");
            return;
        }

        Console.Error.WriteLine("== get ==");
        var export = await Workflow.GetAsync(reference, o);
        Console.Error.WriteLine($"Saved: {export.MarkdownPath}");
    }

    private static async Task<int> PostStepAsync(WorkItemReference reference, WorkflowOptions o, bool cleanLocal = false)
    {
        Console.Error.WriteLine("== post ==");
        var results = o.RunId is null
            ? await Workflow.PostAllAsync(reference, o, cleanLocal)
            : [await Workflow.PostAsync(reference, o, cleanLocal)];
        foreach (var result in results)
        {
            Console.Error.WriteLine($"Work item #{reference.Id}: comment #{result.CommentId}, "
                + $"{result.Attachments} attachment(s), run {result.RunId}, {result.FilesRemoved} local file(s) removed.");
        }
        return 0;
    }

    private static async Task<int> Step(string name, Func<Task<int>> action)
    {
        var label = name == "fix" ? "implement" : name;
        Console.Error.WriteLine($"== {label} ==");
        var code = await action();
        if (code != 0)
        {
            Console.Error.WriteLine($"Step '{label}' exited with code {code}.");
        }

        return code;
    }

    private static WorkflowOptions BuildOptions(Options options)
    {
        var mode = options.Get("mode") switch
        {
            null or "both" => EvidenceMode.Both,
            "video" => EvidenceMode.Video,
            "screenshot" => EvidenceMode.Screenshot,
            var other => throw new ArgumentException($"--mode must be video, screenshot or both, not '{other}'."),
        };
        return new WorkflowOptions(
            Path.GetFullPath(options.Get("repo") ?? Directory.GetCurrentDirectory()),
            AgentRunner.ResolveAgent(options.Get("agent")),
            options.ModelSpec,
            options.Get("lang") ?? "Vietnamese",
            options.Get("app-url"),
            options.Get("start"),
            mode,
            options.Flags.Contains("headless"),
            options.Get("org"),
            AllowDevData: options.Flags.Contains("allow-dev-data"));
    }
}
