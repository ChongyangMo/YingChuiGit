using System.Collections.ObjectModel;
using GitManager.Models;
using GitManager.Services;

namespace GitManager.ViewModels;

public sealed partial class MainViewModel
{
    private VersionSnapshot? _versions;
    private RemoteBranch? _selectedRemoteBranch;
    private CommitInfo? _selectedRemoteCommit;
    private HistoryFile? _selectedRemoteFile;
    private string? _versionRoot;
    private readonly Dictionary<string, DateTimeOffset> _fetchedAt = [];
    private readonly Dictionary<string, string> _fetchErrors = [];
    public ObservableCollection<RemoteBranch> RemoteBranches { get; } = [];
    public ObservableCollection<CommitInfo> RemoteHistory { get; } = [];
    public ObservableCollection<HistoryFile> RemoteFiles { get; } = new BatchObservableCollection<HistoryFile>();
    public RemoteBranch? SelectedRemoteBranch { get => _selectedRemoteBranch; set => Set(ref _selectedRemoteBranch, value); }
    public CommitInfo? SelectedRemoteCommit { get => _selectedRemoteCommit; set { if (Set(ref _selectedRemoteCommit, value)) { Notify(nameof(SelectedRemoteCommitBody)); Notify(nameof(HasSelectedRemoteCommitBody)); } } }
    public HistoryFile? SelectedRemoteFile { get => _selectedRemoteFile; set { if (Set(ref _selectedRemoteFile, value)) Notify(nameof(CurrentPreviewPath)); } }
    public string RemoteSource => _versions?.SourceLabel ?? "远程";
    public string ActiveRemoteUrl => _versions?.RemoteUrl ?? Remote;
    public bool HasRemote => _versions?.HasRemote == true;
    public string RemoteTitle => RemoteHistory.Count > 0 ? $"{RemoteSource} {RemoteHistory.Count}" : RemoteSource;
    public string LocalVersionLabel => _versions?.LocalHead is { } head ? $"本地 {head.ShortHash}" : "尚无提交";
    public string LocalVersionDetail => _versions?.LocalHead?.Subject ?? "";
    public string RemoteVersionHash => _versions?.RemoteHead?.ShortHash ?? (_versions?.HasRemote == true ? "未获取" : "未连接");
    public string RemoteVersionDetail => _versions?.RemoteHead?.Subject ?? "";
    public bool IsMerging => _versions?.IsMerging == true;
    public bool CanResolveSelected => CanWriteRepository && IsMerging && SelectedChange?.IsConflict == true;
    public bool CanMergeRemote => _versions?.Diverged == true && _versions.HasCommonHistory == true && !IsMerging;
    public string CommitButtonLabel => IsMerging ? "完成合并" : "提交";
    public bool ShowCommitAndPush => HasRemote && !IsMerging;
    public bool CanCommitAndPush => CanWriteRepository && ShowCommitAndPush;
    public string SelectedCommitBody => ExtractCommitBody(SelectedCommit);
    public bool HasSelectedCommitBody => SelectedCommitBody.Length > 0;
    public string SelectedRemoteCommitBody => ExtractCommitBody(SelectedRemoteCommit);
    public bool HasSelectedRemoteCommitBody => SelectedRemoteCommitBody.Length > 0;
    public string PrimarySyncOperation => _versions?.HasRemote != true ? "fetch"
        : _versions.Ahead is > 0 && _versions.Behind is 0 or null ? "push"
        : _versions.Behind is > 0 && _versions.Ahead is 0 or null ? "pull"
        : "sync";
    public string PrimarySyncLabel => _versions?.HasRemote != true ? "同步"
        : _versions.Ahead is > 0 && _versions.Behind is 0 or null ? $"推送 ↑{_versions.Ahead}"
        : _versions.Behind is > 0 && _versions.Ahead is 0 or null ? $"拉取 ↓{_versions.Behind}"
        : _versions.Ahead is > 0 && _versions.Behind is > 0 ? $"同步 ↑{_versions.Ahead} ↓{_versions.Behind}"
        : "同步";
    public string SyncBadgeText => IsMerging ? $"冲突 {Changes.Count(file => file.IsConflict)}"
        : _versions?.HasRemote != true ? "仅本地"
        : _backgroundFetchKey == FetchKey ? "检查中"
        : _fetchErrors.ContainsKey(FetchKey) ? "离线缓存"
        : _versions.LocalHead is null ? "尚无提交"
        : _versions.RemoteHead is null ? "远程未建"
        : _versions.HasCommonHistory == false ? "无共同历史"
        : _versions.Ahead == 0 && _versions.Behind == 0 ? "已同步"
        : _versions.Ahead > 0 && _versions.Behind > 0 ? $"↑{_versions.Ahead} ↓{_versions.Behind}"
        : _versions.Ahead > 0 ? $"↑{_versions.Ahead}"
        : $"↓{_versions.Behind}";
    public string SyncBadgeDetail
    {
        get
        {
            List<string> parts = [];
            if (_versions?.LocalHead is { } local) parts.Add($"本地 {Branch} · {local.ShortHash}");
            if (_versions?.Target is { } target) parts.Add($"远程 {target.Display}" + (_versions.RemoteHead is { } remote ? $" · {remote.ShortHash}" : ""));
            parts.Add(SyncStateText);
            parts.Add(FetchStateText);
            if (AutoSyncSummaryText.Length > 0) parts.Add(AutoSyncSummaryText);
            if (AutoUploadStatus.Length > 0) parts.Add("最近自动同步：" + AutoUploadStatus);
            if (FetchError.Length > 0) parts.Add(FetchError);
            return string.Join("\n", parts);
        }
    }
    private static string ExtractCommitBody(CommitInfo? commit)
    {
        if (commit is null) return "";
        string full = commit.FullMessage.Trim();
        string subject = commit.Subject.Trim();
        if (full.Length <= subject.Length) return "";
        string rest = full.StartsWith(subject, StringComparison.Ordinal) ? full[subject.Length..].Trim() : full;
        return rest;
    }
    private string FetchKey => Repository is { } repo ? repo.Path + "\0" + _versions?.RemoteName + "\0" + _versions?.RemoteUrl : "";
    public string FetchStateText => !HasRepository || _versions?.HasRemote != true ? "尚未设置远程仓库"
        : _backgroundFetchKey == FetchKey ? "正在后台获取远程版本"
        : _fetchErrors.ContainsKey(FetchKey) ? "获取失败，显示远程缓存"
        : _fetchedAt.TryGetValue(FetchKey, out var time) ? $"获取于 {time.LocalDateTime:HH:mm:ss}" : "远程缓存，尚未联网检查";
    public string FetchError => HasRepository && _fetchErrors.TryGetValue(FetchKey, out var error) ? error : "";
    public string SyncStateText => IsMerging ? $"合并中 · {Changes.Count(file => file.IsConflict)} 个冲突"
        : _versions?.HasRemote != true ? "仅本地仓库"
        : _versions.LocalHead is null ? "本地尚无提交"
        : _versions.RemoteHead is null ? "远程分支未获取或尚未创建"
        : _versions.HasCommonHistory == false ? "两端没有共同历史"
        : _versions.Ahead == 0 && _versions.Behind == 0 ? "提交已同步"
        : $"待推送 {_versions.Ahead} · 待拉取 {_versions.Behind}";

