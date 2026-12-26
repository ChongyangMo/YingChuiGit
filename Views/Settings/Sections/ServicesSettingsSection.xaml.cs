using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using GitManager.ViewModels.Settings;

namespace GitManager.Views.Settings.Sections;

public partial class ServicesSettingsSection : UserControl
{
    public event RoutedEventHandler? OpenServiceCloudRequested;

    public ServicesSettingsSection() => InitializeComponent();

    public PasswordBox TokenBox => GitHubManagementTokenBox;
    public Button SaveTokenButton => SaveGitHubManagementTokenButton;

    public void ClearSecrets() => GitHubManagementTokenBox.Clear();

    private void GitHubManagementTokenChanged(object sender, RoutedEventArgs e)
    {
        using var password = ((PasswordBox)sender).SecurePassword;
        SaveGitHubManagementTokenButton.IsEnabled = password.Length > 0;
        (DataContext as SettingsViewModel)?.GitHubPermissions.ClearStatus();
    }

    private async void CheckGitHubPermissionsClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            await vm.GitHubPermissions.CheckPermissionsAsync(GitHubManagementTokenBox.Password);
    }

    private async void SaveGitHubManagementTokenClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && await vm.GitHubPermissions.SaveTokenAsync(GitHubManagementTokenBox.Password))
            GitHubManagementTokenBox.Clear();
    }

    private async void RemoveGitHubManagementTokenClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
        {
            await vm.GitHubPermissions.RemoveTokenAsync();
            GitHubManagementTokenBox.Clear();
        }
    }

    private void OpenGitHubTokenSettingsClicked(object sender, RoutedEventArgs e)
        => Process.Start(new ProcessStartInfo("https://github.com/settings/tokens/new?scopes=repo%2Cdelete_repo&description=GitManager")
            { UseShellExecute = true });

    private void OpenServiceCloudClicked(object sender, RoutedEventArgs e)
        => OpenServiceCloudRequested?.Invoke(sender, e);
}
