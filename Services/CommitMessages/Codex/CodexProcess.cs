using System.Diagnostics;
using System.IO;
using System.Text;
using GitManager.Services.Processes;

namespace GitManager.Services.CommitMessages;

internal static class CodexProcess
{
    public static string? FindExecutable(CodexOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ExecutablePath))
            return Path.IsPathFullyQualified(options.ExecutablePath) && File.Exists(options.ExecutablePath) ? options.ExecutablePath : null;
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI", "Codex", "bin");
        try
        {
            return Directory.Exists(root) ? Directory.EnumerateDirectories(root)
                .OrderByDescending(Directory.GetLastWriteTimeUtc).Select(path => Path.Combine(path, "codex.exe"))
                .FirstOrDefault(File.Exists) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static async Task<(int ExitCode, string Output, string Error)> RunAsync(string executable, IEnumerable<string> arguments,
        string directory, string? input, int seconds, CancellationToken token)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        var result = await ExternalProcessRunner.RunAsync(
            start,
            TimeSpan.FromSeconds(seconds),
            token,
            standardInput: input,
            timeoutMessage: "Codex 总结等待超时。").ConfigureAwait(false);
        return (result.ExitCode, result.Output, result.Error);
    }
}
