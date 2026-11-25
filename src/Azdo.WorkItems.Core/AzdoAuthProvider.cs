using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;

namespace Azdo.WorkItems;

// Uses a PAT from AZDO_PAT when present, otherwise the signed-in Azure CLI (`az login`).
public class AzdoAuthProvider
{
    public const string PatVariable = "AZDO_PAT";
    private const string AzdoResourceId = "499b84ac-1321-427f-aa17-267ca6975798";

    public virtual async Task<AuthenticationHeaderValue> GetHeaderAsync(CancellationToken ct = default)
    {
        var pat = Environment.GetEnvironmentVariable(PatVariable);
        if (!string.IsNullOrWhiteSpace(pat))
        {
            var raw = Convert.ToBase64String(Encoding.ASCII.GetBytes($":{pat.Trim()}"));
            return new AuthenticationHeaderValue("Basic", raw);
        }

        return new AuthenticationHeaderValue("Bearer", await GetAzureCliTokenAsync(ct));
    }

    private static async Task<string> GetAzureCliTokenAsync(CancellationToken ct)
    {
        var args = $"account get-access-token --resource {AzdoResourceId} --query accessToken -o tsv";
        var isWindows = OperatingSystem.IsWindows();
        var startInfo = new ProcessStartInfo
        {
            FileName = isWindows ? "cmd.exe" : "az",
            Arguments = isWindows ? $"/c az {args}" : args,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        try
        {
            using var process = Process.Start(startInfo)!;
            // Never let the child share the MCP stdio channel.
            process.StandardInput.Close();
            var output = await process.StandardOutput.ReadToEndAsync(ct);
            var error = await process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            if (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
            {
                return output.Trim();
            }

            throw new InvalidOperationException(NoCredentialMessage(error.Trim()));
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException(NoCredentialMessage("Azure CLI (az) was not found."));
        }
    }

    private static string NoCredentialMessage(string detail) =>
        $"No credentials. Set the {PatVariable} environment variable to a PAT with 'Work Items (Read)' scope, "
        + $"or sign in with 'az login'. {detail}";
}
