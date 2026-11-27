using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Azdo.WorkItems;

namespace Azdo.WorkItems.Tests;

public sealed class ReviewPosterTests : IDisposable
{
    private const string Org = "https://dev.azure.com/sample";
    private readonly string _repo = Path.Combine(Path.GetTempPath(), "azdo-post-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task PreviewOrdersEvidence_ThenPostAndCleanupLeaveOtherRunsAndUnpublishedFiles()
    {
        var paths = CreateRun();
        var old = CreateRun();
        using var server = new FakeServer();
        using var http = new HttpClient(server);
        var client = new AzdoClient(http, new StubAuth(), Org);

        var preview = ReviewPoster.Preview(paths, Org);
        Assert.True(preview.IndexOf("Bước 2:", StringComparison.Ordinal) < preview.IndexOf("Bước 10:", StringComparison.Ordinal));
        Assert.DoesNotContain("review.md", preview);
        Assert.DoesNotContain("unselected.png", preview);
        Assert.Equal(0, server.Uploads);

        var post = await ReviewPoster.PostAsync(client, paths, cleanLocal: false);
        Assert.Equal(4, post.Attachments);
        Assert.Equal(72, post.CommentId);
        Assert.Equal(0, post.FilesRemoved);
        Assert.True(File.Exists(paths.TestReport));
        Assert.Contains("A &lt; B", server.CommentText);
        Assert.Equal(4, server.Links.Count);

        var cleanup = await ReviewPoster.PostAsync(client, paths, cleanLocal: true);
        Assert.Equal(4, cleanup.FilesRemoved);
        Assert.Equal(4, server.Uploads);
        Assert.Equal(1, server.Comments);
        Assert.False(File.Exists(paths.TestReport));
        Assert.False(File.Exists(Path.Combine(paths.Evidence, "step-2-before.png")));
        Assert.False(File.Exists(Path.Combine(paths.Evidence, "recording.webm")));
        Assert.True(File.Exists(Path.Combine(paths.Evidence, "unselected.png")));
        Assert.True(File.Exists(paths.Review));
        Assert.True(File.Exists(old.TestReport));
    }

    [Fact]
    public async Task CleanupRefusesWhenLinkVanishedAndKeepsLocalFiles()
    {
        var paths = CreateRun();
        using var server = new FakeServer();
        using var http = new HttpClient(server);
        var client = new AzdoClient(http, new StubAuth(), Org);
        await ReviewPoster.PostAsync(client, paths, cleanLocal: false);
        server.Links.RemoveAt(0);

        await Assert.ThrowsAsync<InvalidOperationException>(() => ReviewPoster.PostAsync(client, paths, cleanLocal: true));

        Assert.True(File.Exists(paths.TestReport));
        Assert.True(File.Exists(Path.Combine(paths.Evidence, "step-2-before.png")));
        Assert.Equal(1, server.Comments);
    }

    [Fact]
    public async Task CleanupReusesReceiptWhenAzureDevOpsRewritesAttachmentUrls()
    {
        var paths = CreateRun();
        using var server = new FakeServer { RewriteAttachmentUrls = true };
        using var http = new HttpClient(server);
        var client = new AzdoClient(http, new StubAuth(), Org);

        await ReviewPoster.PostAsync(client, paths, cleanLocal: false);
        var cleanup = await ReviewPoster.PostAsync(client, paths, cleanLocal: true);

        Assert.Equal(4, cleanup.FilesRemoved);
        Assert.Equal(1, server.Comments);
        Assert.Equal(4, server.Uploads);
        Assert.False(File.Exists(paths.TestReport));
    }

    [Fact]
    public async Task OversizedVideoIsCompressedUploadedAndCleanedWithItsOriginal()
    {
        var paths = CreateRunWithOversizedVideo();
        using var server = new FakeServer();
        using var http = new HttpClient(server);
        var client = new AzdoClient(http, new StubAuth(), Org);
        var compressor = new FakeCompressor(succeeds: true);

        var post = await ReviewPoster.PostAsync(client, paths, cleanLocal: true, compressor: compressor);

        Assert.Equal(4, post.Attachments);
        Assert.Equal(4, server.Uploads);
        Assert.Equal(1, compressor.Calls);
        Assert.Contains("đã nén từ 60 MB", WebUtility.HtmlDecode(server.CommentText));
        Assert.Equal(5, post.FilesRemoved);
        Assert.False(File.Exists(Path.Combine(paths.Evidence, "big.webm")));
        Assert.False(File.Exists(Path.Combine(paths.Evidence, "big.compressed.webm")));
    }

    [Fact]
    public async Task OversizedVideoThatCannotBeCompressedIsNotedAndKept()
    {
        var paths = CreateRunWithOversizedVideo();
        using var server = new FakeServer();
        using var http = new HttpClient(server);
        var client = new AzdoClient(http, new StubAuth(), Org);

        var post = await ReviewPoster.PostAsync(client, paths, cleanLocal: true, compressor: new FakeCompressor(succeeds: false));

        Assert.Equal(3, post.Attachments);
        Assert.Contains("không nén được", WebUtility.HtmlDecode(server.CommentText));
        Assert.True(File.Exists(Path.Combine(paths.Evidence, "big.webm")));
    }

    private WorkspacePaths CreateRunWithOversizedVideo()
    {
        var paths = CreateRun();
        File.Delete(Path.Combine(paths.Evidence, "recording.webm"));
        using var big = File.Create(Path.Combine(paths.Evidence, "big.webm"));
        big.SetLength(60L * 1024 * 1024);
        return paths;
    }

    private sealed class FakeCompressor(bool succeeds) : IVideoCompressor
    {
        public int Calls { get; private set; }

        public bool TryCompress(string source, string target, long maxBytes)
        {
            Calls++;
            if (succeeds)
                File.WriteAllBytes(target, [1, 2, 3]);
            return succeeds;
        }
    }

    [Theory]
    [InlineData("https://dev.azure.com/other/_apis/wit/attachments/")]
    [InlineData("https://dev.azure.com/sample/_apis/wit/workitems/")]
    [InlineData(null)]
    public async Task CleanupKeepsFilesWhenCommentDoesNotLinkToAnAttachment(string? replacement)
    {
        var paths = CreateRun();
        using var server = new FakeServer();
        using var http = new HttpClient(server);
        var client = new AzdoClient(http, new StubAuth(), Org);
        await ReviewPoster.PostAsync(client, paths, cleanLocal: false);
        var prefix = $"{Org}/_apis/wit/attachments/";
        server.CommentText = replacement is null
            ? server.CommentText!.Replace("href=", "title=")
            : server.CommentText!.Replace(prefix, replacement);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ReviewPoster.PostAsync(client, paths, cleanLocal: true));

        Assert.Contains("link in comment #72", error.Message);
        Assert.True(File.Exists(paths.TestReport));
        Assert.True(File.Exists(Path.Combine(paths.Evidence, "step-2-before.png")));
        Assert.Equal(1, server.Comments);
    }

