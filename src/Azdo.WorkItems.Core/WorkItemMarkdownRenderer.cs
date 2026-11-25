using System.Text;

namespace Azdo.WorkItems;

public static class WorkItemMarkdownRenderer
{
    public static string Render(WorkItemContent item)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# [{item.Type} {item.Id}] {item.Title}").AppendLine();
        sb.AppendLine($"- URL: {item.Url}");
        sb.AppendLine($"- State: {item.State}");
        AppendMeta(sb, "Assigned to", item.AssignedTo);
        AppendMeta(sb, "Iteration", item.Iteration);
        AppendMeta(sb, "Area", item.Area);
        AppendMeta(sb, "Tags", item.Tags);

        AppendSection(sb, "Description", item.Description);
        AppendSection(sb, "Acceptance Criteria", item.AcceptanceCriteria);
        AppendSection(sb, "Repro Steps", item.ReproSteps);

        if (item.Links.Count > 0)
        {
            sb.AppendLine().AppendLine("## Related work items").AppendLine();
            foreach (var link in item.Links)
            {
                sb.AppendLine($"- {link.Relation}: #{link.Id} [{link.Type}] {link.Title} ({link.State})");
            }
        }

        if (item.Attachments.Count > 0)
        {
            sb.AppendLine().AppendLine("## Attachments").AppendLine();
            foreach (var path in item.Attachments)
            {
                sb.AppendLine($"- [{Path.GetFileName(path)}]({path})");
            }
        }

        if (item.Comments.Count > 0)
        {
            sb.AppendLine().AppendLine("## Comments");
            foreach (var comment in item.Comments)
            {
                var date = comment.Date?.ToString("yyyy-MM-dd HH:mm");
                sb.AppendLine().AppendLine($"### {comment.Author} {date}".TrimEnd()).AppendLine();
                sb.AppendLine(comment.Markdown);
            }
        }

        return sb.ToString();
    }

    private static void AppendMeta(StringBuilder sb, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            sb.AppendLine($"- {label}: {value}");
        }
    }

    private static void AppendSection(StringBuilder sb, string title, string? markdown)
    {
        if (!string.IsNullOrWhiteSpace(markdown))
        {
            sb.AppendLine().AppendLine($"## {title}").AppendLine().AppendLine(markdown);
        }
    }
}
