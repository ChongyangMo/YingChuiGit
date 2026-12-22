using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GitManager.Services;
using GitManager.Services.ServiceCloud;
using GitManager.ViewModels;
using GitManager.Views.ServiceCloud;

namespace GitManager.Checks;

internal static partial class Program
{
    private static async Task RunServiceCloudChecksAsync(string credentialFile, string root, string? repositoryName)
    {
        string configuration = credentialFile == "-" ? "" : await File.ReadAllTextAsync(credentialFile);
        string Read(string name) => Regex.Match(configuration, "NETDISK_E2E_" + name + "=([^\"\\r\\n]*)").Groups[1].Value;
        var settings = new SettingsStore();
        using var cloud = new ServiceCloudClient(settings.Value.ServiceCloud.BaseUrl, settings.Value.ServiceCloud.ProxyUrl);
        string password = Read("PASSWORD");
        string username = Read("USERNAME");
        if (credentialFile == "-")
        {
            using var input = JsonDocument.Parse(await Console.In.ReadToEndAsync());
            username = input.RootElement.GetProperty("username").GetString()!;
            password = input.RootElement.GetProperty("password").GetString()!;
        }
        await cloud.LoginAsync(username, password);
        var repositories = await cloud.ListRepositoriesAsync();
        Check(repositories.Count > 0, $"实际服务云账号已登录，读取 {repositories.Count} 个仓库");
        Check(cloud.RepositoryUrl("AA/仓库 空格").Contains("AA/%E4%BB%93%E5%BA%93%20%E7%A9%BA%E6%A0%BC.git", StringComparison.Ordinal), "目录及中文仓库地址正确编码");
        foreach (string invalid in new[] { "../outside", "/outside", "AA//outside", "AA/../outside", "https://other.invalid/repo" })
        {
            bool rejected = false;
            try { cloud.RepositoryUrl(invalid); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "拒绝无效的仓库路径");
        }
        bool rejectedHttp = false;
        try { ServiceCloudClient.NormalizeBaseUrl("http://example.invalid"); } catch (InvalidOperationException) { rejectedHttp = true; }
        Check(rejectedHttp, "服务云账号仅通过 HTTPS 传输");
        if (repositoryName is null) return;

        var credentials = new ServiceCloudCredentials(Runner);
        await credentials.SaveAsync(cloud.BaseUri.AbsoluteUri, username, password);
        Check(await credentials.ReadPasswordAsync(cloud.BaseUri.AbsoluteUri, username) == password, "Windows 凭据保存与读取成功");
        if (!repositories.Any(repo => repo.Name == repositoryName))
            Check(await cloud.CreateRepositoryAsync(repositoryName) == repositoryName, "已建立实际服务云仓库");
        string url = cloud.RepositoryUrl(repositoryName);
        var target = await Git.ConnectServiceCloudAsync(root, cloud.BaseUri.AbsoluteUri, username, url, settings.Value.ServiceCloud.ProxyUrl);
        await Git.SynchronizeVersionsAsync(root, target, "sync", fetch: false);
        var state = await Git.ReadVersionsAsync(root, target);
        Check(state.LocalHead is not null && state.LocalHead.Hash == state.RemoteHead?.Hash && state.Ahead == 0 && state.Behind == 0, "实际服务云与本地提交完全一致");
        Check(state.SourceLabel == "服务云", "远程来源显示服务云");
        string advertised = (await Runner.RunAsync(root, ["ls-remote", target.RemoteName, "refs/heads/" + target.Name])).Output;
        Check(advertised.StartsWith(state.LocalHead!.Hash + "\t", StringComparison.Ordinal), "服务端实际分支哈希与本地一致");
        string clone = CheckDirectories.Create("servicecloud-clone");
        await Git.CloneAsync(url, clone, settings.Value.ServiceCloud.ProxyUrl, username);
        await Git.ConnectServiceCloudAsync(clone, cloud.BaseUri.AbsoluteUri, username, url, settings.Value.ServiceCloud.ProxyUrl);
        var cloned = await Git.ReadVersionsAsync(clone);
        Check(cloned.LocalHead?.Hash == state.LocalHead.Hash, "实际服务云仓库可克隆，提交哈希一致");
        await Git.SynchronizeVersionsAsync(clone, null, "pull");
        Check((await Git.ReadVersionsAsync(clone)).LocalHead?.Hash == state.LocalHead.Hash, "实际服务云拉取通过");
        settings.Value.ServiceCloud = new() { BaseUrl = cloud.BaseUri.AbsoluteUri.TrimEnd('/'), Username = username, ProxyUrl = settings.Value.ServiceCloud.ProxyUrl };
        if (!settings.Value.Repositories.Contains(root, StringComparer.OrdinalIgnoreCase)) settings.Value.Repositories.Add(root);
        settings.Value.LastRepository = root;
        settings.Save();
        Console.WriteLine($"服务云同步完成：{url}，提交 {state.LocalHead.ShortHash}");
    }

