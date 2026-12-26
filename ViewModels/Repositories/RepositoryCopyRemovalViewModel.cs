using GitManager.Models;
using GitManager.Services;
using GitManager.Services.Repositories.Copies;

namespace GitManager.ViewModels;

public sealed record RepositoryRemovalFeedback(Action<string, bool> ReportProgress, Action<string> ReportError, CancellationToken CancellationToken);

public sealed partial class MainViewModel
{
    public async Task<bool> RemoveRepositoryCopyAsync(RepositoryBookmark bookmark, bool deleteLocal,
        Func<IReadOnlyList<DirectoryLockHolder>, bool>? confirmRelease = null, GitHubRepositoryDeletionTarget? remoteTarget = null,
        RepositoryRemovalFeedback? feedback = null)
    {
        string message = remoteTarget is not null ? "正在删除本地和远程仓库" : deleteLocal ? "正在删除本地仓库" : "正在移除仓库记录";
        void ReportProgress(string stage, bool canCancel = false)
        {
            if (feedback is null) return;
            feedback.ReportProgress(stage, canCancel);
            AppLog.Write($"仓库删除进度（{bookmark.Name}）：{stage}");
        }
        bool BlockedByAutoUpload() => _autoUploadWriteRoot is not null && (remoteTarget is not null || IsRepositoryAutoUploading
            || string.Equals(_autoUploadWriteRoot, bookmark.Path, StringComparison.OrdinalIgnoreCase));
        if (feedback is not null)
        {
            AppLog.Write($"已确认{(remoteTarget is not null ? "同步删除本地和 GitHub 仓库" : "删除本地仓库")}：{bookmark.Path}");
            while (BlockedByAutoUpload() && _autoUploadWriteFinished is { } waiting)
            {
                ReportProgress("等待自动同步完成", true);
                await waiting.Task.WaitAsync(feedback.CancellationToken);
            }
            feedback.CancellationToken.ThrowIfCancellationRequested();
            if (_disposed || !Repositories.Contains(bookmark))
            {
                feedback.ReportError("仓库记录已变化，请重新打开删除窗口。");
                return false;
            }
            ReportProgress("正在停止后台刷新");
        }
        else if (BlockedByAutoUpload())
        {
            Status = "正在自动同步，请完成后再删除";
            return false;
        }
        bool removed = false;
        string? result = null;
        await ExecuteAsync(message, async () =>
        {
            if (!Repositories.Contains(bookmark))
            {
                feedback?.ReportError("仓库记录已变化，请重新打开删除窗口。");
                return;
            }
            var previousRepositories = Settings.Value.Repositories;
            var previousIgnored = Settings.Value.IgnoredRepositories;
            var previousManualDependencies = Settings.Value.ManuallyAddedDependencyRepositories;
            string? previousLast = Settings.Value.LastRepository;
            var remaining = Repositories.Where(item => item != bookmark).ToArray();
            Settings.Value.Repositories = remaining.Select(item => item.Path).ToList();
            Settings.Value.IgnoredRepositories = previousIgnored.Append(bookmark.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Settings.Value.ManuallyAddedDependencyRepositories = previousManualDependencies
                .Where(path => !string.Equals(path, bookmark.Path, StringComparison.OrdinalIgnoreCase)).ToList();
            if (Repository == bookmark) Settings.Value.LastRepository = remaining.FirstOrDefault()?.Path;
            try { Settings.Save(); }
            catch
            {
                Settings.Value.Repositories = previousRepositories;
                Settings.Value.IgnoredRepositories = previousIgnored;
                Settings.Value.ManuallyAddedDependencyRepositories = previousManualDependencies;
                Settings.Value.LastRepository = previousLast;
                throw;
            }
            bool remoteDeleted = false;
            async Task DeleteRemoteAsync()
            {
                await Git.DeleteGitHubRepositoryAsync(bookmark.Path, remoteTarget!, stage => ReportProgress(stage), _lifetimeCancellation.Token);
                remoteDeleted = true;
                // 在回收本地目录前记住远程删除结果，阻止其他副本自动重建该仓库。
                Settings.Save();
            }
            try
            {
                if (deleteLocal)
                {
                    // 只等这个仓库的读取，已移出配置的仓库不会继续预读。
                    if (_workspaceReads.TryGetValue(bookmark.Path, out var read) && !read.Content.IsCompleted)
                    {
                        ReportProgress("正在等待当前仓库读取结束");
                        try { await read.Content; } catch { /* 读取失败后仍由删除操作校验目录。 */ }
                    }
                    result = await new RepositoryLocalDeletion(Git).RecycleAsync(bookmark,
                        remaining.Select(item => item.Path).ToArray(), confirmRelease, remoteTarget is null ? null : DeleteRemoteAsync,
                        stage => ReportProgress(stage));
                }
            }
            catch (Exception ex)
            {
                Settings.Value.Repositories = previousRepositories;
                Settings.Value.IgnoredRepositories = previousIgnored;
                Settings.Value.ManuallyAddedDependencyRepositories = previousManualDependencies;
                Settings.Value.LastRepository = previousLast;
                try { Settings.Save(); }
                catch (Exception saveError)
                {
                    AppLog.Write("恢复仓库记录失败", saveError);
                    string prefix = remoteDeleted ? $"GitHub 仓库 {remoteTarget!.Address.FullName} 已删除。" : "";
                    throw new InvalidOperationException(prefix + $"本地删除未完成，无法保存恢复的仓库记录：{saveError.Message}", ex);
                }
                if (remoteDeleted)
                    throw new InvalidOperationException($"GitHub 仓库 {remoteTarget!.Address.FullName} 已删除。本地删除未完成：{ex.Message}", ex);
                throw;
            }
            ReportProgress("正在更新仓库列表");
            CleanupRemovedRepositoryState(bookmark.Path);
            if (Repository == bookmark)
            {
                CancelCommitSummary();
                Repository = null;
                ClearWorkspace();
                SetWorkspaceLoading(false);
                SetWorkspaceLoadError("");
                _fetchAfterOperation = _refreshAfterOperation = false;
            }
            Repositories.Remove(bookmark);
            removed = true;
            AppLog.Write((deleteLocal ? "已删除本地仓库并移除记录：" : "已移除仓库记录：") + bookmark.Path);
            if (!HasRepository && remaining.FirstOrDefault() is { } next)
            {
                ReportProgress("删除完成，正在打开下一个仓库");
                await OpenCoreAsync(next.Path);
            }
            if (result is not null) Status = remoteDeleted ? result + "，已删除 GitHub 仓库 " + remoteTarget!.Address.FullName : result;
        }, feedback?.ReportError);
        return removed;
    }
}
