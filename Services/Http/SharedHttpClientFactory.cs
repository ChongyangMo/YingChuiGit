using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;

namespace GitManager.Services.Http;

internal static class SharedHttpClientFactory
{
    private static readonly ConcurrentDictionary<string, HttpClient> Clients = new(StringComparer.OrdinalIgnoreCase);

    public static HttpClient GetClient(Uri? proxy = null)
    {
        string key = proxy?.AbsoluteUri ?? "__direct__";
        return Clients.GetOrAdd(key, _ =>
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = proxy is not null,
                Proxy = proxy is null ? null : new WebProxy(proxy),
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
                ConnectTimeout = TimeSpan.FromSeconds(15)
            };
            return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        });
    }
}
