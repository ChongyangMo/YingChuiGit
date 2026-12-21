using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using GitManager.Services;
using GitManager.ViewModels;
using GitManager.ViewModels.Settings;
using GitManager.Views.CommitMessages;
using GitManager.Views.ServiceCloud;
using Microsoft.Win32;

namespace GitManager.Views.Settings;

public partial class SettingsWindow : Window
{
    private readonly MainViewModel _main;
    private readonly Func<Window, Action?, Task>? _openServiceCloud;
    private bool _closed, _saving;
    public SettingsViewModel ViewModel { get; }

    public SettingsWindow(MainViewModel main, string initialSection = "General", Func<Window, Action?, Task>? openServiceCloud = null)
    {
        _main = main;
        _openServiceCloud = openServiceCloud;
        ViewModel = new SettingsViewModel(main, initialSection);
        InitializeComponent();
        DataContext = ViewModel;
        ThemeService.Attach(this, "CardBrush");
        Loaded += async (_, _) => await ViewModel.RefreshProviderOrderAsync();
        Loaded += (_, _) => InitializeGitHubPermissions();
        Closed += (_, _) => { _closed = true; CloseGitHubPermissions(); };
        NavList.SelectionChanged += (_, _) => ContentScroll.ScrollToTop();
    }

    private async void SaveClicked(object sender, RoutedEventArgs e)
    {
        if (_saving || _closed) return;
        _saving = true;
        SaveButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        SaveButton.Content = "正在保存…";
        try
        {
            if (await ViewModel.SaveAsync(QwenApiKeyBox.Password))
            {
                QwenApiKeyBox.Password = "";
                CloseSafely(true);
            }
        }
        finally
        {
            _saving = false;
            if (!_closed)
            {
                SaveButton.Content = "保存并应用";
                SaveButton.IsEnabled = true;
                CancelButton.IsEnabled = true;
            }
        }
    }

    private void CloseSafely(bool result)
    {
        if (_closed || !IsLoaded) return;
        try { DialogResult = result; }
        catch (InvalidOperationException)
        {
            if (!_closed) Close();
        }
    }

    private void BrowseGitClicked(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "选择 git.exe", Filter = "Git 程序 (git.exe)|git.exe|可执行文件 (*.exe)|*.exe|所有文件|*.*" };
        if (File.Exists(ViewModel.GitExecutablePath)) picker.InitialDirectory = Path.GetDirectoryName(ViewModel.GitExecutablePath);
        if (picker.ShowDialog(this) == true) ViewModel.GitExecutablePath = picker.FileName;
    }

    private void BrowseAntigravityClicked(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "选择 agy.exe", Filter = "Antigravity CLI (agy.exe)|agy.exe|可执行文件 (*.exe)|*.exe|所有文件|*.*" };
        if (File.Exists(ViewModel.AntigravityExecutablePath)) picker.InitialDirectory = Path.GetDirectoryName(ViewModel.AntigravityExecutablePath);
        if (picker.ShowDialog(this) == true) ViewModel.AntigravityExecutablePath = picker.FileName;
    }

    private void BrowseCodexClicked(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "选择 Codex 可执行文件", Filter = "可执行文件 (*.exe;*.cmd)|*.exe;*.cmd|所有文件|*.*" };
        if (picker.ShowDialog(this) == true) ViewModel.CodexExecutablePath = picker.FileName;
    }

    private void BrowseSshClicked(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "选择 ssh.exe", Filter = "SSH 程序 (ssh.exe)|ssh.exe|可执行文件 (*.exe)|*.exe|所有文件|*.*" };
        if (File.Exists(ViewModel.SshExecutablePath)) picker.InitialDirectory = Path.GetDirectoryName(ViewModel.SshExecutablePath);
        if (picker.ShowDialog(this) == true) ViewModel.SshExecutablePath = picker.FileName;
    }

    private void BatchEnableAllClicked(object sender, RoutedEventArgs e) => ViewModel.BatchSetRepositories(commit: true, push: true, merge: true);
    private void BatchCommitOnlyClicked(object sender, RoutedEventArgs e) => ViewModel.BatchSetRepositories(commit: true, push: false, merge: false);
    private void BatchDisableAllClicked(object sender, RoutedEventArgs e) => ViewModel.BatchSetRepositories(commit: false, push: false, merge: false);

    private async void RefreshProviderOrderClicked(object sender, RoutedEventArgs e) => await ViewModel.RefreshProviderOrderAsync();

    private void OpenUsageWindowClicked(object sender, RoutedEventArgs e)
    {
        new QwenUsageWindow(ViewModel.BuildDraftQwenOptions()) { Owner = this }.ShowDialog();
    }

    private async void OpenServiceCloudClicked(object sender, RoutedEventArgs e)
    {
        if (_openServiceCloud is not null)
            await _openServiceCloud(this, () => ViewModel.SyncServiceCloudFromSettings());
        else
        {
            var dialog = new ServiceCloudWindow(_main.Settings, _main.Repository?.Path) { Owner = this };
            bool? accepted = dialog.ShowDialog();
            ViewModel.SyncServiceCloudFromSettings();
            if (accepted == true && dialog.Connection is { } connection)
                await _main.ConnectServiceCloudAsync(connection);
            else if (dialog.LoggedIn)
                await _main.SyncServiceCloudAfterLoginAsync();
        }
    }

    private void AddDiscoveryRootClicked(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "选择额外扫描根目录" };
        if (picker.ShowDialog(this) == true) ViewModel.AddDiscoveryRoot(picker.FolderName);
    }

    private void RemoveDiscoveryRootClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path }) ViewModel.RemoveDiscoveryRoot(path);
    }

    private void RestoreIgnoredClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path }) ViewModel.RestoreIgnoredRepository(path);
    }

    private void ClearIgnoredClicked(object sender, RoutedEventArgs e) => ViewModel.ClearIgnoredRepositories();

    private void OpenLogsClicked(object sender, RoutedEventArgs e)
    {
        string directory = Path.Combine(SettingsStore.DataDirectory, "logs");
        Directory.CreateDirectory(directory);
        Process.Start(new ProcessStartInfo("explorer.exe", directory) { UseShellExecute = true });
    }

    private void OpenConfigFolderClicked(object sender, RoutedEventArgs e)
    {
        string directory = Path.GetDirectoryName(_main.Settings.FilePath) ?? SettingsStore.DataDirectory;
        Directory.CreateDirectory(directory);
        Process.Start(new ProcessStartInfo("explorer.exe", directory) { UseShellExecute = true });
    }
}