    [Fact]
    public async Task RetryAfterLostCommentResponseResumesWithoutDuplicatingOrLosingEvidence()
    {
        var paths = CreateRun();
        using var server = new FakeServer { LoseFirstCommentResponse = true };
        using var http = new HttpClient(server);
        var client = new AzdoClient(http, new StubAuth(), Org);

        await Assert.ThrowsAsync<HttpRequestException>(() => ReviewPoster.PostAsync(client, paths, cleanLocal: true));
        Assert.True(File.Exists(paths.TestReport));
        var post = await ReviewPoster.PostAsync(client, paths, cleanLocal: true);

        Assert.Equal(72, post.CommentId);
        Assert.Equal(4, post.FilesRemoved);
        Assert.Equal(1, server.Comments);
        Assert.Equal(4, server.Uploads);
    }

    private WorkspacePaths CreateRun()
    {
        var run = new WorkspacePaths(_repo, 15).CreateRun();
        File.WriteAllText(run.TestReport, "Result: PASS\nSummary: A < B\nNot tested: none\nTest data: reset\n");
        File.WriteAllText(run.Review, "Private local diff");
        foreach (var name in new[] { "step-10-after.png", "step-2-before.png", "unselected.png", "recording.webm" })
            File.WriteAllBytes(Path.Combine(run.Evidence, name), [1, 2]);
        return run;
    }

    public void Dispose()
    {
        if (Directory.Exists(_repo))
            Directory.Delete(_repo, recursive: true);
    }

    private sealed class StubAuth : AzdoAuthProvider
    {
        public override Task<AuthenticationHeaderValue> GetHeaderAsync(CancellationToken ct = default) =>
            Task.FromResult(new AuthenticationHeaderValue("Bearer", "mock"));
    }

    private sealed class FakeServer : HttpMessageHandler
    {
        public List<string> Links { get; } = [];
        public int Uploads { get; private set; }
        public int Comments { get; private set; }
        public string? CommentText { get; set; }
        public bool LoseFirstCommentResponse { get; init; }
        public bool RewriteAttachmentUrls { get; init; }

        private const string OriginalBase = $"{Org}/_apis/wit/attachments/";
        private const string ScopedBase = "https://sample.visualstudio.com/23456789-1111-2222-3333-0123456789ab/_apis/wit/attachments/";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path.EndsWith("/_apis/wit/workitems/15"))
                return Json(new { fields = new Dictionary<string, string> { ["System.TeamProject"] = "Test" },
                    relations = Links.Select(url => new { rel = "AttachedFile",
                        url = RewriteAttachmentUrls ? url.Replace(OriginalBase, ScopedBase).Split('?')[0] : url }) });
            if (request.Method == HttpMethod.Post && path.EndsWith("/attachments"))
            {
                Uploads++;
                return Json(new { url = $"{OriginalBase}{Guid.NewGuid():D}?fileName=evidence&api-version=7.1" });
            }
            if (request.Method == HttpMethod.Patch)
            {
                var patch = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct));
                Links.Add(patch![0]!["value"]!["url"]!.GetValue<string>());
                return Json(new { id = 15 });
            }
            if (request.Method == HttpMethod.Post && path.EndsWith("/comments"))
            {
                Assert.Contains("format=html", request.RequestUri.Query);
                Assert.Equal(Uploads, Links.Count);
                Comments++;
                CommentText = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!["text"]!.GetValue<string>();
                return LoseFirstCommentResponse && Comments == 1
                    ? new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("lost response") }
                    : Json(new { commentId = 72 });
            }
            if (request.Method == HttpMethod.Get && path.EndsWith("/comments/72"))
                return Json(new { id = 72,
                    text = RewriteAttachmentUrls ? CommentText?.Replace(OriginalBase, ScopedBase) : CommentText,
                    isDeleted = false });
            if (request.Method == HttpMethod.Get && path.EndsWith("/comments"))
                return Json(new { comments = new[] { new { id = 72, text = CommentText } } });
            throw new InvalidOperationException($"Unexpected fake request: {request.Method} {path}");
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }
}
