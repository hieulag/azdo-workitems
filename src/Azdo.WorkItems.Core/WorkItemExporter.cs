using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Web;

namespace Azdo.WorkItems;

public record WorkItemExport(int Id, string MarkdownPath, string Markdown);

public partial class WorkItemExporter(AzdoClient client)
{
    private static readonly string[] LinkFields = ["System.Title", "System.State", "System.WorkItemType"];

    public async Task<WorkItemExport> ExportAsync(int id, string outputDir, CancellationToken ct = default)
    {
        var workItem = await client.GetWorkItemAsync(id, ct);
        var fields = workItem["fields"]!.AsObject();
        var project = Text(fields["System.TeamProject"]) ?? "";

        var assetsDir = Path.Combine(outputDir, id.ToString());
        var assetsRelative = id.ToString();
        var images = new ImageLocalizer(client, assetsDir, assetsRelative);

        var relations = workItem["relations"]?.AsArray().Where(n => n is not null).Select(n => n!).ToList() ?? [];
        var content = new WorkItemContent(
            id,
            $"{client.OrgUrl}/{Uri.EscapeDataString(project)}/_workitems/edit/{id}",
            Text(fields["System.WorkItemType"]) ?? "Work item",
            Text(fields["System.Title"]) ?? "",
            Text(fields["System.State"]) ?? "",
            Text(fields["System.AssignedTo"]),
            Text(fields["System.IterationPath"]),
            Text(fields["System.AreaPath"]),
            Text(fields["System.Tags"]),
            await ToMarkdownAsync(fields["System.Description"], images, ct),
            await ToMarkdownAsync(fields["Microsoft.VSTS.Common.AcceptanceCriteria"], images, ct),
            await ToMarkdownAsync(fields["Microsoft.VSTS.TCM.ReproSteps"], images, ct),
            await GetLinksAsync(relations, ct),
            await DownloadAttachmentsAsync(relations, images, ct),
            await GetCommentsAsync(project, id, images, ct));

        var markdown = WorkItemMarkdownRenderer.Render(content);
        Directory.CreateDirectory(outputDir);
        var path = Path.GetFullPath(Path.Combine(outputDir, $"{id}.md"));
        await File.WriteAllTextAsync(path, markdown, ct);
        return new WorkItemExport(id, path, markdown);
    }

    private async Task<IReadOnlyList<CommentItem>> GetCommentsAsync(
        string project, int id, ImageLocalizer images, CancellationToken ct)
    {
        if (project.Length == 0)
        {
            return [];
        }

        var result = new List<CommentItem>();
        foreach (var comment in await client.GetCommentsAsync(project, id, ct))
        {
            var markdown = await ToMarkdownAsync(comment["text"], images, ct) ?? "";
            DateTimeOffset.TryParse(Text(comment["createdDate"]), out var date);
            result.Add(new CommentItem(
                Text(comment["createdBy"]) ?? "Unknown",
                date == default ? null : date,
                markdown));
        }

        return result;
    }

    private async Task<IReadOnlyList<LinkedItem>> GetLinksAsync(List<JsonNode> relations, CancellationToken ct)
    {
        var linked = relations
            .Select(r => (Rel: Text(r["rel"]) ?? "", Id: TrailingId(Text(r["url"]))))
            .Where(r => r.Id is not null && r.Rel.StartsWith("System.LinkTypes.", StringComparison.Ordinal))
            .Select(r => (r.Rel, Id: r.Id!.Value))
            .ToList();
        if (linked.Count == 0)
        {
            return [];
        }

        var details = (await client.GetWorkItemsAsync(linked.Select(l => l.Id), LinkFields, ct))
            .ToDictionary(n => n["id"]!.GetValue<int>());
        return linked
            .Where(l => details.ContainsKey(l.Id))
            .Select(l =>
            {
                var f = details[l.Id]["fields"]!;
                return new LinkedItem(
                    RelationName(l.Rel), l.Id, Text(f["System.Title"]) ?? "",
                    Text(f["System.State"]) ?? "", Text(f["System.WorkItemType"]) ?? "");
            })
            .ToList();
    }

