using System.Text;

namespace GitManager.Services.Remote;

public sealed record RemoteHttpAuth(string ScopeUrl, string AuthorizationHeader);

// 当通过非交互 SSH 操作远端主机（如 Mac）的 HTTPS Git 仓库时，macOS 钥匙串会拒绝访问。
// 此处复用 Windows 本机 Git 凭据管理器中的已有凭据，仅在内存中组装一次性 Basic 认证头，通过 SSH 标准输入透传，不落盘、不写入命令行或日志。
public static class RemoteGitCredentials
{
    public static async Task<RemoteHttpAuth?> TryResolveAsync(GitRunner localRunner, string remoteUrl, CancellationToken token)
    {
        if (!Uri.TryCreate(remoteUrl.Trim(), UriKind.Absolute, out var uri)) return null;
        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return null;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return null;

        var result = await localRunner.RunAsync(null, ["-c", "credential.interactive=false", "credential", "fill"],
            allowFailure: true, cancellationToken: token, standardInput: "url=" + uri.AbsoluteUri + "\n\n").ConfigureAwait(false);
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Output)) return null;

        string username = "", password = "";
        foreach (string rawLine in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.TrimEnd('\r');
            if (line.StartsWith("username=", StringComparison.Ordinal)) username = line[9..];
            else if (line.StartsWith("password=", StringComparison.Ordinal)) password = line[9..];
        }
        if (string.IsNullOrEmpty(password)) return null;
        if (string.IsNullOrEmpty(username)) username = "x-access-token";

        string scopeUrl = $"{uri.Scheme}://{uri.Authority}/";
        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
        return new(scopeUrl, "Authorization: Basic " + encoded);
    }

    private static readonly HashSet<string> OptionsWithSeparateValue = new(StringComparer.OrdinalIgnoreCase)
    {
        "-c", "-C", "--git-dir", "--work-tree", "--namespace", "--super-prefix", "--config-env",
        "--depth", "--shallow-since", "--shallow-exclude", "--negotiation-tip", "--negotiate-only",
        "-j", "--jobs", "--upload-pack", "--receive-pack", "--exec", "--reference", "--filter",
        "--recurse-submodules", "--repo", "-o", "--push-option", "--signed", "--refmap", "--server-option",
        "--strategy", "-s", "-X", "--strategy-option", "--cleanup"
    };

    public static string? ExtractRemoteName(string[] args)
    {
        string? command = null;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--") break;
            if (OptionsWithSeparateValue.Contains(arg)) { i++; continue; }
            if (arg.StartsWith('-')) continue;
            if (command is null) { command = arg; continue; }
            if (command.Equals("push", StringComparison.OrdinalIgnoreCase)
                || command.Equals("fetch", StringComparison.OrdinalIgnoreCase)
                || command.Equals("pull", StringComparison.OrdinalIgnoreCase)
                || command.Equals("ls-remote", StringComparison.OrdinalIgnoreCase))
            {
                return arg;
            }
            return null;
        }
        return command is not null ? "origin" : null;
    }

    public static bool IsPushCommand(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--") break;
            if (OptionsWithSeparateValue.Contains(arg)) { i++; continue; }
            if (arg.StartsWith('-')) continue;
            return arg.Equals("push", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }
}
