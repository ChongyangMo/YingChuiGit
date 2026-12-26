using System.Collections.ObjectModel;
using System.IO;
using GitManager.Models;
using GitManager.Services;
using GitManager.Services.CommitMessages;
using GitManager.Services.Remote;
using GitManager.Services.Repositories;

namespace GitManager.ViewModels.Settings;

public sealed class SettingsNavItem(string key, string title, string summary) : ObservableObject
{
    private string _summary = summary;
    public string Key { get; } = key;
    public string Title { get; } = title;
    public string Summary { get => _summary; set => Set(ref _summary, value); }
}

public sealed class RepositorySyncRow : ObservableObject
{
    private bool _autoCommit, _autoPush, _autoMerge;
    public string Path { get; }
    public string Name { get; }
    public string Group { get; }
    public string DisplayPath { get; }
    public string LastStatus { get; }
    public bool HasLastStatus => LastStatus.Length > 0;
    public bool AutoCommit { get => _autoCommit; set => Set(ref _autoCommit, value); }
    public bool AutoPush { get => _autoPush; set => Set(ref _autoPush, value); }
    public bool AutoMerge { get => _autoMerge; set => Set(ref _autoMerge, value); }

    public RepositorySyncRow(string path, string name, string group, string displayPath, string lastStatus, bool autoCommit, bool autoPush, bool autoMerge)
    {
        Path = path; Name = name; Group = group; DisplayPath = displayPath; LastStatus = lastStatus;
        _autoCommit = autoCommit; _autoPush = autoPush; _autoMerge = autoMerge;
    }
}

public sealed class RemoteHostRow : ObservableObject
{
    private bool _enabled;
    public RemoteHostProfile Profile { get; }
    public string Title => $"{Profile.EffectiveLabel}（{Profile.Alias}）";
    public string Detail => $"{(string.IsNullOrWhiteSpace(Profile.User) ? "" : Profile.User + "@")}{Profile.EffectiveSshHost}:{Profile.Port} · {Profile.Roots.Count} 个扫描目录";
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

    public RemoteHostRow(RemoteHostProfile profile)
    {
        Profile = profile;
        _enabled = profile.Enabled;
    }
}

