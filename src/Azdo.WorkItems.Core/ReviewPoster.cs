using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Azdo.WorkItems;

public record ReviewPublication(string RunId, int CommentId, int Attachments, int FilesRemoved);

public static class ReviewPoster
{
    public static string Preview(WorkspacePaths paths, string orgUrl)
    {
        var state = Load(paths, orgUrl);
        var files = string.Join(Environment.NewLine, state.Files.Select(f =>
            $"- {f.RelativePath} ({f.Bytes:N0} bytes){(f.Url is null ? "" : " [uploaded]")}"));
        return $"Work item #{paths.Id} ({orgUrl}) | Run: {paths.RunId}\n"
            + (state.CommentId is int id ? $"Already published as comment #{id}.\n" : "")
            + Render(paths, state, html: false) + $"\nAttachments:\n{files}";
    }

    public static async Task<ReviewPublication> PostAsync(
        AzdoClient client, WorkspacePaths paths, bool cleanLocal, CancellationToken ct = default)
    {
        var lockPath = SafePath(paths, "publication.lock");
        using var publicationLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var state = Load(paths, client.OrgUrl);
        Save(paths, state);
        var marker = $"azdo-wi run {paths.RunId}";
        var item = await client.GetWorkItemAsync(paths.Id, ct);
        var project = item["fields"]?["System.TeamProject"]?.GetValue<string>()
            ?? throw new InvalidOperationException("Work item has no project.");

        if (state.CommentId is null)
        {
            foreach (var file in state.Files)
            {
                if (file.Url is null)
                {
                    var path = SafePath(paths, file.RelativePath);
                    EnsureUnchanged(path, file);
                    file.Url = await client.UploadAttachmentAsync(path, ct);
                    ValidateUrl(client, file.Url);
                    Save(paths, state);
                }
                ValidateUrl(client, file.Url);
                if (!IsLinked(item, file.Url))
                    await client.LinkAttachmentAsync(paths.Id, file.Url, marker, ct);
            }

            if (state.CommentAttempted)
                state.CommentId = await client.FindCommentAsync(project, paths.Id, marker, ct);
            if (state.CommentId is null)
            {
                state.CommentAttempted = true;
                Save(paths, state);
                state.CommentId = await client.AddCommentAsync(project, paths.Id, Render(paths, state, html: true), ct);
            }
            Save(paths, state);
        }

        var removed = 0;
        if (cleanLocal)
        {
            var comment = await client.GetCommentAsync(project, paths.Id, state.CommentId.Value, ct);
            item = await client.GetWorkItemAsync(paths.Id, ct);
            var commentText = WebUtility.HtmlDecode(comment["text"]?.GetValue<string>()) ?? "";
            if (AzdoClient.CommentId(comment) != state.CommentId ||
                comment["isDeleted"]?.GetValue<bool>() == true ||
                !commentText.Contains(marker, StringComparison.Ordinal) ||
                state.Files.Any(f => f.Url is null || !client.IsOrgUrl(f.Url) || !IsLinked(item, f.Url) ||
                    !commentText.Contains(f.Url, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Could not verify the remote comment and attachments. Local files were kept.");
            }

            var toDelete = state.Files.Select(f => (File: f, Path: SafePath(paths, f.RelativePath)))
                .Where(f => File.Exists(f.Path)).ToArray();
            foreach (var file in toDelete)
                EnsureUnchanged(file.Path, file.File);
            foreach (var file in toDelete)
            {
                File.Delete(file.Path);
                removed++;
            }
        }

        return new(paths.RunId!, state.CommentId.Value, state.Files.Count, removed);
    }

    private static bool IsLinked(JsonNode item, string url) =>
        item["relations"]?.AsArray().Any(relation => relation?["rel"]?.ToString() == "AttachedFile" &&
            relation["url"]?.ToString().Equals(url, StringComparison.OrdinalIgnoreCase) == true) == true;

    private static void ValidateUrl(AzdoClient client, string url)
    {
        if (!client.IsOrgUrl(url))
            throw new InvalidOperationException("Attachment URL does not belong to the work item's organization.");
    }

    private static PublicationState Load(WorkspacePaths paths, string orgUrl)
    {
        var statePath = SafePath(paths, "publication.json");
        if (File.Exists(statePath))
        {
            var state = JsonSerializer.Deserialize<PublicationState>(File.ReadAllText(statePath))
                ?? throw new InvalidOperationException("Publication receipt is empty.");
            if (state.WorkItemId != paths.Id || state.RunId != paths.RunId ||
                !string.Equals(state.OrgUrl, orgUrl, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"This run is already bound to work item #{state.WorkItemId} at {state.OrgUrl}.");
            return state;
        }

        var report = SafePath(paths, "test-report.md");
        if (!File.Exists(report))
            throw new InvalidOperationException($"No test report for run {paths.RunId}. Nothing was published.");

        var fields = File.ReadLines(report).Take(8).ToArray();
        string Field(string key) => fields
            .FirstOrDefault(line => line.StartsWith(key + ": ", StringComparison.Ordinal))?[(key.Length + 2)..].Trim()
            ?? "";
        var result = Field("Result");
        if (result is not ("PASS" or "FAIL" or "BLOCKED") || Field("Summary").Length == 0 ||
            Field("Not tested").Length == 0 || Field("Test data").Length == 0)
            throw new InvalidOperationException("Test report needs Result (PASS/FAIL/BLOCKED), Summary, Not tested and Test data lines before publication.");

        var evidence = Directory.EnumerateFiles(SafePath(paths, "evidence"), "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        }).ToArray();
        var steps = evidence.Select(path => (Path: path, Number: StepNumber(path)))
            .Where(f => f.Number.HasValue)
            .OrderBy(f => f.Number).ThenBy(f => f.Path, StringComparer.Ordinal)
            .Take(6)
            .Select(f => MakeFile(paths, f.Path, "step", f.Number)).ToList();
        var video = evidence.Where(f => Path.GetExtension(f).ToLowerInvariant() is ".webm" or ".mp4")
            .OrderByDescending(f => new FileInfo(f).Length).ThenBy(f => f, StringComparer.Ordinal).FirstOrDefault();
        if (video is not null)
            steps.Add(MakeFile(paths, video, "video", null));
        steps.Add(MakeFile(paths, report, "report", null));
        return new PublicationState(orgUrl, paths.Id, paths.RunId!, result, Field("Summary"),
            Field("Not tested"), Field("Test data"), steps);
    }

    private static string Render(WorkspacePaths p, PublicationState state, bool html)
    {
        var sb = new StringBuilder();
        string Link(PublicationFile file, string label) => html
            ? $"<a href=\"{WebUtility.HtmlEncode(file.Url)}\">{WebUtility.HtmlEncode(label)}</a>"
            : $"{label} [{file.RelativePath}]";
        void Line(string label, string value) => sb.AppendLine(html
            ? $"<p><strong>{WebUtility.HtmlEncode(label)}</strong> {WebUtility.HtmlEncode(value)}</p>"
            : $"{label} {value}");

        Line($"Kiểm thử #{p.Id}:", state.Result);
        Line("Đã kiểm tra:", state.Summary);
        foreach (var file in state.Files.Where(f => f.Kind == "step"))
        {
            var label = Path.GetFileNameWithoutExtension(file.RelativePath);
            label = label[(label.IndexOf('-', 5) + 1)..].Replace('-', ' ');
            sb.AppendLine(html ? $"<p>Bước {file.Step}: {Link(file, label)}</p>"
                : $"Bước {file.Step}: {Link(file, label)}");
        }
        Line("Chưa kiểm tra:", state.NotTested);
        Line("Dữ liệu test:", state.TestData);
        foreach (var file in state.Files.Where(f => f.Kind != "step"))
        {
            var link = Link(file, file.Kind == "video" ? "Video" : "Báo cáo kiểm thử");
            sb.AppendLine(html ? $"<p>{link}</p>" : link);
        }
        Line("Lượt:", $"azdo-wi run {p.RunId}");
        return sb.ToString();
    }

    private static int? StepNumber(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg"))
            return null;
        var match = Regex.Match(Path.GetFileNameWithoutExtension(path), @"^step-(\d+)-.+$", RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Value, out var number) && number > 0 ? number : null;
    }

    private static PublicationFile MakeFile(WorkspacePaths paths, string path, string kind, int? step)
    {
        var relative = Path.GetRelativePath(paths.RunDir, path);
        using var file = File.OpenRead(SafePath(paths, relative));
        return new(relative, kind, step, file.Length, Convert.ToHexString(SHA256.HashData(file)));
    }

    private static void EnsureUnchanged(string path, PublicationFile expected)
    {
        using var file = File.OpenRead(path);
        if (file.Length != expected.Bytes || Convert.ToHexString(SHA256.HashData(file)) != expected.Sha256)
            throw new InvalidOperationException($"Attachment changed after it was selected; kept local: {expected.RelativePath}.");
    }

    private static string SafePath(WorkspacePaths paths, string relative)
    {
        if (paths.RunId is null || Path.IsPathRooted(relative))
            throw new InvalidOperationException("Publication requires a verification run and relative attachment paths.");
        var path = Path.GetFullPath(Path.Combine(paths.RunDir, relative));
        var run = Path.GetFullPath(paths.RunDir) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(run, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("Attachment path is outside the verification run.");
        var repo = Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths.RepoDir));
        for (var part = path; part is not null && part != repo; part = Path.GetDirectoryName(part))
        {
            if ((File.Exists(part) || Directory.Exists(part)) && File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException($"Symbolic links are not supported in publication files: {part}.");
        }
        return path;
    }

    private static void Save(WorkspacePaths paths, PublicationState state)
    {
        var path = SafePath(paths, "publication.json");
        var temp = SafePath(paths, "publication.tmp");
        File.WriteAllText(temp, JsonSerializer.Serialize(state));
        File.Move(temp, path, overwrite: true);
    }

    private sealed record PublicationState(string OrgUrl, int WorkItemId, string RunId, string Result, string Summary,
        string NotTested, string TestData, List<PublicationFile> Files)
    {
        public bool CommentAttempted { get; set; }
        public int? CommentId { get; set; }
    }

    private sealed record PublicationFile(string RelativePath, string Kind, int? Step, long Bytes, string Sha256)
    {
        public string? Url { get; set; }
    }
}
