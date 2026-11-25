namespace Azdo.WorkItems;

public record LinkedItem(string Relation, int Id, string Title, string State, string Type);

public record CommentItem(string Author, DateTimeOffset? Date, string Markdown);

public record WorkItemContent(
    int Id,
    string Url,
    string Type,
    string Title,
    string State,
    string? AssignedTo,
    string? Iteration,
    string? Area,
    string? Tags,
    string? Description,
    string? AcceptanceCriteria,
    string? ReproSteps,
    IReadOnlyList<LinkedItem> Links,
    IReadOnlyList<string> Attachments,
    IReadOnlyList<CommentItem> Comments);