public sealed class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly MainViewModel _main;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;
    private readonly bool _initialStartupEnabled;
    private readonly string? _identityRepositoryPath;
    private readonly string _initialGitHubCommitEmail;
    private readonly string _initialRepoUserName;
    private readonly string _initialRepoUserEmail;
    private string _selectedSectionKey = "General";
    private string _syncFilter = "";
    private string _validationError = "";
    private string _providerOrderSummary = "正在检测本机登录状态…";
    public GitHubPermissionsViewModel GitHubPermissions { get; }

    // 通用与外观
    private string _theme;
    private bool _startupEnabled;
    private bool _startupAvailable = true;
    private bool _diffUnifiedMode;
    private bool _diffChangesOnly;
    private string _gitExecutablePath;
    private string _gitReadTimeoutSeconds;
    private string _gitWriteTimeoutSeconds;
    private string _gitHubCommitEmail;
    private string _repoUserName;
    private string _repoUserEmail;

    // 自动同步
    private bool _autoCommitEnabled;
    private bool _autoPushEnabled;
    private bool _autoMergeEnabled;
    private string _quietSeconds;
    private string _checkIntervalSeconds;
    private string _retryMinutes;

    // AI 总结
    private bool _aiEnabled;
    private bool _antigravityEnabled;
    private string _antigravityModel;
    private string _antigravityExecutablePath;
    private string _antigravityTimeoutSeconds;
    private bool _codexEnabled;
    private string _codexModel;
    private string _codexReasoningEffort;
    private string _codexExecutablePath;
    private string _codexTimeoutSeconds;
    private string _qwenBaseUrl;
    private string _qwenModel;
    private string _qwenMaxInputCharacters;
    private string _qwenMaxFileCharacters;
    private string _qwenMaxOutputTokens;
    private string _qwenTimeoutSeconds;
    private string _publicGitHostsText;
    private bool _hasStoredQwenKey;

    // GitHub 与服务云
    private bool _gitHubAutoCreate;
    private bool _gitHubPrivate;
    private string _gitHubProxyUrl;
    private string _serviceCloudBaseUrl;
    private string _serviceCloudGitBaseUrl;
    private string _serviceCloudProxyUrl;
    private string _serviceCloudUsername;

    // 仓库发现与远端主机
    private bool _discoveryEnabled;
    private string _discoveryMaxDepth;
    private string _discoveryMaxDirectories;
    private bool _remoteHostsEnabled;
    private string _sshExecutablePath;
    private string _remoteDiscoveryPort;
    private string _remoteConnectTimeoutSeconds;

    public ObservableCollection<SettingsNavItem> NavItems { get; } = [];
    public ObservableCollection<RepositorySyncRow> RepositorySyncRows { get; } = [];
    public BatchObservableCollection<RepositorySyncRow> FilteredRepositorySyncRows { get; } = new();
    public ObservableCollection<string> DiscoveryRoots { get; } = [];
    public ObservableCollection<string> IgnoredRepositories { get; } = [];
    public ObservableCollection<RemoteHostRow> RemoteHosts { get; } = [];

    public IReadOnlyList<string> ReasoningEfforts { get; } = ["low", "medium", "high", "xhigh", "max"];
    public ObservableCollection<string> AntigravityModels { get; } = ["gemini-4-hydrogen-low", "gemini-4-hydrogen-medium", "gemini-4-hydrogen-high", "gemini-4-carbon-low", "gemini-4-neon-low"];
    public bool HasCurrentRepository => _main.HasRepository;
    public string CurrentRepositoryName => _main.Repository?.Name ?? "";
    public string CurrentRepositoryIdentityTitle => HasCurrentRepository ? $"当前仓库提交身份（{CurrentRepositoryName}）" : "";
    public bool HasRepositories => RepositorySyncRows.Count > 0;
    public bool HasIgnoredRepositories => IgnoredRepositories.Count > 0;
    public bool HasDiscoveryRoots => DiscoveryRoots.Count > 0;
    public bool HasRemoteHosts => RemoteHosts.Count > 0;

    public string SelectedSectionKey
    {
        get => _selectedSectionKey;
        set
        {
            if (!Set(ref _selectedSectionKey, value)) return;
            Notify(nameof(IsGeneralSection));
            Notify(nameof(IsSyncSection));
            Notify(nameof(IsAiSection));
            Notify(nameof(IsServicesSection));
            Notify(nameof(IsDiscoverySection));
        }
    }
    public bool IsGeneralSection => SelectedSectionKey == "General";
    public bool IsSyncSection => SelectedSectionKey == "Sync";
    public bool IsAiSection => SelectedSectionKey == "Ai";
    public bool IsServicesSection => SelectedSectionKey == "Services";
    public bool IsDiscoverySection => SelectedSectionKey == "Discovery";

    public string ValidationError { get => _validationError; set { if (Set(ref _validationError, value)) Notify(nameof(HasValidationError)); } }
    public bool HasValidationError => ValidationError.Length > 0;
    public string ProviderOrderSummary { get => _providerOrderSummary; set => Set(ref _providerOrderSummary, value); }

    // 通用与外观属性
    public string Theme { get => _theme; set { if (Set(ref _theme, value)) { Notify(nameof(IsThemeSystem)); Notify(nameof(IsThemeLight)); Notify(nameof(IsThemeDark)); UpdateNavSummaries(); } } }
    public bool IsThemeSystem { get => Theme == "System"; set { if (value) Theme = "System"; } }
    public bool IsThemeLight { get => Theme == "Light"; set { if (value) Theme = "Light"; } }
    public bool IsThemeDark { get => Theme == "Dark"; set { if (value) Theme = "Dark"; } }
    public bool StartupEnabled { get => _startupEnabled; set { if (Set(ref _startupEnabled, value)) UpdateNavSummaries(); } }
    public bool StartupAvailable { get => _startupAvailable; private set => Set(ref _startupAvailable, value); }
    public bool DiffUnifiedMode { get => _diffUnifiedMode; set => Set(ref _diffUnifiedMode, value); }
    public bool DiffChangesOnly { get => _diffChangesOnly; set => Set(ref _diffChangesOnly, value); }
    public string GitExecutablePath { get => _gitExecutablePath; set => Set(ref _gitExecutablePath, value); }
    public string GitReadTimeoutSeconds { get => _gitReadTimeoutSeconds; set => Set(ref _gitReadTimeoutSeconds, value); }
    public string GitWriteTimeoutSeconds { get => _gitWriteTimeoutSeconds; set => Set(ref _gitWriteTimeoutSeconds, value); }
    public string GitHubCommitEmail { get => _gitHubCommitEmail; set => Set(ref _gitHubCommitEmail, value); }
    public string RepoUserName { get => _repoUserName; set => Set(ref _repoUserName, value); }
    public string RepoUserEmail { get => _repoUserEmail; set => Set(ref _repoUserEmail, value); }

    // 自动同步属性
    public bool AutoCommitEnabled { get => _autoCommitEnabled; set { if (Set(ref _autoCommitEnabled, value)) { Notify(nameof(AutoCommitStatusLabel)); UpdateNavSummaries(); } } }
    public bool AutoPushEnabled { get => _autoPushEnabled; set { if (Set(ref _autoPushEnabled, value)) { Notify(nameof(AutoPushStatusLabel)); UpdateNavSummaries(); } } }
    public bool AutoMergeEnabled { get => _autoMergeEnabled; set { if (Set(ref _autoMergeEnabled, value)) { Notify(nameof(AutoMergeStatusLabel)); UpdateNavSummaries(); } } }
    public string AutoCommitStatusLabel => AutoCommitEnabled ? "已开启" : "已关闭";
    public string AutoPushStatusLabel => AutoPushEnabled ? "已开启" : "已关闭";
    public string AutoMergeStatusLabel => AutoMergeEnabled ? "已开启" : "已关闭";
    public string QuietSeconds { get => _quietSeconds; set => Set(ref _quietSeconds, value); }
    public string CheckIntervalSeconds { get => _checkIntervalSeconds; set => Set(ref _checkIntervalSeconds, value); }
    public string RetryMinutes { get => _retryMinutes; set => Set(ref _retryMinutes, value); }
    public string SyncFilter { get => _syncFilter; set { if (Set(ref _syncFilter, value ?? "")) ApplySyncFilter(); } }

    // AI 总结属性
    public bool AiEnabled { get => _aiEnabled; set { if (Set(ref _aiEnabled, value)) UpdateNavSummaries(); } }
    public bool AntigravityEnabled { get => _antigravityEnabled; set { if (Set(ref _antigravityEnabled, value)) UpdateNavSummaries(); } }
    public string AntigravityModel { get => _antigravityModel; set => Set(ref _antigravityModel, value); }
    public string AntigravityExecutablePath { get => _antigravityExecutablePath; set => Set(ref _antigravityExecutablePath, value); }
    public string AntigravityTimeoutSeconds { get => _antigravityTimeoutSeconds; set => Set(ref _antigravityTimeoutSeconds, value); }
    public bool CodexEnabled { get => _codexEnabled; set { if (Set(ref _codexEnabled, value)) UpdateNavSummaries(); } }
    public string CodexModel { get => _codexModel; set => Set(ref _codexModel, value); }
    public string CodexReasoningEffort { get => _codexReasoningEffort; set => Set(ref _codexReasoningEffort, value); }
    public string CodexExecutablePath { get => _codexExecutablePath; set => Set(ref _codexExecutablePath, value); }
    public string CodexTimeoutSeconds { get => _codexTimeoutSeconds; set => Set(ref _codexTimeoutSeconds, value); }
    public string QwenBaseUrl { get => _qwenBaseUrl; set => Set(ref _qwenBaseUrl, value); }
    public string QwenModel { get => _qwenModel; set => Set(ref _qwenModel, value); }
    public string QwenMaxInputCharacters { get => _qwenMaxInputCharacters; set => Set(ref _qwenMaxInputCharacters, value); }
    public string QwenMaxFileCharacters { get => _qwenMaxFileCharacters; set => Set(ref _qwenMaxFileCharacters, value); }
    public string QwenMaxOutputTokens { get => _qwenMaxOutputTokens; set => Set(ref _qwenMaxOutputTokens, value); }
    public string QwenTimeoutSeconds { get => _qwenTimeoutSeconds; set => Set(ref _qwenTimeoutSeconds, value); }
    public string PublicGitHostsText { get => _publicGitHostsText; set => Set(ref _publicGitHostsText, value); }
    public string QwenApiKeyHint => _hasStoredQwenKey ? "已保存在 Windows 凭据管理器中（留空保持不变）" : "未填写（仅在 Antigravity、Codex 不可用时作为兜底）";

    // GitHub 与服务云属性
    public bool GitHubAutoCreate { get => _gitHubAutoCreate; set { if (Set(ref _gitHubAutoCreate, value)) UpdateNavSummaries(); } }
    public bool GitHubPrivate { get => _gitHubPrivate; set => Set(ref _gitHubPrivate, value); }
    public string GitHubProxyUrl { get => _gitHubProxyUrl; set => Set(ref _gitHubProxyUrl, value); }
    public string ServiceCloudBaseUrl { get => _serviceCloudBaseUrl; set => Set(ref _serviceCloudBaseUrl, value); }
    public string ServiceCloudGitBaseUrl { get => _serviceCloudGitBaseUrl; set => Set(ref _serviceCloudGitBaseUrl, value); }
    public string ServiceCloudProxyUrl { get => _serviceCloudProxyUrl; set => Set(ref _serviceCloudProxyUrl, value); }
    public string ServiceCloudUsername { get => _serviceCloudUsername; set => Set(ref _serviceCloudUsername, value); }

    // 仓库发现与远端主机属性
    public bool DiscoveryEnabled { get => _discoveryEnabled; set { if (Set(ref _discoveryEnabled, value)) UpdateNavSummaries(); } }
    public string DiscoveryMaxDepth { get => _discoveryMaxDepth; set => Set(ref _discoveryMaxDepth, value); }
    public string DiscoveryMaxDirectories { get => _discoveryMaxDirectories; set => Set(ref _discoveryMaxDirectories, value); }
    public bool RemoteHostsEnabled { get => _remoteHostsEnabled; set { if (Set(ref _remoteHostsEnabled, value)) UpdateNavSummaries(); } }
    public string SshExecutablePath { get => _sshExecutablePath; set => Set(ref _sshExecutablePath, value); }
    public string RemoteDiscoveryPort { get => _remoteDiscoveryPort; set => Set(ref _remoteDiscoveryPort, value); }
    public string RemoteConnectTimeoutSeconds { get => _remoteConnectTimeoutSeconds; set => Set(ref _remoteConnectTimeoutSeconds, value); }

    public SettingsViewModel(MainViewModel main, string initialSection = "General")
    {
        _main = main;
        GitHubPermissions = new GitHubPermissionsViewModel(main);
        var s = main.Settings.Value;

        // 通用与外观
        _theme = s.Theme is "Light" or "Dark" ? s.Theme : "System";
        try { _initialStartupEnabled = _startupEnabled = StartupService.IsEnabled; }
        catch (Exception ex) { _startupAvailable = false; AppLog.Write("读取开机自启动状态失败", ex); }
        _diffUnifiedMode = s.DiffUnifiedMode;
        _diffChangesOnly = s.DiffChangesOnly;
        _gitExecutablePath = s.GitExecutablePath;
        _gitReadTimeoutSeconds = s.GitExecution.ReadTimeoutSeconds.ToString();
        _gitWriteTimeoutSeconds = s.GitExecution.WriteTimeoutSeconds.ToString();
        _gitHubCommitEmail = s.GitHub.CommitEmail;
        _initialGitHubCommitEmail = _gitHubCommitEmail.Trim();
        _identityRepositoryPath = main.Repository?.Path;
        _repoUserName = main.UserName;
        _repoUserEmail = main.HasRepository ? main.UserEmail : s.GitHub.CommitEmail;
        _initialRepoUserName = _repoUserName.Trim();
        _initialRepoUserEmail = _repoUserEmail.Trim();

        // 自动同步
        _autoCommitEnabled = s.AutoUpload.AutoCommitEnabled;
        _autoPushEnabled = s.AutoUpload.AutoPushEnabled;
        _autoMergeEnabled = s.AutoMerge.Enabled;
        _quietSeconds = s.AutoUpload.QuietSeconds.ToString();
        _checkIntervalSeconds = s.AutoUpload.CheckIntervalSeconds.ToString();
        _retryMinutes = s.AutoUpload.RetryMinutes.ToString();

        var knownBookmarks = main.Repositories.ToDictionary(r => r.Path, StringComparer.OrdinalIgnoreCase);
        var allPaths = main.Repositories.Select(r => r.Path)
            .Concat(s.Repositories)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string path in allPaths)
        {
            knownBookmarks.TryGetValue(path, out var bookmark);
            string name = bookmark?.Name ?? Path.GetFileName(path.TrimEnd('\\', '/'));
            string group = bookmark?.RemoteGroup is { Length: > 0 } g ? g : (RemoteRepositoryPath.IsRemote(path) ? "远端" : "本地");
            string displayPath = bookmark?.DisplayPath ?? path;
            string lastStatus = main.GetAutoSyncStateFor(path);
            RepositorySyncRows.Add(new RepositorySyncRow(
                path, name, group, displayPath, lastStatus,
                main.GetRepoAutoCommitPreference(path),
                main.GetRepoAutoPushPreference(path),
                main.GetRepoAutoMergePreference(path)));
        }
        ApplySyncFilter();

        // AI 总结
        _aiEnabled = s.Qwen.Enabled;
        _antigravityEnabled = s.Antigravity.Enabled;
        _antigravityModel = string.IsNullOrWhiteSpace(s.Antigravity.Model) ? "gemini-4-hydrogen-low" : s.Antigravity.Model;
        if (!AntigravityModels.Contains(_antigravityModel)) AntigravityModels.Insert(0, _antigravityModel);
        _antigravityExecutablePath = s.Antigravity.ExecutablePath;
        _antigravityTimeoutSeconds = s.Antigravity.TimeoutSeconds.ToString();
        _codexEnabled = s.Codex.Enabled;
        _codexModel = s.Codex.Model;
        _codexReasoningEffort = ReasoningEfforts.Contains(s.Codex.ReasoningEffort) ? s.Codex.ReasoningEffort : "low";
        _codexExecutablePath = s.Codex.ExecutablePath;
        _codexTimeoutSeconds = s.Codex.TimeoutSeconds.ToString();
        _qwenBaseUrl = s.Qwen.BaseUrl;
        _qwenModel = s.Qwen.Model;
        _qwenMaxInputCharacters = s.Qwen.MaxInputCharacters.ToString();
        _qwenMaxFileCharacters = s.Qwen.MaxFileCharacters.ToString();
        _qwenMaxOutputTokens = s.Qwen.MaxOutputTokens.ToString();
        _qwenTimeoutSeconds = s.Qwen.TimeoutSeconds.ToString();
        _publicGitHostsText = string.Join(", ", s.Qwen.PublicGitHosts);
        try { _hasStoredQwenKey = QwenCredentials.Read(s.Qwen) is { Length: > 0 }; }
        catch { _hasStoredQwenKey = false; }

        // GitHub 与服务云
        _gitHubAutoCreate = s.GitHub.AutoCreateMissingRepository;
        _gitHubPrivate = s.GitHub.Private;
        _gitHubProxyUrl = s.GitHub.ProxyUrl;
        _serviceCloudBaseUrl = s.ServiceCloud.BaseUrl;
        _serviceCloudGitBaseUrl = s.ServiceCloud.GitBaseUrl;
        _serviceCloudProxyUrl = s.ServiceCloud.ProxyUrl;
        _serviceCloudUsername = s.ServiceCloud.Username;

        // 仓库发现与远端主机
        _discoveryEnabled = s.RepositoryDiscovery.Enabled;
        _discoveryMaxDepth = s.RepositoryDiscovery.MaxDepth.ToString();
        _discoveryMaxDirectories = s.RepositoryDiscovery.MaxDirectories.ToString();
        foreach (string root in s.RepositoryDiscovery.Roots) DiscoveryRoots.Add(root);
        foreach (string ignored in s.IgnoredRepositories) IgnoredRepositories.Add(ignored);
        var remote = s.RemoteHosts ?? new RemoteHostsOptions();
        _remoteHostsEnabled = remote.Enabled;
        _sshExecutablePath = remote.SshExecutablePath;
        _remoteDiscoveryPort = remote.DiscoveryPort.ToString();
        _remoteConnectTimeoutSeconds = remote.ConnectTimeoutSeconds.ToString();
        foreach (var host in remote.Hosts) RemoteHosts.Add(new RemoteHostRow(host));

        NavItems.Add(new("General", "通用与外观", ""));
        NavItems.Add(new("Sync", "自动同步", ""));
        NavItems.Add(new("Ai", "AI 总结", ""));
        NavItems.Add(new("Services", "GitHub 与服务", ""));
        NavItems.Add(new("Discovery", "发现与远端", ""));
        UpdateNavSummaries();

        _selectedSectionKey = NavItems.Any(i => i.Key == initialSection) ? initialSection : "General";
    }

    public void UpdateNavSummaries()
    {
        if (NavItems.Count < 5) return;
        string themeLabel = Theme switch { "Dark" => "深色", "Light" => "浅色", _ => "跟随系统" };
        NavItems[0].Summary = $"{themeLabel} · {(StartupEnabled ? "自启动开" : "自启动关")}";

        int onCount = (AutoCommitEnabled ? 1 : 0) + (AutoPushEnabled ? 1 : 0) + (AutoMergeEnabled ? 1 : 0);
        NavItems[1].Summary = onCount == 0
            ? "全部已关闭"
            : $"本地{(AutoCommitEnabled ? "开" : "关")} · 推送{(AutoPushEnabled ? "开" : "关")} · 拉取{(AutoMergeEnabled ? "开" : "关")}";

        NavItems[2].Summary = !AiEnabled
            ? "已关闭（本地规则）"
            : string.Join(" → ", new[] { AntigravityEnabled ? "Antigravity" : null, CodexEnabled ? "Codex" : null, "千问" }.Where(x => x is not null));

        NavItems[3].Summary = GitHubAutoCreate ? "GitHub 自动建仓开" : "GitHub 手动建仓";
        NavItems[4].Summary = $"发现{(DiscoveryEnabled ? "开" : "关")} · 远端 {(RemoteHostsEnabled ? RemoteHosts.Count(h => h.Enabled) : 0)} 台";
    }

    public void ApplySyncFilter()
    {
        string q = SyncFilter.Trim();
        RepositorySyncRow[] filtered = q.Length == 0
            ? RepositorySyncRows.ToArray()
            : RepositorySyncRows.Where(row =>
                row.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || row.Group.Contains(q, StringComparison.OrdinalIgnoreCase)
                || row.DisplayPath.Contains(q, StringComparison.OrdinalIgnoreCase)).ToArray();
        FilteredRepositorySyncRows.ReplaceAll(filtered);
    }

    public void BatchSetRepositories(bool commit, bool push, bool merge)
    {
        foreach (var row in FilteredRepositorySyncRows)
        {
            row.AutoCommit = commit;
            row.AutoPush = push;
            row.AutoMerge = merge;
        }
    }

    public void SyncServiceCloudFromSettings()
    {
        var cloud = _main.Settings.Value.ServiceCloud;
        ServiceCloudBaseUrl = cloud.BaseUrl;
        ServiceCloudGitBaseUrl = cloud.GitBaseUrl;
        ServiceCloudProxyUrl = cloud.ProxyUrl;
        ServiceCloudUsername = cloud.Username;
    }

    public void AddDiscoveryRoot(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return;
        if (!DiscoveryRoots.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            DiscoveryRoots.Add(folder);
            Notify(nameof(HasDiscoveryRoots));
        }
    }

    public void RemoveDiscoveryRoot(string folder)
    {
        DiscoveryRoots.Remove(folder);
        Notify(nameof(HasDiscoveryRoots));
    }

    public void RestoreIgnoredRepository(string path)
    {
        IgnoredRepositories.Remove(path);
        Notify(nameof(HasIgnoredRepositories));
    }

    public void ClearIgnoredRepositories()
    {
        IgnoredRepositories.Clear();
        Notify(nameof(HasIgnoredRepositories));
    }

    public async Task RefreshProviderOrderAsync(CancellationToken token = default)
    {
        if (_disposed) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        ProviderOrderSummary = "正在检测本机登录状态…";
        try
        {
            var qwen = BuildDraftQwenOptions();
            var antigravity = new AntigravityOptions { Enabled = AntigravityEnabled, Model = AntigravityModel.Trim(), ExecutablePath = AntigravityExecutablePath.Trim(), TimeoutSeconds = ParseOr(AntigravityTimeoutSeconds, 90) };
            var codex = new CodexOptions { Enabled = CodexEnabled, Model = CodexModel.Trim(), ReasoningEffort = CodexReasoningEffort, ExecutablePath = CodexExecutablePath.Trim(), TimeoutSeconds = ParseOr(CodexTimeoutSeconds, 90) };
            string summary = await SummaryProviderOrder.DescribeAsync(qwen, linked.Token, codex, antigravity);
            if (!_disposed) ProviderOrderSummary = summary;
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_disposed) ProviderOrderSummary = "检测失败：" + AppLog.Clean(ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        GitHubPermissions.Dispose();
    }

    public QwenOptions BuildDraftQwenOptions()
    {
        var prev = _main.Settings.Value.Qwen;
        return new QwenOptions
        {
            Enabled = AiEnabled,
            BaseUrl = QwenBaseUrl.Trim().TrimEnd('/'),
            Model = QwenModel.Trim(),
            MaxInputCharacters = ParseOr(QwenMaxInputCharacters, prev.MaxInputCharacters),
            MaxFileCharacters = ParseOr(QwenMaxFileCharacters, prev.MaxFileCharacters),
            MaxOutputTokens = ParseOr(QwenMaxOutputTokens, prev.MaxOutputTokens),
            TimeoutSeconds = ParseOr(QwenTimeoutSeconds, prev.TimeoutSeconds),
            Pricing = prev.Pricing,
            PublicGitHosts = ParseHosts(PublicGitHostsText)
        };
    }

    public async Task<bool> SaveAsync(string qwenApiKey)
    {
        ValidationError = "";
        try
        {
            string gitPath = GitExecutablePath.Trim();
            if (gitPath.Length == 0 || !File.Exists(gitPath))
                throw new InvalidOperationException("请选择有效的 git.exe 程序路径。");
            int readTimeout = ParseRange(GitReadTimeoutSeconds, 10, 86400, "Git 读操作超时");
            int writeTimeout = ParseRange(GitWriteTimeoutSeconds, 10, 86400, "Git 写与 LFS 超时");

            string githubEmail = GitHubCommitEmail.Trim();
            bool githubEmailChanged = githubEmail != _initialGitHubCommitEmail;
            if (githubEmailChanged && githubEmail.Length > 0 && !IsValidEmail(githubEmail))
                throw new InvalidOperationException("GitHub 默认提交邮箱格式无效。");

            string name = RepoUserName.Trim(), email = RepoUserEmail.Trim();
            string? repoName = name == _initialRepoUserName ? null : name;
            string? repoEmail = email == _initialRepoUserEmail ? null : email;
            bool repoIdentityChanged = _identityRepositoryPath is not null && (repoName is not null || repoEmail is not null);
            if (repoIdentityChanged)
            {
                if (!string.Equals(_identityRepositoryPath, _main.Repository?.Path, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("当前仓库已切换，请重新打开设置修改提交身份。");
                if (repoName is "")
                    throw new InvalidOperationException("请填写当前仓库的提交姓名。");
                if (repoEmail is { Length: > 0 } && !IsValidEmail(repoEmail))
                    throw new InvalidOperationException("当前仓库的提交邮箱格式无效。");
                if (repoEmail is { Length: > 0 } && (repoEmail.EndsWith("@users.noreply.github.com", StringComparison.OrdinalIgnoreCase)
                    || repoEmail.EndsWith("@github.com", StringComparison.OrdinalIgnoreCase))
                    && !await _main.Git.UsesGitHubCommitIdentityAsync(_identityRepositoryPath!))
                    throw new InvalidOperationException("当前仓库为非 GitHub 仓库，请填写对应的公司或服务账号邮箱。");
            }

            int quietSeconds = ParseRange(QuietSeconds, 0, 86400, "改动静止等待时长");
            int checkInterval = ParseRange(CheckIntervalSeconds, 5, 3600, "后台扫描间隔");
            int retryMinutes = ParseRange(RetryMinutes, 1, 1440, "失败重试等待");

            int agyTimeout = ParseRange(AntigravityTimeoutSeconds, 10, 600, "Antigravity 超时");
            var antigravity = new AntigravityOptions
            {
                Enabled = AntigravityEnabled,
                ExecutablePath = AntigravityExecutablePath.Trim(),
                Model = AntigravityModel.Trim(),
                TimeoutSeconds = agyTimeout
            };
            if (antigravity.Enabled) antigravity.Validate();

            int codexTimeout = ParseRange(CodexTimeoutSeconds, 10, 600, "Codex 超时");
            var codex = new CodexOptions
            {
                Enabled = CodexEnabled,
                ExecutablePath = CodexExecutablePath.Trim(),
                Model = CodexModel.Trim(),
                ReasoningEffort = CodexReasoningEffort,
                TimeoutSeconds = codexTimeout
            };
            if (codex.Enabled) codex.Validate();

            var qwen = new QwenOptions
            {
                Enabled = AiEnabled,
                BaseUrl = QwenBaseUrl.Trim().TrimEnd('/'),
                Model = QwenModel.Trim(),
                MaxInputCharacters = ParseRange(QwenMaxInputCharacters, 1024, 500000, "千问最大输入字符"),
                MaxFileCharacters = ParseRange(QwenMaxFileCharacters, 256, 100000, "千问单文件上限"),
                MaxOutputTokens = ParseRange(QwenMaxOutputTokens, 64, 4096, "千问最大输出 Token"),
                TimeoutSeconds = ParseRange(QwenTimeoutSeconds, 5, 180, "千问超时"),
                Pricing = _main.Settings.Value.Qwen.Pricing,
                PublicGitHosts = ParseHosts(PublicGitHostsText)
            };
            _ = qwen.Endpoint();

            int discoveryDepth = ParseRange(DiscoveryMaxDepth, 1, 20, "最大扫描深度");
            int discoveryMaxDirs = ParseRange(DiscoveryMaxDirectories, 100, 500000, "最大目录数");
            int remotePort = ParseRange(RemoteDiscoveryPort, 1, 65535, "远端发现端口");
            int remoteTimeout = ParseRange(RemoteConnectTimeoutSeconds, 1, 120, "远端连接超时");

            // 验证 git.exe 可执行
            await new GitRunner(() => gitPath).RunAsync(null, ["--version"]);

            // 先检查大模型可用性（暂不写入凭据，待所有检查通过后统一提交）。
            bool hasNewQwenKey = !string.IsNullOrWhiteSpace(qwenApiKey);
            if (qwen.Enabled && !hasNewQwenKey && !SummaryProviderOrder.AntigravityInstalled(antigravity) && !SummaryProviderOrder.CodexInstalled(codex)
                && QwenCredentials.Read(qwen) is not { Length: > 0 })
                throw new InvalidOperationException("已启用大模型总结，但未检测到 Antigravity/Codex 且未配置千问 API Key。");

            var s = _main.Settings.Value;
            // 快照当前设置，以便磁盘保存失败时完整回滚内存状态与系统自启动项。
            string snapshotJson = System.Text.Json.JsonSerializer.Serialize(s);
            bool startupChanged = false;
            try
            {
                if (hasNewQwenKey)
                {
                    QwenCredentials.Save(qwen, qwenApiKey.Trim());
                    _hasStoredQwenKey = true;
                }

                if (StartupAvailable && StartupEnabled != _initialStartupEnabled)
                {
                    StartupService.SetEnabled(StartupEnabled);
                    startupChanged = true;
                }

                s.GitExecutablePath = gitPath;
                s.GitExecution.ReadTimeoutSeconds = readTimeout;
                s.GitExecution.WriteTimeoutSeconds = writeTimeout;
                s.Theme = Theme;
                s.DiffUnifiedMode = DiffUnifiedMode;
                s.DiffChangesOnly = DiffChangesOnly;

                // 自动同步
                s.AutoUpload.AutoCommitEnabled = AutoCommitEnabled;
                s.AutoUpload.AutoPushEnabled = AutoPushEnabled;
                s.AutoUpload.QuietSeconds = quietSeconds;
                s.AutoUpload.CheckIntervalSeconds = checkInterval;
                s.AutoUpload.RetryMinutes = retryMinutes;
                s.AutoMerge.Enabled = AutoMergeEnabled;
                foreach (var row in RepositorySyncRows)
                    _main.ApplyRepositoryAutoSync(row.Path, row.AutoCommit, row.AutoPush, row.AutoMerge, save: false);

                // AI
                s.Antigravity = antigravity;
                s.Codex = codex;
                s.Qwen = qwen;

                // GitHub 与服务云
                s.GitHub.AutoCreateMissingRepository = GitHubAutoCreate;
                s.GitHub.Private = GitHubPrivate;
                s.GitHub.ProxyUrl = GitHubProxyUrl.Trim();
                if (githubEmailChanged) s.GitHub.CommitEmail = githubEmail;
                s.ServiceCloud.BaseUrl = ServiceCloudBaseUrl.Trim().TrimEnd('/');
                s.ServiceCloud.GitBaseUrl = ServiceCloudGitBaseUrl.Trim().TrimEnd('/');
                s.ServiceCloud.ProxyUrl = ServiceCloudProxyUrl.Trim();
                s.ServiceCloud.Username = ServiceCloudUsername.Trim();

                // 发现与远端
                s.RepositoryDiscovery.Enabled = DiscoveryEnabled;
                s.RepositoryDiscovery.MaxDepth = discoveryDepth;
                s.RepositoryDiscovery.MaxDirectories = discoveryMaxDirs;
                s.RepositoryDiscovery.Roots = [.. DiscoveryRoots];
                s.IgnoredRepositories = [.. IgnoredRepositories];
                s.RemoteHosts ??= new();
                s.RemoteHosts.Enabled = RemoteHostsEnabled;
                s.RemoteHosts.SshExecutablePath = SshExecutablePath.Trim();
                s.RemoteHosts.DiscoveryPort = remotePort;
                s.RemoteHosts.ConnectTimeoutSeconds = remoteTimeout;
                foreach (var host in RemoteHosts) host.Profile.Enabled = host.Enabled;

                _main.Settings.Save();
            }
            catch
            {
                if (startupChanged)
                {
                    try { StartupService.SetEnabled(_initialStartupEnabled); }
                    catch (Exception rollbackEx) { AppLog.Write("回滚开机自启动状态失败", rollbackEx); }
                }
                RestoreSettingsSnapshot(s, snapshotJson);
                throw;
            }

            ThemeService.Apply(Theme);
            _main.DiffUnifiedMode = DiffUnifiedMode;
            _main.DiffChangesOnly = DiffChangesOnly;
            _main.RefreshAutoSyncSchedule();

            if (repoIdentityChanged && !await _main.SaveCurrentRepositoryIdentityAsync(
                _identityRepositoryPath!, repoName, repoEmail, error => ValidationError = error))
                return false;

            AppLog.Write("已保存应用设置");
            return true;
        }
        catch (Exception ex)
        {
            ValidationError = AppLog.Clean(ex.Message);
            return false;
        }
    }

    private static void RestoreSettingsSnapshot(AppSettings target, string snapshotJson)
    {
        try
        {
            var backup = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(snapshotJson);
            if (backup is null) return;
            target.GitExecutablePath = backup.GitExecutablePath;
            target.GitExecution = backup.GitExecution;
            target.Theme = backup.Theme;
            target.DiffUnifiedMode = backup.DiffUnifiedMode;
            target.DiffChangesOnly = backup.DiffChangesOnly;
            target.AutoUpload = backup.AutoUpload;
            target.AutoMerge = backup.AutoMerge;
            target.Antigravity = backup.Antigravity;
            target.Codex = backup.Codex;
            target.Qwen = backup.Qwen;
            target.GitHub = backup.GitHub;
            target.ServiceCloud = backup.ServiceCloud;
            target.RepositoryDiscovery = backup.RepositoryDiscovery;
            target.IgnoredRepositories = backup.IgnoredRepositories;
            target.RemoteHosts = backup.RemoteHosts;
        }
        catch (Exception ex) { AppLog.Write("回滚内存配置快照失败", ex); }
    }

    private static bool IsValidEmail(string email) => email.Length > 0 && email.Contains('@') && !email.Any(char.IsWhiteSpace);

    private static int ParseOr(string text, int fallback) => int.TryParse(text.Trim(), out int value) ? value : fallback;

    private static int ParseRange(string text, int min, int max, string label)
    {
        if (!int.TryParse(text.Trim(), out int value) || value < min || value > max)
            throw new InvalidOperationException($"{label}需为 {min} 到 {max} 之间的整数。");
        return value;
    }

    private static List<string> ParseHosts(string text) => text
        .Split([',', ';', '\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();
}
