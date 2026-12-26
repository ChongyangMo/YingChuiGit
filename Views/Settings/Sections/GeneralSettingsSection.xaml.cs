using System.IO;
using System.Windows;
using System.Windows.Controls;
using GitManager.ViewModels.Settings;
using Microsoft.Win32;

namespace GitManager.Views.Settings.Sections;

public partial class GeneralSettingsSection : UserControl
{
    public GeneralSettingsSection() => InitializeComponent();

    private void BrowseGitClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var picker = new OpenFileDialog { Title = "选择 git.exe", Filter = "Git 程序 (git.exe)|git.exe|可执行文件 (*.exe)|*.exe|所有文件|*.*" };
        if (File.Exists(vm.GitExecutablePath)) picker.InitialDirectory = Path.GetDirectoryName(vm.GitExecutablePath);
        if (picker.ShowDialog(Window.GetWindow(this)) == true) vm.GitExecutablePath = picker.FileName;
    }
}
