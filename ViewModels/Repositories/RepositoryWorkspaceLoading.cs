using System.IO;
using GitManager.Models;
using GitManager.Services;

namespace GitManager.ViewModels;

public sealed partial class MainViewModel
{
    private readonly Dictionary<string, WorkspaceRead> _workspaceReads = new(StringComparer.OrdinalIgnoreCase);
    private Task? _workspaceRefreshTask;
    private Task? _workspaceWarmupTask;
    private long _workspaceGeneration;
    private bool _workspaceLoading, _workspaceRefreshing, _refreshAfterOperation, _warmingWorkspaces;
    private string _workspaceLoadError = "";
    public bool IsWorkspaceLoading => _workspaceLoading;
    public bool IsWorkspaceOverlayVisible => _workspaceLoading && !_hasLocalWorkspacePreview;
    public bool IsWorkspaceRefreshing => _workspaceRefreshing;
    public string WorkspaceLoadError => _workspaceLoadError;
    public bool HasWorkspaceLoadError => _workspaceLoadError.Length > 0;

    private void SetWorkspaceLoading(bool value)
    {
        _workspaceLoading = value;
        if (!value) _hasLocalWorkspacePreview = false;
        Notify(nameof(IsWorkspaceLoading)); Notify(nameof(CanOperate)); Notify(nameof(CanWriteRepository)); UpdateBusyFeedback();
        Notify(nameof(IsWorkspaceOverlayVisible));
    }

    private void SetWorkspaceLoadError(string message)
    {
        string normalized = message?.Trim() ?? "";
        if (!Set(ref _workspaceLoadError, normalized, nameof(WorkspaceLoadError))) return;
        Notify(nameof(HasWorkspaceLoadError));
        Notify(nameof(CanOperate));
        Notify(nameof(CanWriteRepository));
    }

    public Task OpenRepositoryAsync(string path)
    {
        if (IsBusy || _disposed) return Task.CompletedTask;
        long openGeneration = ++_repositoryOpenGeneration;
        CancelCommitSummary();
        InvalidateHistoryNavigation();
        var bookmark = Repositories.FirstOrDefault(item => string.Equals(item.Path, Services.Repositories.RepositoryDiscovery.Normalize(path), StringComparison.OrdinalIgnoreCase));
        if (bookmark is null) return RegisterRepositoryAsync(path, openGeneration);
        bookmark.RefreshPath();
        CacheCurrentWorkspace();
        _backgroundFetchCancellation?.Cancel();
        Interlocked.Increment(ref _workspaceGeneration);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        using (SuppressSelection())
        {
            try
            {
                Repository = bookmark;
                if (_workspaceCache.TryGetValue(bookmark.Path, out var cached))
                {
                    // 切换仓库时智能落脚：有未提交改动进改动页，否则看本地历史。
                    int smartTab = cached.Content.Snapshot.Changes.Count > 0 ? ChangesTab : HistoryTab;
                    ApplyWorkspace(cached, smartTab);
                    SetWorkspaceLoadError("");
                    SetWorkspaceLoading(false);
                }
                else
                {
                    ClearWorkspace();
                    SetWorkspaceLoadError("");
                    SetWorkspaceLoading(true);
                }
                IsShowingReadme = true;
                Settings.Value.LastRepository = bookmark.Path;
                SaveBookmarks();
                Status = _workspaceLoading ? "正在读取仓库" : "正在刷新本地状态";
            }
            catch (Exception ex)
            {
                string message = AppLog.Clean(ex.Message);
                SetWorkspaceLoading(false);
                SetWorkspaceLoadError(message);
                Status = message;
                AppLog.Write("切换仓库失败", ex);
                return Task.CompletedTask;
            }
        }
        StartWorkspaceRefresh(fetchAfter: true);
        AppLog.Write($"仓库页面已切换：{bookmark.Name}，耗时 {timer.ElapsedMilliseconds} 毫秒");
        return Task.CompletedTask;
    }

    private WorkspaceRead GetWorkspaceRead(string root, WorkspaceSelection selection, Func<bool>? isForeground = null)
    {
        _workspaceReads.TryGetValue(root, out var previous);
        if (previous is { Content.IsCompleted: false } && previous.Selection == selection) return previous;
        var snapshot = Task.Run(async () =>
        {
            // 同一仓库的状态读取顺序执行，避免 Git 更新索引时争用锁。
            if (previous is { Content.IsCompleted: false }) { try { await previous.Content; } catch { } }
            return isForeground is null ? await Git.ReadAsync(root)
                : await GitRunner.ReadForForegroundAsync(isForeground, () => Git.ReadAsync(root));
        });
        var read = new WorkspaceRead(selection, snapshot, Task.Run(() => ReadWorkspaceAsync(root, selection, snapshot)));
        _workspaceReads[root] = read;
        _ = ReleaseWorkspaceReadAsync(root, read);
        return read;
    }

    private async Task ReleaseWorkspaceReadAsync(string root, WorkspaceRead read)
    {
        try
        {
            var content = await read.Content;
            // 用户已切走的读取仍可用于下次打开，但不能覆盖已有草稿或当前页面。
            if (!_disposed && ReferenceEquals(_workspaceReads.GetValueOrDefault(root), read)
                && Repository?.Path != root && !_workspaceCache.ContainsKey(root)
                && Settings.Value.Repositories.Contains(root, StringComparer.OrdinalIgnoreCase))
                StoreWorkspace(root, new(content, "", []));
        }
        catch { /* 读取错误由当前页面或预读流程处理。 */ }
        finally
        {
            if (_workspaceReads.TryGetValue(root, out var current) && ReferenceEquals(current, read))
                _workspaceReads.Remove(root);
        }
    }

