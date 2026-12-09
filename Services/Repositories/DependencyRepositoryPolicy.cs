using System.IO;
using GitManager.Services.Remote;

namespace GitManager.Services.Repositories;

internal static class DependencyRepositoryPolicy
{
    private static readonly HashSet<string> DirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".sdk", ".pio", ".platformio", ".venv", "node_modules", "managed_components",
        "vendor", "third_party", "thirdparty", "3rdparty", "deps", "Pods", "Carthage"
    };

    public static bool IsDependencyDirectory(string name) => DirectoryNames.Contains(name);

    public static bool ContainsDependencyDirectory(string path)
    {
        try
        {
            string directory = RemoteRepositoryPath.TryParse(path, out _, out string remotePath)
                ? remotePath : Path.GetFullPath(path);
            return directory.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Any(IsDependencyDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    public static bool RemoveAutomaticBookmarks(AppSettings settings)
    {
        var manual = settings.ManuallyAddedDependencyRepositories.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool ShouldRemove(string path) => !manual.Contains(path) && ContainsDependencyDirectory(path);
        int removed = settings.Repositories.RemoveAll(ShouldRemove);
        bool resetLast = settings.LastRepository is { } last && ShouldRemove(last);
        if (resetLast) settings.LastRepository = settings.Repositories.FirstOrDefault();
        return removed > 0 || resetLast;
    }

    public static void RememberManualAddition(AppSettings settings, string path)
    {
        if (ContainsDependencyDirectory(path) && !settings.ManuallyAddedDependencyRepositories.Contains(path, StringComparer.OrdinalIgnoreCase))
            settings.ManuallyAddedDependencyRepositories.Add(path);
    }
}
