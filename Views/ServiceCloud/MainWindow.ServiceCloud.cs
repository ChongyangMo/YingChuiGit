using System.Windows;
using GitManager.Views.ServiceCloud;

namespace GitManager;

public partial class MainWindow
{
    private async void ServiceCloudClicked(object sender, RoutedEventArgs e) => await OpenServiceCloudAsync(this);

    internal async Task OpenServiceCloudAsync(Window owner, Action? onDialogClosed = null)
    {
        if (ViewModel.IsBusy) return;
        var dialog = new ServiceCloudWindow(ViewModel.Settings, ViewModel.Repository?.Path) { Owner = owner };
        bool? accepted = dialog.ShowDialog();
        onDialogClosed?.Invoke();
        if (accepted == true && dialog.Connection is { } connection)
            await ViewModel.ConnectServiceCloudAsync(connection);
        else if (dialog.LoggedIn)
            await ViewModel.SyncServiceCloudAfterLoginAsync();
    }
}
