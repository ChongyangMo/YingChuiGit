using System.IO;
using System.Windows.Threading;
using GitManager.Models;
using GitManager.Services;
using GitManager.Services.CommitMessages;
using GitManager.Services.Repositories;

namespace GitManager.ViewModels;

public sealed partial class MainViewModel
{
    private DispatcherTimer? _autoUploadTimer;
    private DispatcherTimer? _autoPushCountdownTimer;
    private DateTime? _nextAutoUploadTickUtc;
    private string? _autoUploadActiveRoot;
    private Task? _autoUploadScan;
    private readonly Dictionary<string, string> _autoUploadStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _autoUploadRetryAt = new(StringComparer.OrdinalIgnoreCase);
    private string _nextAutoPushCountdown = "";
    private string _commitAndPushToolTip = "提交勾选文件并立即推送到远程";
    private string? _cachedLatestWriteRoot;
    private int _cachedLatestWriteCount;
    private DateTime _cachedLatestWriteAtUtc;
    private DateTime? _cachedLatestWriteUtc;
    private bool _refreshingLatestWrite;

    private AutoUploadOptions AutoUpload => Settings.Value.AutoUpload;
    public string NextAutoPushCountdown
    {
        get => _nextAutoPushCountdown;
        private set { if (Set(ref _nextAutoPushCountdown, value)) Notify(nameof(HasNextAutoPushCountdown)); }
    }
    public bool HasNextAutoPushCountdown => _nextAutoPushCountdown.Length > 0;
    public string CommitAndPushToolTip { get => _commitAndPushToolTip; private set => Set(ref _commitAndPushToolTip, value); }
    public string AutoUploadDescription => $"改动停止 {RepositoryAutoUpload.DescribeQuiet(AutoUpload.QuietSeconds)}后自动提交到本地";
    public string AutoPushDescription => "自动推送本地提交到远程（GitHub / 远程仓库）";
    public string AutoMergeDescription => "自动拉取并合并远程更新";
    public string AutoUploadStatus => HasRepository && (IsAutoCommitEnabled || IsAutoPushEnabled || IsAutoMergeEnabled) ? _autoUploadStates.GetValueOrDefault(Root, "") : "";
    public string GetAutoSyncStateFor(string root) =>
        (IsAutoCommitEnabledFor(root) || IsAutoPushEnabledFor(root) || IsAutoMergeEnabledFor(root))
            ? _autoUploadStates.GetValueOrDefault(root, "")
            : "已关闭";
    public string AutoSyncSummaryText
    {
        get
        {
            if (!HasRepository) return "";
            string c = IsAutoCommitEnabled ? "开" : "关";
            string p = IsAutoPushEnabled ? "开" : "关";
            string m = IsAutoMergeEnabled ? "开" : "关";
            return $"自动提交(本地)：{c} · 自动推送(远程)：{p} · 自动拉取：{m}";
        }
    }
    public string AutoSyncCompactBadge
    {
        get
        {
            int on = (AutoUpload.AutoCommitEnabled ? 1 : 0) + (AutoUpload.AutoPushEnabled ? 1 : 0) + (Settings.Value.AutoMerge.Enabled ? 1 : 0);
            if (on == 0) return "自动同步已关";
            if (on == 3) return "全自动同步";
            List<string> parts = [];
            if (AutoUpload.AutoCommitEnabled) parts.Add("提交");
            if (AutoUpload.AutoPushEnabled) parts.Add("推送");
            if (Settings.Value.AutoMerge.Enabled) parts.Add("拉取");
            return "自动:" + string.Join("·", parts);
        }
    }

    // 兼容既有接口与检查：同时控制当前仓库的自动提交与自动推送。
    public bool IsAutoUploadEnabled
    {
        get => HasRepository && IsAutoCommitEnabledFor(Root);
        set
        {
            if (!HasRepository || value == IsAutoUploadEnabled) return;
            string root = Root;
            if (value) AutoUpload.AutoCommitEnabled = true;
            ApplyRepositoryAutoSync(root, commit: value, push: value, merge: GetRepoAutoMergePreference(root));
            AppLog.Write((value ? "已开启自动上传：" : "已关闭自动上传：") + root);
            NotifyAutoUpload();
            if (value) _ = RunAutoUploadAsync();
        }
    }

