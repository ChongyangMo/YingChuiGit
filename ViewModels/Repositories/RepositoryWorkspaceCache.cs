using GitManager.Models;
using GitManager.Services;

namespace GitManager.ViewModels;

public sealed partial class MainViewModel
{
    private readonly Dictionary<string, WorkspaceView> _workspaceCache = new(StringComparer.OrdinalIgnoreCase);

    private async Task RefreshChangesAfterCommitAsync(string root, CancellationToken token)
    {
        // 推送可能很慢或失败，提交后的工作区应独立刷新，保留提交期间新写入的改动。
        List<ChangedFile> changes;
        try { changes = await Git.ReadChangesAsync(root, token); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Write("提交后读取改动失败：" + root, ex);
            return;
        }
        if (_disposed) return;
        _workspaceReads.Remove(root);
        _repositoryPushRevisions[root] = _repositoryPushRevisions.GetValueOrDefault(root) + 1;
        Repositories.FirstOrDefault(item => string.Equals(item.Path, root, StringComparison.OrdinalIgnoreCase))
            ?.UpdateUncommittedCount(changes.Count);
        if (_workspaceCache.TryGetValue(root, out var view))
        {
            var content = view.Content;
            var snapshot = content.Snapshot with { Changes = changes };
            _workspaceCache[root] = view with { Content = content with { Snapshot = snapshot, Comparison = null, Rows = [] } };
        }
        if (!IsCurrentRepository(root)) return;
        var uncheckedPaths = UncheckedChangePaths();
        string? selected = SelectedChange?.Path;
        Replace(Changes, changes);
        foreach (var file in Changes) file.Selected = !uncheckedPaths.Contains(file.Path);
        SelectedChange = Changes.FirstOrDefault(file => file.Path == selected) ?? Changes.FirstOrDefault();
        if (ActiveTab == ChangesTab) Comparison = null;
        Notify(nameof(ChangesTitle));
        UpdateAutoPushCountdown();
        if (_workspaceRefreshing && !IsBusy) StartWorkspaceRefresh(fetchAfter: false);
    }

    private void CacheCurrentWorkspace()
    {
        if (!HasRepository || _versions is null || _snapshotRoot != Root || _workspaceLoading) return;
        var snapshot = new RepositorySnapshot(Branch, Branches.ToList(), Changes.ToList(), History.ToList(), Remote, UserName, UserEmail, _hasHead);
        var content = new WorkspaceContent(snapshot, _versions, CaptureWorkspaceSelection(), HistoryFiles.ToList(),
            RemoteFiles.ToList(), VersionChoices.ToList(), VersionFiles.ToList(), Comparison, DiffRows, Readme);
        StoreWorkspace(Root, new(content, CommitMessage, UncheckedChangePaths()));
    }

    private HashSet<string> UncheckedChangePaths() => Changes.Where(item => !item.Selected).Select(item => item.Path).ToHashSet(StringComparer.Ordinal);
    private HashSet<string> CheckedChangePaths() => Changes.Where(item => item.Selected).Select(item => item.Path).ToHashSet(StringComparer.Ordinal);

    private void StoreWorkspace(string root, WorkspaceView view)
    {
        _workspaceCache.Remove(root);
        _workspaceCache.Add(root, view);
        // 已加入列表的仓库保留页面，避免仓库稍多时来回切换不断淘汰缓存。
        while (_workspaceCache.Count > Math.Max(8, Repositories.Count))
            _workspaceCache.Remove(_workspaceCache.Keys.First(path => !string.Equals(path, Repository?.Path, StringComparison.OrdinalIgnoreCase)));
    }

    private void ApplyWorkspace(WorkspaceView view, int? tab = null)
    {
        var content = view.Content;
        var snapshot = content.Snapshot;
        var selection = content.Selection;
        var previousChanges = _snapshotRoot == Root ? Changes.ToDictionary(item => item.Path, StringComparer.Ordinal) : [];
        _snapshotRoot = _versionRoot = Root;
        _hasHead = snapshot.HasHead;
        Remote = snapshot.Remote;
        Repository?.UpdateRepositoryIdentity(snapshot.Remote.Length > 0 ? snapshot.Remote : content.Versions.ServiceCloudUrl);
        UserName = snapshot.UserName; UserEmail = snapshot.UserEmail;
        if (UserEmail.Length == 0) _ = EnsureCommitEmailAsync();
        CommitMessage = view.Message;
        Replace(Branches, snapshot.Branches);
        Branch = snapshot.Branch;
        Replace(Changes, snapshot.Changes.Select(item => previousChanges.TryGetValue(item.Path, out var previous)
            && previous.OriginalPath == item.OriginalPath && previous.IndexState == item.IndexState
            && previous.WorktreeState == item.WorktreeState ? previous : item));
        foreach (var file in Changes) file.Selected = !view.UncheckedPaths.Contains(file.Path);
        Repository?.UpdateUncommittedCount(Changes.Count);
        Replace(History, snapshot.History);
        SelectedChange = Changes.FirstOrDefault(item => item.Path == selection.Change);
        SelectedCommit = History.FirstOrDefault(item => item.Hash == selection.Commit);
        Replace(HistoryFiles, content.HistoryFiles);
        SelectedHistoryFile = HistoryFiles.FirstOrDefault(item => item.Path == selection.HistoryFile);
        _versions = content.Versions;
        Replace(RemoteBranches, _versions.Branches);
        SelectedRemoteBranch = _versions.Target;
        Replace(RemoteHistory, _versions.RemoteHistory);
        SelectedRemoteCommit = RemoteHistory.FirstOrDefault(item => item.Hash == selection.RemoteCommit);
        Replace(RemoteFiles, content.RemoteFiles);
        SelectedRemoteFile = RemoteFiles.FirstOrDefault(item => item.Path == selection.RemoteFile);
        Replace(VersionChoices, content.Choices);
        ComparisonBefore = selection.Before; ComparisonAfter = selection.After;
        _followHeads = selection.FollowHeads;
        Replace(VersionFiles, content.VersionFiles);
        SelectedVersionFile = VersionFiles.FirstOrDefault(item => item.Path == selection.VersionFile);
        Readme = content.Readme;
        SetWorkspaceTab(tab ?? selection.Tab);
        if (_comparison != content.Comparison)
        {
            _comparison = content.Comparison;
            Notify(nameof(Comparison));
            DiffRows = content.Rows;
        }
        Notify(nameof(ChangesTitle)); Notify(nameof(HistoryTitle)); Notify(nameof(VersionComparisonState));
        Notify(nameof(CurrentPreviewPath));
        NotifyVersionState();
    }

    private void ClearWorkspace()
    {
        _hasLocalWorkspacePreview = false;
        _snapshotRoot = null; _hasHead = false;
        Branch = Remote = UserName = UserEmail = CommitMessage = "";
        Changes.Clear(); History.Clear(); HistoryFiles.Clear(); Branches.Clear();
        SelectedChange = null; SelectedCommit = null; SelectedHistoryFile = null;
        ClearVersions(); Comparison = null; Readme = null;
        IsShowingReadme = false;
        ActiveTab = ChangesTab;
        Notify(nameof(ChangesTitle)); Notify(nameof(HistoryTitle)); Notify(nameof(CurrentPreviewPath));
    }
}
