using System.Collections.ObjectModel;
using System.Windows;
using GitManager.Models;
using GitManager.Services;

namespace GitManager.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    public SettingsStore Settings { get; }
    public GitRepositoryService Git { get; }
    public ObservableCollection<RepositoryBookmark> Repositories { get; } = [];
    public ObservableCollection<ChangedFile> Changes { get; } = new BatchObservableCollection<ChangedFile>();
    public ObservableCollection<CommitInfo> History { get; } = [];
    public ObservableCollection<HistoryFile> HistoryFiles { get; } = new BatchObservableCollection<HistoryFile>();
    public ObservableCollection<string> Branches { get; } = [];
    private bool _busy, _hasHead;
    private int _suppressSelectionCount;
    private long _writeOperationSequence;
    private TaskCompletionSource? _idleSignal;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private string _status = "添加本地仓库开始使用", _branch = "", _remote = "", _userName = "", _userEmail = "", _commitMessage = "";
    private RepositoryBookmark? _repository;
    private string? _snapshotRoot;
    private ChangedFile? _selectedChange;
    private CommitInfo? _selectedCommit;
    private HistoryFile? _selectedHistoryFile;
    private FileComparison? _comparison;
    private List<DiffRow> _diffRows = [];
    private bool _isShowingReadme, _isPreviewExpanded, _isSidebarExpanded = true;
    private string _repositorySearchText = "";
    // 工作区标签页顺序，与 MainWindow.xaml 中 TabItem 的排列一致；ReadmeTab 作为独立预览模式保留常量兼容。
    public const int ChangesTab = 0, HistoryTab = 1, RemoteTab = 2, VersionTab = 3, ReadmeTab = 4;
    private int _activeTab = ChangesTab;
    public bool IsBusy
    {
        get => _busy;
        private set
        {
            if (_busy == value) return;
            Set(ref _busy, value);
            if (!value)
            {
                var signal = Interlocked.Exchange(ref _idleSignal, null);
                signal?.TrySetResult();
            }
            Notify(nameof(IsIdle)); Notify(nameof(CanOperate)); Notify(nameof(CanWriteRepository)); Notify(nameof(CanCommitAndPush)); UpdateBusyFeedback();
        }
    }
    public bool IsSuppressingSelection => _suppressSelectionCount > 0;
    public bool IsIdle => !IsBusy;

    private SelectionSuppression SuppressSelection() => new(this);

    private readonly struct SelectionSuppression : IDisposable
    {
        private readonly MainViewModel _owner;
        public SelectionSuppression(MainViewModel owner) { _owner = owner; _owner._suppressSelectionCount++; }
        public void Dispose() { _owner._suppressSelectionCount = Math.Max(0, _owner._suppressSelectionCount - 1); }
    }

    private Task WaitUntilIdleAsync(CancellationToken token)
    {
        if (!IsBusy || _disposed) return Task.CompletedTask;
        var signal = _idleSignal ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return signal.Task.WaitAsync(token);
    }
    public bool HasRepository => Repository is not null;
    public bool CanOperate => HasRepository && IsIdle && !_workspaceLoading && !HasWorkspaceLoadError;
    public string Root => Repository?.Path ?? throw new InvalidOperationException("请先选择仓库。");
    public RepositoryBookmark? Repository { get => _repository; private set { if (Set(ref _repository, value)) SetSummaryCost(null); Notify(nameof(HasRepository)); Notify(nameof(CanOperate)); NotifyAutoUpload(); NotifyAutoUploadActivity(); } }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Branch { get => _branch; set => Set(ref _branch, value); }
    public string Remote { get => _remote; private set { if (Set(ref _remote, value)) { Notify(nameof(RemoteAddresses)); Notify(nameof(HasRemoteAddresses)); } } }
    public string UserName { get => _userName; private set => Set(ref _userName, value); }
    public string UserEmail { get => _userEmail; private set => Set(ref _userEmail, value); }
    public string CommitMessage { get => _commitMessage; set { if (Set(ref _commitMessage, value)) _commitMessageRevision++; } }
    public ChangedFile? SelectedChange { get => _selectedChange; set { if (Set(ref _selectedChange, value)) { Notify(nameof(CanResolveSelected)); Notify(nameof(CurrentPreviewPath)); } } }
    public CommitInfo? SelectedCommit { get => _selectedCommit; set { if (Set(ref _selectedCommit, value)) { Notify(nameof(SelectedCommitBody)); Notify(nameof(HasSelectedCommitBody)); } } }
    public HistoryFile? SelectedHistoryFile { get => _selectedHistoryFile; set { if (Set(ref _selectedHistoryFile, value)) Notify(nameof(CurrentPreviewPath)); } }
    public int ActiveTab
    {
        get => _activeTab;
        set
        {
            if (value == ReadmeTab)
            {
                IsShowingReadme = true;
                return;
            }
            if (SetWorkspaceTab(value)) IsShowingReadme = false;
        }
    }

    private bool SetWorkspaceTab(int value)
    {
        int tab = value is >= ChangesTab and <= VersionTab ? value : ChangesTab;
        if (!Set(ref _activeTab, tab, nameof(ActiveTab))) return false;
        Notify(nameof(CurrentPreviewPath));
        return true;
    }

    public bool IsShowingReadme { get => _isShowingReadme; set => Set(ref _isShowingReadme, value); }
    public bool IsPreviewExpanded { get => _isPreviewExpanded; set => Set(ref _isPreviewExpanded, value); }
    public bool IsSidebarExpanded { get => _isSidebarExpanded; set => Set(ref _isSidebarExpanded, value); }
    public string RepositorySearchText
    {
        get => _repositorySearchText;
        set { if (Set(ref _repositorySearchText, value ?? "")) Notify(nameof(HasRepositorySearch)); }
    }
    public bool HasRepositorySearch => !string.IsNullOrWhiteSpace(RepositorySearchText);
    public bool DiffUnifiedMode
    {
        get => Settings.Value.DiffUnifiedMode;
        set
        {
            if (Settings.Value.DiffUnifiedMode == value) return;
            Settings.Value.DiffUnifiedMode = value;
            Settings.Save();
            Notify();
        }
    }
    public bool DiffChangesOnly
    {
        get => Settings.Value.DiffChangesOnly;
        set
        {
            if (Settings.Value.DiffChangesOnly == value) return;
            Settings.Value.DiffChangesOnly = value;
            Settings.Save();
            Notify();
        }
    }
    public string ThemeToggleLabel => ThemeService.IsDark ? "浅色" : "深色";
    public string CurrentPreviewPath => ActiveTab switch
    {
        ChangesTab => SelectedChange?.Path ?? "",
        HistoryTab => SelectedHistoryFile?.Path ?? "",
        RemoteTab => SelectedRemoteFile?.Path ?? "",
        VersionTab => SelectedVersionFile?.Path ?? "",
        _ => ""
    };
    public string ChangesTitle => Changes.Count > 0 ? $"改动 {Changes.Count}" : "改动";
    public string HistoryTitle => History.Count > 0 ? $"本地 {History.Count}" : "本地";
    public List<DiffRow> DiffRows { get => _diffRows; private set => Set(ref _diffRows, value); }
    public FileComparison? Comparison
    {
        get => _comparison;
        private set { if (Set(ref _comparison, value)) DiffRows = value is null ? [] : DiffBuilder.Build(value); }
    }

    public MainViewModel(SettingsStore settings)
    {
        Settings = settings;
        var remoteSsh = new Services.Remote.RemoteSshRunner(() => Settings.Value.RemoteHosts ?? new(), _lifetimeCancellation.Token, () => Settings.Value.GitExecution);
        Git = new(new GitRunner(() => Settings.Value.GitExecutablePath, _lifetimeCancellation.Token, () => Settings.Value.GitExecution, remoteSsh), Settings.Value.GitHub, () => Settings.Value.ServiceCloud);
        Repositories.CollectionChanged += RepositoryBookmarksChanged;
        ThemeService.Changed += ThemeServiceChanged;
        foreach (string path in settings.Value.Repositories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var bookmark = new RepositoryBookmark(path);
            if (settings.Value.RepositorySidebarCache.TryGetValue(bookmark.Path, out var metadata))
            {
                bookmark.UpdateDisplayName(metadata.DisplayName);
                bookmark.UpdateRemoteGroup(metadata.RemoteGroup);
                bookmark.UpdateDetectedThreeInOne(metadata.IsThreeInOne);
            }
            ApplyRemoteHostLabel(bookmark);
            Repositories.Add(bookmark);
        }
    }

    private void ThemeServiceChanged() => Notify(nameof(ThemeToggleLabel));

    private void ApplyRemoteHostLabel(RepositoryBookmark bookmark)
    {
        if (!Services.Remote.RemoteRepositoryPath.TryParse(bookmark.Path, out string alias, out _)) return;
        bookmark.UpdateHostLabel(Settings.Value.RemoteHosts?.Find(alias)?.EffectiveLabel ?? alias);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ThemeService.Changed -= ThemeServiceChanged;
        Repositories.CollectionChanged -= RepositoryBookmarksChanged;
        foreach (var bookmark in Repositories) bookmark.PropertyChanged -= RepositoryBookmarkChanged;
        CancelCommitSummary();
        InvalidateHistoryNavigation();
        Interlocked.Increment(ref _workspaceGeneration);
        _backgroundFetchCancellation?.Cancel();
        _backgroundFetchCancellation?.Dispose();
        _busyFeedbackTimer?.Stop(); _busyFeedbackTimer = null;
        _repositoryPushTimer?.Stop(); _repositoryPushTimer = null;
        _autoPushCountdownTimer?.Stop(); _autoPushCountdownTimer = null;
        _autoUploadTimer?.Stop(); _autoUploadTimer = null;
        Interlocked.Exchange(ref _idleSignal, null)?.TrySetCanceled();
        _lifetimeCancellation.Cancel();
        _lifetimeCancellation.Dispose();
    }

    private void CleanupRemovedRepositoryState(string root)
    {
        _workspaceCache.Remove(root);
        _workspaceReads.Remove(root);
        _autoUploadStates.Remove(root);
        _autoUploadRetryAt.Remove(root);
        _repositoryPushRevisions.Remove(root);
        string prefix = root + "\0";
        foreach (string key in _fetchedAt.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray())
            _fetchedAt.Remove(key);
        foreach (string key in _fetchErrors.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray())
            _fetchErrors.Remove(key);
    }

    public async Task ExecuteAsync(string message, Func<Task> action, Action<string>? reportError = null)
    {
        if (IsBusy)
        {
            reportError?.Invoke("另一个操作正在进行，请稍后重试。");
            return;
        }
        if (IsRepositoryAutoUploading)
        {
            Status = "当前仓库正在自动同步，请稍后再执行写操作";
            reportError?.Invoke(Status);
            return;
        }
        _repositoryOpenGeneration++;
        InvalidateHistoryNavigation();
        Interlocked.Increment(ref _writeOperationSequence);
        IsBusy = true;
        Status = message;
        try
        {
            await PauseWorkspaceRefreshAsync();
            await StopBackgroundFetchAsync();
            await action();
            if (Status == message) Status = "就绪";
        }
        catch (Exception ex)
        {
            Status = AppLog.Clean(ex.Message);
            AppLog.Write(message + "失败", ex);
            if (reportError is null) MessageBox.Show(Status, "操作未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
            else reportError(Status);
        }
        finally
        {
            CacheCurrentWorkspace();
            IsBusy = false;
            if (_refreshAfterOperation)
            {
                _refreshAfterOperation = false;
                StartWorkspaceRefresh(fetchAfter: false);
            }
            if (_fetchAfterOperation)
            {
                _fetchAfterOperation = false;
                StartBackgroundFetch();
            }
        }
    }

    // 只为当前仓库读取对应服务的提交身份。
    private async Task EnsureCommitEmailAsync()
    {
        if (Repository is null) return;
        string root = Root;
        try
        {
            var identity = await Git.ResolveCommitIdentityAsync(root, token: _lifetimeCancellation.Token);
            if (!_disposed && IsCurrentRepository(root)) { UserName = identity.Name; UserEmail = identity.Email; }
            Settings.Save();
        }
        catch (Exception ex) { if (!_disposed) AppLog.Write("读取仓库提交身份失败", ex); }
    }

    private static void Replace<T>(ObservableCollection<T> destination, IEnumerable<T> source)
    {
        T[] items = source.ToArray();
        if (Math.Max(destination.Count, items.Length) >= 256 && destination is BatchObservableCollection<T> batch)
        {
            batch.ReplaceAll(items);
            return;
        }
        for (int i = 0; i < items.Length; i++)
        {
            if (i < destination.Count && EqualityComparer<T>.Default.Equals(destination[i], items[i])) continue;
            int existingIndex = destination.IndexOf(items[i]);
            if (existingIndex >= 0) destination.Move(existingIndex, i);
            else destination.Insert(i, items[i]);
        }
        while (destination.Count > items.Length) destination.RemoveAt(destination.Count - 1);
    }
}
