using System.Collections.Specialized;
using System.ComponentModel;
using GitManager.Models;
using GitManager.Services;
using GitManager.Services.Repositories.Copies;

namespace GitManager.ViewModels;

public sealed partial class MainViewModel
{
    private readonly HashSet<RepositoryBookmark> _trackedBookmarks = [];

    private void RepositoryBookmarksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var old in _trackedBookmarks) old.PropertyChanged -= RepositoryBookmarkChanged;
            _trackedBookmarks.Clear();
            foreach (var bookmark in Repositories)
            {
                ApplyRepositorySidebarPreferences(bookmark);
                bookmark.PropertyChanged += RepositoryBookmarkChanged;
                _trackedBookmarks.Add(bookmark);
            }
        }
        else
        {
            if (e.OldItems is not null)
                foreach (RepositoryBookmark bookmark in e.OldItems)
                {
                    bookmark.PropertyChanged -= RepositoryBookmarkChanged;
                    _trackedBookmarks.Remove(bookmark);
                }
            if (e.NewItems is not null)
                foreach (RepositoryBookmark bookmark in e.NewItems)
                {
                    ApplyRepositorySidebarPreferences(bookmark);
                    if (_trackedBookmarks.Add(bookmark)) bookmark.PropertyChanged += RepositoryBookmarkChanged;
                }
        }
        UpdateRepositoryNameConflicts();
        UpdateRepositoryListOrder();
    }

    private void RepositoryBookmarkChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is RepositoryBookmark bookmark && e.PropertyName == nameof(RepositoryBookmark.Path)) ApplyRepositorySidebarPreferences(bookmark);
        if (e.PropertyName is nameof(RepositoryBookmark.DefaultName) or nameof(RepositoryBookmark.RepositoryTarget)) UpdateRepositoryNameConflicts();
        if (e.PropertyName is nameof(RepositoryBookmark.Name) or nameof(RepositoryBookmark.RemoteGroup)) UpdateRepositoryListOrder();
    }

    private void UpdateRepositoryListOrder()
    {
        var items = Repositories.ToArray();
        int[] order = Services.Repositories.RepositorySystemName.ListOrder(items.Select(item => (item.Name, item.RemoteGroup)).ToArray());
        for (int index = 0; index < items.Length; index++) items[index].UpdateListOrder(order[index]);
    }

    private void UpdateRepositoryNameConflicts()
    {
        foreach (var nameGroup in Repositories.GroupBy(item => item.DefaultName, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var targetGroup in nameGroup.GroupBy(item => item.RepositoryTarget, StringComparer.OrdinalIgnoreCase))
            {
                if (targetGroup.Key is null)
                {
                    foreach (var bookmark in targetGroup) bookmark.UpdateNameConflict([]);
                    continue;
                }
                var copies = targetGroup.ToArray();
                var unresolved = copies.ToDictionary(bookmark => bookmark, bookmark => copies.Where(other => other == bookmark
                    || !RepositoryCopyRetention.Contains(Settings.Value.RetainedRepositoryPairs, bookmark.Path, other.Path)).ToArray());
                if (copies.Any(item => unresolved[item].Length > 1 && !item.HasNameConflict))
                    AppLog.Write($"检测到同名仓库：{nameGroup.Key}，共 {copies.Length} 个独立目录");
                foreach (var bookmark in copies) bookmark.UpdateNameConflict(unresolved[bookmark]);
            }
        }
    }

    public IReadOnlyList<RepositoryBookmark> GetSameNameRepositories(RepositoryBookmark bookmark)
        => bookmark.RepositoryTarget is null ? [] : Repositories.Where(item => string.Equals(item.DefaultName, bookmark.DefaultName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(item.RepositoryTarget, bookmark.RepositoryTarget, StringComparison.OrdinalIgnoreCase)).ToArray();
}
