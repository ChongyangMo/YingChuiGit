using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using GitManager.Models;
using GitManager.Services;
using GitManager.ViewModels;
using GitManager.Views;
using Microsoft.Win32;

namespace GitManager;

public partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; }
    private GridLength _savedWorkspaceWidth = new(330);
    private ListCollectionView? _repositoriesView;

    public MainWindow(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        GroupRepositoriesByRemote();
        FitToWorkArea();
        ThemeService.Attach(this, "CardBrush");
        viewModel.PropertyChanged += ViewModelPropertyChanged;
        Closed += (_, _) =>
        {
            viewModel.PropertyChanged -= ViewModelPropertyChanged;
            viewModel.Repositories.CollectionChanged -= RepositoriesCollectionChanged;
            foreach (var bookmark in viewModel.Repositories) bookmark.PropertyChanged -= RepositoryGroupChanged;
            viewModel.Dispose();
        };
    }

    private void ViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsPreviewExpanded))
            ApplyPreviewExpansion();
        else if (e.PropertyName == nameof(MainViewModel.IsSidebarExpanded))
            ApplySidebarExpansion();
        else if (e.PropertyName == nameof(MainViewModel.RepositoryFolders))
            RefreshRepositoryFolderGroups();
    }

    private void ApplyPreviewExpansion()
    {
        if (ViewModel.IsPreviewExpanded)
        {
            if (WorkspaceListColumn.ActualWidth > 0) _savedWorkspaceWidth = new GridLength(WorkspaceListColumn.ActualWidth);
            WorkspaceListColumn.MinWidth = 0;
            WorkspaceListColumn.Width = new GridLength(0);
            WorkspaceSplitterColumn.Width = new GridLength(0);
            WorkspaceSplitter.Visibility = Visibility.Collapsed;
        }
        else
        {
            WorkspaceListColumn.MinWidth = 265;
            WorkspaceListColumn.Width = _savedWorkspaceWidth;
            WorkspaceSplitterColumn.Width = new GridLength(4);
            WorkspaceSplitter.Visibility = Visibility.Visible;
        }
    }

    private void ApplySidebarExpansion()
    {
        bool expanded = ViewModel.IsSidebarExpanded;
        SidebarColumn.Width = expanded ? new GridLength(224) : new GridLength(0);
        SidebarBorder.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        ExpandSidebarButton.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ToggleSidebarClicked(object sender, RoutedEventArgs e)
        => ViewModel.IsSidebarExpanded = !ViewModel.IsSidebarExpanded;

    private async void ToggleThemeClicked(object sender, RoutedEventArgs e)
        => await ViewModel.SetThemeAsync(ThemeService.IsDark ? "Light" : "Dark");

    private void GroupRepositoriesByRemote()
    {
        _repositoriesView = (ListCollectionView)CollectionViewSource.GetDefaultView(ViewModel.Repositories);
        _repositoriesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(RepositoryBookmark.SidebarGroup)) { CustomSort = new RemoteGroupComparer() });
        RefreshRepositoryFolderGroups();
        _repositoriesView.LiveGroupingProperties.Add(nameof(RepositoryBookmark.SidebarGroup));
        _repositoriesView.IsLiveGrouping = true;
        _repositoriesView.SortDescriptions.Add(new SortDescription(nameof(RepositoryBookmark.ListOrder), ListSortDirection.Ascending));
        _repositoriesView.LiveSortingProperties.Add(nameof(RepositoryBookmark.ListOrder));
        _repositoriesView.IsLiveSorting = true;
        _repositoriesView.Filter = FilterRepository;
        ViewModel.Repositories.CollectionChanged += RepositoriesCollectionChanged;
        foreach (var bookmark in ViewModel.Repositories) bookmark.PropertyChanged += RepositoryGroupChanged;
    }

    private void RepositoriesCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        foreach (RepositoryBookmark bookmark in e.NewItems ?? Array.Empty<RepositoryBookmark>()) bookmark.PropertyChanged += RepositoryGroupChanged;
        foreach (RepositoryBookmark bookmark in e.OldItems ?? Array.Empty<RepositoryBookmark>()) bookmark.PropertyChanged -= RepositoryGroupChanged;
    }

    private bool FilterRepository(object item)
    {
        string query = ViewModel.RepositorySearchText.Trim();
        if (query.Length == 0) return true;
        if (item is not RepositoryBookmark repo) return true;
        return repo.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || repo.RemoteGroup.Contains(query, StringComparison.OrdinalIgnoreCase)
            || repo.ThreeInOneLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
            || repo.SidebarFolder?.Name.Contains(query, StringComparison.OrdinalIgnoreCase) == true
            || repo.DisplayPath.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void RepositorySearchChanged(object sender, TextChangedEventArgs e) => _repositoriesView?.Refresh();

    private void RepositoryGroupChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(RepositoryBookmark.SidebarGroup) or nameof(RepositoryBookmark.ListOrder))) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (RepositoryList.SelectedItem != ViewModel.Repository)
                RepositoryList.SetCurrentValue(ListBox.SelectedItemProperty, ViewModel.Repository);
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private sealed class RemoteGroupComparer : System.Collections.IComparer
    {
        public int Compare(object? x, object? y)
        {
            object? first = (x as CollectionViewGroup)?.Name;
            object? second = (y as CollectionViewGroup)?.Name;
            bool firstArchive = first is RepositorySidebarFolder { IsArchive: true };
            bool secondArchive = second is RepositorySidebarFolder { IsArchive: true };
            if (firstArchive || secondArchive) return firstArchive.CompareTo(secondArchive);
            bool firstFolder = first is RepositorySidebarFolder;
            bool secondFolder = second is RepositorySidebarFolder;
            if (firstFolder || secondFolder) return secondFolder.CompareTo(firstFolder);
            string a = first as string ?? "", b = second as string ?? "";
            int order = Services.Repositories.RepositoryRemoteGroup.Order(a).CompareTo(Services.Repositories.RepositoryRemoteGroup.Order(b));
            return order != 0 ? order : StringComparer.OrdinalIgnoreCase.Compare(a, b);
        }
    }

    private void FitToWorkArea()
    {
        var area = SystemParameters.WorkArea;
        Width = Math.Max(Math.Min(Width, area.Width * 0.88), Math.Min(MinWidth, area.Width));
        Height = Math.Max(Math.Min(Height, area.Height * 0.88), Math.Min(MinHeight, area.Height));
    }

    private string? ChooseFolder(string title)
    {
        var picker = new OpenFolderDialog { Title = title };
        return picker.ShowDialog(this) == true ? picker.FolderName : null;
    }

    private void AddMenuClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button) { menu.PlacementTarget = button; menu.IsOpen = true; }
    }

    private async void AddRepositoryClicked(object sender, RoutedEventArgs e)
    {
        if (ChooseFolder("添加本地仓库") is { } path) await ViewModel.OpenRepositoryAsync(path);
    }

    private async void AddRemoteRepositoryClicked(object sender, RoutedEventArgs e)
    {
        string defaultAlias = ViewModel.Settings.Value.RemoteHosts?.Hosts.FirstOrDefault(host => host.Enabled)?.Alias is { Length: > 0 } alias ? alias : "macmini";
        var dialog = new FormWindow("添加远端仓库", new("主机别名", defaultAlias), new("远端绝对路径")) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        try
        {
            string remotePath = Services.Remote.RemoteRepositoryPath.Format(dialog.Fields[0].Value, dialog.Fields[1].Value);
            await ViewModel.OpenRepositoryAsync(remotePath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, AppLog.Clean(ex.Message), "无法添加远端仓库", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void CreateRepositoryClicked(object sender, RoutedEventArgs e)
    {
        if (ChooseFolder("选择要建立仓库的文件夹") is { } path) await ViewModel.CreateRepositoryAsync(path);
    }

    private async void CloneRepositoryClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new FormWindow("克隆仓库", new("仓库地址"), new("本地空目录", picker: "folder")) { Owner = this };
        if (dialog.ShowDialog() == true) await ViewModel.CloneRepositoryAsync(dialog.Fields[0].Value.Trim(), dialog.Fields[1].Value.Trim());
    }

    private async void RepositoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel.IsBusy || ViewModel.IsSuppressingSelection || RepositoryList.SelectedItem is not RepositoryBookmark repository || repository == ViewModel.Repository) return;
        await ViewModel.OpenRepositoryAsync(repository.Path);
    }

    private void RepositoryRowClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && !ViewModel.IsBusy && e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(RepositoryList, source) is ListBoxItem { DataContext: RepositoryBookmark repository }
            && repository == ViewModel.Repository)
            ViewModel.IsShowingReadme = true;
    }

    private void WorkspaceItemClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && ViewModel.CanOperate && ViewModel.IsShowingReadme && e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(null, source) is (ListBoxItem { IsSelected: true } or TabItem { IsSelected: true }))
            ViewModel.IsShowingReadme = false;
    }

    private async void RefreshClicked(object sender, RoutedEventArgs e) => await ViewModel.RefreshAsync();
    private async void CommitClicked(object sender, RoutedEventArgs e) => await ViewModel.CommitAsync(pushAfter: false);
    private async void CommitAndPushClicked(object sender, RoutedEventArgs e) => await ViewModel.CommitAsync(pushAfter: true);
    private async void GenerateSummaryClicked(object sender, RoutedEventArgs e) => await ViewModel.GenerateCommitMessageAsync();
    private void MinimizeStatusModalClicked(object sender, RoutedEventArgs e) => ViewModel.MinimizeStatusModal();
    private void RestoreStatusModalClicked(object sender, RoutedEventArgs e) => ViewModel.RestoreStatusModal();
    private void SelectAllClicked(object sender, RoutedEventArgs e) { foreach (var file in ViewModel.Changes) file.Selected = true; }
    private void SelectNoneClicked(object sender, RoutedEventArgs e) { foreach (var file in ViewModel.Changes) file.Selected = false; }
    private async void ChangeSelected(object sender, SelectionChangedEventArgs e) { if (!ViewModel.IsBusy && !ViewModel.IsSuppressingSelection) await ViewModel.ShowChangeAsync(); }

    private async void CommitSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel.IsBusy || ViewModel.IsSuppressingSelection || ViewModel.IsUpdatingHistorySelection || sender is not ListBox list) return;
        ViewModel.SelectedCommit = list.SelectedItem as CommitInfo;
        await ViewModel.ShowCommitAsync();
    }

    private async void HistoryFileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel.IsBusy || ViewModel.IsSuppressingSelection || ViewModel.IsUpdatingHistorySelection || sender is not ListBox list) return;
        ViewModel.SelectedHistoryFile = list.SelectedItem as HistoryFile;
        await ViewModel.ShowChangeAsync();
    }

    private async void TabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != WorkspaceTabs || ViewModel.IsBusy || ViewModel.IsSuppressingSelection) return;
        ViewModel.ActiveTab = WorkspaceTabs.SelectedIndex;
        await ViewModel.ShowActiveTabAsync();
    }

    private void SettingsClicked(object sender, RoutedEventArgs e) => OpenSettingsWindow("General");

    private void AutoSyncSettingsClicked(object sender, RoutedEventArgs e) => OpenSettingsWindow("Sync");

    private void OpenSettingsWindow(string section)
    {
        var dialog = new Views.Settings.SettingsWindow(ViewModel, section, OpenServiceCloudAsync)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private async void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel.IsBusy) return;
        if (e.Key == Key.F5) { e.Handled = true; await ViewModel.RefreshAsync(); }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && ViewModel.HasRepository) { e.Handled = true; await ViewModel.CommitAsync(pushAfter: false); }
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; AddRepositoryClicked(sender, e); }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; if (!ViewModel.IsSidebarExpanded) ViewModel.IsSidebarExpanded = true; RepositorySearchBox.Focus(); RepositorySearchBox.SelectAll(); }
        else if (e.Key == Key.Escape && ViewModel.IsShowingReadme) { e.Handled = true; ViewModel.IsShowingReadme = false; }
    }

    private async void RepositoryDropped(object sender, DragEventArgs e)
    {
        if (!ViewModel.IsBusy && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            foreach (string path in paths.Where(Directory.Exists)) await ViewModel.OpenRepositoryAsync(path);
    }
}
