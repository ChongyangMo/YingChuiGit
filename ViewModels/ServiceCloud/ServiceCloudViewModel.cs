using GitManager.Models;
using GitManager.Services;
using GitManager.Services.ServiceCloud;

namespace GitManager.ViewModels;

public sealed partial class MainViewModel
{
    public async Task ConnectServiceCloudAsync(CloudConnection connection)
    {
        _autoUploadRetryAt.Clear();
        await ExecuteAsync("正在同步服务云", async () =>
        {
            if (connection.CloneDirectory is { } directory)
                await OpenCoreAsync(await Git.CloneAsync(connection.RepositoryUrl, directory, connection.ProxyUrl, connection.Username));
            if (!HasRepository) throw new InvalidOperationException("请先选择本地仓库。");
            try
            {
                SelectedRemoteBranch = await Git.ConnectServiceCloudAsync(Root, connection.BaseUrl, connection.Username, connection.RepositoryUrl, connection.ProxyUrl);
                await TryRefreshServiceCloudIdentityAsync(Root);
                await RefreshVersionsCoreAsync();
                var outcome = connection.CloneDirectory is null
                    ? await Git.SynchronizeVersionsAsync(Root, SelectedRemoteBranch, "sync", fetch: false)
                    : new SyncOutcome("服务云仓库已克隆");
                if (outcome.HasConflicts) ActiveTab = ChangesTab;
                Status = outcome.Message;
                AppLog.Write("服务云仓库同步完成");
            }
            finally { _workspaceCache.Remove(Root); await RefreshCoreAsync(); }
        });
        if (!_disposed && HasRepository && (IsAutoCommitEnabled || IsAutoPushEnabled || IsAutoMergeEnabled))
            _ = RunAutoUploadAsync();
    }

    public async Task SyncServiceCloudAfterLoginAsync()
    {
        _autoUploadRetryAt.Clear();
        if (!HasRepository)
        {
            UpdateAutoPushCountdown();
            return;
        }
        var linked = await Git.FindLinkedServiceCloudRemoteAsync(Root);
        if (linked is null)
        {
            UpdateAutoPushCountdown();
            return;
        }
        await ExecuteAsync("正在同步服务云", async () =>
        {
            try
            {
                await Git.SyncLinkedServiceCloudAccessAsync(Root);
                await TryRefreshServiceCloudIdentityAsync(Root);
                await Git.FetchVersionsAsync(Root, linked.RemoteName);
                await RefreshVersionsCoreAsync();
                if (_versions?.LocalHead is null)
                {
                    Status = "已刷新服务云状态";
                    AppLog.Write("服务云登录后已刷新当前仓库");
                    return;
                }
                var target = RemoteBranches.FirstOrDefault(branch => branch.RemoteName == linked.RemoteName && branch.Name == Branch)
                    ?? RemoteBranches.FirstOrDefault(branch => branch.RemoteName == linked.RemoteName)
                    ?? (Branch.Length > 0 && Branch != "分离 HEAD" ? new RemoteBranch(linked.RemoteName, Branch) : SelectedRemoteBranch);
                if (target is not null) SelectedRemoteBranch = target;
                var outcome = await Git.SynchronizeVersionsAsync(Root, SelectedRemoteBranch, "sync", fetch: false);
                if (outcome.HasConflicts) ActiveTab = ChangesTab;
                Status = outcome.Message;
                AppLog.Write("服务云登录后已同步当前仓库");
            }
            finally { _workspaceCache.Remove(Root); await RefreshCoreAsync(); }
        });
        if (!_disposed && HasRepository && (IsAutoCommitEnabled || IsAutoPushEnabled || IsAutoMergeEnabled))
            _ = RunAutoUploadAsync();
    }

    private async Task TryRefreshServiceCloudIdentityAsync(string root)
    {
        try { await Git.ResolveCommitIdentityAsync(root); }
        catch (Exception ex) { AppLog.Write("刷新服务云提交身份失败", ex); }
    }
}