    private static void RenderServiceCloud(string root, string screenshot)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (string theme in new[] { "Light", "Controls", "Workspace", "VersionTemplates" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/GitManager;component/Themes/{theme}.xaml", UriKind.Relative) });
        var window = new ServiceCloudWindow(new SettingsStore(), root)
        { ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000 };
        bool started = false;
        int result = 0;
        window.Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            try
            {
                var list = (ListBox)window.FindName("RepositoryList");
                var status = (TextBlock)window.FindName("StatusText");
                var timeout = DateTime.UtcNow.AddSeconds(40);
                while (list.Items.Count == 0 && DateTime.UtcNow < timeout) await Task.Delay(100);
                Check(list.Items.Count > 0 && list.IsEnabled, "服务云窗口通过已保存账号加载真实仓库");
                list.SelectedIndex = 0;
                Check(((Button)window.FindName("ConnectButton")).IsEnabled, "选择实际仓库后可连接同步");
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                SaveScreenshot(window, screenshot);
                ((Button)window.FindName("RefreshButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (!list.IsEnabled && DateTime.UtcNow < timeout) await Task.Delay(100);
                Check(list.Items.Count > 0 && list.IsEnabled, "服务云窗口刷新真实列表成功");
                ThemeService.Apply("Dark");
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                SaveScreenshot(window, Path.ChangeExtension(screenshot, "dark.png"));
                Console.WriteLine("服务云界面检查通过：" + status.Text);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); result = 1; }
            finally { window.Close(); app.Shutdown(); }
        };
        app.Run(window);
        if (result != 0) throw new InvalidOperationException("服务云界面检查失败。");
    }

    private static async Task RunServiceCloudPostLoginChecksAsync()
    {
        await RunServiceCloudProxyChecksAsync();
        string directory = CheckDirectories.Create("ServiceCloudPostLogin");
        string local = Path.Combine(directory, "本地仓库"), remote = Path.Combine(directory, "服务云远程.git");
        string githubLocal = Path.Combine(directory, "GitHub仓库");
        Directory.CreateDirectory(local);
        Directory.CreateDirectory(githubLocal);
        await Runner.RunAsync(null, ["init", "--bare", "--initial-branch=main", remote]);

        await Git.InitializeAsync(local);
        await Git.SaveIdentityAsync(local, "服务云检查", ChecksCommitEmail);
        await File.WriteAllTextAsync(Path.Combine(local, "readme.txt"), "v1\n");
        await CommitAllAsync(local, "初始提交");
        const string fakeCloudUrl = "https://sdservergit.luxvisions-inno.com/70063423/demo.git";
        string remoteFileUrl = new Uri(remote).AbsoluteUri;
        await Runner.RunAsync(local, ["remote", "add", "origin", fakeCloudUrl]);
        await Runner.RunAsync(local, ["config", "--local", $"url.{remoteFileUrl}.insteadOf", fakeCloudUrl]);
        await Runner.RunAsync(local, ["push", "-u", "origin", "main"]);

        // 再做一个本地新提交，模拟登录后关闭弹窗自动同步将其推送到远端。
        await File.WriteAllTextAsync(Path.Combine(local, "readme.txt"), "v2\n");
        await CommitAllAsync(local, "登录后待同步提交");

        await Git.InitializeAsync(githubLocal);
        await Git.SaveIdentityAsync(githubLocal, "GitHub检查", ChecksCommitEmail);
        await Runner.RunAsync(githubLocal, ["remote", "add", "origin", "https://github.com/example/demo.git"]);

        var settings = new SettingsStore(Path.Combine(directory, "settings.json"));
        settings.Value.RepositoryDiscovery.Enabled = false;
        settings.Value.AutoUpload.AutoCommitEnabled = false;
        settings.Value.AutoUpload.AutoPushEnabled = false;
        settings.Value.AutoMerge.Enabled = false;
        settings.Value.Repositories = [local, githubLocal];
        settings.Value.ServiceCloud = new()
        {
            BaseUrl = "https://sdserver.luxvisions-inno.com",
            GitBaseUrl = "https://sdservergit.luxvisions-inno.com",
            Username = "admin",
            ProxyUrl = "http://127.0.0.1:1080"
        };
        settings.Save();

        using var model = new MainViewModel(settings);
        await model.InitializeAsync(local);
        var linked = await model.Git.FindLinkedServiceCloudRemoteAsync(local);
        Check(linked is { RemoteName: "origin", RepositoryUrl: fakeCloudUrl }, "已关联服务云的仓库可被正确识别");
        Check(await model.Git.FindLinkedServiceCloudRemoteAsync(githubLocal) is null, "GitHub 仓库不会被误判为服务云仓库");

        await model.SyncServiceCloudAfterLoginAsync();
        string credUser = (await Runner.RunAsync(local, ["config", "--local", "--get", "credential.https://sdservergit.luxvisions-inno.com.username"])).Output.Trim();
        string proxy = (await Runner.RunAsync(local, ["config", "--local", "--get", "http.https://sdservergit.luxvisions-inno.com.proxy"])).Output.Trim();
        Check(credUser == "admin" && proxy == "http://127.0.0.1:1080", "服务云登录后自动更新当前仓库的凭据用户名和代理配置");
        var versions = await model.Git.ReadVersionsAsync(local);
        Check(versions.Ahead == 0 && versions.Behind == 0 && versions.LocalHead?.Hash == versions.RemoteHead?.Hash,
            "已关联服务云的仓库在登录后关闭可自动完成版本同步");
    }

    private static async Task RunServiceCloudProxyChecksAsync()
    {
        string root = CheckDirectories.Create("ServiceCloudProxy");
        Directory.CreateDirectory(root);
        await Git.InitializeAsync(root);
        await Git.SaveIdentityAsync(root, "代理检查", ChecksCommitEmail);
        await File.WriteAllTextAsync(Path.Combine(root, "file.txt"), "v1");
        await CommitAllAsync(root, "代理检查");
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        string endpoint = "http://" + server.LocalEndpoint;
        var cloud = new ServiceCloudOptions { GitBaseUrl = endpoint, ProxyUrl = endpoint };
        var service = new GitRepositoryService(Runner, serviceCloudOptions: () => cloud);
        await Runner.RunAsync(root, ["remote", "add", "origin", endpoint + "/owner/test.git"]);
        await Runner.RunAsync(root, ["remote", "add", "other", endpoint.Replace("127.0.0.1", "localhost") + "/other.git"]);
        await Runner.RunAsync(root, ["config", "remote.other.proxy", ""]);

        // 本机同一端口模拟代理和 Git 服务。代理请求包含完整 URL，直连请求只有路径。
        async Task ProbeAsync(Func<Task> operation, bool viaProxy, string description)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            Task request = operation();
            var accept = server.AcceptTcpClientAsync(timeout.Token).AsTask();
            if (await Task.WhenAny(request, accept) == request) await request;
            using var client = await accept;
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream);
            string? line = await reader.ReadLineAsync(timeout.Token);
            await stream.WriteAsync("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), timeout.Token);
            try { await request.WaitAsync(timeout.Token); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("403")) { }
            Check(line?.StartsWith(viaProxy ? "GET http://" : "GET /", StringComparison.Ordinal) == true, description);
        }

        await ProbeAsync(() => service.SynchronizeAutomaticallyAsync(root, true, false), true, "未单独连接的仓库自动同步时使用服务云代理");
        await Runner.RunAsync(root, ["config", "remote.origin.proxy", "http://127.0.0.1:1"]);
        await ProbeAsync(() => service.SynchronizeVersionsAsync(root, null, "push", fetch: false), true, "推送覆盖仓库旧代理");
        await ProbeAsync(() => service.CloneAsync(endpoint + "/owner/test.git", CheckDirectories.Create("CloudProxyClone")), true, "普通克隆也使用服务云代理");
        await ProbeAsync(() => service.FetchVersionsAsync(root, "other"), false, "同仓库其他远程不使用服务云代理");
        cloud.ProxyUrl = "";
        await ProbeAsync(() => service.FetchVersionsAsync(root, "origin"), false, "清空服务云代理后直接连接");
        Check(await service.ReadConfigAsync(root, "remote.origin.proxy") == "http://127.0.0.1:1", "单次代理覆盖不会改写仓库配置");
    }
}