    private async Task RefreshVersionsCoreAsync(RepositorySnapshot? snapshot = null)
    {
        bool same = string.Equals(_versionRoot, Root, StringComparison.OrdinalIgnoreCase);
        var state = await Git.ReadVersionsAsync(Root, same && _versions?.LocalBranch == Branch ? SelectedRemoteBranch : null, snapshot);
        string? selectedHash = same ? SelectedRemoteCommit?.Hash : null;
        _versionRoot = Root;
        _versions = state;
        Replace(RemoteBranches, state.Branches);
        SelectedRemoteBranch = state.Target;
        Replace(RemoteHistory, state.RemoteHistory);
        SelectedRemoteCommit = RemoteHistory.FirstOrDefault(item => item.Hash == selectedHash) ?? RemoteHistory.FirstOrDefault();
        await LoadRemoteFilesCoreAsync();
        UpdateVersionChoices(same);
        if (ActiveTab == VersionTab) await LoadVersionFilesCoreAsync();
        NotifyVersionState();
    }

    private void NotifyVersionState()
    {
        if (_versions is not null && _versionRoot is { } versionRoot && Repository?.Path == versionRoot)
            UpdateRepositoryPushIndicator(versionRoot, _versions.HasRemote ? _versions.Ahead : null);
        Notify(nameof(ActiveRemoteUrl)); Notify(nameof(RemoteAddresses)); Notify(nameof(HasRemoteAddresses));
        UpdateGitHubVisibility();
        foreach (string name in new[]
        {
            nameof(HasRemote), nameof(RemoteSource), nameof(RemoteTitle), nameof(LocalVersionLabel), nameof(LocalVersionDetail),
            nameof(RemoteVersionHash), nameof(RemoteVersionDetail), nameof(IsMerging), nameof(CanResolveSelected),
            nameof(CanMergeRemote), nameof(CommitButtonLabel), nameof(ShowCommitAndPush), nameof(CanCommitAndPush), nameof(PrimarySyncOperation),
            nameof(PrimarySyncLabel), nameof(SyncBadgeText), nameof(SyncBadgeDetail), nameof(FetchStateText),
            nameof(FetchError), nameof(SyncStateText), nameof(SelectedCommitBody), nameof(HasSelectedCommitBody),
            nameof(SelectedRemoteCommitBody), nameof(HasSelectedRemoteCommitBody)
        }) Notify(name);
        UpdateAutoPushCountdown();
    }

