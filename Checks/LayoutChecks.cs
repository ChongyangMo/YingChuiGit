using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GitManager.Services;
using GitManager.ViewModels;

namespace GitManager.Checks;

internal static partial class Program
{
    private static void RunLayoutChecks(string repository, string screenshot)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (string theme in new[] { "Dark", "Controls", "Workspace", "VersionTemplates" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/GitManager;component/Themes/{theme}.xaml", UriKind.Relative) });
        var store = new SettingsStore(Path.Combine(CheckDirectories.Create("Checks"), "settings.json"));
        store.Value.RepositoryDiscovery.Enabled = false;
        var model = new MainViewModel(store);
        var window = new MainWindow(model) { ShowInTaskbar = false, ShowActivated = false, Left = -30000, Top = -30000, WindowStartupLocation = WindowStartupLocation.Manual };
        Exception? failure = null;
        window.Loaded += async (_, _) =>
        {
            try
            {
                await model.InitializeAsync(repository);
                model.ActiveTab = MainViewModel.HistoryTab;
                await WaitForIdleAsync(model, "加载本地提交记录");
                await model.ShowCommitAsync();
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

                var sidebarBorder = (FrameworkElement)window.FindName("SidebarBorder");
                var expandSidebarButton = (FrameworkElement)window.FindName("ExpandSidebarButton");
                var workspaceSplitter = (FrameworkElement)window.FindName("WorkspaceSplitter");
                Check(model.IsSidebarExpanded && sidebarBorder.Visibility == Visibility.Visible && expandSidebarButton.Visibility == Visibility.Collapsed,
                    "默认展开侧栏且展开按钮隐藏");

                model.IsSidebarExpanded = false;
                window.UpdateLayout();
                Check(sidebarBorder.Visibility == Visibility.Collapsed && expandSidebarButton.Visibility == Visibility.Visible,
                    "折叠侧栏后侧栏隐藏并显示展开入口");
                SaveScreenshot(window, Path.ChangeExtension(screenshot, "collapsed.png"));

                model.IsSidebarExpanded = true;
                window.UpdateLayout();
                Check(sidebarBorder.Visibility == Visibility.Visible && expandSidebarButton.Visibility == Visibility.Collapsed,
                    "重新展开侧栏后恢复显示");

                model.IsPreviewExpanded = true;
                window.UpdateLayout();
                Check(workspaceSplitter.Visibility == Visibility.Collapsed, "最大化预览时隐藏中间分隔条");
                SaveScreenshot(window, Path.ChangeExtension(screenshot, "fill.png"));

                model.IsPreviewExpanded = false;
                window.UpdateLayout();
                Check(workspaceSplitter.Visibility == Visibility.Visible, "还原预览后恢复中间分隔条");
                SaveScreenshot(window, screenshot);
                Check(model.HistoryFiles.Count > 0 && model.Comparison is not null, "布局切换保留真实提交文件和差异");
            }
            catch (Exception ex) { failure = ex; }
            finally { app.Shutdown(); }
        };
        app.Run(window);
        if (failure is not null) throw new InvalidOperationException("布局切换检查失败。", failure);
    }
}
