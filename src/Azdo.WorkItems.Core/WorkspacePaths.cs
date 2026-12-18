namespace Azdo.WorkItems;

// Every artifact of one work item lives under <repo>/.workitems so it can be git-ignored in one line.
public record WorkspacePaths(string RepoDir, int Id, string? RunId = null)
{
    public string Root => Path.Combine(RepoDir, ".workitems");
    public string Markdown => Path.Combine(Root, $"{Id}.md");
    public string Dir => Path.Combine(Root, Id.ToString());
    public string Runs => Path.Combine(Dir, "runs");
    public string RunDir => RunId is null ? Dir : Path.Combine(Runs, RunId);
    public string Evidence => Path.Combine(RunDir, "evidence");
    public string Videos => Path.Combine(Evidence, "videos");
    public string Summary => Path.Combine(Dir, "summary.md");
    public string TestReport => Path.Combine(RunDir, "test-report.md");
    public string Review => Path.Combine(RunDir, "review.md");
    public string Repair => Path.Combine(RunDir, "repair.md");
    public string PromptsDir => Path.Combine(RunDir, "prompts");
    public string UsageDir => Path.Combine(Dir, "usage");

    public string Relative(string path) =>
        Path.GetRelativePath(RepoDir, path).Replace('\\', '/');

    public WorkspacePaths CreateRun()
    {
        var run = WithRun($"{DateTimeOffset.UtcNow:yyyyMMddTHHmmssfffZ}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(run.Evidence);
        return run;
    }

    public WorkspacePaths WithRun(string runId)
    {
        if (runId.Length != 52 || runId[19] != '-' ||
            !DateTimeOffset.TryParseExact(runId[..19], "yyyyMMdd'T'HHmmssfff'Z'",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out _) ||
            !Guid.TryParseExact(runId[20..], "N", out _))
            throw new ArgumentException($"Invalid verification run ID: '{runId}'.");
        return this with { RunId = runId };
    }

    public WorkspacePaths ResolveRun(string? runId, bool required)
    {
        if (runId is not null)
        {
            var run = WithRun(runId);
            if (!Directory.Exists(run.RunDir))
                throw new InvalidOperationException($"Verification run '{runId}' does not exist.");
            return run;
        }

        var latest = Directory.Exists(Runs)
            ? Directory.EnumerateDirectories(Runs).Select(Path.GetFileName).OrderDescending(StringComparer.Ordinal).FirstOrDefault()
            : null;
        if (latest is not null)
            return WithRun(latest);
        if (required)
            throw new InvalidOperationException("No isolated verification run. Run 'azdo-wi verify' first; legacy evidence is not posted automatically.");
        return this;
    }
}

public enum EvidenceMode
{
    Video,
    Screenshot,
    Both,
}
