using System.IO;
using System.Net.Http;
using GitManager.Services;
using GitManager.Services.GitHub;

namespace GitManager.ViewModels.Settings;

public sealed class GitHubPermissionsViewModel : ObservableObject, IDisposable
{
    private readonly MainViewModel _main;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;
    private bool _isBusy;
    private string _statusMessage = "";
    private bool _isError;

    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) Notify(nameof(IsIdle)); } }
    public bool IsIdle => !IsBusy;
    public string StatusMessage { get => _statusMessage; private set { if (Set(ref _statusMessage, value)) Notify(nameof(HasStatusMessage)); } }
    public bool HasStatusMessage => _statusMessage.Length > 0;
    public bool IsError { get => _isError; private set => Set(ref _isError, value); }

    public GitHubPermissionsViewModel(MainViewModel main)
    {
        _main = main;
        try
        {
            if (GitHubManagementCredentials.Read() is not null)
                SetStatus("已保存通用管理令牌");
        }
        catch (InvalidOperationException ex)
        {
            SetStatus(ex.Message, error: true);
        }
    }

    public void ClearStatus()
    {
        StatusMessage = "";
        IsError = false;
    }

    public Task CheckPermissionsAsync(string tokenInput) => ExecuteAsync(async token =>
    {
        var address = GitHubRepositoryAddress.Parse(_main.Remote);
        var check = await _main.Git.CheckGitHubPermissionsAsync(_main.Repository?.Path, address, tokenInput, token);
        if (!_disposed) ApplyResult(check);
    });

    public async Task<bool> SaveTokenAsync(string tokenInput)
    {
        bool saved = false;
        await ExecuteAsync(async token =>
        {
            var check = await _main.Git.SaveGitHubManagementTokenAsync(_main.Repository?.Path, tokenInput, token);
            if (_disposed) return;
            ApplyResult(check);
            _main.ReloadGitHubVisibility();
            saved = true;
        });
        return saved;
    }

    public Task RemoveTokenAsync() => ExecuteAsync(_ =>
    {
        bool removed = GitHubManagementCredentials.Remove();
        SetStatus(removed ? "已移除通用管理令牌。" : "尚未保存通用管理令牌。");
        _main.ReloadGitHubVisibility();
        return Task.CompletedTask;
    });

    private async Task ExecuteAsync(Func<CancellationToken, Task> action)
    {
        if (_disposed || IsBusy) return;
        var token = _lifetime.Token;
        IsBusy = true;
        SetStatus("正在处理…");
        try { await action(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (OperationCanceledException) { if (!_disposed) SetStatus("GitHub 请求超时，请检查网络或代理。", error: true); }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or IOException or TimeoutException)
        {
            AppLog.Write("GitHub 权限设置失败", ex);
            if (!_disposed) SetStatus(AppLog.Clean(ex.Message), error: true);
        }
        finally { IsBusy = false; }
    }

    private void ApplyResult(GitHubPermissionCheck check)
    {
        string deletion = check.Permissions.HasDeleteScope switch
        {
            true => "已授予 delete_repo",
            false => "缺少 delete_repo",
            null => "按 GitHub 授权范围"
        };
        string repository = check.Permissions.HasAdmin switch
        {
            false => "\n当前仓库缺少管理员权限",
            true when check.Permissions.HasAdministrationRead == false => "\n当前仓库管理权限读取未通过",
            true when check.Permissions.HasAdministrationRead == true => "\n当前仓库管理权限可读",
            _ => ""
        };
        SetStatus($"{check.Permissions.Login} · {check.CredentialSource}\n删除权限 {deletion}{repository}");
    }

    private void SetStatus(string message, bool error = false)
    {
        IsError = error;
        StatusMessage = message;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
