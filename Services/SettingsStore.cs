using System.IO;
using System.Text.Json;
using GitManager.Models;

namespace GitManager.Services;

public sealed class AppSettings
{
    public string GitExecutablePath { get; set; } = @"C:\Program Files\Git\cmd\git.exe";
    public GitExecutionOptions GitExecution { get; set; } = new();
    public List<string> Repositories { get; set; } = [];
    public Dictionary<string, RepositorySidebarMetadata> RepositorySidebarCache { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<RepositorySidebarFolder> RepositoryFolders { get; set; } = [];
    public List<string> ArchivedRepositories { get; set; } = [];
    public List<string> RepositoryDirectoryNames { get; set; } = [];
    public Dictionary<string, bool> RepositoryThreeInOneOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ManuallyAddedDependencyRepositories { get; set; } = [];
    public string? LastRepository { get; set; }
    public string Theme { get; set; } = "System";
    public bool DiffUnifiedMode { get; set; } = true;
    public bool DiffChangesOnly { get; set; }
    public GitHub.GitHubOptions GitHub { get; set; } = new();
    public Dictionary<string, Layout.PaneLayoutState> WorkspaceLayout { get; set; } = new();
    public List<string> IgnoredRepositories { get; set; } = [];
    public List<Repositories.Copies.RetainedRepositoryPair> RetainedRepositoryPairs { get; set; } = [];
    public Repositories.RepositoryDiscoveryOptions RepositoryDiscovery { get; set; } = new();
    public Repositories.AutoUploadOptions AutoUpload { get; set; } = new();
    public Repositories.AutoMergeOptions AutoMerge { get; set; } = new();
    public ServiceCloud.ServiceCloudOptions ServiceCloud { get; set; } = null!;
    public CommitMessages.QwenOptions Qwen { get; set; } = new();
    public CommitMessages.AntigravityOptions Antigravity { get; set; } = new();
    public CommitMessages.CodexOptions Codex { get; set; } = new();
    public Remote.RemoteHostsOptions? RemoteHosts { get; set; }
}

public sealed class SettingsStore
{
    public static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GitManager");

    // 从打包应用（如 Codex）启动时，Windows 会把 LocalAppData 的写入重定向到 Packages\<包名>\LocalCache\Local
    public static IReadOnlyList<string> PackagedDataDirectories()
    {
        string packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
        try
        {
            return Directory.EnumerateDirectories(packages)
                .Select(package => Path.Combine(package, "LocalCache", "Local", "GitManager"))
                .Where(Directory.Exists).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
    public string FilePath { get; }
    public AppSettings Value { get; }
    private readonly object _saveGate = new();

    public SettingsStore(string? filePath = null)
    {
        FilePath = filePath ?? Path.Combine(DataDirectory, "settings.json");
        string source = File.Exists(FilePath) ? FilePath : Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        Value = File.Exists(source) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(source)) ?? throw new InvalidDataException("配置文件内容为空。") : new();
        Value.Repositories ??= [];
        Value.RepositoryFolders = (Value.RepositoryFolders ?? []).Where(folder => !string.IsNullOrWhiteSpace(folder?.Name)).ToList();
        foreach (var folder in Value.RepositoryFolders) folder.Repositories ??= [];
        Value.ArchivedRepositories ??= [];
        Value.RepositoryDirectoryNames ??= [];
        Value.RepositoryThreeInOneOverrides = new Dictionary<string, bool>(Value.RepositoryThreeInOneOverrides ?? [], StringComparer.OrdinalIgnoreCase);
        Value.ManuallyAddedDependencyRepositories ??= [];
        Value.GitExecution ??= new();
        Value.GitHub ??= new();
        Value.GitHub.AutoCreateExcludedRepositories ??= [];
        Value.WorkspaceLayout ??= new();
        Value.IgnoredRepositories ??= [];
        Value.RetainedRepositoryPairs ??= [];
        Value.RepositoryDiscovery ??= new();
        Value.RepositoryDiscovery.Roots ??= [];
        Value.AutoUpload ??= new();
        Value.AutoUpload.Repositories ??= [];
        Value.AutoUpload.DisabledRepositories ??= [];
        Value.AutoUpload.PushDisabledRepositories ??= [];
        Value.AutoUpload.PushEnabledRepositories ??= [];
        Value.AutoMerge ??= new();
        Value.AutoMerge.DisabledRepositories ??= [];
        Value.Qwen ??= new();
        Value.Antigravity ??= new();
        Value.Codex ??= new();
        Value.Qwen.PublicGitHosts ??= [];
        if (Value.ServiceCloud is null)
        {
            string defaults = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            Value.ServiceCloud = File.Exists(defaults)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(defaults))?.ServiceCloud ?? new()
                : new();
        }
        if (Value.RemoteHosts is null)
        {
            string defaults = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            Value.RemoteHosts = File.Exists(defaults)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(defaults))?.RemoteHosts ?? new()
                : new();
        }
        Value.RemoteHosts.Hosts ??= [];
        {
            string defaults = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            var defaultHosts = File.Exists(defaults)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(defaults))?.RemoteHosts?.Hosts
                : null;
            if (defaultHosts is not null)
            {
                foreach (var host in Value.RemoteHosts.Hosts)
                {
                    if (!string.IsNullOrWhiteSpace(host.ForwardProxyUrl)) continue;
                    var matched = defaultHosts.FirstOrDefault(item => string.Equals(item.Alias, host.Alias, StringComparison.OrdinalIgnoreCase));
                    if (!string.IsNullOrWhiteSpace(matched?.ForwardProxyUrl))
                        host.ForwardProxyUrl = matched.ForwardProxyUrl;
                }
            }
        }
        bool pathsChanged = Repositories.RepositoryPaths.Refresh(Value);
        bool dependenciesRemoved = Repositories.DependencyRepositoryPolicy.RemoveAutomaticBookmarks(Value);
        var knownPaths = Value.Repositories.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sidebarCache = new Dictionary<string, RepositorySidebarMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, metadata) in Value.RepositorySidebarCache ?? [])
            if (knownPaths.Contains(path) && !string.IsNullOrWhiteSpace(metadata?.RemoteGroup)) sidebarCache[path] = metadata;
        Value.RepositorySidebarCache = sidebarCache;
        if ((pathsChanged || dependenciesRemoved) && File.Exists(FilePath))
        {
            Save();
            if (pathsChanged) AppLog.Write("已按磁盘实际目录名更新仓库路径记录");
            if (dependenciesRemoved) AppLog.Write("已清理依赖目录的自动仓库记录");
        }
        if (string.IsNullOrWhiteSpace(Value.ServiceCloud.GitBaseUrl))
        {
            string defaults = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            var cloud = File.Exists(defaults) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(defaults))?.ServiceCloud : null;
            if (cloud is not null && string.Equals(Value.ServiceCloud.BaseUrl.TrimEnd('/'), cloud.BaseUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                Value.ServiceCloud.GitBaseUrl = cloud.GitBaseUrl;
        }
    }

    public void Save()
    {
        lock (_saveGate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(Value, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temporary, FilePath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
            }
        }
    }
}
