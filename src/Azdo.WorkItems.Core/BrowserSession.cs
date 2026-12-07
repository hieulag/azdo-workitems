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
}
