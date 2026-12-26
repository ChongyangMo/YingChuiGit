using System.Diagnostics;
using System.IO;
using System.Windows;
using GitManager.Services;
using GitManager.ViewModels;
using GitManager.ViewModels.Settings;
using GitManager.Views.ServiceCloud;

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
        // 向窗口命名作用域暴露关键内部控件，便于无障碍定位与自动化检查访问。
        RegisterName("GitHubManagementTokenBox", ServicesSection.TokenBox);
        RegisterName("SaveGitHubManagementTokenButton", ServicesSection.SaveTokenButton);
        DataContext = ViewModel;
        ThemeService.Attach(this, "CardBrush");
        Loaded += async (_, _) => await ViewModel.RefreshProviderOrderAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            AiSection.ClearQwenApiKey();
            ServicesSection.ClearSecrets();
            ViewModel.Dispose();
        };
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
            if (await ViewModel.SaveAsync(AiSection.QwenApiKey))
            {
                AiSection.ClearQwenApiKey();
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
