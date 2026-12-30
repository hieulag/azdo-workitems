using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azdo.WorkItems;

namespace Azdo.WorkItems.Tests;

public class WorkflowTests : IDisposable
{
    private readonly string _repo = Path.Combine(Path.GetTempPath(), "azdo-flow-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(false, "Existing shared records are read-only")]
    [InlineData(true, "explicitly permits scoped writes to existing records")]
    public void VerifyPrompt_PutsScopedSetupBeforeReproAndUsesRunLocalRecovery(bool allowDevData, string permission)
    {
        var run = new WorkspacePaths(_repo, 42).CreateRun();
        var prompt = PromptBuilder.Verify(run, "https://localhost:8009", "dotnet run", EvidenceMode.Both,
            "Vietnamese", allowDevData);

        Assert.Contains(permission, prompt);
        Assert.Contains("before running the repro", prompt);
        Assert.Contains(run.Relative(Path.Combine(run.RunDir, "data-rollback.json")), prompt);
        Assert.Contains("at most one minimal equivalent", prompt);
        Assert.Contains("If neither baseline is confirmed, report BLOCKED", prompt);
        Assert.Contains("do not overwrite a possible concurrent change", prompt);
        Assert.Contains("for up to 10 minutes in total", prompt);
        Assert.Contains("First free the port", prompt);
        Assert.Contains("Do not give up while the process is alive", prompt);
        Assert.Contains("browser_network_requests", prompt);
        Assert.Contains("browser_network_request", prompt);
        Assert.Contains("wait no more than 30 seconds", prompt);
        Assert.Contains("before waiting for the UI to settle", prompt);
        Assert.Contains("Never wait indefinitely for a spinner or navigation", prompt);
        Assert.Contains("timed out/no response", prompt);
        Assert.Contains("Network/API responses", prompt);
        Assert.Contains("relevant response-body fields", prompt);
        Assert.Contains("Never include credentials, cookies, tokens", prompt);
    }

    [Fact]
    public void RepairPrompt_ForbidsBrowserAndRequiresOutcomeLine()
    {
        var run = new WorkspacePaths(_repo, 42).CreateRun();
        var prompt = PromptBuilder.Repair(run, "Vietnamese");

        Assert.Contains(run.Relative(run.TestReport), prompt);
        Assert.Contains("Repair: FIXED", prompt);
        Assert.Contains("Repair: NO-CODE-CHANGE", prompt);
        Assert.Contains("Do NOT open a browser", prompt);
    }

    [Theory]
    [InlineData("Result: BLOCKED")]
    [InlineData("Result: PASS")]
    public async Task Repair_RefusesRunsThatDidNotFail(string result)
    {
        var paths = new WorkspacePaths(_repo, 42);
        Directory.CreateDirectory(paths.Root);
        File.WriteAllText(paths.Markdown, "# task");
        var run = paths.CreateRun();
        File.WriteAllText(run.TestReport, result + "\nSummary: x\n");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Workflow.RepairAsync(42, new WorkflowOptions(_repo, "copilot") { RunId = run.RunId }));
        Assert.Contains("Result: FAIL", ex.Message);
    }

    [Fact]
    public void AgentBuild_Copilot_PassesPromptFileMcpConfigAndModel()
    {
        var command = AgentRunner.Build("copilot", "p.md", "mcp.json", "gpt-x", @"C:\repo with spaces\usage.json");

        var args = string.Join('|', command.Arguments);
        Assert.Contains("-p", args);
        Assert.Contains("p.md", args);
        Assert.Contains("--additional-mcp-config|@mcp.json", args);
        Assert.Contains("--model|gpt-x", args);
        Assert.Contains(@"--usage-output-file|C:\repo with spaces\usage.json", args);
    }

