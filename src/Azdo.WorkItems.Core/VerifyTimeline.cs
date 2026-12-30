using System.Text.Json;

namespace Azdo.WorkItems;

// Records where the time of one verify run goes. Phases inside the agent (build, app start, polling) cannot be timed
// from here, so the browser-open and first-screenshot moments are read back from the timestamps of the evidence files.
public static class VerifyTimeline
{
    private static readonly object Gate = new();
    private static readonly List<(string Phase, DateTimeOffset At)> Marks = [];
    private static DateTimeOffset? _start;

    public static void Begin()
    {
        lock (Gate)
        {
            Marks.Clear();
            _start = DateTimeOffset.UtcNow;
        }
    }

    public static void Mark(string phase)
    {
        lock (Gate)
        {
            if (_start is null)
                return;
            Marks.Add((phase, DateTimeOffset.UtcNow));
        }
    }

    // Writes <run>/timings.json and prints a short table. Never throws: timing must not fail a verification.
    public static void Complete(WorkspacePaths run)
    {
        try
        {
            List<(string Phase, DateTimeOffset At)> phases;
            DateTimeOffset start;
            lock (Gate)
            {
                if (_start is null)
                    return;
                start = _start.Value;
                phases = [.. Marks];
                _start = null;
            }

            AddFromFile(phases, "browser-opened (video file created)", FirstVideoCreated(run));
            AddFromFile(phases, "first-screenshot", FirstScreenshotWritten(run));
            AddFromFile(phases, "test-report-written", File.Exists(run.TestReport) ? File.GetLastWriteTimeUtc(run.TestReport) : null);
            phases = [.. phases.OrderBy(p => p.At)];

            var rows = new List<object>();
            var previous = start;
            Console.Error.WriteLine("== verify timeline ==");
            foreach (var (phase, at) in phases)
            {
                var sinceStart = (at - start).TotalSeconds;
                var step = (at - previous).TotalSeconds;
                Console.Error.WriteLine($"  {sinceStart,7:F1}s  (+{step,6:F1}s)  {phase}");
                rows.Add(new { phase, atUtc = at, secondsSinceStart = Math.Round(sinceStart, 1), secondsSincePrevious = Math.Round(step, 1) });
                previous = at;
            }

            Directory.CreateDirectory(run.RunDir);
            File.WriteAllText(Path.Combine(run.RunDir, "timings.json"),
                JsonSerializer.Serialize(new { startUtc = start, phases = rows }, new JsonSerializerOptions { WriteIndented = true }));
            Console.Error.WriteLine($"  Saved: {run.Relative(Path.Combine(run.RunDir, "timings.json"))}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Warning: cannot record verify timeline: {ex.Message}");
        }
    }

    private static void AddFromFile(List<(string Phase, DateTimeOffset At)> phases, string phase, DateTime? utc)
    {
        if (utc is { } value)
            phases.Add((phase, new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc))));
    }

    private static DateTime? FirstVideoCreated(WorkspacePaths run) =>
        Directory.Exists(run.Videos)
            ? Directory.EnumerateFiles(run.Videos).Select(File.GetCreationTimeUtc).Order().Cast<DateTime?>().FirstOrDefault()
            : null;

    private static DateTime? FirstScreenshotWritten(WorkspacePaths run) =>
        Directory.Exists(run.Evidence)
            ? Directory.EnumerateFiles(run.Evidence, "*.png", SearchOption.TopDirectoryOnly)
                .Select(File.GetLastWriteTimeUtc).Order().Cast<DateTime?>().FirstOrDefault()
            : null;
}
