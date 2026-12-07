using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Azdo.WorkItems;

public sealed record DecomposedTask(
    string Key,
    string Title,
    string Description,
    IReadOnlyList<string> AcceptanceCriteria,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<string> AffectedFiles);

public sealed record DecompositionPlan(
    int SourceWorkItemId,
    string Status,
    IReadOnlyList<DecomposedTask> Tasks);

public sealed record CreatedTask(string Key, int WorkItemId, string Title);

public sealed record TaskCreationReceipt(
    string OrgUrl,
    int ParentId,
    string PlanSha256,
    IReadOnlyDictionary<string, int> Created);

public sealed record DecompositionPaths(string RepoDir, int SourceId)
{
    public string Directory => Path.Combine(RepoDir, ".workitems", SourceId.ToString(), "decomposition");
    public string Plan => Path.Combine(Directory, "tasks.json");
    public string Readme => Path.Combine(Directory, "tasks.md");
    public string SourceReview => Path.Combine(Directory, "source-review.md");
    public string Attachments => Path.Combine(Directory, "attachments.md");
    public string Prompt => Path.Combine(Directory, "decompose-prompt.md");
    public string Receipt => Path.Combine(Directory, "creation-receipt.json");
}

public static class WorkItemDecomposition
{
    private const int MaxTasks = 30;
    private const int MaxTitleLength = 200;
    private const int MaxDescriptionLength = 8000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    public static DecompositionPlan ReadAndValidate(string planPath, int sourceId, bool requireApproval)
    {
        var json = File.ReadAllText(planPath);
        var plan = JsonSerializer.Deserialize<DecompositionPlan>(json, JsonOptions)
            ?? throw new InvalidDataException($"Task plan is empty or invalid JSON: {planPath}");
        Validate(plan, sourceId, requireApproval);
        return plan;
    }

