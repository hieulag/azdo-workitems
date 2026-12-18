using Azdo.WorkItems;

namespace Azdo.WorkItems.Tests;

public sealed class DomainKnowledgeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "azdo-domain-" + Guid.NewGuid().ToString("N"));

    public DomainKnowledgeTests()
    {
        var src = Path.Combine(_root, "src");
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "EnrollmentService.cs"),
            "public class EnrollmentService { public void Enroll() { } }");
        File.WriteAllText(Path.Combine(src, "EnrollmentController.cs"),
            "public class EnrollmentController { public void Create(EnrollmentService s) { s.Enroll(); } }");
        Directory.CreateDirectory(Path.Combine(_root, "docs", "project-structure", "flows"));
    }

    [Fact]
    public void Match_IgnoresCaseAndDiacriticsAndRequiresWholeWords()
    {
        var terms = new List<TermEntry>
        {
            new("đăng ký học", ["EnrollmentService.Enroll"]),
            new("stage", ["StageService"]),
        };

        var matched = ProjectTerms.Match(terms, "Khi DANG KY HOC thì lỗi; thêm staging");

        Assert.Equal(["đăng ký học"], matched.Select(term => term.Phrase));
    }

    [Fact]
    public void Load_RejectsPhrasesThatNormalizeToTheSameKey()
    {
        File.WriteAllText(ProjectTerms.PathFor(_root, null),
            "{\"terms\":{\"Sign Up\":\"A\",\"sign-up\":\"B\"}}");

        Assert.Throws<InvalidDataException>(() => ProjectTerms.Load(_root, null));
    }

    [Fact]
    public async Task Check_FlagsMissingSymbolAndScopesMembersToTheirClass()
    {
        var source = await SourceSnapshot.LoadAsync(_root);

        Assert.Equal(SymbolStatus.Ok, source.Resolve("EnrollmentService.Enroll").Status);
        Assert.Equal(SymbolStatus.Missing, source.Resolve("EnrollmentService.Create").Status);
        Assert.Equal(SymbolStatus.Missing, source.Resolve("GhostService").Status);
    }

    [Fact]
    public async Task Flow_DetectsMovedStepAndIsTouchedByChangedFile()
    {
        var flow = BusinessFlows.Parse("""
            {"id":"enroll","title":"Enroll","description":"d","phrases":["enroll a student"],
             "steps":[{"role":"entry","symbol":"EnrollmentController.Create","file":"src/Old.cs"},
                      {"role":"test","file":"tests/missing.cs"}]}
            """, "enroll");
        var source = await SourceSnapshot.LoadAsync(_root);

        var checks = BusinessFlows.Check(flow, source);

        Assert.Equal(SymbolStatus.Moved, checks[0].Resolution.Status);
        Assert.Equal(SymbolStatus.Missing, checks[1].Resolution.Status);
        Assert.Single(BusinessFlows.Touched([flow], source, new HashSet<string> { "src/EnrollmentController.cs" }));
        Assert.Empty(BusinessFlows.Touched([flow], source, new HashSet<string> { "src/Other.cs" }));
    }

    [Fact]
    public void Parse_RejectsUnknownKeysAndMismatchedId()
    {
        Assert.Throws<InvalidDataException>(() => BusinessFlows.Parse(
            """{"id":"a","title":"t","description":"d","extra":1,"steps":[{"role":"entry","symbol":"X"}]}""", "a"));
        Assert.Throws<InvalidDataException>(() => BusinessFlows.Parse(
            """{"id":"a","title":"t","description":"d","steps":[{"role":"entry","symbol":"X"}]}""", "b"));
    }

    [Fact]
    public async Task Context_ListsMatchedTermsAndFlowsOnlyWhenTheWorkItemMentionsThem()
    {
        var dir = Path.Combine(_root, "docs", "project-structure");
        File.WriteAllText(Path.Combine(dir, "terms.json"), "{\"terms\":{\"sign up\":[\"EnrollmentService.Enroll\"]}}");
        File.WriteAllText(Path.Combine(dir, "flows", "enroll.json"),
            "{\"id\":\"enroll\",\"title\":\"Enrollment\",\"description\":\"d\",\"steps\":[{\"role\":\"logic\",\"symbol\":\"EnrollmentService.Enroll\"}]}");

        var context = await DomainContext.BuildAsync(_root, null, "Users cannot sign up");
        var none = await DomainContext.BuildAsync(_root, null, "Unrelated billing bug");

        Assert.NotNull(context);
        Assert.Contains("EnrollmentService.Enroll", context);
        Assert.Contains("Enrollment (`enroll`)", context);
        Assert.Null(none);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
