using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using GitManager.Models;

namespace GitManager.Services.Processes;

public static class ExternalProcessRunner
{
    public static async Task<GitResult> RunAsync(
        ProcessStartInfo startInfo,
        TimeSpan timeoutDuration,
        CancellationToken cancellationToken,
        CancellationToken lifetime = default,
        string? standardInput = null,
        string? timeoutMessage = null)
    {
        using var process = new Process { StartInfo = startInfo };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime);
        timeout.CancelAfter(timeoutDuration);
        process.Start();
        using var cancellation = timeout.Token.Register(() => TryKillProcessTree(process));

        Task<string> outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
        Task<string> errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
        Task inputTask = WriteInputAsync(process, standardInput, timeout.Token);

        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await inputTask.ConfigureAwait(false);
            string output = await outputTask.ConfigureAwait(false);
            string error = AppLog.Clean(await errorTask.ConfigureAwait(false));
            return new GitResult(process.ExitCode, output, error);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            using var exitWait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await process.WaitForExitAsync(exitWait.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            try { await Task.WhenAll(outputTask, errorTask, inputTask).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or IOException) { }
            cancellationToken.ThrowIfCancellationRequested();
            lifetime.ThrowIfCancellationRequested();
            throw new TimeoutException(timeoutMessage ?? "外部进程执行超时。");
        }
    }

    private static async Task WriteInputAsync(Process process, string? standardInput, CancellationToken token)
    {
        try
        {
            if (standardInput is not null)
                await process.StandardInput.WriteAsync(standardInput.AsMemory(), token).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // 子进程提前退出时会断开标准输入管道，保留其真实退出码与错误输出。
        }
        finally
        {
            try { process.StandardInput.Close(); }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
        }
    }

    public static void TryKillProcessTree(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }
}
