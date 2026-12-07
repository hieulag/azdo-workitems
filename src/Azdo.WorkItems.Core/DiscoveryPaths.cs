using System.Text;
using System.Text.RegularExpressions;

namespace Azdo.WorkItems;

// Discover -> Spec -> Build artifacts. The system map is meant to be committed with the app repo;
// per-feature drafts live under .features/<slug>.
public record DiscoveryPaths(string RepoDir, string? Slug = null)
{
    public const string ApprovedLine = "Status: Approved";
    public const string DraftLine = "Status: Draft";

    public string SystemDir => Path.Combine(RepoDir, ".system-map");
    public string Flows => Path.Combine(SystemDir, "flows.md");
    public string UiConventions => Path.Combine(SystemDir, "ui-conventions.md");
    public string CodeMap => Path.Combine(SystemDir, "code-map.md");
    public string Screens => Path.Combine(SystemDir, "screens");
    public string SystemPrompts => Path.Combine(SystemDir, ".prompts");

    public string FeaturesDir => Path.Combine(RepoDir, ".features");
    public string FeatureDir => Path.Combine(FeaturesDir, Slug ?? throw new InvalidOperationException("Feature name is required."));
    public string Idea => Path.Combine(FeatureDir, "idea.md");
    public string Spec => Path.Combine(FeatureDir, "spec.md");
    public string Design => Path.Combine(FeatureDir, "design.md");
    public string DesignDir => Path.Combine(FeatureDir, "design");
    public string Wireframe => Path.Combine(DesignDir, "wireframe.html");
    public string Summary => Path.Combine(FeatureDir, "summary.md");
    public string PromptsDir => Path.Combine(FeatureDir, "prompts");

    public string Relative(string path) => Path.GetRelativePath(RepoDir, path).Replace('\\', '/');

    public bool SystemMapExists => File.Exists(Flows) && File.Exists(UiConventions);

    public static string Slugify(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormD);
        var ascii = new StringBuilder();
        foreach (var c in normalized)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                ascii.Append(c == 'đ' ? 'd' : c == 'Đ' ? 'D' : c);
        }

        var slug = Regex.Replace(ascii.ToString().ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 40)
            slug = slug[..40].TrimEnd('-');
        if (slug.Length == 0)
            throw new ArgumentException("Cannot derive a feature name from the idea; pass --name.");
        return slug;
    }

    public static bool IsApproved(string specPath) =>
        File.Exists(specPath) && File.ReadLines(specPath).Take(10)
            .Any(l => l.Trim().Equals(ApprovedLine, StringComparison.OrdinalIgnoreCase));
}
