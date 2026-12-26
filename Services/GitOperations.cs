using System.IO;
using GitManager.Models;
using GitManager.Services.Remote;

namespace GitManager.Services;

public sealed partial class GitRepositoryService
{
    public async Task CommitAsync(string root, IReadOnlyList<ChangedFile> files, string message, string? remote = null)
    {
        if (string.IsNullOrWhiteSpace(message)) throw new InvalidOperationException("请填写提交说明。");
        if (files.Count == 0) throw new InvalidOperationException("请勾选需要提交的文件。");
        if ((await ReadChangesAsync(root)).Any(file => file.IsConflict)) throw new InvalidOperationException("仓库中存在冲突，请先解决冲突后再提交。");
        await EnsureNoOperationAsync(root);
        string[] paths = files.SelectMany(file => file.Paths).Distinct(StringComparer.Ordinal).ToArray();
        var indexedPaths = (await Run(root, "ls-files", "-z")).Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        string[] stagePaths;
        if (RemoteRepositoryPath.IsRemote(root))
        {
            string[] unindexed = paths.Where(path => !indexedPaths.Contains(path)).ToArray();
            var existing = await RemoteFiles.FilterExistingPathsAsync(root, unindexed);
            stagePaths = paths.Where(path => indexedPaths.Contains(path) || existing.Contains(path)).ToArray();
        }
        else
        {
            stagePaths = paths.Where(path => indexedPaths.Contains(path) || File.Exists(Path.Combine(root, path)) || Directory.Exists(Path.Combine(root, path))).ToArray();
        }
        if (stagePaths.Length > 0) await RunWithPathsAsync(root, ["add", "-A"], stagePaths);
        await RunWithPathsAsync(root, ["commit", "--only", "-m", message.Trim()], paths, remote);
        AppLog.Write("已保存本地提交：" + root);
    }

    public async Task SwitchBranchAsync(string root, string branch, bool create = false, bool stashChanges = false)
    {
        await EnsureNoOperationAsync(root);
        var changes = await ReadChangesAsync(root);
        if (changes.Count > 0)
        {
            if (!stashChanges) throw new InvalidOperationException("请先提交当前修改，再切换分支。");
            if (changes.Any(file => file.IsConflict)) throw new InvalidOperationException("仓库存在冲突，请先解决冲突后再切换分支。");
            await Runner.RunAsync(root, ["stash", "push", "--include-untracked", "--message", $"GitManager 切分支前自动暂存 {DateTime.Now:yyyy-MM-dd HH:mm:ss}"]);
            AppLog.Write("切换分支前已自动暂存未提交修改：" + root);
        }
        await Run(root, "check-ref-format", "--branch", branch);
        await Runner.RunAsync(root, create ? ["switch", "-c", branch] : ["switch", branch]);
        AppLog.Write("已切换分支：" + branch);
    }

