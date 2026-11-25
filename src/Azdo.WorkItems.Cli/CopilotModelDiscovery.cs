using Azdo.WorkItems;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;

internal static class CopilotModelDiscovery
{
    public static async Task<ModelTiers> ResolveAsync()
    {
        var economy = ReadOverride(ModelRouter.EconomyVariable);
        var standard = ReadOverride(ModelRouter.StandardVariable);
        var cli = FindInstalledCli();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        IList<Model> models;
        try
        {
            await using var client = new CopilotClient(new CopilotClientOptions
            {
                Mode = CopilotClientMode.CodingAgent,
                Runtime = RuntimeConnection.ForSpawnedStdio(cli, workingDirectory: Path.GetTempPath()),
                GitHub = new() { UseLoggedInUser = true },
            });
            await client.StartAsync(timeout.Token);
            models = await client.ListModelsAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new InvalidOperationException("Copilot model catalog timed out. Try again or use --model <id> or --model default.");
        }
        catch (RemoteRpcException ex)
        {
            throw new InvalidOperationException($"Copilot rejected model discovery (RPC {ex.ErrorCode}). Check 'copilot login' and organization policy, or use --model <id> or --model default.", ex);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException("Could not read the Copilot model catalog. Update Copilot CLI and check 'copilot login', or use --model <id> or --model default.", ex);
        }
        if (models.Count == 0)
            throw new InvalidOperationException("Copilot returned an empty model catalog. Check 'copilot login' and your organization policy.");

        return ModelCatalog.Select(models.Select(m => new CatalogModel(m.Id, m.Policy?.State.ToString(),
            m.Billing?.TokenPrices?.InputPrice, m.Billing?.TokenPrices?.OutputPrice,
            m.Billing?.TokenPrices?.BatchSize, m.Billing?.Multiplier, m.Capabilities?.Supports?.ReasoningEffort == true,
            m.Capabilities?.Limits?.MaxContextWindowTokens ?? 0)), economy, standard);
    }

    private static string FindInstalledCli()
    {
        if (!OperatingSystem.IsWindows())
            return "copilot";

        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var directory = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory))
                continue;
            var exe = Path.Combine(directory, "copilot.exe");
            if (File.Exists(exe))
                return exe;
            var loader = Path.Combine(directory, "node_modules", "@github", "copilot", "npm-loader.js");
            if (File.Exists(Path.Combine(directory, "copilot.cmd")) && File.Exists(loader))
                return loader;
        }
        throw new InvalidOperationException("Copilot CLI not found on PATH. Install or update Copilot CLI and run 'copilot login'.");
    }

    private static string? ReadOverride(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable)?.Trim();
        if (!string.IsNullOrEmpty(value) && !ModelRouter.IsConcreteModelId(value))
            throw new ArgumentException($"{variable} must be a concrete Copilot model ID, or unset.");
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
