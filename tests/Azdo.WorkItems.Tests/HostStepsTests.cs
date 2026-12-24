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
}
