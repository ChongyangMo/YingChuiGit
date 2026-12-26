namespace GitManager.Services.CommitMessages;

public sealed record PublicModelReply(string Message, string Source, QwenCostEstimate Cost);

// 提交总结和仓库分析共用外网顺序，支持会话级缓存已探活通道，避免分批总结时重复拉起外部 CLI 检查登录态。
public sealed class PublicModelSummary(GitRepositoryService git, SettingsStore settings, IReadOnlyList<ISummaryProvider>? providers = null)
{
    private readonly IReadOnlyList<ISummaryProvider> _providers = providers ??
    [
        new AntigravitySummaryProvider(settings),
        new CodexSummaryProvider(settings),
        new QwenSummaryProvider(settings)
    ];
    private readonly Dictionary<string, (bool Checked, object? Context)> _prepared = new(StringComparer.Ordinal);
    private bool _routingVerified;

    public async Task<PublicModelReply> GenerateAsync(string[] roots, string content, CancellationToken token, string? prompt = null)
    {
        var routing = new RepositorySummaryRouting(git, settings);
        if (!_routingVerified)
        {
            await routing.EnsureAsync(roots, SummaryModelTarget.PublicModels, token);
            _routingVerified = true;
        }

        for (int i = 0; i < _providers.Count; i++)
        {
            var provider = _providers[i];
            bool isLast = i == _providers.Count - 1;
            if (!_prepared.TryGetValue(provider.Name, out var state))
            {
                object? context = await provider.TryPrepareAsync(token);
                state = (true, context);
                _prepared[provider.Name] = state;
            }
            if (state.Context is null)
            {
                if (isLast)
                    throw new InvalidOperationException("外网没有可用的大模型，请登录 Antigravity、Codex，或在“设置 → AI 总结”中填写千问 API Key。");
                continue;
            }

            await routing.EnsureAsync(roots, SummaryModelTarget.PublicModels, token);
            try
            {
                return await provider.GenerateAsync(state.Context, content, prompt, token);
            }
            catch (Exception ex) when (!isLast && CanFallback(ex, token))
            {
                string nextName = _providers[i + 1].Name;
                AppLog.Write($"{provider.Name} 总结失败，改用 {nextName}：" + AppLog.Clean(ex.Message));
            }
        }
        throw new InvalidOperationException("外网没有可用的大模型，请登录 Antigravity、Codex，或在“设置 → AI 总结”中填写千问 API Key。");
    }

    private static bool CanFallback(Exception ex, CancellationToken token) => !token.IsCancellationRequested
        && ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception or UnauthorizedAccessException;
}
