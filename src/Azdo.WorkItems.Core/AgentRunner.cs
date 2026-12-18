using System.Diagnostics;

namespace Azdo.WorkItems;

public record AgentCommand(string FileName, IReadOnlyList<string> Arguments);

// Drives an AI coding agent non-interactively. The long prompt goes through a file so no shell quoting is involved.
public static class AgentRunner
{
    public const string AgentVariable = "AZDO_AGENT";

    public static string ResolveAgent(string? requested) =>
        !string.IsNullOrWhiteSpace(requested) ? requested
        : Environment.GetEnvironmentVariable(AgentVariable) is { Length: > 0 } fromEnv ? fromEnv
        : "copilot";

    public const string FusionModel = "fusion";
    private static readonly string[] FusionTiers = ["standard", "high", "max"];

    // Copilot Fusion is selected as "fusion" or "fusion:<tier>"; the CLI wants --model fusion --fusion-tier <tier>.
    public static string? ApplyFusionTier(string? model, string? tier)
    {
        var isFusion = model is not null && (model.Equals(FusionModel, StringComparison.OrdinalIgnoreCase));
        if (tier is null)
            return model;
        if (!isFusion)
            throw new ArgumentException("--fusion-tier requires --model fusion.");
        if (!FusionTiers.Contains(tier.ToLowerInvariant()))
            throw new ArgumentException("--fusion-tier must be standard, high or max.");
        return $"{FusionModel}:{tier.ToLowerInvariant()}";
    }

    private static void AddCopilotModel(List<string> args, string model)
    {
        if (model.Equals(FusionModel, StringComparison.OrdinalIgnoreCase) ||
            model.StartsWith(FusionModel + ":", StringComparison.OrdinalIgnoreCase))
        {
            args.AddRange(["--model", FusionModel, "--fusion-tier", model.Contains(':') ? model[(model.IndexOf(':') + 1)..] : "standard"]);
            return;
        }

        args.AddRange(["--model", model]);
    }

    private static void RejectFusion(string model)
    {
        if (model.StartsWith(FusionModel, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("--model fusion (Copilot Fusion) is supported only with --agent copilot.");
    }

    // agent: "copilot", "claude", or any command line (the short prompt is appended as the last argument).
    public static AgentCommand Build(string agent, string promptFile, string? mcpConfigFile, string? model,
        string? usageOutputFile = null)
    {
        var shortPrompt = $"Read the file {promptFile} and carry out every instruction in it.";
        var args = new List<string>();
        switch (agent.Trim().ToLowerInvariant())
        {
            case "copilot":
                args.AddRange(["-p", shortPrompt, "--allow-all-tools"]);
                if (usageOutputFile is not null)
                {
                    args.AddRange(["--usage-output-file", usageOutputFile]);
                }

                if (mcpConfigFile is not null)
                {
                    args.AddRange(["--additional-mcp-config", "@" + mcpConfigFile]);
                }

                if (model is not null)
                {
                    AddCopilotModel(args, model);
                }

                return Wrap("copilot", args);
            case "claude":
                args.AddRange(["-p", shortPrompt, "--permission-mode", "acceptEdits",
                    "--allowedTools", "Bash,Read,Edit,Write,Glob,Grep,mcp__playwright"]);
                if (mcpConfigFile is not null)
                {
                    args.AddRange(["--mcp-config", mcpConfigFile]);
                }

                if (model is not null)
                {
                    RejectFusion(model);
                    args.AddRange(["--model", model]);
                }

                return Wrap("claude", args);
            default:
                var parts = agent.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                args.AddRange(parts.Skip(1));
                args.Add(shortPrompt);
                return Wrap(parts[0], args);
        }
    }

    // Documentation and decomposition agents only need repository reads and writes to one output directory.
    public static AgentCommand BuildRestricted(
        string agent, string promptFile, string writableDirectory, string? model, string? workingDirectory = null)
    {
        var shortPrompt = $"Read the file {promptFile} and carry out every instruction in it.";
        var workspace = Path.GetFullPath(workingDirectory ?? Directory.GetCurrentDirectory());
        var writablePath = Path.GetRelativePath(workspace, Path.GetFullPath(writableDirectory)).Replace('\\', '/');
        if (writablePath is "." or ".." || writablePath.StartsWith("../", StringComparison.Ordinal) ||
            Path.IsPathRooted(writablePath) || writablePath.IndexOfAny(['*', '?', '[', ']']) >= 0)
            throw new ArgumentException("Restricted agent output must be a non-root directory inside the workspace without wildcard characters.");
        EnsureNoReparsePoints(workspace, writablePath);
        var args = new List<string>();
        switch (agent.Trim().ToLowerInvariant())
        {
            case "copilot":
                args.AddRange([
                    "-p", shortPrompt,
                    "--available-tools=view,glob,grep,create,edit,apply_patch,write",
                    "--allow-tool=read",
                    $"--allow-tool=write({writablePath}/**)",
                    "--deny-tool=shell",
                    "--deny-tool=url",
                    "--disallow-temp-dir",
                    "--no-custom-instructions",
                    "--disable-builtin-mcps",
                ]);
                if (model is not null)
                    AddCopilotModel(args, model);
                return Wrap("copilot", args);
            case "claude":
                args.AddRange([
                    "-p", shortPrompt,
                    "--permission-mode", "acceptEdits",
                    "--allowedTools", $"Read(./**),Glob(./**),Grep(./**),Write({writablePath}/**)",
                ]);
                if (model is not null)
                {
                    RejectFusion(model);
                    args.AddRange(["--model", model]);
                }
                return Wrap("claude", args);
            default:
                throw new InvalidOperationException(
                    "The structure/decompose commands support only copilot or claude because custom agents cannot be restricted to the output directory.");
        }
    }

    private static void EnsureNoReparsePoints(string workspace, string relativePath)
    {
        var current = workspace;
        foreach (var segment in relativePath.Split('/'))
        {
            current = Path.Combine(current, segment);
            if (!Directory.Exists(current) && !File.Exists(current))
                return;
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Restricted agent output cannot contain a symbolic link: {current}");
        }

        if (!Directory.Exists(current))
            return;
        var pending = new Stack<string>();
        pending.Push(current);
        while (pending.TryPop(out var directory))
        {
            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException($"Restricted agent output cannot contain a symbolic link: {child}");
                pending.Push(child);
            }
            foreach (var file in Directory.EnumerateFiles(directory))
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException($"Restricted agent output cannot contain a symbolic link: {file}");
        }
    }

    public static async Task<int> RunAsync(
        AgentCommand command, string workingDir, CancellationToken ct = default)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = command.FileName,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
        };
        foreach (var arg in command.Arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        try
        {
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Could not start '{command.FileName}'.");
            await process.WaitForExitAsync(ct);
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException(
                $"Could not start the agent command '{command.FileName}' ({ex.Message}). "
                + $"Install it, or choose another with --agent / {AgentVariable}.");
        }
    }

