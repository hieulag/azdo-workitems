using System.Web;

namespace Azdo.WorkItems;

public record WorkItemReference(string? OrgUrl, int Id)
{
    // Accepts a bare id, a board/taskboard URL (?workitem=ID), or an edit URL (_workitems/edit/ID).
    public static WorkItemReference Parse(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            throw new ArgumentException("Work item URL or id is required.");
        }

        input = input.Trim();
        if (int.TryParse(input, out var bareId) && bareId > 0)
        {
            return new WorkItemReference(null, bareId);
        }

        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException($"'{input}' is not a work item id or a valid URL.");
        }

        var id = ExtractId(uri) ?? throw new ArgumentException($"Cannot find a work item id in '{input}'.");
        return new WorkItemReference(ExtractOrgUrl(uri), id);
    }

    public static string ExtractOrgUrl(Uri uri)
    {
        if (uri.Host.EndsWith(".visualstudio.com", StringComparison.OrdinalIgnoreCase))
        {
            return $"https://{uri.Host}";
        }

        if (uri.Host.Equals("dev.azure.com", StringComparison.OrdinalIgnoreCase))
        {
            var org = uri.Segments.Skip(1).FirstOrDefault()?.Trim('/');
            if (string.IsNullOrEmpty(org))
            {
                throw new ArgumentException($"Cannot find the organization in '{uri}'.");
            }

            return $"https://dev.azure.com/{org}";
        }

        throw new ArgumentException($"Unsupported host '{uri.Host}'. Only Azure DevOps Services is supported.");
    }

    private static int? ExtractId(Uri uri)
    {
        var fromQuery = HttpUtility.ParseQueryString(uri.Query)["workitem"];
        if (int.TryParse(fromQuery, out var queryId))
        {
            return queryId;
        }

        var segments = uri.Segments.Select(s => s.Trim('/')).ToArray();
        for (var i = 0; i < segments.Length - 1; i++)
        {
            var isIdMarker = segments[i].Equals("edit", StringComparison.OrdinalIgnoreCase)
                || segments[i].Equals("workitems", StringComparison.OrdinalIgnoreCase);
            if (isIdMarker && int.TryParse(segments[i + 1], out var pathId))
            {
                return pathId;
            }
        }

        return null;
    }
}
