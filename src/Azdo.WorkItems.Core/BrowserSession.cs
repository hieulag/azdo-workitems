using System.Text.Json;
using System.Text.Json.Nodes;

namespace Azdo.WorkItems;

// A persistent Edge profile lets the user sign in once (MFA on their phone) and every later run reuses the session.
public static class BrowserSession
{
    public const string ProfileVariable = "AZDO_BROWSER_PROFILE";
    private const int CaptureWidth = 1920;
    private const int CaptureHeight = 1080;

    public static string ProfileDir =>
        Environment.GetEnvironmentVariable(ProfileVariable) is { Length: > 0 } custom
            ? custom
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AzdoTool", "browser-profile");

    public static string IdeDirectory(string repoDir) =>
        Path.Combine(Path.GetFullPath(repoDir), ".workitems", "browser");

    public static string IdeConfig(string repoDir) =>
        Path.Combine(IdeDirectory(repoDir), "playwright.config.json");

    public static string IdeOutput(string repoDir) =>
        Path.Combine(IdeDirectory(repoDir), "artifacts");

    public static string IdeVideos(string repoDir) =>
        Path.Combine(IdeOutput(repoDir), "videos");

    public static async Task<string> EnsureIdeConfigAsync(
        string repoDir, bool headless = false, CancellationToken ct = default)
    {
        var configPath = IdeConfig(repoDir);
        Directory.CreateDirectory(IdeOutput(repoDir));
        Directory.CreateDirectory(IdeVideos(repoDir));
        if (!File.Exists(configPath))
            await File.WriteAllTextAsync(
                configPath, BuildPlaywrightConfig(IdeOutput(repoDir), IdeVideos(repoDir), headless), ct);
        return configPath;
    }

    public static IReadOnlyList<string> CollectIdeVideos(WorkspacePaths run)
    {
        var source = IdeVideos(run.RepoDir);
        if (!Directory.Exists(source))
            return [];
        Directory.CreateDirectory(run.Videos);
        var moved = new List<string>();
        var runStarted = Directory.GetCreationTimeUtc(run.RunDir).AddSeconds(-5);
        foreach (var video in Directory.EnumerateFiles(source, "*.webm", SearchOption.TopDirectoryOnly)
                     .Where(file => File.GetLastWriteTimeUtc(file) >= runStarted)
                     .Order(StringComparer.Ordinal))
        {
            var target = Path.Combine(run.Videos, Path.GetFileName(video));
            if (File.Exists(target))
                target = Path.Combine(run.Videos, $"{Guid.NewGuid():N}-{Path.GetFileName(video)}");
            File.Move(video, target);
            moved.Add(target);
        }
        return moved;
    }

    public static string BuildPlaywrightConfig(WorkspacePaths paths, EvidenceMode mode, bool headless) =>
        BuildPlaywrightConfig(paths.Evidence, mode == EvidenceMode.Screenshot ? null : paths.Videos, headless);

    // Same signed-in profile, optional video; used by verify and by the discovery steps (no video).
    public static string BuildPlaywrightConfig(string outputDir, string? videoDir, bool headless)
    {
        var context = new JsonObject
        {
            ["viewport"] = CaptureSize(),
            ["ignoreHTTPSErrors"] = true,
        };
        if (videoDir is not null)
        {
            context["recordVideo"] = new JsonObject
            {
                ["dir"] = videoDir,
                ["size"] = CaptureSize(),
            };
        }

        var config = new JsonObject
        {
            ["browser"] = new JsonObject
            {
                ["browserName"] = "chromium",
                ["userDataDir"] = ProfileDir,
                ["launchOptions"] = new JsonObject { ["channel"] = "msedge", ["headless"] = headless },
                ["contextOptions"] = context,
            },
            ["outputDir"] = outputDir,
        };
        return config.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static JsonObject CaptureSize() => new() { ["width"] = CaptureWidth, ["height"] = CaptureHeight };

    // Copilot CLI wants type "local" and an explicit tool list; other clients use plain stdio.
    public static string BuildMcpConfig(string playwrightConfigPath, bool copilotFormat, bool includeFigma = false)
    {
        var server = new JsonObject
        {
            ["command"] = "npx",
            ["args"] = new JsonArray("-y", "@playwright/mcp@latest", "--config", playwrightConfigPath),
        };
        if (copilotFormat)
        {
            server["type"] = "local";
            server["tools"] = new JsonArray("*");
        }

        var servers = new JsonObject { ["playwright"] = server };
        if (includeFigma)
        {
            // Remote Figma MCP server; the agent CLI handles the one-time OAuth sign-in.
            var figma = new JsonObject { ["type"] = "http", ["url"] = "https://mcp.figma.com/mcp" };
            if (copilotFormat)
                figma["tools"] = new JsonArray("*");
            servers["figma"] = figma;
        }

        var root = new JsonObject { ["mcpServers"] = servers };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static string BuildIdeMcpServerConfig(string playwrightConfigPath, bool includeFigma = false)
    {
        var playwright = new JsonObject
        {
            ["command"] = "npx",
            ["args"] = new JsonArray("-y", "@playwright/mcp@latest", "--config", Path.GetFullPath(playwrightConfigPath)),
            ["disabled"] = false,
            ["autoApprove"] = new JsonArray(),
        };
        var servers = new JsonObject { ["azdo-playwright"] = playwright };
        if (includeFigma)
            servers["figma"] = new JsonObject
            {
                ["type"] = "http",
                ["url"] = "https://mcp.figma.com/mcp",
                ["disabled"] = false,
                ["autoApprove"] = new JsonArray(),
            };
        return servers.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static string BuildIdeWorkspaceSnippet(
        string playwrightConfigPath, string ide = "kiro", bool includeFigma = false)
    {
        var servers = JsonNode.Parse(BuildIdeMcpServerConfig(playwrightConfigPath, includeFigma))!;
        var normalized = ide.Trim().ToLowerInvariant();
        var key = normalized switch
        {
            "kiro" => "mcpServers",
            "vscode" or "vs-code" or "vs code" => "servers",
            "generic" or "claude" => "mcpServers",
            _ => throw new ArgumentException("Unsupported IDE. Use kiro, vscode or generic."),
        };
        if (normalized is "vscode" or "vs-code" or "vs code" or "generic" or "claude")
        {
            foreach (var server in servers.AsObject().Select(item => item.Value).OfType<JsonObject>())
            {
                server.Remove("disabled");
                server.Remove("autoApprove");
                if (server["command"] is not null)
                    server["type"] = "stdio";
            }
        }
        return new JsonObject { [key] = servers }.ToJsonString(
            new JsonSerializerOptions { WriteIndented = true });
    }
}
