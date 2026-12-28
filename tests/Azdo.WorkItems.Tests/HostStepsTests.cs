using System.Diagnostics;
using Azdo.WorkItems;

namespace Azdo.WorkItems.Tests;

public sealed class HostStepsTests : IDisposable
{
    private readonly string _repo = Directory.CreateTempSubdirectory("azdo-host-").FullName;
    private readonly WorkItemReference _reference = WorkItemReference.Parse("7");

    public HostStepsTests()
    {
        Git("init", "-q");
        Git("-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "--allow-empty", "-m", "init");
        Write(Path.Combine(".workitems", "7.md"), "# Work item 7");
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_repo, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_repo, recursive: true);
    }

    private void Git(params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = _repo };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private string Write(string relative, string content)
    {
        var path = Path.Combine(_repo, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task SuggestRevise_ReturnsCliPrompt_AndEnforcesDraftAndScopeOnComplete()
    {
        var plan = new ImplementationPlanPaths(_repo, 7);
        Write(plan.Plan, "Status: Draft\n# Plan");

        var instructions = await HostSteps.PrepareAsync("suggest-revise", _reference, new PlanOptions(_repo, Note: "smaller"));

        Assert.Contains(File.ReadAllText(plan.Prompt), instructions);
        await Assert.ThrowsAsync<InvalidOperationException>(() => HostSteps.CompleteAsync("suggest-revise", 7, _repo));

        Write(plan.Plan, "Status: Approved\n# Revised");
        Write("app.cs", "// not allowed in a plan step");
        var report = await HostSteps.CompleteAsync("suggest-revise", 7, _repo);

        Assert.Equal(ImplementationPlan.Draft, ImplementationPlan.ReadStatus(plan.Plan));
        Assert.Contains("app.cs", report);
        await Assert.ThrowsAsync<InvalidOperationException>(() => HostSteps.CompleteAsync("suggest-revise", 7, _repo));
    }

    [Fact]
    public async Task Implement_RequiresSummary_AndReportsFilesOutsideApprovedPlan()
    {
        Write(new ImplementationPlanPaths(_repo, 7).Plan, "Status: Approved\n## Files to change\n- `src/a.cs` - edit");

        var instructions = await HostSteps.PrepareAsync("implement", _reference, new PlanOptions(_repo));

        Assert.Contains("APPROVED", instructions);
        await Assert.ThrowsAsync<InvalidOperationException>(() => HostSteps.CompleteAsync("implement", 7, _repo));

        Write(Path.Combine("src", "a.cs"), "a");
        Write(Path.Combine("src", "b.cs"), "b");
        Write(Path.Combine(".workitems", "7", "summary.md"), "done");
        var report = await HostSteps.CompleteAsync("implement", 7, _repo);

        Assert.Contains("src/b.cs", report);
        Assert.DoesNotContain("src/a.cs", report);
    }

    [Fact]
    public async Task Verify_AndRepair_UseSamePromptsAndValidateHostOutput()
    {
        Write(new ImplementationPlanPaths(_repo, 7).Plan, "Status: Approved\n# Plan");
        var flow = new WorkflowOptions(
            _repo, "host", AppUrl: "https://localhost:5001", StartCommand: "dotnet run");

        var verifyInstructions = await HostSteps.PrepareAsync(
            "verify", _reference, new PlanOptions(_repo), flowOptions: flow);
        var runs = Directory.GetDirectories(new WorkspacePaths(_repo, 7).Runs);
        var run = new WorkspacePaths(_repo, 7).WithRun(Path.GetFileName(runs.Single()));

        Assert.Contains(File.ReadAllText(Path.Combine(run.PromptsDir, "verify.md")), verifyInstructions);
        await Assert.ThrowsAsync<InvalidOperationException>(() => HostSteps.CompleteAsync("verify", 7, _repo));

        Write(run.TestReport, "Result: FAIL\nSummary: assertion\n");
        var verifyReport = await HostSteps.CompleteAsync("verify", 7, _repo);
        Assert.Contains("Verification FAIL", verifyReport);

        var repairInstructions = await HostSteps.PrepareAsync(
            "repair", _reference, new PlanOptions(_repo),
            flowOptions: flow with { RunId = run.RunId });
        Assert.Contains(File.ReadAllText(Path.Combine(run.PromptsDir, "repair.md")), repairInstructions);
        await Assert.ThrowsAsync<InvalidOperationException>(() => HostSteps.CompleteAsync("repair", 7, _repo));

        Write(run.Repair, "Repair: FIXED\nCause: incomplete fix");
        Assert.Contains("Repair FIXED", await HostSteps.CompleteAsync("repair", 7, _repo));
    }

    [Fact]
    public async Task NextStep_EnforcesImplementVerifyRepairReverifyReview()
    {
        Write(new ImplementationPlanPaths(_repo, 7).Plan,
            "Status: Approved\n## Files to change\n- `src/a.cs` - edit");
        var startOptions = new HostRunOptions(
            _repo, AppUrl: "https://localhost:5001", StartCommand: "dotnet run");
        var storedOptions = new HostRunOptions(_repo);

        Assert.Contains("write", await HostFlow.NextAsync(_reference, startOptions), StringComparison.OrdinalIgnoreCase);
        Write(Path.Combine(".workitems", "7", "summary.md"), "# Summary\nimplemented");

        Assert.Contains("real browser", await HostFlow.NextAsync(_reference, storedOptions));
        var failed = LatestRun();
        Write(failed.TestReport, "Result: FAIL\nSummary: failed assertion\n");

        Assert.Contains("repairing the fix", await HostFlow.NextAsync(_reference, storedOptions));
        Write(failed.Repair, "Repair: FIXED\nCause: fixed");
        Write(Path.Combine("src", "a.cs"), "fixed");

        Assert.Contains("real browser", await HostFlow.NextAsync(_reference, storedOptions));
        var passed = LatestRun();
        Assert.NotEqual(failed.RunId, passed.RunId);
        Write(passed.TestReport, "Result: PASS\nSummary: all good\n");

        var complete = await HostFlow.NextAsync(_reference, storedOptions);
        Assert.Contains("Flow complete", complete);
        Assert.Contains("preview_review_post", complete);
        Assert.Equal(complete, await HostFlow.NextAsync(_reference, storedOptions));
        Assert.True(File.Exists(passed.Review));
    }

    [Fact]
    public async Task NextStep_DoesNotRepairBlockedVerification()
    {
        Write(new ImplementationPlanPaths(_repo, 7).Plan,
            "Status: Approved\n## Files to change\n- `src/a.cs` - edit");
        var options = new HostRunOptions(_repo, AppUrl: "https://localhost:5001");
        await HostFlow.NextAsync(_reference, options);
        Write(Path.Combine(".workitems", "7", "summary.md"), "done");
        await HostFlow.NextAsync(_reference, options);
        var run = LatestRun();
        Write(run.TestReport, "Result: BLOCKED\nSummary: no browser\n");

        var complete = await HostFlow.NextAsync(_reference, options);
        Assert.Contains("BLOCKED", complete);
        Assert.DoesNotContain("repairing the fix", complete);
        Assert.True(File.Exists(run.Review));
        Assert.False(File.Exists(run.Repair));
    }

    [Fact]
    public async Task NextStep_CanResumeWhenNextPhasePreparationFails()
    {
        Write(new ImplementationPlanPaths(_repo, 7).Plan, "Status: Approved\n# Plan");
        await HostFlow.NextAsync(_reference, new HostRunOptions(_repo));
        Write(Path.Combine(".workitems", "7", "summary.md"), "done");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            HostFlow.NextAsync(_reference, new HostRunOptions(_repo)));

        var resumed = await HostFlow.NextAsync(
            _reference, new HostRunOptions(_repo, AppUrl: "https://localhost:5001"));
        Assert.Contains("real browser", resumed);
    }

    [Fact]
    public async Task Structure_UsesHostAgentAndCompletesAfterTemplatesChange()
    {
        Write("src/a.cs", "class A {}");
        var instructions = await HostSteps.PrepareAsync(
            "structure", null, new PlanOptions(_repo));

        var readme = Path.Combine(_repo, "docs", "project-structure", "README.md");
        Assert.Contains(File.ReadAllText(Path.Combine(_repo, ".workitems", "structure", "prompt.md")), instructions);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HostSteps.CompleteAsync("structure", 0, _repo));

        Write(Path.Combine("docs", "project-structure", "README.md"), "# Actual structure");
        Assert.Contains("Project structure docs", await HostSteps.CompleteAsync("structure", 0, _repo));
        Assert.True(File.Exists(readme));
    }

