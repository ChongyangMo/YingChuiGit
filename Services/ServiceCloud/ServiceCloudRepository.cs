using GitManager.Models;
using GitManager.Services.Repositories;
using GitManager.Services.ServiceCloud;

namespace GitManager.Services;

public sealed record LinkedServiceCloudRemote(string RemoteName, string RepositoryUrl);

public sealed partial class GitRepositoryService
{
    // 每次访问都读取当前设置。自动发现的仓库可能从未执行过“连接服务云”。
    private async Task<string[]> WithServiceCloudProxyAsync(string root, string remote, string[] command, CancellationToken token = default)
    {
        var cloud = CloudOptions();
        if (string.IsNullOrWhiteSpace(cloud.BaseUrl) && string.IsNullOrWhiteSpace(cloud.GitBaseUrl)) return command;

        // Git 会展开 insteadOf，且同一远程的推送地址可以与拉取地址不同。
        string[] query = command[0] == "push" ? ["remote", "get-url", "--push", "--all", "--", remote]
            : ["remote", "get-url", "--", remote];
        var result = await Runner.RunAsync(root, query, cancellationToken: token);
        var urls = result.Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var targets = urls.Where(url => IsCloudHttpUrl(url, cloud)).ToArray();
        if (targets.Length == 0) return command;

        ServiceCloudClient.ParseProxy(cloud.ProxyUrl);
        string proxy = cloud.ProxyUrl.Trim();
        // 空值也要传给 Git，确保清空设置后不再沿用仓库中的旧代理。
        if (targets.Length == urls.Length)
            return ["-c", $"remote.{remote}.proxy={proxy}", .. command];

        // 混合推送时仅覆盖服务云地址，保留其他主机的代理。
        List<string> args = [];
        foreach (string authority in targets.Select(url => new Uri(url).GetLeftPart(UriPartial.Authority)).Distinct())
            args.AddRange(["-c", $"http.{authority}.proxy={proxy}"]);
        return [.. args, .. command];
    }

    private static bool IsCloudHttpUrl(string url, ServiceCloudOptions cloud) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
        && IsServiceCloudUrl(url, "", cloud);

    public async Task<LinkedServiceCloudRemote?> FindLinkedServiceCloudRemoteAsync(string root, ServiceCloudOptions? options = null)
    {
        var cloud = options ?? CloudOptions();
        if (string.IsNullOrWhiteSpace(cloud.BaseUrl) && string.IsNullOrWhiteSpace(cloud.GitBaseUrl)) return null;
        string cloudUrl = await ReadConfigAsync(root, "gitmanager.serviceCloudUrl");
        var remotes = (await Run(root, "remote")).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IEnumerable<string> ordered = new[] { "servicecloud", "origin" }
            .Where(name => remotes.Contains(name, StringComparer.Ordinal))
            .Concat(remotes.Where(name => name is not ("servicecloud" or "origin")));
        foreach (string remote in ordered)
        {
            string url = await ReadConfigAsync(root, "remote." + remote + ".url");
            if (url.Length > 0 && IsServiceCloudUrl(url, cloudUrl, cloud))
                return new(remote, url);
        }
        return null;
    }

    public async Task<LinkedServiceCloudRemote?> SyncLinkedServiceCloudAccessAsync(string root, ServiceCloudOptions? options = null)
    {
        var cloud = options ?? CloudOptions();
        var linked = await FindLinkedServiceCloudRemoteAsync(root, cloud);
        if (linked is null || string.IsNullOrWhiteSpace(cloud.BaseUrl) || string.IsNullOrWhiteSpace(cloud.Username))
            return linked;
        var serviceBase = ServiceCloud.ServiceCloudClient.NormalizeBaseUrl(cloud.BaseUrl);
        ServiceCloud.ServiceCloudClient.ParseProxy(cloud.ProxyUrl);
        if (Uri.TryCreate(linked.RepositoryUrl, UriKind.Absolute, out var repoUri))
            await ConfigureServiceCloudAccessAsync(root, serviceBase, repoUri, cloud.Username.Trim(), cloud.ProxyUrl);
        await Run(root, "config", "--local", "gitmanager.serviceCloudUrl", linked.RepositoryUrl);
        return linked;
    }

    public async Task<RemoteBranch> ConnectServiceCloudAsync(string root, string baseUrl, string username, string repositoryUrl, string proxyUrl = "")
    {
        var uri = ServiceCloud.ServiceCloudClient.NormalizeBaseUrl(baseUrl);
        ServiceCloud.ServiceCloudClient.ParseProxy(proxyUrl);
        ValidateRemote(repositoryUrl);
        if (!Uri.TryCreate(repositoryUrl, UriKind.Absolute, out var repoUri) || !ServiceCloud.ServiceCloudGitAddress.BelongsTo(uri, repoUri, CloudOptions()))
            throw new InvalidOperationException("仓库地址不属于当前服务云。");
        string origin = await ReadConfigAsync(root, "remote.origin.url");
        string remote = origin.Length == 0 || origin == repositoryUrl ? "origin" : "servicecloud";
        var remotes = (await Run(root, "remote")).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string previous = await ReadConfigAsync(root, "remote." + remote + ".url");
        if (previous.Length > 0 && previous != repositoryUrl) throw new InvalidOperationException("此本地仓库已连接其他服务云仓库，请先检查远程地址。");
        await Runner.RunAsync(root, remotes.Contains(remote) ? ["remote", "set-url", remote, repositoryUrl] : ["remote", "add", remote, repositoryUrl]);
        await ConfigureServiceCloudAccessAsync(root, uri, repoUri, username, proxyUrl);
        await Run(root, "config", "--local", "gitmanager.serviceCloudUrl", repositoryUrl);
        await FetchVersionsAsync(root, remote);
        string branch = (await Run(root, "symbolic-ref", "--short", "HEAD")).Output.Trim();
        AppLog.Write("已连接服务云仓库");
        return new(remote, branch);
    }

    private async Task ConfigureServiceCloudAccessAsync(string root, Uri serviceBase, Uri repoUri, string username, string proxyUrl)
    {
        foreach (string authority in new[] { serviceBase.GetLeftPart(UriPartial.Authority), repoUri.GetLeftPart(UriPartial.Authority) }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string credentialKey = "credential." + authority;
            await Run(root, "config", "--local", credentialKey + ".username", username);
            await Run(root, "config", "--local", credentialKey + ".helper", "manager");
            await Run(root, "config", "--local", credentialKey + ".credentialStore", "wincredman");
            await Run(root, "config", "--local", "http." + authority + ".proxy", proxyUrl.Trim());
        }
    }

    private static bool IsServiceCloudUrl(string url, string savedCloudUrl, ServiceCloudOptions options)
    {
        if (RepositoryRemoteGroup.FromRemote(url, savedCloudUrl, options.BaseUrl, options.GitBaseUrl) == RepositoryRemoteGroup.ServiceCloud)
            return true;
        if (string.IsNullOrWhiteSpace(options.BaseUrl) || !Uri.TryCreate(url, UriKind.Absolute, out var repoUri))
            return false;
        try { return ServiceCloud.ServiceCloudGitAddress.BelongsTo(ServiceCloud.ServiceCloudClient.NormalizeBaseUrl(options.BaseUrl), repoUri, options); }
        catch (InvalidOperationException) { return false; }
    }
}
