using Azdo.WorkItems;

namespace Azdo.WorkItems.Tests;

public sealed class ImplementationPlanTests : IDisposable
{
    private readonly string _repo = Directory.CreateTempSubdirectory("azdo-plan-").FullName;

    public void Dispose() => Directory.Delete(_repo, recursive: true);

    private string WritePlan(string content)
    {
        var plan = new ImplementationPlanPaths(_repo, 7).Plan;
        Directory.CreateDirectory(Path.GetDirectoryName(plan)!);
        File.WriteAllText(plan, content);
        return plan;
    }

    [Fact]
    public void ResolveApproved_ReturnsNullWithoutPlan_AndBlocksDraft()
    {
        var paths = new WorkspacePaths(_repo, 7);
        Assert.Null(ImplementationPlan.ResolveApproved(paths));
        WritePlan("Status: Draft\n# Plan");
        Assert.Throws<InvalidOperationException>(() => ImplementationPlan.ResolveApproved(paths));
    }

    [Fact]
    public void ResolveApproved_ReturnsApprovedPlan()
    {
        var plan = WritePlan("\nStatus: approved\n# Plan");
        Assert.Equal(plan, ImplementationPlan.ResolveApproved(new WorkspacePaths(_repo, 7)));
    }

    [Fact]
    public async Task ForceDraftAsync_RevokesApprovalAndAddsMissingStatus()
    {
        var plan = WritePlan("Status: Approved\n# Plan");
        await ImplementationPlan.ForceDraftAsync(plan);
        Assert.Equal(ImplementationPlan.Draft, ImplementationPlan.ReadStatus(plan));

        File.WriteAllText(plan, "# Plan without status");
        await ImplementationPlan.ForceDraftAsync(plan);
        Assert.Equal(ImplementationPlan.Draft, ImplementationPlan.ReadStatus(plan));
        Assert.Contains("# Plan without status", File.ReadAllText(plan));
    }

    [Fact]
    public void FixPrompt_FollowsApprovedPlanOnlyWhenGiven()
    {
        var paths = new WorkspacePaths(_repo, 7);
        Assert.DoesNotContain("APPROVED", PromptBuilder.Fix(paths, "English"));
        var plan = new ImplementationPlanPaths(_repo, 7).Plan;
        var prompt = PromptBuilder.Fix(paths, "English", plan);
        Assert.Contains("APPROVED", prompt);
        Assert.Contains("implementation-plan.md", prompt);
    }
}
