using System.IO;
using GitManager.Models;
using GitManager.Services;
using GitManager.Services.CommitMessages;

namespace GitManager.ViewModels;

public sealed partial class MainViewModel
{
    private string? _autoUploadWriteRoot;
    private TaskCompletionSource? _autoUploadWriteFinished;
    public bool IsRepositoryAutoUploading => _autoUploadWriteRoot is not null && IsCurrentRepository(_autoUploadWriteRoot);
    public bool CanWriteRepository => CanOperate && !IsRepositoryAutoUploading;

    private void NotifyAutoUploadActivity()
    {
        Notify(nameof(IsRepositoryAutoUploading));
        Notify(nameof(CanWriteRepository));
        Notify(nameof(CanCommitAndPush));
        Notify(nameof(CanResolveSelected));
        NotifyBusyFeedback();
        UpdateAutoPushCountdown();
    }

    private async Task WriteAutoUploadAsync(string root, IReadOnlyList<ChangedFile> files, GeneratedCommitMessage? summary, bool hasRemote, string? expectedHead, CancellationToken token)
    {
        // 自动上传和合并共用写保护，不占用前台导航和其他仓库的操作。
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _autoUploadWriteFinished = finished;
        _autoUploadWriteRoot = root;
        try
        {
            NotifyAutoUploadActivity();
            if (IsCurrentRepository(root))
            {
                Status = "正在自动同步";
                await StopBackgroundFetchAsync();
            }
            bool commit = IsAutoCommitEnabledFor(root), push = IsAutoPushEnabledFor(root), merge = IsAutoMergeEnabledFor(root);
            if (_disposed || (!commit && !push && !merge) || (summary is not null && !commit)
                || Settings.Value.IgnoredRepositories.Contains(root, StringComparer.OrdinalIgnoreCase)) return;
            if (summary is not null)
            {
                bool committed = await Task.Run(async () =>
                {
                    if (expectedHead is not null)
                    {
                        var headCheck = await Git.Runner.RunAsync(root, ["rev-parse", "--verify", "HEAD"], allowFailure: true, cancellationToken: token);
                        string currentHead = headCheck.ExitCode == 0 ? headCheck.Output.Trim() : "";
                        if (!string.Equals(currentHead, expectedHead, StringComparison.Ordinal)) return false;
                    }
                    var latest = await Git.ReadChangesAsync(root, token);
                    if (!latest.Select(file => file.Path).ToHashSet(StringComparer.Ordinal).SetEquals(files.Select(file => file.Path))) return false;
                    await Git.CommitAsync(root, files, summary.Message);
                    AppLog.Write($"自动提交已通过{summary.Source}总结并提交 {files.Count} 个文件：{root}");
                    return true;
                }, token);
                if (!committed || _disposed) return;
                await RefreshChangesAfterCommitAsync(root, token);
            }
            string result = await Task.Run(async () =>
            {
                string message = summary is null ? "已推送" : $"已提交 {files.Count} 个文件";
                bool canMerge = merge && (summary is not null || files.Count == 0);
                if (hasRemote && (push || canMerge))
                {
                    var outcome = await Git.SynchronizeAutomaticallyAsync(root, push, canMerge, token);
                    if (outcome.HasConflicts)
                    {
                        AppLog.Write("自动合并遇到冲突，已暂停同步，请在改动中处理：" + root);
                        outcome = outcome with { Message = outcome.Message + "，自动同步已暂停" };
                    }
                    message = summary is null ? outcome.Message : message + "，" + outcome.Message;
                }
                else if (!hasRemote) message += "，未设置远程，仅保存到本地";
                else message += "，仅提交到本地（未开启自动推送）";
                return message;
            }, token);
            _autoUploadRetryAt.Remove(root);
            SetAutoUploadState(root, $"{DateTime.Now:MM-dd HH:mm} {result}");
            if (!_disposed && IsCurrentRepository(root) && !IsBusy)
            {
                if (summary is not null) SetSummaryCost(summary.Cost);
                Status = $"{Path.GetFileName(root.TrimEnd('\\', '/'))} 自动同步：{result}";
            }
        }
        finally
        {
            _autoUploadWriteRoot = null;
            _autoUploadWriteFinished = null;
            finished.TrySetResult();
            NotifyAutoUploadActivity();
            if (!_disposed)
            {
                // 丢弃提交前开始的读取；完成时重新判断当前仓库，避免切换后串页或覆盖草稿。
                _workspaceReads.Remove(root);
                if (IsCurrentRepository(root))
                {
                    if (IsBusy) _refreshAfterOperation = true;
                    else StartWorkspaceRefresh(fetchAfter: false);
                }
                _ = RefreshRepositoryPushIndicatorsAsync();
            }
        }
    }
}