    [Fact]
    public void AgentBuild_Fusion_UsesFusionTierForCopilotOnly()
    {
        var model = AgentRunner.ApplyFusionTier("fusion", "high");
        var args = string.Join('|', AgentRunner.Build("copilot", "p.md", null, model).Arguments);

        Assert.Contains("--model|fusion|--fusion-tier|high", args);
        Assert.Contains("--fusion-tier|standard", string.Join('|', AgentRunner.Build("copilot", "p.md", null, "fusion").Arguments));
        Assert.Throws<ArgumentException>(() => AgentRunner.ApplyFusionTier("gpt-x", "high"));
        Assert.Throws<ArgumentException>(() => AgentRunner.Build("claude", "p.md", null, "fusion"));
    }

    [Fact]
    public void AgentBuild_CustomCommand_AppendsPromptAsLastArgument()
    {
        var command = AgentRunner.Build("myagent --flag", "p.md", null, null);

        Assert.Contains("--flag", command.Arguments);
        Assert.Contains("p.md", command.Arguments[^1]);
        Assert.Contains("myagent", command.Arguments.Append(command.FileName));
    }

    [Theory]
    [InlineData("fix", "# Fix typo\n## Acceptance Criteria\n\nShow the correct label.", null, "cheap-model")]
    [InlineData("fix", "# Đồng bộ quota\n## Repro Steps\r\n\r\n1. Change Department limits.", null, "strong-model")]
    [InlineData("verify", "# Đồng bộ quota\n## Repro Steps\n\n1. Change Department limits.", "dotnet run", "cheap-model")]
    [InlineData("verify", "# Fix typo\n## Acceptance Criteria\n\nShow the correct label.", null, "strong-model")]
    [InlineData("verify", "# Fix typo\n## Repro Steps\n\n## Description\n\nNo repro yet.", "dotnet run", "strong-model")]
    [InlineData("fix", "# Fix typo\n## Comments\n## Acceptance Criteria\n\nShow the correct label.", null, "strong-model")]
    public void ModelRouter_SelectsConfiguredModelsByStepAndScope(string step, string markdown,
        string? startCommand, string expected)
    {
        var decision = new ModelRouter("cheap-model", "strong-model").Choose(step, markdown, startCommand);
        Assert.Equal(expected, decision.RequestedModel);
        Assert.StartsWith("Auto: ", decision.Reason);
    }

    [Fact]
    public void ModelRouter_RejectsMissingOrImplicitModelConfiguration()
    {
        Assert.Contains(ModelRouter.EconomyVariable,
            Assert.Throws<ArgumentException>(() => new ModelRouter(null, "strong-model")).Message);
        Assert.Contains(ModelRouter.StandardVariable,
            Assert.Throws<ArgumentException>(() => new ModelRouter("cheap-model", "auto")).Message);
    }

    [Fact]
    public void ModelCatalog_RanksNormalizedPricesAndSkipsDisabledModels()
    {
        CatalogModel[] models =
        [
            new("disabled", "disabled", 0, 0, 100, 0, true, 128_000),
            new("economy", "enabled", 2, 4, 1_000, null, false, 32_000),
            new("standard", "enabled", 1, 2, 100, null, true, 64_000),
            new("expensive", "enabled", 2, 4, 100, null, true, 128_000),
        ];
        var tiers = ModelCatalog.Select(models, null, null);
        Assert.Equal("economy", tiers.Economy);
        Assert.Equal("standard", tiers.Standard);
        Assert.Equal("expensive", ModelCatalog.Select(models, null, "expensive").Standard);
        Assert.Throws<InvalidOperationException>(() => ModelCatalog.Select(models, "disabled", null));
    }

    [Fact]
    public void ModelCatalog_DoesNotGuessUnknownPricesAndCanUseLegacyMultipliers()
    {
        CatalogModel[] models =
        [
            new("unknown", null, null, null, null, null, true, 128_000),
            new("known", null, null, null, null, 0.5, true, 64_000),
        ];
        var tiers = ModelCatalog.Select(models, null, null);
        Assert.Equal("known", tiers.Economy);
        Assert.Equal("known", tiers.Standard);
        Assert.Throws<InvalidOperationException>(() =>
            ModelCatalog.Select([models[0], models[1] with { Multiplier = null }], null, null));
    }

