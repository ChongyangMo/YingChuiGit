using System.IO;
using GitManager.Models;
using GitManager.Services.Remote;

namespace GitManager.Services;

public sealed partial class GitRepositoryService(GitRunner runner, GitHub.GitHubOptions? gitHubOptions = null, Func<ServiceCloud.ServiceCloudOptions>? serviceCloudOptions = null)
{
    public GitRunner Runner { get; } = runner;
    private RemoteFileSystem? _remoteFiles;
    internal RemoteFileSystem RemoteFiles => _remoteFiles ??= new(Runner.Remote ?? throw new InvalidOperationException("当前未配置远端 SSH 执行器。"));
    private GitHub.GitHubOptions GitHubOptions { get; } = gitHubOptions ?? new();
    private ServiceCloud.ServiceCloudOptions CloudOptions() => serviceCloudOptions?.Invoke() ?? new();
    private Task<GitResult> Run(string root, params string[] args) => Runner.RunAsync(root, args);

    public async Task<string> OpenAsync(string directory, CancellationToken cancellationToken = default)
    {
        if (RemoteRepositoryPath.TryParse(directory, out string alias, out string remoteDir))
        {
            var remoteResult = await Runner.RunAsync(directory, ["rev-parse", "--show-toplevel", "--show-prefix"], allowFailure: true, cancellationToken: cancellationToken);
            if (remoteResult.ExitCode != 0)
            {
                if (remoteResult.ExitCode == 255)
                    throw new IOException("无法连接到远端主机：" + (string.IsNullOrWhiteSpace(remoteResult.Error) ? alias : remoteResult.Error.Trim()));
                throw new InvalidOperationException("远端目录不是有效的 Git 仓库：" + remoteDir);
            }
            string[] lines = remoteResult.Output.Replace("\r\n", "\n").Split('\n');
            string topLevel = RemoteRepositoryPath.NormalizePosix(lines.Length > 0 ? lines[0].Trim() : "");
            string prefix = lines.Length > 1 ? lines[1].Trim() : "";
            if (topLevel.Length == 0)
                throw new InvalidOperationException("无法识别远端仓库根目录：" + remoteDir);
            if (prefix.Length > 0)
                throw new InvalidOperationException("请选择远端仓库根目录，当前目录属于上级仓库：" + topLevel);
            return RemoteRepositoryPath.Format(alias, topLevel);
        }
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("仓库目录不存在。" + directory);
        var result = await Runner.RunAsync(directory, ["rev-parse", "--show-toplevel"], allowFailure: true, cancellationToken: cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException("这个目录尚未建立 Git 仓库，请使用“新建仓库”。");
        string root = Path.GetFullPath(result.Output.Trim());
        if (!string.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请选择仓库根目录，当前目录属于上级仓库：" + root);
        return Repositories.RepositoryPaths.Actual(root);
    }

    public async Task<string> InitializeAsync(string directory)
    {
        if (File.Exists(Path.Combine(directory, ".git")) || Directory.Exists(Path.Combine(directory, ".git")))
            throw new InvalidOperationException("所选目录已经是仓库，请直接添加。");
        await Run(directory, "init", "--initial-branch=main", ".");
        AppLog.Write("已建立本地仓库：" + directory);
        return await OpenAsync(directory);
    }

    public async Task<string> CloneAsync(string url, string destination, string? proxyUrl = null, string? credentialUsername = null)
    {
        ValidateRemote(url);
        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any()) throw new InvalidOperationException("克隆目标必须是空目录。");
        List<string> arguments = [];
        var cloud = CloudOptions();
        if (IsCloudHttpUrl(url, cloud)) proxyUrl = cloud.ProxyUrl;
        if (proxyUrl is not null)
        {
            ServiceCloud.ServiceCloudClient.ParseProxy(proxyUrl);
            arguments.AddRange(["-c", "remote.origin.proxy=" + proxyUrl.Trim(), "-c", "http.proxy=" + proxyUrl.Trim()]);
        }
        if (credentialUsername is not null && Uri.TryCreate(url, UriKind.Absolute, out var credentialUri) && credentialUri.Scheme is "http" or "https")
        {
            string authority = credentialUri.GetLeftPart(UriPartial.Authority);
            arguments.AddRange(["-c", "credential." + authority + ".username=" + credentialUsername, "-c", "credential.credentialStore=wincredman", "-c", "credential.helper=manager"]);
        }
        arguments.AddRange(["clone", "--", url, destination]);
        await Runner.RunAsync(null, arguments);
        return await OpenAsync(destination);
    }

    public async Task<RepositorySnapshot> ReadAsync(string root)
    {
        await OpenAsync(root);
        var branchTask = Runner.RunAsync(root, ["symbolic-ref", "--quiet", "--short", "HEAD"], true);
        var headTask = Runner.RunAsync(root, ["rev-parse", "--verify", "HEAD"], true);
        var branchesTask = Run(root, "for-each-ref", "--format=%(refname:short)", "refs/heads/");
        var changesTask = ReadChangesAsync(root);
        var remoteTask = ReadConfigAsync(root, "remote.origin.url");
        var identityTask = ReadCommitIdentityAsync(root);
        await Task.WhenAll(branchTask, headTask, branchesTask, changesTask, remoteTask, identityTask);
        var branch = await branchTask;
        var head = await headTask;
        string current = branch.ExitCode == 0 ? branch.Output.Trim() : "分离 HEAD";
        var branches = (await branchesTask).Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        if (!branches.Contains(current)) branches.Insert(0, current);
        var changes = await changesTask;
        List<CommitInfo> commits = [];
        if (head.ExitCode == 0)
        {
            commits = await ReadCommitsAsync(root, head.Output.Trim());
        }
        var identity = await identityTask;
        return new(current, branches, changes, commits, await remoteTask, identity.Name, identity.Email, head.ExitCode == 0);
    }

    public async Task<List<ChangedFile>> ReadChangesAsync(string root, CancellationToken cancellationToken = default)
    {
        // 状态读取不刷新磁盘索引，允许用户浏览时后台同时提交。
        string output = (await Runner.RunAsync(root, ["--no-optional-locks", "status", "--porcelain=v1", "-z", "--untracked-files=all"], cancellationToken: cancellationToken)).Output;
        string[] entries = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        List<ChangedFile> result = [];
        for (int i = 0; i < entries.Length; i++)
        {
            string entry = entries[i];
            if (entry.Length < 4) continue;
            string? oldPath = (entry[0] is 'R' or 'C' || entry[1] is 'R' or 'C') && i + 1 < entries.Length ? entries[++i] : null;
            result.Add(new(entry[3..], oldPath, entry[0], entry[1]));
        }
        return result;
    }

    public async Task<string> ReadConfigAsync(string root, string name)
    {
        var result = await Runner.RunAsync(root, ["config", "--get", name], true);
        if (result.ExitCode is not (0 or 1)) throw new InvalidOperationException("读取 Git 配置失败：" + result.Error);
        return result.Output.Trim();
    }

    public async Task<List<HistoryFile>> ReadHistoryFilesAsync(string root, CommitInfo commit)
        => (await _historyFiles.GetAsync(HistoryKey(root, commit.Hash + "\0" + commit.FirstParent), () => ReadHistoryFilesCoreAsync(root, commit))).ToList();

    private async Task<List<HistoryFile>> ReadHistoryFilesCoreAsync(string root, CommitInfo commit)
    {
        string[] args = commit.FirstParent.Length == 0
            ? ["diff-tree", "--root", "--no-commit-id", "--name-status", "--no-renames", "-r", "-z", commit.Hash, "--"]
            : ["diff", "--name-status", "--no-renames", "-z", commit.FirstParent, commit.Hash, "--"];
        string[] fields = (await Run(root, args)).Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        List<HistoryFile> files = [];
        for (int i = 0; i + 1 < fields.Length; i += 2)
            files.Add(new(fields[i + 1], fields[i] switch { "A" => "新增", "D" => "删除", _ => "修改" }));
        return files;
    }
}
