using GitManager.Models;
using GitManager.Services.Remote;

namespace GitManager.Services;

public interface IGitRunner
{
    RemoteSshRunner? Remote { get; }

    Task<GitResult> RunAsync(
        string? directory,
        IEnumerable<string> arguments,
        bool allowFailure = false,
        CancellationToken cancellationToken = default,
        bool strictUtf8 = false,
        string? standardInput = null,
        bool binaryOutput = false);
}
