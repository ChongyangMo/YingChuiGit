namespace GitManager.Services.CommitMessages;

public interface ISummaryProvider
{
    string Name { get; }
    Task<object?> TryPrepareAsync(CancellationToken token);
    Task<PublicModelReply> GenerateAsync(object preparedContext, string content, string? systemPrompt, CancellationToken token);
}

internal sealed class AntigravitySummaryProvider(SettingsStore settings) : ISummaryProvider
{
    public string Name => "Antigravity";

    public async Task<object?> TryPrepareAsync(CancellationToken token)
    {
        var options = settings.Value.Antigravity;
        if (!options.Enabled) return null;
        string? executable = AntigravityClient.FindExecutable(options);
        if (executable is null) return null;
        return await AntigravityClient.IsLoggedInAsync(executable, token).ConfigureAwait(false) ? executable : null;
    }

    public async Task<PublicModelReply> GenerateAsync(object preparedContext, string content, string? systemPrompt, CancellationToken token)
    {
        var reply = await AntigravityClient.GenerateAsync(settings.Value.Antigravity, (string)preparedContext, content, token, systemPrompt: systemPrompt).ConfigureAwait(false);
        return new(reply.Message, Name, reply.Cost);
    }
}

internal sealed class CodexSummaryProvider(SettingsStore settings) : ISummaryProvider
{
    public string Name => "Codex";

    public async Task<object?> TryPrepareAsync(CancellationToken token)
    {
        var options = settings.Value.Codex;
        if (!options.Enabled) return null;
        string? executable = CodexClient.FindExecutable(options);
        if (executable is null) return null;
        return await CodexClient.IsLoggedInAsync(executable, token).ConfigureAwait(false) ? executable : null;
    }

    public async Task<PublicModelReply> GenerateAsync(object preparedContext, string content, string? systemPrompt, CancellationToken token)
    {
        var reply = await CodexClient.GenerateAsync(settings.Value.Codex, (string)preparedContext, content, token, systemPrompt: systemPrompt).ConfigureAwait(false);
        return new(reply.Message, Name, reply.Cost);
    }
}

internal sealed class QwenSummaryProvider(SettingsStore settings) : ISummaryProvider
{
    public string Name => "千问";

    public Task<object?> TryPrepareAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string? key = QwenCredentials.Read(settings.Value.Qwen);
        return Task.FromResult<object?>(string.IsNullOrWhiteSpace(key) ? null : key);
    }

    public async Task<PublicModelReply> GenerateAsync(object preparedContext, string content, string? systemPrompt, CancellationToken token)
    {
        var reply = await QwenClient.GenerateAsync(settings.Value.Qwen, (string)preparedContext, content, token, systemPrompt).ConfigureAwait(false);
        return new(reply.Message, Name, reply.Cost);
    }
}
