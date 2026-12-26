using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GitManager.Services.Http;

namespace GitManager.Services.GitHub;

public sealed partial class GitHubRepositoryClient : IDisposable
{
    private static readonly Uri ApiBaseUri = new("https://api.github.com/");
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private readonly HttpClient _http;
    private readonly string _token;
    private readonly bool _usesClassicScopes;

    public GitHubRepositoryClient(string token, string proxyUrl)
    {
        _token = token;
        _usesClassicScopes = token.StartsWith("ghp_", StringComparison.Ordinal) || token.StartsWith("gho_", StringComparison.Ordinal);
        var proxy = ServiceCloud.ServiceCloudClient.ParseProxy(proxyUrl);
        _http = SharedHttpClientFactory.GetClient(proxy);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, new Uri(ApiBaseUri, relativePath)) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        request.Headers.UserAgent.ParseAdd("GitManager/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        return request;
    }

    private async Task<HttpResponseMessage> SendRequestAsync(HttpMethod method, string relativePath, CancellationToken token, HttpContent? content = null, string? timeoutMessage = null, string? networkMessage = null)
    {
        using var request = CreateRequest(method, relativePath, content);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(RequestTimeout);
        try { return await _http.SendAsync(request, timeout.Token); }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException(timeoutMessage ?? "GitHub 请求超时，请检查网络或代理设置。", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException(networkMessage ?? "无法连接 GitHub，请检查网络或代理设置。", ex);
        }
    }

