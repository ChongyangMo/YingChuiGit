using GitManager.Models;
using GitManager.Services.Repositories;
using GitManager.Services.ServiceCloud;

namespace GitManager.Services;

public sealed record LinkedServiceCloudRemote(string RemoteName, string RepositoryUrl);

public sealed partial class GitRepositoryService
{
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
