using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GitManager.Services;
using GitManager.ViewModels;
using GitManager.ViewModels.Settings;
using GitManager.Views.Settings;

namespace GitManager.Checks;

internal static partial class Program
{
    private static void RunSettingsChecks()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (string theme in new[] { "Dark", "Controls", "Workspace", "VersionTemplates" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/GitManager;component/Themes/{theme}.xaml", UriKind.Relative) });
        Exception? failure = null;
        app.Startup += async (_, _) =>
        {
            try
            {
                await CheckSettingsCommitEmailAsync();
                await RunAutoSyncSplitChecksAsync();
                await RenderSettingsPreviewAsync();
            }
            catch (Exception ex) { failure = ex; }
            finally { app.Shutdown(); }
        };
        app.Run();
        if (failure is not null) throw new InvalidOperationException("设置与自动同步拆分检查失败。", failure);
    }

    private static async Task CheckSettingsCommitEmailAsync()
    {
        string directory = CheckDirectories.Create("SettingsIdentity");
        string root = Path.Combine(directory, "仓库");
        Directory.CreateDirectory(root);
        await Git.InitializeAsync(root);
        await Git.SaveIdentityAsync(root, "设置检查", ChecksCommitEmail);
        var settings = new SettingsStore(Path.Combine(directory, "settings.json"));
        settings.Value.Repositories = [root];
        settings.Value.RepositoryDiscovery.Enabled = false;
        using var model = new MainViewModel(settings);
        await model.OpenRepositoryAsync(root);
        var early = new SettingsViewModel(model, "Services") { GitHubPrivate = !settings.Value.GitHub.Private };
        Check(early.RepoUserEmail.Length == 0 && await early.SaveAsync("")
            && new SettingsStore(settings.FilePath).Value.GitHub.Private == early.GitHubPrivate,
            "提交邮箱尚未读取时仍可保存 GitHub 设置");
        await WaitWorkspaceReadsAsync(model);
        string savedEmail = (await Runner.RunAsync(root, ["config", "--local", "--get", "user.email"])).Output.Trim();
        Check(savedEmail == ChecksCommitEmail, "保存无关设置时保留当前仓库的本地邮箱");

        var identity = new SettingsViewModel(model, "General") { RepoUserEmail = "邮箱格式检查" };
        Check(!await identity.SaveAsync("") && identity.ValidationError.Contains("邮箱格式无效"),
            "实际修改提交邮箱时提示无效格式");
        identity.RepoUserEmail = "";
        Check(await identity.SaveAsync("")
            && (await Runner.RunAsync(root, ["config", "--local", "--get", "user.email"], true)).ExitCode == 1,
            "清空提交邮箱会移除本地覆盖，使用默认提交身份");

        settings.Value.ServiceCloud.Username = "";
        settings.Value.ServiceCloud.ProxyUrl = "http://127.0.0.1:1080";
        settings.Save();
        var cloudSettingsVm = new SettingsViewModel(model, "Services");
        settings.Value.ServiceCloud.Username = "admin";
        settings.Value.ServiceCloud.ProxyUrl = "http://127.0.0.1:7897";
        settings.Save();
        cloudSettingsVm.SyncServiceCloudFromSettings();
        Check(await cloudSettingsVm.SaveAsync(""), "服务云登录后同步设置视图并保存成功");
        var reloaded = new SettingsStore(settings.FilePath).Value.ServiceCloud;
        Check(reloaded.Username == "admin" && reloaded.ProxyUrl == "http://127.0.0.1:7897",
            "在设置窗口中登录服务云后保存设置不会把服务云账号覆盖为空");
    }

    private static async Task RunAutoSyncSplitChecksAsync()
    {
        string directory = CheckDirectories.Create("AutoSyncSplitChecks");
        string local = Path.Combine(directory, "本地仓库"), remote = Path.Combine(directory, "远程.git");
        Directory.CreateDirectory(local);
        await Git.InitializeAsync(local);
        await Git.SaveIdentityAsync(local, "自动同步拆分校验", ChecksCommitEmail);
        await File.WriteAllTextAsync(Path.Combine(local, "初始.txt"), "hello\n");
        await CommitAllAsync(local, "初始提交");
        await Runner.RunAsync(null, ["init", "--bare", "--initial-branch=main", remote]);
        await Git.SaveRemoteAsync(local, remote);
        await Git.SynchronizeVersionsAsync(local, null, "push");

        var settings = new SettingsStore(Path.Combine(directory, "settings", "settings.json"));
        settings.Value.RepositoryDiscovery.Enabled = false;
        settings.Value.Repositories = [local];
        settings.Value.AutoUpload.QuietSeconds = 0;
        using var model = new MainViewModel(settings);
        await model.InitializeAsync(local);

        // 1. 仅开启自动提交到本地，关闭自动推送与自动拉取
        model.IsAutoCommitEnabled = true;
        model.IsAutoPushEnabled = false;
        model.IsAutoMergeEnabled = false;
        Check(model.IsAutoCommitEnabled && !model.IsAutoPushEnabled && !model.IsAutoMergeEnabled, "三个自动同步开关可独立设置");
        await File.WriteAllTextAsync(Path.Combine(local, "仅本地.txt"), "local only\n");
        await model.RunAutoUploadAsync();
        await WaitWorkspaceReadsAsync(model);
        var state = await Git.ReadVersionsAsync(local);
        Check((await Git.ReadChangesAsync(local)).Count == 0 && state.Ahead == 1 && state.LocalHead!.Hash != state.RemoteHead?.Hash,
            "关闭自动推送时仅自动提交到本地，不推送到远程");
        Check(model.AutoUploadStatus.Contains("仅提交到本地"), "状态明确提示仅提交到本地：" + model.AutoUploadStatus);

        // 2. 关闭自动提交到本地，单独开启自动推送到远程
        model.IsAutoCommitEnabled = false;
        model.IsAutoPushEnabled = true;
        Check(!model.IsAutoCommitEnabled && model.IsAutoPushEnabled, "可关闭自动提交但保留自动推送");
        await File.WriteAllTextAsync(Path.Combine(local, "不自动提交.txt"), "uncommitted\n");
        await model.RunAutoUploadAsync();
        await WaitWorkspaceReadsAsync(model);
        state = await Git.ReadVersionsAsync(local);
        Check((await Git.ReadChangesAsync(local)).Count == 1 && state.Ahead == 0 && state.LocalHead!.Hash == state.RemoteHead?.Hash,
            "仅开自动推送时不提交未暂存文件，但自动推送已有的本地提交到远程");

        // 3. 全局开关优先级检查
        settings.Value.AutoUpload.AutoPushEnabled = false;
        settings.Value.AutoMerge.Enabled = false;
        Check(!model.IsAutoPushEnabled && !model.IsAutoMergeEnabled, "全局开关关闭时立即生效覆盖单仓开关");
        settings.Value.AutoUpload.AutoPushEnabled = true;
        settings.Value.AutoMerge.Enabled = true;
        // 4. 设置窗口在非模态显示或保存中途关闭时，不触发 DialogResult 异常
        var dialog = new SettingsWindow(model, "Sync")
        {
            ShowInTaskbar = false, ShowActivated = false, Left = -30000, Top = -30000,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        dialog.Show();
        await dialog.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var saveButton = (System.Windows.Controls.Button)dialog.FindName("SaveButton");
        saveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        var closeDeadline = DateTime.UtcNow.AddSeconds(5);
        while (dialog.IsLoaded && DateTime.UtcNow < closeDeadline) await Task.Delay(25);
        Check(!dialog.IsLoaded, "设置窗口非模态保存后安全关闭且不抛出 DialogResult 异常");
        Console.WriteLine("自动同步三路独立控制检查通过。");
    }

    private static async Task RenderSettingsPreviewAsync()
    {
        var settings = new SettingsStore();
        using var model = new MainViewModel(settings);
        var window = new SettingsWindow(model, "Sync")
        {
            ShowInTaskbar = false, ShowActivated = false, Left = -30000, Top = -30000,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        window.Show();
        await Task.Delay(300);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        SaveScreenshot(window, Path.Combine(Directory.GetCurrentDirectory(), "artifacts", "settings-sync-dark.png"));

        window.ViewModel.SelectedSectionKey = "Ai";
        await Task.Delay(500);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        SaveScreenshot(window, Path.Combine(Directory.GetCurrentDirectory(), "artifacts", "settings-ai-dark.png"));

        window.ViewModel.SelectedSectionKey = "Services";
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var githubToken = (PasswordBox)window.FindName("GitHubManagementTokenBox");
        var saveGitHubToken = (Button)window.FindName("SaveGitHubManagementTokenButton");
        Check(githubToken.IsVisible && githubToken.Password.Length == 0 && !saveGitHubToken.IsEnabled
            && window.FindName("GitHubPermissionRepositoryBox") is null && window.FindName("ShareGitHubManagementTokenBox") is null,
            "GitHub 设置只需填写一个通用令牌，已保存的令牌不会显示在输入框");

        ThemeService.Apply("Light");
        window.ViewModel.SelectedSectionKey = "Sync";
        await Task.Delay(200);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        SaveScreenshot(window, Path.Combine(Directory.GetCurrentDirectory(), "artifacts", "settings-sync-light.png"));

        window.ViewModel.SelectedSectionKey = "General";
        await Task.Delay(200);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        SaveScreenshot(window, Path.Combine(Directory.GetCurrentDirectory(), "artifacts", "settings-general-light.png"));
        window.Close();
        Console.WriteLine("设置窗口渲染检查通过。");
    }
}