    [Fact]
    public void ModelCatalog_CanChooseTwoReasoningModelsWithTheSameContext()
    {
        CatalogModel[] models =
        [
            new("fast", "enabled", null, null, null, 0.25, true, 64_000),
            new("standard", "enabled", null, null, null, 1, true, 64_000),
        ];
        var tiers = ModelCatalog.Select(models, null, null);
        Assert.Equal("fast", tiers.Economy);
        Assert.Equal("standard", tiers.Standard);
    }

    [Fact]
    public void ModelRouter_AssessmentUsesOnlyDerivedSignalsAndCannotOverrideClearRoutes()
    {
        var router = new ModelRouter("cheap-model", "strong-model");
        const string markdown = "# Fix label\n## Description\nprivate-detail-for-test";
        var unclear = router.Route("fix", markdown, null);
        var risky = router.Route("fix", markdown + " quota", null);
        var noStartup = router.Route("verify", markdown, null);
        var clear = router.Route("fix", markdown + "\n## Acceptance Criteria\nShow the label.", null);
        Assert.True(unclear.CanAssess);
        Assert.False(risky.CanAssess);
        Assert.False(noStartup.CanAssess);
        Assert.False(clear.CanAssess);
        Assert.Equal("cheap-model", router.ApplyAssessment(unclear, "economy").RequestedModel);
        Assert.Equal("strong-model", router.ApplyAssessment(risky, "economy").RequestedModel);
        Assert.Equal(unclear.Decision, router.ApplyAssessment(unclear, null));
        var prompt = router.AssessmentPrompt(markdown, true, false);
        Assert.Contains("keywords present", prompt);
        Assert.DoesNotContain("private-detail-for-test", prompt);
    }

    [Theory]
    [InlineData("economy standard\n")]
    [InlineData("custom-model standard")]
    [InlineData("economy standard extra")]
    public void AgentRunner_AssessmentAcceptsOnlyTwoKnownTiers(string output)
    {
        if (output.EndsWith('\n'))
            Assert.Equal(("economy", "standard"), AgentRunner.ParseAssessment(output));
        else
            Assert.Throws<FormatException>(() => AgentRunner.ParseAssessment(output));
    }

    [Fact]
    public void CopilotUsage_ReportsAssessmentCostAndMissingMeasurements()
    {
        Directory.CreateDirectory(_repo);
        File.WriteAllText(Path.Combine(_repo, "verify.json"), UsageJson);
        File.WriteAllText(Path.Combine(_repo, "assess.model.json"),
            JsonSerializer.Serialize(new ModelDecision("cheap-model", "Assessment.")));
        var partial = CopilotUsage.ReadRun(_repo, "verify");
        Assert.Equal(new[] { "assess", "verify" }, partial.Steps.Select(step => step.Name));
        Assert.False(partial.Complete);
        Assert.Equal(137, partial.Measured!.TotalTokens);

        File.WriteAllText(Path.Combine(_repo, "assess.json"), UsageJson);
        var complete = CopilotUsage.ReadRun(_repo, "verify");
        Assert.True(complete.Complete);
        Assert.Equal(274, complete.Measured!.TotalTokens);
        Assert.Equal(complete.Steps[1].Usage!.AiCredits * 2, complete.Measured.AiCredits);
    }