    public bool IsAutoCommitEnabled
    {
        get => HasRepository && IsAutoCommitEnabledFor(Root);
        set
        {
            if (!HasRepository || value == IsAutoCommitEnabled) return;
            string root = Root;
            if (value) AutoUpload.AutoCommitEnabled = true;
            ApplyRepositoryAutoSync(root, commit: value, push: GetRepoAutoPushPreference(root), merge: GetRepoAutoMergePreference(root));
            AppLog.Write((value ? "已开启自动提交到本地：" : "已关闭自动提交到本地：") + root);
            NotifyAutoUpload();
            if (value) _ = RunAutoUploadAsync();
        }
    }

    public bool IsAutoPushEnabled
    {
        get => HasRepository && IsAutoPushEnabledFor(Root);
        set
        {
            if (!HasRepository || value == IsAutoPushEnabled) return;
            string root = Root;
            if (value) AutoUpload.AutoPushEnabled = true;
            ApplyRepositoryAutoSync(root, commit: GetRepoAutoCommitPreference(root), push: value, merge: GetRepoAutoMergePreference(root));
            AppLog.Write((value ? "已开启自动推送到远程：" : "已关闭自动推送到远程：") + root);
            NotifyAutoUpload();
            if (value) _ = RunAutoUploadAsync();
        }
    }

    public void RefreshAutoSyncSchedule()
    {
        var interval = TimeSpan.FromSeconds(Math.Max(5, AutoUpload.CheckIntervalSeconds));
        if (_autoUploadTimer is not null)
        {
            _autoUploadTimer.Stop();
            _autoUploadTimer.Interval = interval;
            _nextAutoUploadTickUtc = DateTime.UtcNow + interval;
            _autoUploadTimer.Start();
        }
        else
        {
            _nextAutoUploadTickUtc = DateTime.UtcNow + interval;
        }
        _autoUploadRetryAt.Clear();
        NotifyAutoUpload();
        if (!_disposed && (AutoUpload.AutoCommitEnabled || AutoUpload.AutoPushEnabled || Settings.Value.AutoMerge.Enabled))
            _ = RunAutoUploadAsync();
    }

    private void NotifyAutoUpload()
    {
        Notify(nameof(AutoUploadDescription));
        Notify(nameof(IsAutoUploadEnabled));
        Notify(nameof(IsAutoCommitEnabled));
        Notify(nameof(IsAutoPushEnabled));
        Notify(nameof(IsAutoMergeEnabled));
        Notify(nameof(AutoUploadStatus));
        Notify(nameof(AutoSyncSummaryText));
        Notify(nameof(AutoSyncCompactBadge));
        Notify(nameof(SyncBadgeDetail));
        UpdateAutoPushCountdown();
    }