    [Fact]
    public async Task Walkthrough_RequiresAndValidatesAWorkItemFreeArtifact()
    {
        Write("src/a.cs", "one");
        Git("add", ".");
        Git("-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "source");
        Write("src/a.cs", "two");

        var instructions = await HostSteps.PrepareAsync(
            "walkthrough", null, new PlanOptions(_repo));
        var walkthrough = Path.Combine(
            _repo, ".workitems", "local", "walkthrough", "walkthrough.md");
        Assert.Contains("walkthrough.md", instructions);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HostSteps.CompleteAsync("walkthrough", 0, _repo));

        Write(Path.Combine(".workitems", "local", "walkthrough", "walkthrough.md"), "# Walkthrough");
        Assert.Contains(walkthrough, await HostSteps.CompleteAsync("walkthrough", 0, _repo));
    }

    [Fact]
    public async Task Explore_PreparesCliPromptAndValidatesSystemMap()
    {
        var instructions = await HostSteps.PrepareAsync(
            "explore", null, new PlanOptions(_repo),
            projectOptions: new HostProjectOptions(AppUrl: "https://localhost:5001"));

        Assert.Contains("Build (or incrementally update) a \"system map\"", instructions);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HostSteps.CompleteAsync("explore", 0, _repo));

        var paths = new DiscoveryPaths(_repo);
        Write(Path.GetRelativePath(_repo, paths.Flows), "# flows");
        Write(Path.GetRelativePath(_repo, paths.UiConventions), "# ui");
        Write(Path.GetRelativePath(_repo, paths.CodeMap), "# code");
        Assert.Contains("System map", await HostSteps.CompleteAsync("explore", 0, _repo));
    }

    [Fact]
    public async Task Spec_ForcesDraftAndKeepsFeatureStateSeparate()
    {
        WriteSystemMap();
        var instructions = await HostSteps.PrepareAsync(
            "spec", null, new PlanOptions(_repo),
            projectOptions: new HostProjectOptions(
                Idea: "Add report export", Name: "report-export"));
        Assert.Contains("feature \"report-export\"", instructions);

        var paths = new DiscoveryPaths(_repo, "report-export");
        Write(Path.GetRelativePath(_repo, paths.Spec), "Status: Approved\n# Spec");
        var report = await HostSteps.CompleteAsync(
            "spec", 0, _repo, "report-export");

        Assert.Equal("Status: Draft", File.ReadLines(paths.Spec).First());
        Assert.Contains("Feature: report-export", report);
    }

    [Fact]
    public async Task DesignAndBuild_ValidateTheirArtifacts()
    {
        WriteSystemMap();
        var paths = new DiscoveryPaths(_repo, "reports");
        Write(Path.GetRelativePath(_repo, paths.Idea), "idea");
        Write(Path.GetRelativePath(_repo, paths.Spec), "Status: Approved\n# Spec");

        await HostSteps.PrepareAsync(
            "design", null, new PlanOptions(_repo),
            projectOptions: new HostProjectOptions(Feature: "reports"));
        Write(Path.GetRelativePath(_repo, paths.Design), "# Design");
        Write(Path.GetRelativePath(_repo, paths.Wireframe), "<html></html>");
        Assert.Contains("Feature design", await HostSteps.CompleteAsync(
            "design", 0, _repo, "reports"));

        await HostSteps.PrepareAsync(
            "build", null, new PlanOptions(_repo),
            projectOptions: new HostProjectOptions(Feature: "reports"));
        Write(Path.GetRelativePath(_repo, paths.Summary), "# Summary");
        Assert.Contains("Feature build", await HostSteps.CompleteAsync(
            "build", 0, _repo, "reports"));
    }

    [Fact]
    public void RunFlowPolicy_RepairsOnlyOneFailAndNeverRepairsBlocked()
    {
        Assert.Equal(RunNextAction.Repair, RunFlowPolicy.AfterVerify("FAIL", false, false));
        Assert.Equal(RunNextAction.Review, RunFlowPolicy.AfterVerify("FAIL", false, true));
        Assert.Equal(RunNextAction.Review, RunFlowPolicy.AfterVerify("FAIL", true, false));
        Assert.Equal(RunNextAction.ReviewBlocked, RunFlowPolicy.AfterVerify("BLOCKED", false, false));
        Assert.Equal(RunNextAction.Verify, RunFlowPolicy.AfterRepair("FIXED"));
        Assert.Equal(RunNextAction.Review, RunFlowPolicy.AfterRepair("NO-CODE-CHANGE"));
    }

    private WorkspacePaths LatestRun()
    {
        var id = Directory.GetDirectories(new WorkspacePaths(_repo, 7).Runs)
            .Select(Path.GetFileName).OrderDescending().First()!;
        return new WorkspacePaths(_repo, 7).WithRun(id);
    }

    private void WriteSystemMap()
    {
        var paths = new DiscoveryPaths(_repo);
        Write(Path.GetRelativePath(_repo, paths.Flows), "# flows");
        Write(Path.GetRelativePath(_repo, paths.UiConventions), "# ui");
        Write(Path.GetRelativePath(_repo, paths.CodeMap), "# code");
    }
}
