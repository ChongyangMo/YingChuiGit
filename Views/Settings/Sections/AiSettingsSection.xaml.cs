using System.IO;
using System.Windows;
using System.Windows.Controls;
using GitManager.ViewModels.Settings;
using GitManager.Views.CommitMessages;
using Microsoft.Win32;

namespace GitManager.Views.Settings.Sections;

public partial class AiSettingsSection : UserControl
{
    public AiSettingsSection() => InitializeComponent();

    public string QwenApiKey => QwenApiKeyBox.Password;
    public void ClearQwenApiKey() => QwenApiKeyBox.Clear();

    private void BrowseAntigravityClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var picker = new OpenFileDialog { Title = "选择 agy.exe", Filter = "Antigravity CLI (agy.exe)|agy.exe|可执行文件 (*.exe)|*.exe|所有文件|*.*" };
        if (File.Exists(vm.AntigravityExecutablePath)) picker.InitialDirectory = Path.GetDirectoryName(vm.AntigravityExecutablePath);
        if (picker.ShowDialog(Window.GetWindow(this)) == true) vm.AntigravityExecutablePath = picker.FileName;
    }

    private void BrowseCodexClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var picker = new OpenFileDialog { Title = "选择 Codex 可执行文件", Filter = "可执行文件 (*.exe;*.cmd)|*.exe;*.cmd|所有文件|*.*" };
        if (picker.ShowDialog(Window.GetWindow(this)) == true) vm.CodexExecutablePath = picker.FileName;
    }

    private async void RefreshProviderOrderClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm) await vm.RefreshProviderOrderAsync();
    }

    private void OpenUsageWindowClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            new QwenUsageWindow(vm.BuildDraftQwenOptions()) { Owner = Window.GetWindow(this) }.ShowDialog();
    }
}
