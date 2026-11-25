using Azdo.WorkItems;

namespace Azdo.WorkItems.Tests;

public class WorkItemReferenceTests
{
    [Fact]
    public void Parse_TaskboardUrl_ReadsWorkItemQueryAndLegacyOrg()
    {
        var url = "https://bitank.visualstudio.com/HYPER%20AI/_sprints/taskboard/HYPER%20AI/HYPER%20AI/2026W47?workitem=3375";

        var result = WorkItemReference.Parse(url);

        Assert.Equal(3375, result.Id);
        Assert.Equal("https://bitank.visualstudio.com", result.OrgUrl);
    }

    [Theory]
    [InlineData("https://dev.azure.com/acme/Proj/_workitems/edit/42", "https://dev.azure.com/acme", 42)]
    [InlineData("https://acme.visualstudio.com/Proj/_workitems/edit/7/", "https://acme.visualstudio.com", 7)]
    [InlineData("https://dev.azure.com/acme/Proj/_boards/board/t/Team/Stories?workitem=9", "https://dev.azure.com/acme", 9)]
    public void Parse_KnownUrlShapes(string url, string org, int id)
    {
        var result = WorkItemReference.Parse(url);

        Assert.Equal(org, result.OrgUrl);
        Assert.Equal(id, result.Id);
    }

    [Fact]
    public void Parse_BareId_HasNoOrg()
    {
        var result = WorkItemReference.Parse("123");

        Assert.Null(result.OrgUrl);
        Assert.Equal(123, result.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("https://example.com/_workitems/edit/5")]
    [InlineData("https://dev.azure.com/acme/Proj/_boards")]
    public void Parse_Invalid_Throws(string input)
    {
        Assert.Throws<ArgumentException>(() => WorkItemReference.Parse(input));
    }
}
