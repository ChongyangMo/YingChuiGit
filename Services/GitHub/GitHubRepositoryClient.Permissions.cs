using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace GitManager.Services.GitHub;

public sealed record GitHubRepositoryPermissions(string Login, bool? HasAdmin, bool? HasDeleteScope, bool? HasAdministrationRead);

public sealed partial class GitHubRepositoryClient
{
    public async Task<GitHubRepositoryPermissions> CheckPermissionsAsync(GitHubRepositoryAddress? address, CancellationToken token = default)
    {
        using var userResponse = await SendRequestAsync(HttpMethod.Get, "user", token);
        if (!userResponse.IsSuccessStatusCode) throw Failure(userResponse);
        using var user = await ParseJsonAsync(userResponse, token);
        string login = RequireString(user.RootElement, "login", "GitHub 未返回登录账号。");
        bool? deleteScope = ReadDeleteScope(userResponse);
        if (address is null) return new(login, null, deleteScope, null);

        using var response = await SendRequestAsync(HttpMethod.Get, address.ApiPath, token);
        if (!response.IsSuccessStatusCode) throw Failure(response);
        using var body = await ParseJsonAsync(response, token);
        CheckRepositoryAddress(body.RootElement, address);
        bool admin = HasAdminPermission(body.RootElement);
        deleteScope = ReadDeleteScope(response) ?? deleteScope;
        bool? administrationRead = null;
        if (admin && deleteScope is null)
        {
            using var management = await SendRequestAsync(HttpMethod.Get, address.ApiPath + "/actions/permissions", token);
            administrationRead = management.StatusCode switch
            {
                HttpStatusCode.OK => true,
                HttpStatusCode.Forbidden or HttpStatusCode.NotFound => false,
                _ => null
            };
        }
        return new(login, admin, deleteScope, administrationRead);
    }

    private bool? ReadDeleteScope(HttpResponseMessage response)
    {
        var scopes = response.Headers.TryGetValues("X-OAuth-Scopes", out var header)
            ? header.SelectMany(value => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToArray()
            : [];
        return scopes.Length == 0 && !_usesClassicScopes ? null : scopes.Contains("delete_repo", StringComparer.OrdinalIgnoreCase);
    }
}
