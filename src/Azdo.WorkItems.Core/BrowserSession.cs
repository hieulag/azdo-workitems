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

    public static string BuildPlaywrightConfig(WorkspacePaths paths, EvidenceMode mode, bool headless)
    {
        var context = new JsonObject
        {
            ["viewport"] = CaptureSize(),
            ["ignoreHTTPSErrors"] = true,
        };
        if (mode != EvidenceMode.Screenshot)
        {
            context["recordVideo"] = new JsonObject
            {
                ["dir"] = paths.Videos,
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
            ["outputDir"] = paths.Evidence,
        };
        return config.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static JsonObject CaptureSize() => new() { ["width"] = CaptureWidth, ["height"] = CaptureHeight };

    // Copilot CLI wants type "local" and an explicit tool list; other clients use plain stdio.
    public static string BuildMcpConfig(string playwrightConfigPath, bool copilotFormat)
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

        var root = new JsonObject { ["mcpServers"] = new JsonObject { ["playwright"] = server } };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}
