using GitManager.Models;
using GitManager.Services;
using GitManager.Services.Repositories;

namespace GitManager.ViewModels;

public sealed partial class MainViewModel
{
    private bool _hasLocalWorkspacePreview;

    private void ApplyLocalWorkspacePreview(RepositorySnapshot snapshot)
    {
        using (SuppressSelection())
        {
            Branch = snapshot.Branch;
            Replace(Branches, snapshot.Branches);
            Replace(Changes, snapshot.Changes);
            Replace(History, snapshot.History);
            SelectedChange = Changes.FirstOrDefault();
            SelectedCommit = History.FirstOrDefault();
            if (ActiveTab == ChangesTab && Changes.Count == 0 && History.Count > 0 && CommitMessage.Length == 0)
                SetWorkspaceTab(HistoryTab);
            Notify(nameof(ChangesTitle));
            Notify(nameof(HistoryTitle));
            _hasLocalWorkspacePreview = true;
            Notify(nameof(IsWorkspaceOverlayVisible));
        }
    }

    private WorkspaceContent KeepWorkspacePreviewSelection(WorkspaceContent content)
    {
        var selection = content.Selection;
        if (!_workspaceLoading || (!_hasLocalWorkspacePreview && selection.AutoSelectTab)) return content;
        int tab = ActiveTab;
        string? change = tab == ChangesTab ? SelectedChange?.Path ?? selection.Change : selection.Change;
        string? commit = tab == HistoryTab ? SelectedCommit?.Hash ?? selection.Commit : selection.Commit;
        if (tab == selection.Tab && change == selection.Change && commit == selection.Commit) return content;
        return content with
        {
            Selection = selection with { Tab = tab, Change = change, Commit = commit },
            HistoryFiles = commit == selection.Commit ? content.HistoryFiles : [],
            Comparison = null,
            Rows = []
        };
    }

    // 说明页直接读取本地文件，不等待 Git 状态、提交文件列表和远程版本关系。
    private async Task LoadWorkspacePreviewAsync(string root, long generation)
    {
        try
        {
            var readme = await Task.Run(() => ReadmeReader.ReadAsync(root, _lifetimeCancellation.Token));
            if (_disposed || generation != Volatile.Read(ref _workspaceGeneration) || Repository?.Path != root || !_workspaceLoading) return;
            Readme = readme;
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception ex) { if (!_disposed) AppLog.Write("预读仓库说明失败", ex); }
    }
}