    public Task RetryLoadWorkspaceAsync()
    {
        if (_disposed || IsBusy || !HasRepository) return Task.CompletedTask;
        if (Repository is { } bookmark && Services.Repositories.RepositoryPaths.IsMissingLocalDirectory(bookmark.Path))
        {
            PruneMissingLocalRepositories();
            if (!HasRepository && Repositories.FirstOrDefault() is { } next) return OpenRepositoryAsync(next.Path);
            return Task.CompletedTask;
        }
        StartWorkspaceRefresh(fetchAfter: true);
        return _workspaceRefreshTask ?? Task.CompletedTask;
    }

    private void StartWorkspaceRefresh(bool fetchAfter)
    {
        if (_disposed || !HasRepository) return;
        long generation = Interlocked.Increment(ref _workspaceGeneration);
        string root = Root;
        bool hasLoadedSnapshot = string.Equals(_snapshotRoot, root, StringComparison.OrdinalIgnoreCase);
        if (!hasLoadedSnapshot)
        {
            SetWorkspaceLoadError("");
            SetWorkspaceLoading(true);
        }
        var selection = hasLoadedSnapshot ? CaptureWorkspaceSelection() : new WorkspaceSelection();
        _workspaceRefreshing = true;
        bool localPreview = !hasLoadedSnapshot && Repository is { IsRemote: false };
        var read = GetWorkspaceRead(root, selection, localPreview ? () => Volatile.Read(ref _workspaceGeneration) == generation : null);
        _workspaceRefreshTask = RefreshWorkspaceInBackgroundAsync(root, generation, read, localPreview, fetchAfter);
        if (_workspaceLoading) _ = LoadWorkspacePreviewAsync(root, generation);
    }

    private async Task RefreshWorkspaceInBackgroundAsync(string root, long generation, WorkspaceRead read, bool localPreview, bool fetchAfter)
    {
        try
        {
            if (localPreview)
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var snapshot = await read.Snapshot;
                if (IsCurrentWorkspaceRead(root, generation) && !read.Content.IsCompleted)
                {
                    ApplyLocalWorkspacePreview(snapshot);
                    AppLog.Write($"仓库本地列表已显示：{Repository?.Name}，耗时 {timer.ElapsedMilliseconds} 毫秒");
                }
            }
            var content = await read.Content;
            if (!IsCurrentWorkspaceRead(root, generation)) return;
            var selectedContent = KeepWorkspacePreviewSelection(content);
            using (SuppressSelection())
            {
                ApplyWorkspace(new(selectedContent, CommitMessage, UncheckedChangePaths()));
                SetWorkspaceLoadError("");
                SetWorkspaceLoading(false);
                CacheCurrentWorkspace();
                Status = "就绪";
            }
            if (!IsShowingReadme && (selectedContent != content || ActiveTab != content.Selection.Tab)) _ = ShowActiveTabAsync();
            if (fetchAfter) StartBackgroundFetch();
        }
        catch (Exception ex)
        {
            if (_disposed || generation != Volatile.Read(ref _workspaceGeneration) || Repository?.Path != root) return;
            string message = AppLog.Clean(ex.Message);
            // 已有画面时保留已显示的页面，错误通过状态栏呈现；首次加载失败则退出加载遮罩并明确展示失败原因。
            Status = message;
            AppLog.Write("后台读取仓库失败", ex);
            if (_workspaceLoading)
            {
                SetWorkspaceLoadError(message);
                SetWorkspaceLoading(false);
            }
        }
        finally
        {
            if (generation == Volatile.Read(ref _workspaceGeneration))
            {
                _workspaceRefreshing = false;
                _workspaceRefreshTask = null;
            }
        }
    }

    private bool IsCurrentWorkspaceRead(string root, long generation)
        => !_disposed && generation == Volatile.Read(ref _workspaceGeneration) && Repository?.Path == root && !IsBusy;

    private async Task PauseWorkspaceRefreshAsync()
    {
        if (!_workspaceRefreshing && _workspaceRefreshTask is not { IsCompleted: false }) return;
        if (_workspaceRefreshing) _refreshAfterOperation = true;
        Interlocked.Increment(ref _workspaceGeneration);
        _workspaceRefreshing = false;
        if (_workspaceRefreshTask is { } task)
        {
            try { await task; }
            catch (Exception ex) { AppLog.Write("等待后台刷新结束时忽略异常", ex); }
        }
        _workspaceRefreshTask = null;
    }

    public Task PreloadRepositoriesAsync()
    {
        if (_workspaceWarmupTask is { IsCompleted: false }) return _workspaceWarmupTask;
        return _workspaceWarmupTask = WarmOtherWorkspacesAsync();
    }

    private async Task WarmOtherWorkspacesAsync()
    {
        if (_warmingWorkspaces || _disposed) return;
        _warmingWorkspaces = true;
        try
        {
            await Task.Yield();
            foreach (var bookmark in Repositories.ToArray())
            {
                if (_disposed) break;
                if (Repository?.Path == bookmark.Path || _workspaceCache.ContainsKey(bookmark.Path)) continue;
                if (!Settings.Value.Repositories.Contains(bookmark.Path, StringComparer.OrdinalIgnoreCase)) continue;
                if (Services.Repositories.RepositoryPaths.IsMissingLocalDirectory(bookmark.Path)) continue;
                try
                {
                    // 由 ReleaseWorkspaceReadAsync 统一检查读取是否仍有效并写入缓存。
                    await GetWorkspaceRead(bookmark.Path, new()).Content;
                }
                catch (Exception ex) { AppLog.Write("预读本地仓库失败：" + bookmark.Name, ex); }
            }
        }
        finally { _warmingWorkspaces = false; }
    }
}