    public async Task<bool> EnsureExistsAsync(GitHubRepositoryAddress address, bool isPrivate, CancellationToken token = default)
    {
        using var current = await SendRequestAsync(HttpMethod.Get, address.ApiPath, token);
        if (current.IsSuccessStatusCode) return false;
        if (current.StatusCode != HttpStatusCode.NotFound) throw Failure(current);

        using var userResponse = await SendRequestAsync(HttpMethod.Get, "user", token);
        if (!userResponse.IsSuccessStatusCode) throw Failure(userResponse);
        using var user = await ParseJsonAsync(userResponse, token);
        string login = RequireString(user.RootElement, "login", "GitHub 未返回当前登录账号。");
        string endpoint = "user/repos";
        if (!login.Equals(address.Owner, StringComparison.OrdinalIgnoreCase))
        {
            using var ownerResponse = await SendRequestAsync(HttpMethod.Get, "users/" + Uri.EscapeDataString(address.Owner), token);
            if (!ownerResponse.IsSuccessStatusCode) throw Failure(ownerResponse);
            using var owner = await ParseJsonAsync(ownerResponse, token);
            if (RequireString(owner.RootElement, "type", "GitHub 未返回账号类型。") != "Organization")
                throw new InvalidOperationException($"当前 GitHub 登录账号为 {login}，无法在 {address.Owner} 的个人账号下创建仓库，请切换 Git 登录账号。");
            endpoint = "orgs/" + Uri.EscapeDataString(address.Owner) + "/repos";
        }

        using var created = await SendRequestAsync(HttpMethod.Post, endpoint, token, JsonContent.Create(new { name = address.Name, @private = isPrivate, auto_init = false }));
        if (created.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            // 其他窗口可能刚刚建好同名仓库；重新确认后继续正常获取和推送。
            using var concurrent = await SendRequestAsync(HttpMethod.Get, address.ApiPath, token);
            if (concurrent.IsSuccessStatusCode) return false;
        }
        if (created.StatusCode != HttpStatusCode.Created) throw Failure(created);
        using var body = await ParseJsonAsync(created, token);
        if (!body.RootElement.TryGetProperty("full_name", out var createdName)
            || !string.Equals(createdName.GetString(), address.FullName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("GitHub 返回的仓库地址与远程配置不一致，请检查后重试。");
        AppLog.Write($"已自动创建 GitHub {(isPrivate ? "私有" : "公开")}仓库：{address.FullName}");
        return true;
    }

    // GitHub 为每个账号提供与账号关联的 noreply 邮箱，不需要额外的邮箱读取授权。
    public async Task<string> GetAccountEmailAsync(CancellationToken token = default)
    {
        using var response = await SendRequestAsync(HttpMethod.Get, "user", token);
        if (!response.IsSuccessStatusCode) throw Failure(response);
        using var user = await ParseJsonAsync(response, token);
        if (!user.RootElement.TryGetProperty("id", out var idProp) || !idProp.TryGetInt64(out long id))
            throw new InvalidOperationException("GitHub 未返回账号编号。");
        string login = RequireString(user.RootElement, "login", "GitHub 未返回登录账号。");
        return $"{id}+{login}@users.noreply.github.com";
    }

    public async Task<GitHubRepositoryVisibility> GetVisibilityAsync(GitHubRepositoryAddress address, CancellationToken token = default)
    {
        using var response = await SendRequestAsync(HttpMethod.Get, address.ApiPath, token);
        if (!response.IsSuccessStatusCode) throw Failure(response);
        return await ReadVisibilityAsync(response, address, token);
    }

    public async Task DeleteAsync(GitHubRepositoryAddress address, Action<string> reportProgress, CancellationToken token = default)
    {
        reportProgress("正在检查 GitHub 删除权限");
        using var current = await SendDeletionRequestAsync(HttpMethod.Get, address, token);
        if (!current.IsSuccessStatusCode) throw Failure(current);
        using var body = await ParseJsonAsync(current, token);
        var repo = body.RootElement;
        CheckRepositoryAddress(repo, address);
        if (!HasAdminPermission(repo))
            throw new InvalidOperationException("当前 GitHub 账号没有此仓库的管理员权限。");
        if (ReadDeleteScope(current) == false)
            throw new InvalidOperationException("当前 GitHub 凭据缺少 delete_repo 权限。请在设置的 GitHub 栏更新通用管理令牌。");

        reportProgress("正在请求 GitHub 删除仓库");
        using var removed = await SendDeletionRequestAsync(HttpMethod.Delete, address, token);
        if (removed.StatusCode == HttpStatusCode.Forbidden)
            throw new InvalidOperationException("GitHub 拒绝删除。请检查通用令牌是否授权了此仓库，以及账号和组织的删除权限。");
        if (removed.StatusCode != HttpStatusCode.NoContent) throw Failure(removed);
    }

    private Task<HttpResponseMessage> SendDeletionRequestAsync(HttpMethod method, GitHubRepositoryAddress address, CancellationToken token)
        => SendRequestAsync(
            method,
            address.ApiPath,
            token,
            timeoutMessage: method == HttpMethod.Delete ? "GitHub 删除请求超时。请确认远程仓库状态后再试。" : "读取 GitHub 删除权限超时，请检查网络或代理。",
            networkMessage: method == HttpMethod.Delete ? "GitHub 删除请求连接中断。请确认远程仓库状态后再试。" : "无法连接 GitHub 检查删除权限，请检查网络或代理。");

    public async Task<GitHubRepositoryVisibility> SetVisibilityAsync(GitHubRepositoryAddress address, bool isPrivate, CancellationToken token = default)
    {
        using var response = await SendRequestAsync(HttpMethod.Patch, address.ApiPath, token, JsonContent.Create(new { visibility = isPrivate ? "private" : "public" }));
        if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
            throw new InvalidOperationException("GitHub 拒绝修改可见性，分叉仓库或组织策略可能不允许此操作。");
        if (!response.IsSuccessStatusCode) throw Failure(response);
        var result = await ReadVisibilityAsync(response, address, token);
        if (result.IsPrivate != isPrivate) throw new InvalidOperationException("GitHub 未应用新的可见性，请稍后刷新确认。");
        AppLog.Write($"已将 GitHub 仓库 {address.FullName} 改为{result.Label}");
        return result;
    }

    private static async Task<GitHubRepositoryVisibility> ReadVisibilityAsync(HttpResponseMessage response, GitHubRepositoryAddress address, CancellationToken token)
    {
        using var body = await ParseJsonAsync(response, token);
        var root = body.RootElement;
        CheckRepositoryAddress(root, address);
        string visibility = root.TryGetProperty("visibility", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : root.TryGetProperty("private", out var isPriv) && isPriv.ValueKind == JsonValueKind.True ? "private" : "public";
        bool fork = root.TryGetProperty("fork", out var forked) && forked.ValueKind == JsonValueKind.True;
        return new(visibility, HasAdminPermission(root) && !fork);
    }

    private static async Task<JsonDocument> ParseJsonAsync(HttpResponseMessage response, CancellationToken token)
    {
        try { return JsonDocument.Parse(await response.Content.ReadAsStringAsync(token)); }
        catch (JsonException) { throw new InvalidOperationException("GitHub 返回了无法识别的响应内容。"); }
    }

    private static string RequireString(JsonElement element, string property, string errorMessage)
    {
        if (!element.TryGetProperty(property, out var prop) || prop.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(prop.GetString()))
            throw new InvalidOperationException(errorMessage);
        return prop.GetString()!;
    }

    private static void CheckRepositoryAddress(JsonElement repo, GitHubRepositoryAddress address)
    {
        if (!repo.TryGetProperty("full_name", out var name) || !string.Equals(name.GetString(), address.FullName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("GitHub 返回的仓库地址与远程配置不一致，请检查后重试。");
    }

    private static bool HasAdminPermission(JsonElement repo)
        => repo.TryGetProperty("permissions", out var permissions) && permissions.TryGetProperty("admin", out var flag) && flag.ValueKind == JsonValueKind.True;

    private static InvalidOperationException Failure(HttpResponseMessage response) => new(response.StatusCode switch
    {
        HttpStatusCode.Unauthorized => "GitHub 登录凭据已失效，请更新令牌或重新登录。",
        HttpStatusCode.Forbidden => "当前 GitHub 凭据没有此操作的权限，或请求受到限制，请检查账号授权。",
        HttpStatusCode.NotFound => "GitHub 账号或仓库不可访问，请检查远程地址和登录账号。",
        HttpStatusCode.UnprocessableEntity => "GitHub 未能创建仓库，同名仓库可能已存在但当前账号无权访问，请检查账号授权。",
        _ => $"GitHub 仓库操作失败（{(int)response.StatusCode}），请检查网络和账号授权。"
    });

    // HttpClient 由 SharedHttpClientFactory 托管复用，此处无需释放底层连接池。
    public void Dispose() { }
}

public sealed record GitHubRepositoryVisibility(string Visibility, bool CanChange)
{
    public bool IsPrivate => Visibility != "public";
    public string Label => Visibility switch { "public" => "公开", "internal" => "内部", _ => "私有" };
}
