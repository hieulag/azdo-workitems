using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Azdo.WorkItems;

namespace Azdo.WorkItems.Tests;

public sealed class ProjectPlanningTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "azdo-planning-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Scan_InventoriesSourceAndSkipsGeneratedDependenciesAndSecrets()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src", "Web"));
        Directory.CreateDirectory(Path.Combine(_root, "node_modules", "pkg"));
        Directory.CreateDirectory(Path.Combine(_root, "docs", "project-structure"));
        File.WriteAllText(Path.Combine(_root, "src", "Web", "Page.tsx"), "export const Page = 1;");
        File.WriteAllText(Path.Combine(_root, "src", "Web", "appsettings.Development.json"), "{\"token\":\"secret\"}");
        File.WriteAllText(Path.Combine(_root, "src", "Web", "Generated.g.cs"), "generated");
        File.WriteAllText(Path.Combine(_root, "node_modules", "pkg", "index.js"), "ignored");
        File.WriteAllText(Path.Combine(_root, "docs", "project-structure", "README.md"), "generated docs");

        var inventory = ProjectStructure.Scan(_root);

        Assert.Contains(inventory.Files, file => file.Path == "src/Web/Page.tsx" && file.Category == "Frontend");
        Assert.DoesNotContain(inventory.Files, file => file.Path.Contains("node_modules", StringComparison.Ordinal));
        Assert.DoesNotContain(inventory.Files, file => file.Path.Contains("project-structure", StringComparison.Ordinal));
        Assert.Contains(inventory.Skipped, file => file.Contains("appsettings.Development.json", StringComparison.Ordinal));
        Assert.Contains(inventory.Skipped, file => file.Contains("Generated.g.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_RequiresDraftPlanAndRejectsDependencyCycles()
    {
        var plan = new DecompositionPlan(42, "Draft",
        [
            new DecomposedTask("T01", "Build endpoint", "Implement endpoint", ["Returns expected response"], ["T02"], ["src/api.cs"]),
            new DecomposedTask("T02", "Add data model", "Implement model", ["Persists valid data"], ["T01"], ["src/model.cs"]),
        ]);

        Assert.Throws<InvalidDataException>(() => WorkItemDecomposition.Validate(plan, 42, requireApproval: false));
        Assert.Throws<InvalidOperationException>(() => WorkItemDecomposition.Validate(plan with { Tasks = [plan.Tasks[0] with { DependsOn = [] }] }, 42, requireApproval: true));
    }

    [Fact]
    public void SuggestFixPrompt_IsReadOnlyAndListsStructureDocs()
    {
        var prompt = SuggestFixPrompt.Build(7, "wi.md", "att.md", ["docs/project-structure/README.md"], "out/suggestion.md", "English");

        Assert.Contains("READ-ONLY", prompt);
        Assert.Contains("`docs/project-structure/README.md`", prompt);
        Assert.Contains("only file you may write is `out/suggestion.md`", prompt);
    }

    [Fact]
    public void RestrictedAgentCommand_DoesNotGrantShellAndScopesWrites()
    {
        var output = Path.Combine(_root, "docs", "project-structure");
        var command = AgentRunner.BuildRestricted("copilot", "prompt.md", output, null, _root);
        var args = string.Join(" ", command.Arguments);

        Assert.Contains("--available-tools=view,glob,grep,create,edit,apply_patch,write", args);
        Assert.Contains("--allow-tool=write(", args);
        Assert.Contains("docs/project-structure/**", args);
        Assert.DoesNotContain("--allow-all-tools", args);
        Assert.DoesNotContain("shell,", args);
        var claudeArgs = string.Join(" ",
            AgentRunner.BuildRestricted("claude", "prompt.md", output, null, _root).Arguments);
        Assert.Contains("Read(./**),Glob(./**),Grep(./**),Write(docs/project-structure/**)", claudeArgs);
        Assert.DoesNotContain("Bash", claudeArgs);
        Assert.Throws<InvalidOperationException>(() => AgentRunner.BuildRestricted("custom command", "prompt.md", output, null, _root));
        Assert.Throws<ArgumentException>(() => AgentRunner.BuildRestricted(
            "copilot", "prompt.md", Path.GetFullPath(Path.Combine(_root, "..", "outside")), null, _root));
    }

    [Fact]
    public async Task CreateChildTask_UsesPatchAndLinksParentAndSource()
    {
        HttpMethod? capturedMethod = null;
        string? capturedUri = null;
        string? capturedContentType = null;
        string? capturedBody = null;
        var handler = new CaptureHandler(request =>
        {
            capturedMethod = request.Method;
            capturedUri = request.RequestUri!.AbsoluteUri;
            capturedContentType = request.Content!.Headers.ContentType!.MediaType;
            capturedBody = request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent("{\"id\":123}", Encoding.UTF8, "application/json"),
            };
        });
        var client = new AzdoClient(new HttpClient(handler), new TestAuthProvider(), "https://dev.azure.com/org");

        var id = await client.CreateChildTaskAsync("Project Name", 10, 42, "A task", "<p>Body</p>", "Area", "Sprint",
            new Dictionary<string, string> { ["Custom.DEV"] = "dev@example.com" });

        Assert.Equal(123, id);
        Assert.Equal(HttpMethod.Post, capturedMethod);
        Assert.Contains("/Project%20Name/_apis/wit/workitems/$Task", capturedUri);
        Assert.Equal("application/json-patch+json", capturedContentType);
        using var patch = JsonDocument.Parse(capturedBody!);
        var operations = patch.RootElement.EnumerateArray().ToArray();
        Assert.Contains(operations, op => op.GetProperty("path").GetString() == "/relations/-" &&
            op.GetProperty("value").GetProperty("rel").GetString() == "System.LinkTypes.Hierarchy-Reverse" &&
            op.GetProperty("value").GetProperty("url").GetString()!.EndsWith("/10", StringComparison.Ordinal));
        Assert.Contains(operations, op => op.GetProperty("path").GetString() == "/relations/-" &&
            op.GetProperty("value").GetProperty("rel").GetString() == "System.LinkTypes.Related" &&
            op.GetProperty("value").GetProperty("url").GetString()!.EndsWith("/42", StringComparison.Ordinal));
        Assert.Contains(operations, op => op.GetProperty("path").GetString() == "/fields/System.AreaPath" &&
            op.GetProperty("value").GetString() == "Area");
        Assert.Contains(operations, op => op.GetProperty("path").GetString() == "/fields/System.IterationPath" &&
            op.GetProperty("value").GetString() == "Sprint");
        Assert.Contains(operations, op => op.GetProperty("path").GetString() == "/fields/Custom.DEV" &&
            op.GetProperty("value").GetString() == "dev@example.com");
    }

    [Fact]
    public async Task ApprovedPlan_CreatesTasksOnceAndWritesReceiptForRetry()
    {
        Directory.CreateDirectory(_root);
        var planPath = Path.Combine(_root, "tasks.json");
        var receiptPath = Path.Combine(_root, "receipt.json");
        var plan = new DecompositionPlan(42, "Approved",
        [
            new DecomposedTask("T01", "Add endpoint", "Implement endpoint", ["Returns expected response"], [], ["src/api.cs"]),
        ]);
        await File.WriteAllTextAsync(planPath, JsonSerializer.Serialize(plan));
        var createCount = 0;
        var handler = new CaptureHandler(request =>
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/42", StringComparison.Ordinal))
                return Json("{\"id\":42,\"fields\":{\"System.TeamProject\":\"Project\",\"System.WorkItemType\":\"Bug\"}}");
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/99", StringComparison.Ordinal))
                return Json("{\"id\":99,\"fields\":{\"System.TeamProject\":\"Project\",\"System.WorkItemType\":\"User Story\"}}");
            if (request.Method == HttpMethod.Post)
            {
                createCount++;
                return new HttpResponseMessage(HttpStatusCode.Created)
                {
                    Content = new StringContent("{\"id\":123}", Encoding.UTF8, "application/json"),
                };
            }
            throw new InvalidOperationException($"Unexpected request: {request.Method} {request.RequestUri}");
        });
        var client = new AzdoClient(new HttpClient(handler), new TestAuthProvider(), "https://dev.azure.com/org");

        var first = await WorkItemDecomposition.CreateTasksAsync(client, 42, 99, receiptPath, planPath);
        var retry = await WorkItemDecomposition.CreateTasksAsync(client, 42, 99, receiptPath, planPath);

        Assert.Equal(1, createCount);
        Assert.Equal(123, Assert.Single(first).WorkItemId);
        Assert.Equal(123, Assert.Single(retry).WorkItemId);
        Assert.True(File.Exists(receiptPath));
    }

    [Fact]
    public async Task PreparedDecomposition_ValidatesAndWritesDraftReadme()
    {
        Directory.CreateDirectory(_root);
        var paths = new DecompositionPaths(_root, 7);
        Directory.CreateDirectory(paths.Directory);
        File.WriteAllText(paths.Plan, JsonSerializer.Serialize(new DecompositionPlan(7, "Draft",
        [
            new DecomposedTask("T1", "Task", "Description", ["Done"], [], ["src/a.cs"]),
        ])));
        File.WriteAllText(paths.SourceReview, "# Review\ncovered");

        var plan = await WorkItemDecompositionWorkflow.CompletePlanAsync(
            new PreparedDecomposition(paths, 7));

        Assert.Equal("Draft", plan.Status);
        Assert.Contains("T1", File.ReadAllText(paths.Readme));
    }

    [Fact]
    public void PreparedSuggestion_OnlyCompletesAfterSuggestionChanges()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "suggestion.md");
        var prepared = new PreparedSuggestion(path, "prompt.md", "");
        Assert.False(SuggestFixWorkflow.Complete(prepared));
        File.WriteAllText(path, "analysis");
        Assert.True(SuggestFixWorkflow.Complete(prepared));
    }

    [Fact]
    public async Task LinkPredecessor_IsIdempotentWhenRelationAlreadyExists()
    {
        var linked = false;
        var patchCount = 0;
        string? patchBody = null;
        var handler = new CaptureHandler(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                var relations = linked
                    ? "[{\"rel\":\"System.LinkTypes.Dependency-Reverse\",\"url\":\"https://dev.azure.com/org/_apis/wit/workItems/42\"}]"
                    : "[]";
                return Json($"{{\"id\":99,\"relations\":{relations}}}");
            }

            patchCount++;
            patchBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            linked = true;
            return Json("{\"id\":99}");
        });
        var client = new AzdoClient(new HttpClient(handler), new TestAuthProvider(), "https://dev.azure.com/org");

        await client.LinkPredecessorAsync(99, 42);
        await client.LinkPredecessorAsync(99, 42);

        Assert.Equal(1, patchCount);
        using var patch = JsonDocument.Parse(patchBody!);
        var relation = Assert.Single(patch.RootElement.EnumerateArray());
        Assert.Equal("System.LinkTypes.Dependency-Reverse", relation.GetProperty("value").GetProperty("rel").GetString());
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private sealed class CaptureHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(content, Encoding.UTF8, "application/json"),
    };

    private sealed class TestAuthProvider : AzdoAuthProvider
    {
        public override Task<AuthenticationHeaderValue> GetHeaderAsync(CancellationToken ct = default) =>
            Task.FromResult(new AuthenticationHeaderValue("Bearer", "test"));
    }
}
