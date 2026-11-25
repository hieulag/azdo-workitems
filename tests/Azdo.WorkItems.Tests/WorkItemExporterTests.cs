using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Azdo.WorkItems;

namespace Azdo.WorkItems.Tests;

public class WorkItemExporterTests : IDisposable
{
    private const string Org = "https://bitank.visualstudio.com";
    private const string ImageUrl = "https://dev.azure.com/bitank/_apis/wit/attachments/abc?fileName=shot.png";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "azdo-wi-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Export_WritesMarkdownWithSectionsLinksCommentsAndLocalImages()
    {
        var handler = new FakeHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/_apis/wit/workitems/3375" => Json(WorkItemJson),
            "/_apis/wit/workitems" => Json(
                """{"value":[{"id":3300,"fields":{"System.Title":"Parent story","System.State":"Active","System.WorkItemType":"User Story"}}]}"""),
            "/HYPER%20AI/_apis/wit/workItems/3375/comments" => Json(
                """{"comments":[{"text":"<p>Please check <b>this</b></p>","createdBy":{"displayName":"Bob"},"createdDate":"2026-11-20T10:00:00Z"}]}"""),
            "/bitank/_apis/wit/attachments/abc" => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3]),
            },
            var other => throw new InvalidOperationException("Unexpected " + other),
        });
        var client = new AzdoClient(new HttpClient(handler), new StubAuth(), Org);

        var export = await new WorkItemExporter(client).ExportAsync(3375, _dir);

        Assert.Contains("# [Task 3375] Fix login", export.Markdown);
        Assert.Contains("## Description", export.Markdown);
        Assert.Contains("Do the thing", export.Markdown);
        Assert.Contains("## Acceptance Criteria", export.Markdown);
        Assert.Contains("Parent: #3300 [User Story] Parent story (Active)", export.Markdown);
        Assert.Contains("Bob", export.Markdown);
        Assert.Contains("**this**", export.Markdown);
        Assert.Contains("(3375/shot.png)", export.Markdown);
        Assert.True(File.Exists(Path.Combine(_dir, "3375", "shot.png")));
        Assert.True(File.Exists(export.MarkdownPath));
        Assert.All(handler.AuthHeaders, h => Assert.Equal("Basic", h?.Scheme));
    }

    [Fact]
    public async Task Download_ForeignHost_IsRefusedBeforeAnyRequest()
    {
        var handler = new FakeHandler(_ => throw new InvalidOperationException("must not be called"));
        var client = new AzdoClient(new HttpClient(handler), new StubAuth(), Org);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.DownloadAsync("https://evil.example.com/x.png"));
        Assert.Empty(handler.AuthHeaders);
    }

    [Fact]
    public async Task Unauthorized_ProducesActionableMessage()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent(""),
        });
        var client = new AzdoClient(new HttpClient(handler), new StubAuth(), Org);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetWorkItemAsync(1));

        Assert.Contains("401", ex.Message);
        Assert.Contains("expired", ex.Message);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private const string WorkItemJson = $$"""
        {
          "id": 3375,
          "fields": {
            "System.TeamProject": "HYPER AI",
            "System.WorkItemType": "Task",
            "System.Title": "Fix login",
            "System.State": "Active",
            "System.AssignedTo": {"displayName": "Me"},
            "System.IterationPath": "HYPER AI\\2026W47",
            "System.Description": "<div>Do the thing<img src=\"{{ImageUrl}}\"></div>",
            "Microsoft.VSTS.Common.AcceptanceCriteria": "<ul><li>Works</li></ul>"
          },
          "relations": [
            {"rel": "System.LinkTypes.Hierarchy-Reverse", "url": "https://bitank.visualstudio.com/_apis/wit/workItems/3300"}
          ]
        }
        """;

    private class StubAuth : AzdoAuthProvider
    {
        public override Task<AuthenticationHeaderValue> GetHeaderAsync(CancellationToken ct = default) =>
            Task.FromResult(new AuthenticationHeaderValue("Basic", "x"));
    }

    private class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<AuthenticationHeaderValue?> AuthHeaders { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            AuthHeaders.Add(request.Headers.Authorization);
            return Task.FromResult(respond(request));
        }
    }
}
