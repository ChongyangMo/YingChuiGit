using System.IO;
using System.Windows;
using System.Windows.Controls;
using GitManager.ViewModels.Settings;
using Microsoft.Win32;

namespace GitManager.Views.Settings.Sections;

public partial class DiscoverySettingsSection : UserControl
{
    public DiscoverySettingsSection() => InitializeComponent();

    private void BrowseSshClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var picker = new OpenFileDialog { Title = "选择 ssh.exe", Filter = "SSH 程序 (ssh.exe)|ssh.exe|可执行文件 (*.exe)|*.exe|所有文件|*.*" };
        if (File.Exists(vm.SshExecutablePath)) picker.InitialDirectory = Path.GetDirectoryName(vm.SshExecutablePath);
        if (picker.ShowDialog(Window.GetWindow(this)) == true) vm.SshExecutablePath = picker.FileName;
    }

    private void AddDiscoveryRootClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var picker = new OpenFolderDialog { Title = "选择额外扫描根目录" };
        if (picker.ShowDialog(Window.GetWindow(this)) == true) vm.AddDiscoveryRoot(picker.FolderName);
    }

    private void RemoveDiscoveryRootClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && sender is Button { Tag: string path }) vm.RemoveDiscoveryRoot(path);
    }

    private void RestoreIgnoredClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && sender is Button { Tag: string path }) vm.RestoreIgnoredRepository(path);
    }

    private void ClearIgnoredClicked(object sender, RoutedEventArgs e)
        => (DataContext as SettingsViewModel)?.ClearIgnoredRepositories();
}