    public async Task DiscardFileAsync(string root, ChangedFile file)
    {
        await EnsureNoOperationAsync(root);
        if (file.IsConflict) throw new InvalidOperationException("冲突文件请在顶部冲突栏选择处理方式。");
        if (RemoteRepositoryPath.IsRemote(root))
        {
            if (file.IsUntracked)
                throw new InvalidOperationException("远端仓库暂不支持直接删除未跟踪文件，请在远端主机处理。");
            string[] remotePaths = file.Paths.Distinct(StringComparer.Ordinal).ToArray();
            var remoteHead = await Runner.RunAsync(root, ["rev-parse", "--verify", "HEAD"], true);
            if (file.IndexState == 'A' || remoteHead.ExitCode != 0)
            {
                await RunWithPathsAsync(root, ["rm", "--cached", "-f", "--ignore-unmatch"], remotePaths);
                AppLog.Write("已取消远端新增文件暂存：" + file.Path);
                return;
            }
            await RunWithPathsAsync(root, ["restore", "--source=HEAD", "--staged", "--worktree"], remotePaths);
            AppLog.Write("已撤销远端文件改动：" + file.Path);
            return;
        }
        if (file.IsUntracked)
        {
            string fullPath = ResolveInsideRoot(root, file.Path);
            if (File.Exists(fullPath))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(fullPath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else if (Directory.Exists(fullPath))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(fullPath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            AppLog.Write("已将未跟踪文件移到回收站：" + file.Path);
            return;
        }
        string[] paths = file.Paths.Distinct(StringComparer.Ordinal).ToArray();
        // 如果是全新暂存的新增文件（HEAD 中不存在），先取消暂存再移入回收站。
        var headCheck = await Runner.RunAsync(root, ["rev-parse", "--verify", "HEAD"], true);
        bool hasHead = headCheck.ExitCode == 0;
        if (file.IndexState == 'A' || !hasHead)
        {
            await RunWithPathsAsync(root, ["rm", "--cached", "-f", "--ignore-unmatch"], paths);
            string fullPath = ResolveInsideRoot(root, file.Path);
            if (File.Exists(fullPath))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(fullPath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            AppLog.Write("已撤销新增文件并移到回收站：" + file.Path);
            return;
        }
        await RunWithPathsAsync(root, ["restore", "--source=HEAD", "--staged", "--worktree"], paths);
        if (file.OriginalPath is not null && !string.Equals(file.OriginalPath, file.Path, StringComparison.OrdinalIgnoreCase))
        {
            string renamedPath = ResolveInsideRoot(root, file.Path);
            if (File.Exists(renamedPath))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(renamedPath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        AppLog.Write("已撤销文件改动：" + file.Path);
    }

    public async Task AddToGitIgnoreAsync(string root, string relativePath)
    {
        if (RemoteRepositoryPath.IsRemote(root))
            throw new InvalidOperationException("远端仓库暂不支持直接修改 .gitignore。");
        string normalized = relativePath.Replace('\\', '/').Trim();
        if (normalized.Length == 0) return;
        string ignoreFile = Path.Combine(root, ".gitignore");
        string existing = File.Exists(ignoreFile) ? await File.ReadAllTextAsync(ignoreFile) : "";
        var lines = existing.Replace("\r\n", "\n").Split('\n', StringSplitOptions.TrimEntries);
        if (lines.Contains(normalized, StringComparer.Ordinal)) return;
        string prefix = existing.Length > 0 && !existing.EndsWith('\n') ? Environment.NewLine : "";
        await File.AppendAllTextAsync(ignoreFile, prefix + normalized + Environment.NewLine, new System.Text.UTF8Encoding(false));
        AppLog.Write("已添加到忽略列表：" + normalized);
    }

    public Task SaveIdentityAsync(string root, string name, string email) => UpdateLocalCommitIdentityAsync(root, name, email);

    internal async Task UpdateLocalCommitIdentityAsync(string root, string? name, string? email)
    {
        if (name is not null)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("请填写提交姓名。");
            await Run(root, "config", "--local", "user.name", name.Trim());
        }
        if (email is null) return;
        if (email.Trim() is { Length: > 0 } localEmail)
        {
            await Run(root, "config", "--local", "user.email", localEmail);
            return;
        }
        var cleared = await Runner.RunAsync(root, ["config", "--local", "--unset-all", "user.email"], allowFailure: true);
        if (cleared.ExitCode is not (0 or 5)) throw new InvalidOperationException("清除仓库提交邮箱失败：" + cleared.Error);
    }

    public async Task SaveRemoteAsync(string root, string url, string remote = "origin")
    {
        ValidateRemote(url);
        var remotes = (await Run(root, "remote")).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        await Runner.RunAsync(root, remotes.Contains(remote) ? ["remote", "set-url", remote, url.Trim()] : ["remote", "add", remote, url.Trim()]);
        AppLog.Write("已更新仓库远程地址");
    }

    public async Task SynchronizeAsync(string root, string operation)
    {
        await SynchronizeVersionsAsync(root, null, operation);
    }

    public async Task EnsureNoOperationAsync(string root)
    {
        string metadata = (await Run(root, "rev-parse", "--absolute-git-dir")).Output.Trim();
        string[] markers = ["MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "rebase-merge", "rebase-apply", "BISECT_LOG"];
        if (RemoteRepositoryPath.IsRemote(root))
        {
            if (await RemoteFiles.HasAnyGitMarkerAsync(root, metadata, markers))
                throw new InvalidOperationException("仓库正在合并、变基或执行其他操作，请先完成或取消该操作。");
            return;
        }
        foreach (string marker in markers)
            if (File.Exists(Path.Combine(metadata, marker)) || Directory.Exists(Path.Combine(metadata, marker)))
                throw new InvalidOperationException("仓库正在合并、变基或执行其他操作，请先完成或取消该操作。");
    }

    public static void ValidateRemote(string url)
    {
        string trimmed = url?.Trim() ?? "";
        if (trimmed.Length == 0 || trimmed.StartsWith('-') || trimmed.Any(char.IsControl))
            throw new InvalidOperationException("请输入有效的远程仓库地址。");
        if (trimmed.StartsWith("ext::", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("fd::", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("::", StringComparison.Ordinal))
            throw new InvalidOperationException("不支持危险的 Git 传输协议地址。");
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme is "https" or "http")
            {
                if (!string.IsNullOrEmpty(uri.UserInfo))
                    throw new InvalidOperationException("请勿在地址中填写密码或令牌，请使用 Git 凭据管理器登录。");
                return;
            }
            if (uri.Scheme is "ssh" or "git" or "file") return;
            if (!Path.IsPathRooted(trimmed))
                throw new InvalidOperationException($"不支持的远程仓库协议：{uri.Scheme}");
        }
    }

    internal static string ResolveInsideRoot(string root, string relativePath)
    {
        string fullRoot = Path.GetFullPath(root);
        string normalizedRoot = fullRoot.EndsWith(Path.DirectorySeparatorChar) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(Path.Combine(fullRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!candidate.Equals(fullRoot, StringComparison.OrdinalIgnoreCase)
            && !candidate.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("文件路径超出仓库根目录范围：" + relativePath);
        return candidate;
    }

    private async Task RunWithPathsAsync(string root, IEnumerable<string> command, IEnumerable<string> paths, string? remote = null)
    {
        string nulPaths = string.Join('\0', paths) + '\0';
        if (RemoteRepositoryPath.IsRemote(root))
        {
            string[] remoteArgs = command.Concat(["--pathspec-from-file=-", "--pathspec-file-nul"]).ToArray();
            if (remoteArgs[0] == "commit") await RunWithCommitIdentityAsync(root, remoteArgs, remote: remote, standardInput: nulPaths);
            else await Runner.RunAsync(root, remoteArgs, standardInput: nulPaths);
            return;
        }
        string directory = Path.Combine(SettingsStore.DataDirectory, "pathspecs");
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            await File.WriteAllTextAsync(file, nulPaths, new System.Text.UTF8Encoding(false));
            string[] arguments = command.Concat(["--pathspec-from-file=" + file, "--pathspec-file-nul"]).ToArray();
            if (arguments[0] == "commit") await RunWithCommitIdentityAsync(root, arguments, remote: remote);
            else await Runner.RunAsync(root, arguments);
        }
        finally
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write("清理临时路径清单失败", ex); }
        }
    }
}