    private void StartAutoUploadMonitoring()
    {
        if (_disposed || _autoUploadTimer is not null) return;
        var interval = TimeSpan.FromSeconds(Math.Max(5, AutoUpload.CheckIntervalSeconds));
        _autoUploadTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = interval };
        _autoUploadTimer.Tick += (_, _) =>
        {
            _nextAutoUploadTickUtc = DateTime.UtcNow + _autoUploadTimer.Interval;
            UpdateAutoPushCountdown();
            _ = RunAutoUploadAsync();
        };
        _nextAutoUploadTickUtc = DateTime.UtcNow + interval;
        _autoUploadTimer.Start();
        UpdateAutoPushCountdown();
        _ = RunAutoUploadAsync();
    }

    internal void UpdateAutoPushCountdown(DateTime? nowOverrideUtc = null)
    {
        if (_disposed) return;
        const string baseTip = "提交勾选文件并立即推送到远程";

        if (!HasRepository || !HasRemote || IsMerging || !IsAutoPushEnabled
            || Settings.Value.IgnoredRepositories.Contains(Root, StringComparer.OrdinalIgnoreCase))
        {
            NextAutoPushCountdown = "";
            CommitAndPushToolTip = baseTip;
            SetAutoPushCountdownTimerRunning(false);
            return;
        }

        if (IsRepositoryAutoUploading || (_autoUploadActiveRoot is not null && IsCurrentRepository(_autoUploadActiveRoot)))
        {
            NextAutoPushCountdown = "同步中…";
            CommitAndPushToolTip = "正在自动同步当前仓库，请稍候";
            SetAutoPushCountdownTimerRunning(false);
            return;
        }

        bool hasUncommitted = Changes.Count > 0;
        if (hasUncommitted && Changes.Any(file => file.IsConflict))
        {
            NextAutoPushCountdown = "";
            CommitAndPushToolTip = baseTip;
            SetAutoPushCountdownTimerRunning(false);
            return;
        }

        int ahead = _versions?.Ahead ?? 0;
        DateTime now = nowOverrideUtc ?? DateTime.UtcNow;
        DateTime? latestWrite = hasUncommitted ? ReadCurrentLatestChangeWriteUtc(now) : null;
        DateTime? retryAt = _autoUploadRetryAt.TryGetValue(Root, out var retry) && retry > now ? retry : null;

        var delay = RepositoryAutoUpload.ComputeNextPushDelay(
            now,
            _nextAutoUploadTickUtc,
            TimeSpan.FromSeconds(Math.Max(5, AutoUpload.CheckIntervalSeconds)),
            TimeSpan.FromSeconds(Math.Max(0, AutoUpload.QuietSeconds)),
            latestWrite,
            retryAt,
            hasUncommitted,
            IsAutoCommitEnabled,
            IsAutoPushEnabled,
            ahead);

        if (delay is null)
        {
            NextAutoPushCountdown = "";
            CommitAndPushToolTip = baseTip;
            SetAutoPushCountdownTimerRunning(false);
            return;
        }

        NextAutoPushCountdown = RepositoryAutoUpload.FormatCountdown(delay.Value);
        string detail = RepositoryAutoUpload.FormatCountdownDetail(delay.Value);
        CommitAndPushToolTip = retryAt is not null
            ? $"{baseTip}\n上次自动同步未完成，预计 {detail}"
            : $"{baseTip}\n预计 {detail}";
        SetAutoPushCountdownTimerRunning(_autoUploadTimer is not null);
    }

    private DateTime? ReadCurrentLatestChangeWriteUtc(DateTime nowUtc)
    {
        if (!HasRepository || Services.Remote.RemoteRepositoryPath.IsRemote(Root)) return null;
        string root = Root;
        int count = Changes.Count;
        // 后台异步刷新文件最新写入时间，避免 1 秒倒计时在 UI 线程执行同步磁盘 stat。
        int throttleSeconds = count > 200 ? 5 : 2;
        bool sameCache = string.Equals(_cachedLatestWriteRoot, root, StringComparison.OrdinalIgnoreCase) && _cachedLatestWriteCount == count;
        if (!sameCache || (nowUtc - _cachedLatestWriteAtUtc).TotalSeconds >= throttleSeconds)
            ScheduleLatestWriteRefresh(root, count, Changes.ToArray());
        return sameCache ? _cachedLatestWriteUtc : null;
    }

    private async void ScheduleLatestWriteRefresh(string root, int count, ChangedFile[] snapshot)
    {
        if (_refreshingLatestWrite || _disposed) return;
        _refreshingLatestWrite = true;
        try
        {
            DateTime latest = await Task.Run(() => RepositoryAutoUpload.ReadLatestWriteUtc(root, snapshot), _lifetimeCancellation.Token);
            if (_disposed) return;
            _cachedLatestWriteRoot = root;
            _cachedLatestWriteCount = count;
            _cachedLatestWriteAtUtc = DateTime.UtcNow;
            _cachedLatestWriteUtc = latest > DateTime.MinValue ? latest : null;
            if (IsCurrentRepository(root)) UpdateAutoPushCountdown();
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception ex) { AppLog.Write("后台读取改动文件时间失败", ex); }
        finally { _refreshingLatestWrite = false; }
    }

    private void SetAutoPushCountdownTimerRunning(bool shouldRun)
    {
        if (_disposed) shouldRun = false;
        if (!shouldRun)
        {
            _autoPushCountdownTimer?.Stop();
            return;
        }
        if (_autoPushCountdownTimer is null)
        {
            _autoPushCountdownTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _autoPushCountdownTimer.Tick += (_, _) => UpdateAutoPushCountdown();
        }
        if (!_autoPushCountdownTimer.IsEnabled) _autoPushCountdownTimer.Start();
    }

    public Task RunAutoUploadAsync()
    {
        if (_disposed) return Task.CompletedTask;
        if (_autoUploadScan is { IsCompleted: false }) return _autoUploadScan;
        return _autoUploadScan = ScanAutoUploadAsync();
    }

    private async Task ScanAutoUploadAsync()
    {
        try
        {
            var roots = Settings.Value.Repositories.Concat(AutoUpload.Repositories)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(root => (IsAutoCommitEnabledFor(root) || IsAutoPushEnabledFor(root) || IsAutoMergeEnabledFor(root))
                    && !Settings.Value.IgnoredRepositories.Contains(root, StringComparer.OrdinalIgnoreCase))
                .OrderBy(root => IsCurrentRepository(root) ? 0 : 1).ToArray();
            foreach (string root in roots)
            {
                if (_disposed) return;
                if ((!Services.Remote.RemoteRepositoryPath.IsRemote(root) && !Directory.Exists(root)) || _autoUploadRetryAt.TryGetValue(root, out var retry) && DateTime.UtcNow < retry) continue;
                try { await UploadRepositoryAsync(root, _lifetimeCancellation.Token); }
                catch (OperationCanceledException) when (_disposed) { return; }
                catch (Exception ex)
                {
                    if (_disposed) return;
                    _autoUploadRetryAt[root] = DateTime.UtcNow.AddMinutes(Math.Max(1, AutoUpload.RetryMinutes));
                    string message = AppLog.Clean(ex.Message);
                    SetAutoUploadState(root, $"{DateTime.Now:MM-dd HH:mm} 未完成：{message}");
                    if (IsCurrentRepository(root))
                    {
                        if (!IsBusy) Status = "自动同步未完成：" + message;
                        UpdateAutoPushCountdown();
                    }
                    AppLog.Write("自动同步失败：" + root, ex);
                }
            }
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception ex) { AppLog.Write("后台自动同步扫描异常", ex); }
    }

    private bool IsCurrentRepository(string root) => string.Equals(Repository?.Path, root, StringComparison.OrdinalIgnoreCase);

    private async Task UploadRepositoryAsync(string root, CancellationToken token)
    {
        // 当前仓库正在执行操作、生成说明或处理合并时，留到下一轮。
        if (IsBusy || IsCurrentRepository(root) && (IsGeneratingCommitMessage || IsMerging)) return;
        long writeSequenceBefore = Volatile.Read(ref _writeOperationSequence);
        var quiet = TimeSpan.FromSeconds(Math.Max(0, AutoUpload.QuietSeconds));
        var files = await Task.Run(() => RepositoryAutoUpload.ReadSettledChangesAsync(Git, root, quiet, token), token);
        if (files is null) return;
        bool commit = IsAutoCommitEnabledFor(root), push = IsAutoPushEnabledFor(root), merge = IsAutoMergeEnabledFor(root);
        if (!commit && !push && !merge) return;
        bool hasRemote = await RepositoryAutoUpload.HasRemoteAsync(Git, root, token);
        string? beforeHead = null;
        GeneratedCommitMessage? summary = null;
        try
        {
            if (commit && files.Count > 0)
            {
                await Git.EnsureNoOperationAsync(root);
                var headResult = await Git.Runner.RunAsync(root, ["rev-parse", "--verify", "HEAD"], allowFailure: true, cancellationToken: token);
                beforeHead = headResult.ExitCode == 0 ? headResult.Output.Trim() : "";
                _autoUploadActiveRoot = root;
                if (IsCurrentRepository(root)) UpdateAutoPushCountdown();
                summary = await Task.Run(() => new CommitMessageGenerator(Git, Settings).GenerateAsync(root, files, token), token);
            }
            else
            {
                if (files.Count > 0 && merge)
                {
                    SetAutoUploadState(root, "等待提交或处理本地修改后自动合并");
                    if (!push) return;
                }
                if (!hasRemote) return;
                if (!push && !merge) return;
                if (files.Count > 0 && !push) return;
                bool canMergeNow = merge && files.Count == 0;
                if (!canMergeNow && await RepositoryPushStatus.ReadAsync(Git, root) == 0) return;
                _autoUploadActiveRoot = root;
                if (IsCurrentRepository(root)) UpdateAutoPushCountdown();
            }
            if (_disposed || IsBusy || Volatile.Read(ref _writeOperationSequence) != writeSequenceBefore
                || (!IsAutoCommitEnabledFor(root) && !IsAutoPushEnabledFor(root) && !IsAutoMergeEnabledFor(root))
                || Settings.Value.IgnoredRepositories.Contains(root, StringComparer.OrdinalIgnoreCase)
                || IsCurrentRepository(root) && IsGeneratingCommitMessage) return;

            // 生成说明期间可能关闭自动提交，不再提交已读取的工作区改动。
            if (summary is not null && !IsAutoCommitEnabledFor(root)) return;
            await WriteAutoUploadAsync(root, files, summary, hasRemote, beforeHead, token);
        }
        finally
        {
            if (string.Equals(_autoUploadActiveRoot, root, StringComparison.OrdinalIgnoreCase))
            {
                _autoUploadActiveRoot = null;
                if (!_disposed && IsCurrentRepository(root)) UpdateAutoPushCountdown();
            }
        }
    }

    private void SetAutoUploadState(string root, string text)
    {
        _autoUploadStates[root] = text;
        if (IsCurrentRepository(root)) Notify(nameof(AutoUploadStatus));
    }
}