    public static void Validate(DecompositionPlan plan, int sourceId, bool requireApproval)
    {
        if (sourceId <= 0 || plan.SourceWorkItemId <= 0)
            throw new InvalidDataException("Source work item IDs must be positive.");
        if (plan.SourceWorkItemId != sourceId)
            throw new InvalidDataException($"Task plan source ID {plan.SourceWorkItemId} does not match work item {sourceId}.");
        if (string.IsNullOrWhiteSpace(plan.Status))
            throw new InvalidDataException("Task plan must have a status.");
        if (!plan.Status.Equals("Draft", StringComparison.OrdinalIgnoreCase) &&
            !plan.Status.Equals("Approved", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Task plan status must be Draft or Approved.");
        if (requireApproval && !plan.Status.Equals("Approved", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Review tasks.json and set \"status\": \"Approved\" before creating Azure DevOps tasks.");
        if (plan.Tasks is null || plan.Tasks.Count is < 1 or > MaxTasks)
            throw new InvalidDataException($"Task plan must contain between 1 and {MaxTasks} tasks.");
        if (plan.Tasks.Any(task => task is null))
            throw new InvalidDataException("Task plan cannot contain null task entries.");

        var byKey = new Dictionary<string, DecomposedTask>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in plan.Tasks)
        {
            if (string.IsNullOrWhiteSpace(task.Key) || !Regex.IsMatch(task.Key, "^[A-Za-z0-9][A-Za-z0-9._-]{0,39}$"))
                throw new InvalidDataException($"Invalid task key '{task.Key}'.");
            if (!byKey.TryAdd(task.Key, task))
                throw new InvalidDataException($"Duplicate task key '{task.Key}'.");
            if (string.IsNullOrWhiteSpace(task.Title) || task.Title.Trim().Length > MaxTitleLength)
                throw new InvalidDataException($"Task '{task.Key}' title must be 1-{MaxTitleLength} characters.");
            if (string.IsNullOrWhiteSpace(task.Description) || task.Description.Length > MaxDescriptionLength)
                throw new InvalidDataException($"Task '{task.Key}' description must be 1-{MaxDescriptionLength} characters.");
            if (task.AcceptanceCriteria is null || task.AcceptanceCriteria.Count is < 1 or > 20 ||
                task.AcceptanceCriteria.Any(item => string.IsNullOrWhiteSpace(item) || item.Length > 2000))
                throw new InvalidDataException($"Task '{task.Key}' must have 1-20 non-empty acceptance criteria.");
            if (task.DependsOn is null || task.AffectedFiles is null ||
                task.DependsOn.Count > MaxTasks || task.AffectedFiles.Count > 100)
                throw new InvalidDataException($"Task '{task.Key}' is missing required arrays.");
            if (task.DependsOn.Any(dependency => string.IsNullOrWhiteSpace(dependency)))
                throw new InvalidDataException($"Task '{task.Key}' contains an empty dependency key.");
            if (task.AffectedFiles.Any(path => !IsSafeRepositoryPath(path)))
                throw new InvalidDataException($"Task '{task.Key}' contains a non-repository-relative affected file path.");
            if (task.DependsOn.Distinct(StringComparer.OrdinalIgnoreCase).Count() != task.DependsOn.Count)
                throw new InvalidDataException($"Task '{task.Key}' has duplicate dependencies.");
        }

        foreach (var task in plan.Tasks)
        {
            foreach (var dependency in task.DependsOn)
            {
                if (!byKey.ContainsKey(dependency))
                    throw new InvalidDataException($"Task '{task.Key}' depends on unknown task '{dependency}'.");
                if (dependency.Equals(task.Key, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Task '{task.Key}' cannot depend on itself.");
            }
        }

        EnsureAcyclic(byKey);
    }

    public static string RenderPlan(DecompositionPlan plan)
    {
        var builder = new StringBuilder($"# Proposed child tasks for work item #{plan.SourceWorkItemId}\n\n");
        builder.AppendLine($"> Status: {plan.Status}. Review `tasks.json`; set its `status` to `Approved` only after review.");
        builder.AppendLine();
        foreach (var task in plan.Tasks)
        {
            builder.AppendLine($"## {task.Key}: {task.Title}");
            builder.AppendLine();
            builder.AppendLine(task.Description);
            builder.AppendLine();
            builder.AppendLine("### Acceptance criteria");
            foreach (var criterion in task.AcceptanceCriteria)
                builder.AppendLine($"- {criterion}");
            if (task.DependsOn.Count > 0)
                builder.AppendLine($"\n**Depends on:** {string.Join(", ", task.DependsOn)}");
            if (task.AffectedFiles.Count > 0)
                builder.AppendLine($"\n**Likely affected files:** {string.Join(", ", task.AffectedFiles.Select(f => $"`{f}`"))}");
            builder.AppendLine();
        }

        return builder.ToString();
    }

    public static async Task<IReadOnlyList<CreatedTask>> CreateTasksAsync(
        AzdoClient client, int sourceId, int parentId, string receiptPath, string planPath,
        IReadOnlyDictionary<string, string>? extraFields = null, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(parentId);
        var plan = ReadAndValidate(planPath, sourceId, requireApproval: true);
        var source = await client.GetWorkItemAsync(sourceId, ct);
        var parent = await client.GetWorkItemAsync(parentId, ct);
        var sourceFields = source["fields"] ?? throw new InvalidDataException($"Source work item #{sourceId} has no fields.");
        var parentFields = parent["fields"] ?? throw new InvalidDataException($"Parent work item #{parentId} has no fields.");
        var sourceProject = sourceFields["System.TeamProject"]?.ToString();
        var parentProject = parentFields["System.TeamProject"]?.ToString();
        if (string.IsNullOrWhiteSpace(parentProject) ||
            !string.Equals(sourceProject, parentProject, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The parent story and source work item must belong to the same Azure DevOps project.");

        var parentType = parentFields["System.WorkItemType"]?.ToString() ?? "";
        if (!IsStoryType(parentType))
            throw new InvalidOperationException(
                $"Parent work item #{parentId} is '{parentType}', not a story type (User Story, Product Backlog Item, Requirement, or Story).");

        var planHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(planPath, ct)));
        var receipt = await ReadReceiptAsync(receiptPath, client.OrgUrl, parentId, planHash, ct);
        if (receipt.Created is null)
            throw new InvalidDataException($"Task creation receipt has no created-task map: {receiptPath}");
        var created = receipt.Created.ToDictionary(StringComparer.OrdinalIgnoreCase);
        var knownKeys = plan.Tasks.Select(task => task.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (created.Any(entry => !knownKeys.Contains(entry.Key) || entry.Value <= 0))
            throw new InvalidDataException($"Task creation receipt contains an unknown task key or invalid work item ID: {receiptPath}");
        foreach (var task in plan.Tasks)
        {
            if (created.ContainsKey(task.Key))
                continue;

            var id = await client.CreateChildTaskAsync(
                parentProject, parentId, sourceId, task.Title, FormatDescription(sourceId, task),
                parentFields["System.AreaPath"]?.ToString(),
                parentFields["System.IterationPath"]?.ToString(), extraFields, ct);
            created.Add(task.Key, id);
            receipt = new TaskCreationReceipt(client.OrgUrl, parentId, planHash, created);
            await WriteReceiptAsync(receiptPath, receipt, ct);
        }

        foreach (var task in plan.Tasks)
            foreach (var dependency in task.DependsOn)
                await client.LinkPredecessorAsync(created[task.Key], created[dependency], ct);

        return plan.Tasks.Select(task => new CreatedTask(task.Key, created[task.Key], task.Title)).ToList();
    }

    private static async Task<TaskCreationReceipt> ReadReceiptAsync(
        string path, string orgUrl, int parentId, string planHash, CancellationToken ct)
    {
        if (!File.Exists(path))
            return new TaskCreationReceipt(orgUrl, parentId, planHash, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));

        var receipt = JsonSerializer.Deserialize<TaskCreationReceipt>(await File.ReadAllTextAsync(path, ct), JsonOptions)
            ?? throw new InvalidDataException($"Task creation receipt is invalid: {path}");
        if (string.IsNullOrWhiteSpace(receipt.OrgUrl) || string.IsNullOrWhiteSpace(receipt.PlanSha256) ||
            receipt.Created is null ||
            !receipt.OrgUrl.Equals(orgUrl, StringComparison.OrdinalIgnoreCase) ||
            receipt.ParentId != parentId || !receipt.PlanSha256.Equals(planHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The saved creation receipt belongs to a different organization, parent story, or task plan.");
        return receipt;
    }

    private static async Task WriteReceiptAsync(string path, TaskCreationReceipt receipt, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(receipt, JsonOptions), ct);
        File.Move(temp, path, overwrite: true);
    }

    private static string FormatDescription(int sourceId, DecomposedTask task)
    {
        static string E(string value) => System.Net.WebUtility.HtmlEncode(value);
        var builder = new StringBuilder();
        builder.Append("<p>").Append(E(task.Description)).Append("</p><h3>Acceptance criteria</h3><ul>");
        foreach (var criterion in task.AcceptanceCriteria)
            builder.Append("<li>").Append(E(criterion)).Append("</li>");
        builder.Append("</ul>");
        if (task.DependsOn.Count > 0)
            builder.Append("<p><b>Depends on:</b> ").Append(E(string.Join(", ", task.DependsOn))).Append("</p>");
        if (task.AffectedFiles.Count > 0)
            builder.Append("<p><b>Likely affected files:</b> ").Append(E(string.Join(", ", task.AffectedFiles))).Append("</p>");
        builder.Append("<p><b>Source work item:</b> #").Append(sourceId).Append("</p>");
        return builder.ToString();
    }

    private static bool IsStoryType(string value) =>
        value.Equals("User Story", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("Product Backlog Item", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("Requirement", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("Story", StringComparison.OrdinalIgnoreCase);

    private static bool IsSafeRepositoryPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path))
            return false;
        var segments = path.Replace('\\', '/').Split('/');
        return segments.All(segment => segment.Length > 0 && segment is not ("." or ".."));
    }

    private static void EnsureAcyclic(IReadOnlyDictionary<string, DecomposedTask> byKey)
    {
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(string key)
        {
            if (visited.Contains(key))
                return;
            if (!visiting.Add(key))
                throw new InvalidDataException($"Dependency cycle detected at task '{key}'.");
            foreach (var dependency in byKey[key].DependsOn)
                Visit(dependency);
            visiting.Remove(key);
            visited.Add(key);
        }

        foreach (var key in byKey.Keys)
            Visit(key);
    }

}