    private void ClearVersions()
    {
        _versions = null; _versionRoot = null;
        RemoteBranches.Clear(); RemoteHistory.Clear(); RemoteFiles.Clear(); VersionChoices.Clear(); VersionFiles.Clear();
        SelectedRemoteBranch = null; SelectedRemoteCommit = null; SelectedRemoteFile = null;
        ComparisonBefore = null; ComparisonAfter = null; SelectedVersionFile = null;
        NotifyVersionState(); Notify(nameof(VersionComparisonState));
    }

    private async Task FetchRemoteCoreAsync(bool tolerateFailure, bool createMissing = false)
    {
        if (_versions?.HasRemote != true) return;
        string key = FetchKey;
        try
        {
            await Git.FetchVersionsAsync(Root, _versions.RemoteName, _lifetimeCancellation.Token, createMissing);
            _fetchedAt[key] = DateTimeOffset.Now;
            _fetchErrors.Remove(key);
        }
        catch (Exception ex)
        {
            _fetchErrors[key] = AppLog.Clean(ex.Message);
            AppLog.Write("获取远程版本失败，保留缓存", ex);
            if (!tolerateFailure) throw;
        }
        finally { NotifyVersionState(); }
    }

    private async Task LoadRemoteFilesCoreAsync()
    {
        string? path = SelectedRemoteFile?.Path;
        Replace(RemoteFiles, SelectedRemoteCommit is null ? [] : await Git.ReadHistoryFilesAsync(Root, SelectedRemoteCommit));
        SelectedRemoteFile = RemoteFiles.FirstOrDefault(item => item.Path == path) ?? RemoteFiles.FirstOrDefault();
    }

    public async Task SelectRemoteBranchAsync()
    {
        if (_disposed || !CanOperate) return;
        InvalidateHistoryNavigation();
        StartWorkspaceRefresh(fetchAfter: true);
        if (_workspaceRefreshTask is { } refresh) await refresh;
    }

    public Task ShowRemoteCommitAsync() => ShowHistoryCommitAsync(remote: true);
}
