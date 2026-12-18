using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;

namespace Azdo.WorkItems;

public record ReviewPublication(string RunId, int CommentId, int Attachments, int FilesRemoved);

public static class ReviewPoster
{
    // Azure DevOps rejects work item attachments of 60 MB or more (TF237082).
    private const long MaxAttachmentBytes = 59L * 1024 * 1024;
    private const string CompressedSuffix = ".compressed.webm";

    public static string Preview(WorkspacePaths paths, string orgUrl, IVideoCompressor? compressor = null)
    {
        var state = Load(paths, orgUrl, compressor ?? new FfmpegVideoCompressor());
        var files = string.Join(Environment.NewLine, state.Files.Select(f =>
            $"- {f.RelativePath} ({f.Bytes:N0} bytes){(f.Url is null ? "" : " [uploaded]")}"));
        return $"Work item #{paths.Id} ({orgUrl}) | Run: {paths.RunId}\n"
            + (state.CommentId is int id ? $"Already published as comment #{id}.\n" : "")
            + Render(paths, state, html: false) + $"\nAttachments:\n{files}";
    }

    public static async Task<ReviewPublication> PostAsync(
        AzdoClient client, WorkspacePaths paths, bool cleanLocal, CancellationToken ct = default,
        IVideoCompressor? compressor = null)
    {
        var lockPath = SafePath(paths, "publication.lock");
        using var publicationLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var state = Load(paths, client.OrgUrl, compressor ?? new FfmpegVideoCompressor());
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
                if (!IsLinked(client, item, GetAttachmentId(client, file.Url)))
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
            var commentHtml = comment["text"]?.GetValue<string>() ?? "";
            if (AzdoClient.CommentId(comment) != state.CommentId ||
                comment["isDeleted"]?.GetValue<bool>() == true ||
                !WebUtility.HtmlDecode(commentHtml).Contains(marker, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Could not verify comment #{state.CommentId} for this run. Local files were kept.");
            }

            using var document = new HtmlParser().ParseDocument(commentHtml);
            var commentAttachments = document.QuerySelectorAll("a[href]")
                .Select(link => GetAttachmentId(client, link.GetAttribute("href"))).ToHashSet();
            foreach (var file in state.Files)
            {
                var id = GetAttachmentId(client, file.Url);
                if (!IsLinked(client, item, id))
                    throw new InvalidOperationException($"Could not verify the work item attachment for '{file.RelativePath}'. Local files were kept.");
                if (!commentAttachments.Contains(id))
                    throw new InvalidOperationException($"Could not verify the link in comment #{state.CommentId} for '{file.RelativePath}'. Local files were kept.");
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

            foreach (var original in state.Files.Select(f => f.Original).OfType<string>())
            {
                var path = SafePath(paths, original);
                if (File.Exists(path))
                {
                    File.Delete(path);
                    removed++;
                }
            }
        }

        return new(paths.RunId!, state.CommentId.Value, state.Files.Count, removed);
    }

    private static bool IsLinked(AzdoClient client, JsonNode item, Guid? attachmentId) =>
        attachmentId.HasValue && item["relations"]?.AsArray().Any(relation =>
            relation?["rel"]?.ToString() == "AttachedFile" &&
            GetAttachmentId(client, relation["url"]?.ToString()) == attachmentId) == true;

    private static Guid? GetAttachmentId(AzdoClient client, string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || !client.IsOrgUrl(url))
            return null;

        var path = uri.AbsolutePath.Split('/');
        var scopeSegments = path.Length - 5 - (uri.Host.Equals("dev.azure.com", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
        if (scopeSegments is not (0 or 1) ||
            !path[^4].Equals("_apis", StringComparison.OrdinalIgnoreCase) ||
            !path[^3].Equals("wit", StringComparison.OrdinalIgnoreCase) ||
            !path[^2].Equals("attachments", StringComparison.OrdinalIgnoreCase))
            return null;

        return Guid.TryParseExact(path[^1], "D", out var id) ? id : null;
    }

    private static void ValidateUrl(AzdoClient client, string url)
    {
        if (!GetAttachmentId(client, url).HasValue)
            throw new InvalidOperationException("Invalid attachment URL for the work item's organization.");
    }

    private static PublicationState Load(WorkspacePaths paths, string orgUrl, IVideoCompressor compressor)
    {
        var statePath = SafePath(paths, "publication.json");
        if (File.Exists(statePath))
        {
            var state = JsonSerializer.Deserialize<PublicationState>(File.ReadAllText(statePath))
                ?? throw new InvalidOperationException("Publication receipt is empty.");
            if (state.WorkItemId != paths.Id || state.RunId != paths.RunId ||
                !string.Equals(state.OrgUrl, orgUrl, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"This run is already bound to work item #{state.WorkItemId} at {state.OrgUrl}.");
            if (state.CommentId is null)
                PrepareVideoForUpload(paths, state, compressor,
                    discover: state.SkippedVideoBytes is not null && state.Files.All(f => f.Kind != "video"));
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
        steps.Add(MakeFile(paths, report, "report", null));
        if (File.Exists(SafePath(paths, "repair.md")))
            steps.Add(MakeFile(paths, SafePath(paths, "repair.md"), "repair", null));
        if (steps.FirstOrDefault(f => f.Bytes > MaxAttachmentBytes) is { } tooLarge)
            throw new InvalidOperationException(OversizeMessage(tooLarge));
        var created = new PublicationState(orgUrl, paths.Id, paths.RunId!, result, Field("Summary"),
            Field("Not tested"), Field("Test data"), steps);
        PrepareVideoForUpload(paths, created, compressor, discover: true);
        return created;
    }

    // Picks the largest video; one over the Azure DevOps limit is re-encoded smaller instead of being dropped.
    private static void PrepareVideoForUpload(
        WorkspacePaths paths, PublicationState state, IVideoCompressor compressor, bool discover)
    {
        var existing = state.Files.FirstOrDefault(f => f.Kind == "video" && f.Url is null && f.Bytes > MaxAttachmentBytes);
        if (state.Files.Any(f => f.Kind != "video" && f.Url is null && f.Bytes > MaxAttachmentBytes))
            throw new InvalidOperationException(OversizeMessage(state.Files.First(f => f.Kind != "video" && f.Bytes > MaxAttachmentBytes)));
        if (existing is null && !discover)
            return;

        string[] candidates = existing is not null
            ? [SafePath(paths, existing.RelativePath)]
            : Directory.EnumerateFiles(SafePath(paths, "evidence"), "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            }).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".webm" or ".mp4" &&
                !f.EndsWith(CompressedSuffix, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => new FileInfo(f).Length).ThenBy(f => f, StringComparer.Ordinal).ToArray();

        var index = existing is null ? state.Files.Count - 1 : state.Files.IndexOf(existing);
        if (existing is not null)
            state.Files.RemoveAt(index);
        state.SkippedVideoBytes = null;
        if (candidates.Length == 0 || !File.Exists(candidates[0]))
            return;

        var source = candidates[0];
        var sourceBytes = new FileInfo(source).Length;
        PublicationFile? video = null;
        if (sourceBytes <= MaxAttachmentBytes)
        {
            video = MakeFile(paths, source, "video", null);
        }
        else
        {
            var target = Path.Combine(Path.GetDirectoryName(source)!, Path.GetFileNameWithoutExtension(source) + CompressedSuffix);
            var reusable = File.Exists(target) && new FileInfo(target).Length <= MaxAttachmentBytes &&
                File.GetLastWriteTimeUtc(target) >= File.GetLastWriteTimeUtc(source);
            if (reusable || compressor.TryCompress(source, SafePath(paths, Path.GetRelativePath(paths.RunDir, target)), MaxAttachmentBytes))
            {
                video = MakeFile(paths, target, "video", null);
                video.Original = Path.GetRelativePath(paths.RunDir, source);
                video.OriginalBytes = sourceBytes;
            }
            else if (candidates.Skip(1).FirstOrDefault(f => new FileInfo(f).Length <= MaxAttachmentBytes) is { } smaller)
            {
                video = MakeFile(paths, smaller, "video", null);
            }
        }

        if (video is null)
            state.SkippedVideoBytes = sourceBytes;
        else
            state.Files.Insert(Math.Clamp(index, 0, state.Files.Count), video);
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
            var link = Link(file, file.Kind switch
            {
                "video" => "Video",
                "repair" => "Báo cáo sửa lỗi (lý do lần kiểm thử này thất bại)",
                _ => "Báo cáo kiểm thử",
            });
            sb.AppendLine(html ? $"<p>{link}</p>" : link);
            if (file.OriginalBytes is long original)
                Line("Ghi chú video:", $"đã nén từ {original / 1024 / 1024} MB để đính kèm được lên Azure DevOps.");
        }
        if (state.SkippedVideoBytes is long skipped)
            Line("Video:", $"không đính kèm vì {skipped / 1024 / 1024} MB vượt giới hạn tệp đính kèm của Azure DevOps và không nén được (cần ffmpeg).");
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

    private static string OversizeMessage(PublicationFile file) =>
        $"'{file.RelativePath}' is {file.Bytes / 1024 / 1024} MB; Azure DevOps rejects attachments of 60 MB or more. Nothing was published.";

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
        public long? SkippedVideoBytes { get; set; }
        public int? CommentId { get; set; }
    }

    private sealed record PublicationFile(string RelativePath, string Kind, int? Step, long Bytes, string Sha256)
    {
        public string? Url { get; set; }
        public string? Original { get; set; }
        public long? OriginalBytes { get; set; }
    }
}