        public static async Task<(string FixTier, string VerifyTier)> AssessAsync(string prompt, string model,
            string? usageOutputFile)
        {
            var args = new List<string>
            {
                "--prompt", prompt, "--model", model, "--silent", "--stream", "off", "--no-color",
                "--no-custom-instructions", "--disable-builtin-mcps", "--no-ask-user",
                "--available-tools=azdo_assessment_no_tools", "--sync-session=off",
            };
            var scratch = Directory.CreateTempSubdirectory("azdo-assess-");
            try
            {
                const string usageName = "assess.json";
                if (usageOutputFile is not null)
                    args.AddRange(["--usage-output-file", usageName]);
                var command = Wrap("copilot", args);
                var info = new ProcessStartInfo(command.FileName)
                {
                    WorkingDirectory = scratch.FullName, UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                foreach (var arg in command.Arguments)
                    info.ArgumentList.Add(arg);

                using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start Copilot.");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var errors = process.StandardError.ReadToEndAsync(timeout.Token);
                try
                {
                    await Task.WhenAll(process.WaitForExitAsync(timeout.Token), output, errors);
                    if (process.ExitCode != 0)
                        throw new InvalidOperationException($"Assessment Copilot exited with code {process.ExitCode}.");
                    return ParseAssessment(await output);
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        await process.WaitForExitAsync();
                    }
                    throw new InvalidOperationException("Assessment timed out after 45 seconds.");
                }
                finally
                {
                    var usage = Path.Combine(scratch.FullName, usageName);
                    if (usageOutputFile is not null && File.Exists(usage))
                        File.Move(usage, usageOutputFile);
                }
            }
            finally
            {
                scratch.Delete(recursive: true);
            }
        }

        public static (string FixTier, string VerifyTier) ParseAssessment(string output)
        {
            var tiers = output.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tiers.Length != 2 || tiers.Any(tier => tier is not ("economy" or "standard")))
                throw new FormatException("Assessment did not return two valid model tiers.");
            return (tiers[0], tiers[1]);
        }

    // .cmd shims (npm tools) need cmd.exe on Windows.
    private static AgentCommand Wrap(string exe, List<string> args) =>
        OperatingSystem.IsWindows()
            ? new AgentCommand("cmd.exe", ["/c", exe, .. args])
            : new AgentCommand(exe, args);
}