    [Fact]
    public void PlaywrightConfig_RecordsVideoUnlessScreenshotMode()
    {
        var paths = new WorkspacePaths(_repo, 7);

        var both = JsonNode.Parse(BrowserSession.BuildPlaywrightConfig(paths, EvidenceMode.Both, false))!;
        var shots = JsonNode.Parse(BrowserSession.BuildPlaywrightConfig(paths, EvidenceMode.Screenshot, true))!;

        var context = both["browser"]!["contextOptions"]!;
        var viewport = context["viewport"]!;
        var video = context["recordVideo"]!;
        Assert.Equal(paths.Videos, video["dir"]!.GetValue<string>());
        Assert.True(viewport["width"]!.GetValue<int>() > 1280);
        Assert.True(viewport["height"]!.GetValue<int>() > 720);
        Assert.True(JsonNode.DeepEquals(viewport, video["size"]));
        Assert.Null(shots["browser"]!["contextOptions"]!["recordVideo"]);
        Assert.True(shots["browser"]!["launchOptions"]!["headless"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("kiro", "mcpServers")]
    [InlineData("vscode", "servers")]
    [InlineData("generic", "mcpServers")]
    public void IdeBrowserSnippet_UsesPortableHostSchema(string ide, string rootKey)
    {
        var config = Path.Combine(_repo, "run", "playwright.config.json");
        var snippet = JsonNode.Parse(BrowserSession.BuildIdeWorkspaceSnippet(config, ide))!;

        Assert.NotNull(snippet[rootKey]);
        var server = snippet[rootKey]!["azdo-playwright"]!;
        Assert.Equal("npx", server["command"]!.GetValue<string>());
        Assert.Contains("--config", server["args"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Contains(Path.GetFullPath(config), server["args"]!.AsArray().Select(x => x!.GetValue<string>()));
        if (ide == "vscode")
            Assert.Equal("stdio", server["type"]!.GetValue<string>());
        if (ide == "kiro")
            Assert.NotNull(server["disabled"]);
        else
            Assert.Null(server["disabled"]);
    }

    [Fact]
    public async Task VerifyHostPrompt_ContainsBrowserSetup()
    {
        var paths = new WorkspacePaths(_repo, 42);
        Directory.CreateDirectory(paths.Root);
        File.WriteAllText(paths.Markdown, "# task");
        var options = new PlanOptions(_repo);
        await HostSteps.PrepareAsync(
            "verify", WorkItemReference.Parse("42"), options,
            flowOptions: new WorkflowOptions(
                _repo, "host", AppUrl: "https://localhost:5001"));

        var run = paths.ResolveRun(null, required: true);
        var prompt = File.ReadAllText(Path.Combine(run.PromptsDir, "verify.md"));
        Assert.Contains("Browser MCP setup for the host IDE", prompt);
        Assert.Contains("\"mcpServers\"", prompt);
        Assert.Contains(BrowserSession.IdeConfig(_repo), prompt.Replace("\\\\", "\\"));
        Assert.DoesNotContain(run.PromptsDir, prompt.Replace("\\\\", "\\"));
    }

    [Fact]
    public void IdeVideoStaging_MovesOnlyCurrentRunVideo()
    {
        var run = new WorkspacePaths(_repo, 42).CreateRun();
        Directory.CreateDirectory(BrowserSession.IdeVideos(_repo));
        var old = Path.Combine(BrowserSession.IdeVideos(_repo), "old.webm");
        var current = Path.Combine(BrowserSession.IdeVideos(_repo), "current.webm");
        File.WriteAllText(old, "old");
        File.WriteAllText(current, "current");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddMinutes(-10));
        File.SetLastWriteTimeUtc(current, DateTime.UtcNow);

        var moved = BrowserSession.CollectIdeVideos(run);

        Assert.Single(moved);
        Assert.True(File.Exists(old));
        Assert.True(File.Exists(Path.Combine(run.Videos, "current.webm")));
    }

    private const string UsageJson = """
        {
          "aiCreditsStatus": "complete",
          "totalNanoAiu": 1250000000,
          "modelMetrics": {
            "model-a": { "usage": { "inputTokens": 100, "outputTokens": 10, "cacheReadTokens": 40, "cacheWriteTokens": 20, "reasoningTokens": 3 } },
            "model-b": { "usage": { "inputTokens": 25, "outputTokens": 2, "cacheReadTokens": 10, "cacheWriteTokens": 2, "reasoningTokens": 1 } }
          },
          "agentMetrics": { "main": { "totalNanoAiu": 1250000000 } }
        }
        """;

    [Fact]
    public void CopilotUsage_SumsModelsWithoutDoubleCountingCacheOrReasoning()
    {
        using var json = new MemoryStream(Encoding.UTF8.GetBytes(UsageJson));
        var usage = CopilotUsage.Read(json);

        Assert.Equal(new TokenUsage(125, 12, 50, 22, 4, 1.25m), usage);
        Assert.Equal(137, usage.TotalTokens);
    }

    [Fact]
    public void CopilotUsage_MissingStageIsPartialAndRemainsSeparateFromMeasuredTokens()
    {
        Directory.CreateDirectory(_repo);
        File.WriteAllText(Path.Combine(_repo, "fix.json"), UsageJson);
        var chosen = new ModelDecision("requested-model", "Auto: explicit scope.");
        File.WriteAllText(Path.Combine(_repo, "fix.model.json"), JsonSerializer.Serialize(chosen));
        File.WriteAllText(Path.Combine(_repo, "verify.model.json"), JsonSerializer.Serialize(chosen));
        var partial = CopilotUsage.ReadRun(_repo, "run");

        Assert.False(partial.Complete);
        Assert.Equal(137, partial.Measured!.TotalTokens);
        Assert.Equal(chosen, partial.Steps[0].Selection);
        Assert.Equal(new[] { "model-a", "model-b" }, partial.Steps[0].ActualModels);
        Assert.Null(partial.Steps[1].Usage);
        Assert.NotNull(partial.Steps[1].Unavailable);
        Assert.Equal(chosen, partial.Steps[1].Selection);
        Assert.Empty(partial.Steps[1].ActualModels);

        File.WriteAllText(Path.Combine(_repo, "verify.json"), UsageJson);
        var complete = CopilotUsage.ReadRun(_repo, "run");
        Assert.True(complete.Complete);
        Assert.Equal(274, complete.Measured!.TotalTokens);
        Assert.Equal(2.5m, complete.Measured.AiCredits);
    }

    [Fact]
    public void CopilotUsage_EmptyModelMetricsCannotBeReportedAsZero()
    {
        using var json = new MemoryStream(Encoding.UTF8.GetBytes("""{"modelMetrics":{}}"""));
        Assert.Throws<JsonException>(() => CopilotUsage.Read(json));
    }

    [Fact]
    public async Task Review_IncludesSummaryEvidenceAndDiffButNotWorkitemsFolder()
    {
        Directory.CreateDirectory(_repo);
        Git("init", "-q");
        File.WriteAllText(Path.Combine(_repo, "a.txt"), "old\n");
        Git("add", ".");
        Git("-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");
        File.WriteAllText(Path.Combine(_repo, "a.txt"), "new\n");
        File.WriteAllText(Path.Combine(_repo, "b.txt"), "added\n");
        var paths = new WorkspacePaths(_repo, 7);
        Directory.CreateDirectory(paths.Videos);
        File.WriteAllText(paths.Summary, "Root cause: X");
        File.WriteAllBytes(Path.Combine(paths.Videos, "run.webm"), [1]);

        var review = await ReviewBuilder.BuildAsync(paths);

        Assert.Contains("Root cause: X", review);
        Assert.Contains("evidence/videos/run.webm", review);
        Assert.Contains("+new", review);
        Assert.Contains("b.txt", review);
        Assert.DoesNotContain("summary.md", review.Split("## Diff")[1]);
        Assert.True(File.Exists(paths.Review));
    }

    private void Git(params string[] args)
    {
        var startInfo = new ProcessStartInfo("git") { WorkingDirectory = _repo, RedirectStandardError = true };
        foreach (var a in args)
        {
            startInfo.ArgumentList.Add(a);
        }

        using var p = Process.Start(startInfo)!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    public void Dispose()
    {
        if (Directory.Exists(_repo))
        {
            foreach (var f in Directory.EnumerateFiles(_repo, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(f, FileAttributes.Normal);
            }

            Directory.Delete(_repo, true);
        }
    }
}
