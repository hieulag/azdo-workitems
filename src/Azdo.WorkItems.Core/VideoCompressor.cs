using System.Diagnostics;

namespace Azdo.WorkItems;

public interface IVideoCompressor
{
    // Writes a copy of source no larger than maxBytes to target; returns false when it cannot.
    bool TryCompress(string source, string target, long maxBytes);
}

// Re-encodes with ffmpeg (AZDO_FFMPEG or PATH), lowering resolution and frame rate until the file fits.
public sealed class FfmpegVideoCompressor : IVideoCompressor
{
    public const string FfmpegVariable = "AZDO_FFMPEG";
    private static readonly (int Height, int Fps, int Crf)[] Attempts = [(720, 15, 36), (540, 12, 40), (360, 10, 44)];

    public bool TryCompress(string source, string target, long maxBytes)
    {
        var ffmpeg = Environment.GetEnvironmentVariable(FfmpegVariable);
        if (string.IsNullOrWhiteSpace(ffmpeg))
            ffmpeg = "ffmpeg";

        var temp = target + ".tmp.webm";
        foreach (var (height, fps, crf) in Attempts)
        {
            Console.Error.WriteLine($"Compressing {Path.GetFileName(source)} to fit Azure DevOps ({height}p, {fps} fps)...");
            if (!Run(ffmpeg, source, temp, height, fps, crf))
            {
                File.Delete(temp);
                return false;
            }

            if (new FileInfo(temp).Length <= maxBytes)
            {
                File.Move(temp, target, overwrite: true);
                return true;
            }
        }

        File.Delete(temp);
        return false;
    }

    private static bool Run(string ffmpeg, string source, string target, int height, int fps, int crf)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpeg,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[]
        {
            "-hide_banner", "-loglevel", "error", "-y", "-i", source, "-an",
            "-vf", $"scale=-2:'min({height},ih)',fps={fps}",
            "-c:v", "libvpx-vp9", "-crf", crf.ToString(), "-b:v", "0", "-row-mt", "1", "-cpu-used", "4", target,
        })
            startInfo.ArgumentList.Add(arg);

        try
        {
            using var process = Process.Start(startInfo)!;
            process.StandardInput.Close();
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            if (!process.WaitForExit(TimeSpan.FromMinutes(30)))
            {
                process.Kill(entireProcessTree: true);
                return false;
            }

            return process.ExitCode == 0 && File.Exists(target);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
