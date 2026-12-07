using Azdo.WorkItems;

namespace Azdo.WorkItems.Tests;

public class DiscoveryTests : IDisposable
{
    private readonly string _repo = Path.Combine(Path.GetTempPath(), "azdo-disc-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("Xuất báo cáo doanh thu ra Excel", "xuat-bao-cao-doanh-thu-ra-excel")]
    [InlineData("  Đăng nhập / SSO!! ", "dang-nhap-sso")]
    public void Slugify_ProducesSafeFolderName(string idea, string expected) =>
        Assert.Equal(expected, DiscoveryPaths.Slugify(idea));

    [Fact]
    public void Slugify_RejectsTextWithoutLetters() =>
        Assert.Throws<ArgumentException>(() => DiscoveryPaths.Slugify("!!!"));

    [Fact]
    public async Task Build_RequiresApprovedSpecUnlessForced()
    {
        var p = new DiscoveryPaths(_repo, "export");
        Directory.CreateDirectory(p.SystemDir);
        Directory.CreateDirectory(p.FeatureDir);
        File.WriteAllText(p.Flows, "x");
        File.WriteAllText(p.UiConventions, "x");
        File.WriteAllText(p.Spec, $"{DiscoveryPaths.DraftLine}\nbody");
        var o = new DiscoveryOptions(_repo, "none");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Discovery.BuildAsync(p, o));

        File.WriteAllText(p.Spec, $"{DiscoveryPaths.ApprovedLine}\nbody");
        Assert.True(DiscoveryPaths.IsApproved(p.Spec));
    }

    [Fact]
    public void McpConfig_AddsFigmaOnlyWhenRequested()
    {
        Assert.DoesNotContain("figma", BrowserSession.BuildMcpConfig("p.json", false));
        Assert.Contains("https://mcp.figma.com/mcp", BrowserSession.BuildMcpConfig("p.json", false, includeFigma: true));
    }

    public void Dispose()
    {
        if (Directory.Exists(_repo))
            Directory.Delete(_repo, recursive: true);
    }
}
