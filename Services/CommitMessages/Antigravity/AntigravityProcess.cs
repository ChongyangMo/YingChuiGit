using System.Diagnostics;
using System.IO;
using System.Text;
using GitManager.Services.Processes;

namespace GitManager.Services.CommitMessages;

internal static class AntigravityProcess
{
    public static string? FindExecutable(AntigravityOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ExecutablePath))
            return Path.IsPathFullyQualified(options.ExecutablePath) && File.Exists(options.ExecutablePath) ? options.ExecutablePath : null;

        var candidates = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin", "agy.exe")
        };
        candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(dir => Path.Combine(dir.Trim('"'), "agy.exe")));

        foreach (string path in candidates)
        {
            try { if (File.Exists(path)) return path; }
            catch (Exception ex) when (ex is ArgumentException or IOException) { }
        }
        return null;
    }

    public static async Task<(int ExitCode, string Output, string Error)> RunAsync(string executable, IEnumerable<string> arguments,
        string directory, string? input, int seconds, CancellationToken token)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = directory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);

        var result = await ExternalProcessRunner.RunAsync(
            start,
            TimeSpan.FromSeconds(seconds),
            token,
            standardInput: input,
            timeoutMessage: "Antigravity 总结等待超时。").ConfigureAwait(false);
        return (result.ExitCode, result.Output, result.Error);
    }
}
