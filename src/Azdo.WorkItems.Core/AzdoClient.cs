using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Azdo.WorkItems;

public class AzdoClient(HttpClient http, AzdoAuthProvider auth, string orgUrl)
{
    private const string ApiVersion = "7.1";
    private const int BatchSize = 200;
    private readonly string _orgUrl = orgUrl.TrimEnd('/');

    public string OrgUrl => _orgUrl;

    public Task<JsonNode> GetWorkItemAsync(int id, CancellationToken ct = default) =>
        GetJsonAsync($"{_orgUrl}/_apis/wit/workitems/{id}?$expand=all&api-version={ApiVersion}", ct);

    public async Task<IReadOnlyList<JsonNode>> GetWorkItemsAsync(
        IEnumerable<int> ids, string[] fields, CancellationToken ct = default)
    {
        var result = new List<JsonNode>();
        foreach (var chunk in ids.Distinct().Chunk(BatchSize))
        {
            var url = $"{_orgUrl}/_apis/wit/workitems?ids={string.Join(',', chunk)}"
                + $"&fields={string.Join(',', fields)}&api-version={ApiVersion}";
            var page = await GetJsonAsync(url, ct);
            result.AddRange(page["value"]!.AsArray().Where(n => n is not null).Select(n => n!));
        }

        return result;
    }

    public async Task<IReadOnlyList<JsonNode>> GetCommentsAsync(
        string project, int id, CancellationToken ct = default)
    {
        var url = $"{_orgUrl}/{Uri.EscapeDataString(project)}/_apis/wit/workItems/{id}/comments"
            + "?order=asc&api-version=7.1-preview.4";
        var page = await GetJsonAsync(url, ct);
        return page["comments"]?.AsArray().Where(n => n is not null).Select(n => n!).ToList() ?? [];
    }

    // One display line per open work item assigned to the caller.
    public async Task<IReadOnlyList<string>> ListAssignedToMeAsync(string? project, CancellationToken ct = default)
    {
        var ids = await QueryAssignedToMeAsync(project, ct);
        if (ids.Count == 0)
        {
            return [];
        }

        var fields = new[] { "System.Title", "System.State", "System.WorkItemType", "System.IterationPath" };
        return (await GetWorkItemsAsync(ids, fields, ct)).Select(item =>
        {
            var f = item["fields"]!;
            return $"{item["id"],6}  {f["System.WorkItemType"],-12} {f["System.State"],-12} "
                + $"{f["System.Title"]}  [{f["System.IterationPath"]}]";
        }).ToList();
    }

    public async Task<IReadOnlyList<int>> QueryAssignedToMeAsync(string? project, CancellationToken ct = default)
    {
        var wiql = "SELECT [System.Id] FROM WorkItems WHERE [System.AssignedTo] = @Me "
            + "AND [System.State] NOT IN ('Closed','Done','Removed') ORDER BY [System.ChangedDate] DESC";
        var scope = string.IsNullOrWhiteSpace(project) ? "" : $"/{Uri.EscapeDataString(project)}";
        using var request = await CreateRequestAsync(
            HttpMethod.Post, $"{_orgUrl}{scope}/_apis/wit/wiql?api-version={ApiVersion}", ct);
        request.Content = JsonContent.Create(new { query = wiql });
        var json = await SendForJsonAsync(request, ct);
        return json["workItems"]!.AsArray().Select(n => n!["id"]!.GetValue<int>()).ToList();
    }

    // visualstudio.com and dev.azure.com URLs of the same organization are equivalent.
    public bool IsOrgUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && TryGetOrgName(uri, out var name)
        && TryGetOrgName(new Uri(_orgUrl), out var own)
        && name.Equals(own, StringComparison.OrdinalIgnoreCase);

