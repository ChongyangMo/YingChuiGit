using System.Windows;
using System.Windows.Controls;
using GitManager.ViewModels.Settings;

namespace GitManager.Views.Settings.Sections;

public partial class SyncSettingsSection : UserControl
{
    public SyncSettingsSection() => InitializeComponent();

    private void BatchEnableAllClicked(object sender, RoutedEventArgs e)
        => (DataContext as SettingsViewModel)?.BatchSetRepositories(commit: true, push: true, merge: true);

    private void BatchCommitOnlyClicked(object sender, RoutedEventArgs e)
        => (DataContext as SettingsViewModel)?.BatchSetRepositories(commit: true, push: false, merge: false);

    private void BatchDisableAllClicked(object sender, RoutedEventArgs e)
        => (DataContext as SettingsViewModel)?.BatchSetRepositories(commit: false, push: false, merge: false);
}
