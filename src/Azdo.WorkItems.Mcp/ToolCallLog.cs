using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Azdo.WorkItems.Mcp;

// Logs every tool call to a daily file and returns the real error to the client. Without this the MCP SDK replaces
// the message of any exception other than McpException with "An error occurred invoking '<tool>'".
public static class ToolCallLog
{
    private const int MaxArgumentLength = 200;
    private static readonly object Gate = new();

    public static string Directory { get; } =
        Environment.GetEnvironmentVariable("AZDO_MCP_LOG_DIR") is { Length: > 0 } custom
            ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AzdoTool", "logs");

    private static string CurrentFile => Path.Combine(Directory, $"mcp-{DateTime.Now:yyyyMMdd}.log");

    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Filter(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (request, ct) =>
        {
            var tool = request.Params?.Name ?? "?";
            var call = $"{tool} #{Guid.NewGuid().ToString("N")[..6]}";
            var timer = Stopwatch.StartNew();
            Write($"CALL  {call} {Describe(request.Params?.Arguments)}");
            try
            {
                var result = await next(request, ct);
                var status = result.IsError == true ? "ERROR" : "OK   ";
                Write($"{status} {call} {timer.ElapsedMilliseconds} ms");
                return result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Write($"CANCEL {call} {timer.ElapsedMilliseconds} ms");
                throw;
            }
            catch (Exception ex)
            {
                Write($"ERROR {call} {timer.ElapsedMilliseconds} ms{Environment.NewLine}{ex}");
                if (ex is McpProtocolException)
                    throw;
                return new CallToolResult
                {
                    IsError = true,
                    Content =
                    [
                        new TextContentBlock
                        {
                            Text = $"{tool} failed: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}Log: {CurrentFile}",
                        },
                    ],
                };
            }
        };

    public static void Start()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            foreach (var old in System.IO.Directory.EnumerateFiles(Directory, "mcp-*.log")
                         .Where(file => File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-14)))
                File.Delete(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Warning: cannot prepare log directory {Directory}: {ex.Message}");
        }

        var version = typeof(ToolCallLog).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion;
        // The working directory is what a relative or omitted repoDir resolves against.
        Write($"START version {version}, working directory {Environment.CurrentDirectory}");
    }

    private static string Describe(IDictionary<string, JsonElement>? arguments) =>
        arguments is null
            ? ""
            : string.Join(" ", arguments.Select(argument =>
            {
                var value = argument.Value.GetRawText();
                return $"{argument.Key}={(value.Length > MaxArgumentLength ? value[..MaxArgumentLength] + "..." : value)}";
            }));

    // Logging must never fail a tool call. Several IDEs can run a server at once, so the file is opened per entry.
    private static void Write(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} [{Environment.ProcessId}] {message}{Environment.NewLine}";
        try
        {
            lock (Gate)
                File.AppendAllText(CurrentFile, line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Warning: cannot write log: {ex.Message}");
        }
    }
}