    private static async Task<IReadOnlyList<string>> DownloadAttachmentsAsync(
        List<JsonNode> relations, ImageLocalizer images, CancellationToken ct)
    {
        var result = new List<string>();
        foreach (var relation in relations.Where(r => Text(r["rel"]) == "AttachedFile"))
        {
            var url = Text(relation["url"]);
            var name = Text(relation["attributes"]?["name"]) ?? "attachment";
            if (url is not null)
            {
                result.Add(await images.SaveAsync(url, name, ct));
            }
        }

        return result;
    }

    private static async Task<string?> ToMarkdownAsync(JsonNode? html, ImageLocalizer images, CancellationToken ct)
    {
        var value = Text(html);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var localized = await images.LocalizeAsync(value, ct);
#pragma warning disable CS0618 // ReverseMarkdown 6.3 still exposes these as the working options
        var config = new ReverseMarkdown.Config
        {
            UnknownTags = ReverseMarkdown.Config.UnknownTagsOption.Bypass,
            GithubFlavored = true,
            RemoveComments = true,
        };
#pragma warning restore CS0618
        return WebUtility.HtmlDecode(new ReverseMarkdown.Converter(config).Convert(localized).Trim());
    }

    // Identity fields come back as objects with displayName; everything else is a plain value.
    private static string? Text(JsonNode? node) => node switch
    {
        null => null,
        JsonObject obj => obj["displayName"]?.GetValue<string>(),
        _ => node.ToString(),
    };

    private static int? TrailingId(string? url) =>
        url is not null && int.TryParse(url[(url.LastIndexOf('/') + 1)..], out var id) ? id : null;

    private static string RelationName(string rel) => rel switch
    {
        "System.LinkTypes.Hierarchy-Reverse" => "Parent",
        "System.LinkTypes.Hierarchy-Forward" => "Child",
        "System.LinkTypes.Related" => "Related",
        "System.LinkTypes.Dependency-Forward" => "Successor",
        "System.LinkTypes.Dependency-Reverse" => "Predecessor",
        _ => rel.Replace("System.LinkTypes.", ""),
    };

    private partial class ImageLocalizer(AzdoClient client, string directory, string relativePrefix)
    {
        private readonly HashSet<string> _usedNames = new(StringComparer.OrdinalIgnoreCase);

        public async Task<string> LocalizeAsync(string html, CancellationToken ct)
        {
            foreach (var src in ImageSource().Matches(html).Select(m => HttpUtility.HtmlDecode(m.Groups[1].Value)).Distinct())
            {
                if (!client.IsOrgUrl(src))
                {
                    continue;
                }

                var name = HttpUtility.ParseQueryString(new Uri(src).Query)["fileName"]
                    ?? Path.GetFileName(new Uri(src).AbsolutePath);
                var local = await SaveAsync(src, name, ct);
                html = html.Replace(src, local).Replace(HttpUtility.HtmlEncode(src), local);
            }

            return html;
        }

        public async Task<string> SaveAsync(string url, string fileName, CancellationToken ct)
        {
            var safe = string.Concat(fileName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var name = safe;
            for (var n = 2; !_usedNames.Add(name); n++)
            {
                name = $"{Path.GetFileNameWithoutExtension(safe)}-{n}{Path.GetExtension(safe)}";
            }

            Directory.CreateDirectory(directory);
            await File.WriteAllBytesAsync(Path.Combine(directory, name), await client.DownloadAsync(url, ct), ct);
            return $"{relativePrefix}/{name}";
        }

        [GeneratedRegex("""<img[^>]*?\ssrc\s*=\s*["']([^"']+)["']""", RegexOptions.IgnoreCase)]
        private static partial Regex ImageSource();
    }
}