    // The token is only ever sent to the configured organization.
    public async Task<byte[]> DownloadAsync(string url, CancellationToken ct = default)
    {
        if (!IsOrgUrl(url))
        {
            throw new InvalidOperationException($"Refusing to send credentials to '{new Uri(url).Host}'.");
        }

        using var request = await CreateRequestAsync(HttpMethod.Get, url, ct);
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    // Write operations below need a credential with 'Work Items (Read & Write)'.
    public async Task<string> UploadAttachmentAsync(string path, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(path);
        using var request = await CreateRequestAsync(HttpMethod.Post,
            $"{_orgUrl}/_apis/wit/attachments?fileName={Uri.EscapeDataString(Path.GetFileName(path))}&api-version={ApiVersion}", ct);
        request.Content = new StreamContent(stream);
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        var json = await SendForJsonAsync(request, ct);
        return json["url"]!.GetValue<string>();
    }

    public async Task LinkAttachmentAsync(int id, string attachmentUrl, string comment, CancellationToken ct = default)
    {
        var patch = new[]
        {
            new
            {
                op = "add",
                path = "/relations/-",
                value = new { rel = "AttachedFile", url = attachmentUrl, attributes = new { comment } },
            },
        };
        using var request = await CreateRequestAsync(
            new HttpMethod("PATCH"), $"{_orgUrl}/_apis/wit/workitems/{id}?api-version={ApiVersion}", ct);
        request.Content = JsonContent.Create(patch, new System.Net.Http.Headers.MediaTypeHeaderValue("application/json-patch+json"));
        await SendForJsonAsync(request, ct);
    }

    public async Task<int> AddCommentAsync(string project, int id, string html, CancellationToken ct = default)
    {
        using var request = await CreateRequestAsync(HttpMethod.Post,
            $"{_orgUrl}/{Uri.EscapeDataString(project)}/_apis/wit/workItems/{id}/comments?format=html&api-version=7.1-preview.4", ct);
        request.Content = JsonContent.Create(new { text = html });
        var json = await SendForJsonAsync(request, ct);
        return CommentId(json) ?? throw new HttpRequestException("Azure DevOps did not return a comment ID.");
    }

    public async Task<int> CreateChildTaskAsync(
        string project, int parentId, int sourceId, string title, string descriptionHtml,
        string? areaPath = null, string? iterationPath = null,
        IReadOnlyDictionary<string, string>? extraFields = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(project);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(parentId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceId);
        var relations = new List<object>
        {
            new
            {
                op = "add",
                path = "/relations/-",
                value = new
                {
                    rel = "System.LinkTypes.Hierarchy-Reverse",
                    url = $"{_orgUrl}/_apis/wit/workItems/{parentId}",
                },
            },
        };
        if (sourceId != parentId)
        {
            relations.Add(new
            {
                op = "add",
                path = "/relations/-",
                value = new
                {
                    rel = "System.LinkTypes.Related",
                    url = $"{_orgUrl}/_apis/wit/workItems/{sourceId}",
                },
            });
        }

        var patch = new List<object>
        {
            new { op = "add", path = "/fields/System.Title", value = title },
            new { op = "add", path = "/fields/System.Description", value = descriptionHtml },
        };
        if (!string.IsNullOrWhiteSpace(areaPath))
            patch.Add(new { op = "add", path = "/fields/System.AreaPath", value = areaPath });
        if (!string.IsNullOrWhiteSpace(iterationPath))
            patch.Add(new { op = "add", path = "/fields/System.IterationPath", value = iterationPath });
        foreach (var (name, value) in extraFields ?? new Dictionary<string, string>())
            patch.Add(new { op = "add", path = $"/fields/{name}", value });
        patch.AddRange(relations);
        using var request = await CreateRequestAsync(
            HttpMethod.Post,
            $"{_orgUrl}/{Uri.EscapeDataString(project)}/_apis/wit/workitems/$Task?api-version={ApiVersion}",
            ct);
        request.Content = JsonContent.Create(patch,
            new System.Net.Http.Headers.MediaTypeHeaderValue("application/json-patch+json"));
        var created = await SendForJsonAsync(request, ct);
        return created["id"]?.GetValue<int>() is > 0 and var id
            ? id
            : throw new HttpRequestException("Azure DevOps did not return the created task ID.");
    }

    public async Task LinkPredecessorAsync(int successorId, int predecessorId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(successorId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(predecessorId);
        if (successorId == predecessorId)
            throw new ArgumentException("A work item cannot be its own predecessor.", nameof(predecessorId));

        var successor = await GetWorkItemAsync(successorId, ct);
        var relations = successor["relations"]?.AsArray() ?? [];
        if (relations.Any(relation =>
                relation?["rel"]?.GetValue<string>() == "System.LinkTypes.Dependency-Reverse" &&
                RelationTargets(relation?["url"]?.ToString(), predecessorId)))
            return;

        var patch = new[]
        {
            new
            {
                op = "add",
                path = "/relations/-",
                value = new
                {
                    rel = "System.LinkTypes.Dependency-Reverse",
                    url = $"{_orgUrl}/_apis/wit/workItems/{predecessorId}",
                },
            },
        };
        using var request = await CreateRequestAsync(
            new HttpMethod("PATCH"), $"{_orgUrl}/_apis/wit/workitems/{successorId}?api-version={ApiVersion}", ct);
        request.Content = JsonContent.Create(patch,
            new System.Net.Http.Headers.MediaTypeHeaderValue("application/json-patch+json"));
        await SendForJsonAsync(request, ct);
    }

    private static bool RelationTargets(string? url, int id) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        int.TryParse(uri.Segments.LastOrDefault()?.Trim('/'), out var linkedId) &&
        linkedId == id;

    internal static int? CommentId(JsonNode comment) =>
        (comment["id"] ?? comment["commentId"])?.GetValue<int>() is int id && id > 0 ? id : null;

    public Task<JsonNode> GetCommentAsync(string project, int id, int commentId, CancellationToken ct = default) =>
        GetJsonAsync($"{_orgUrl}/{Uri.EscapeDataString(project)}/_apis/wit/workItems/{id}/comments/{commentId}?api-version=7.1-preview.4", ct);

    public async Task<int?> FindCommentAsync(string project, int id, string marker, CancellationToken ct = default)
    {
        var url = $"{_orgUrl}/{Uri.EscapeDataString(project)}/_apis/wit/workItems/{id}/comments?order=desc&$top=100&api-version=7.1-preview.4";
        var seenTokens = new HashSet<string>();
        string? token = null;
        do
        {
            var page = await GetJsonAsync(token is null ? url : $"{url}&continuationToken={Uri.EscapeDataString(token)}", ct);
            foreach (var comment in page["comments"]?.AsArray() ?? [])
                if (comment?["isDeleted"]?.GetValue<bool>() != true &&
                    comment?["text"]?.GetValue<string>().Contains(marker, StringComparison.Ordinal) == true)
                    return CommentId(comment) ?? throw new HttpRequestException("Azure DevOps did not return a comment ID.");
            token = page["continuationToken"]?.ToString();
            if (!string.IsNullOrEmpty(token) && !seenTokens.Add(token))
                throw new HttpRequestException("Azure DevOps repeated a comments continuation token.");
        } while (!string.IsNullOrEmpty(token));
        return null;
    }

    private async Task<JsonNode> GetJsonAsync(string url, CancellationToken ct)
    {
        using var request = await CreateRequestAsync(HttpMethod.Get, url, ct);
        return await SendForJsonAsync(request, ct);
    }

    private async Task<JsonNode> SendForJsonAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        try
        {
            return JsonNode.Parse(body)!;
        }
        catch (System.Text.Json.JsonException)
        {
            throw new HttpRequestException(
                "Azure DevOps returned a non-JSON response (usually a sign-in page): the credential is invalid or expired.");
        }
    }

    private async Task<HttpRequestMessage> CreateRequestAsync(HttpMethod method, string url, CancellationToken ct)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = await auth.GetHeaderAsync(ct);
        return request;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var hint = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => " Credentials were rejected or expired (a sign-in page redirect also means this).",
            HttpStatusCode.Forbidden => " The credential lacks the required permission (reads need Work Items Read; creating tasks needs Work Items Read & Write).",
            HttpStatusCode.NotFound => " Work item or project not found, or no access to it.",
            _ => "",
        };
        var body = await response.Content.ReadAsStringAsync(ct);
        throw new HttpRequestException(
            $"Azure DevOps returned {(int)response.StatusCode} {response.StatusCode}.{hint} {Truncate(body)}");
    }

    private static bool TryGetOrgName(Uri uri, out string name)
    {
        name = "";
        if (uri.Host.EndsWith(".visualstudio.com", StringComparison.OrdinalIgnoreCase))
        {
            name = uri.Host[..uri.Host.IndexOf('.')];
        }
        else if (uri.Host.Equals("dev.azure.com", StringComparison.OrdinalIgnoreCase))
        {
            name = uri.Segments.Skip(1).FirstOrDefault()?.Trim('/') ?? "";
        }

        return name.Length > 0;
    }

    private static string Truncate(string value) => value.Length <= 300 ? value : value[..300];
}
