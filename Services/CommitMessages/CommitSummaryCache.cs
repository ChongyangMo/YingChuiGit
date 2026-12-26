using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GitManager.Services.CommitMessages;

public sealed class CommitSummaryCache(string directory)
{
    public static string ContentHash(CommitContent content)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content.Fingerprint + "\0" + content.Text)));

    public static string Key(string root, QwenOptions options, CommitContent content, string? contentHash = null) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { Root = Repositories.RepositoryDiscovery.Normalize(root), Endpoint = options.Endpoint().AbsoluteUri,
            options.Model, options.MaxOutputTokens, Prompt = QwenPrompt.Version, QwenPrompt.System, Hash = contentHash ?? ContentHash(content) }))));

    public static string AntigravityKey(string root, AntigravityOptions options, CommitContent content, string? contentHash = null) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { Root = Repositories.RepositoryDiscovery.Normalize(root), Provider = "antigravity",
            options.Model, Prompt = QwenPrompt.Version, QwenPrompt.System, Hash = contentHash ?? ContentHash(content) }))));

    public static string CodexKey(string root, CodexOptions options, CommitContent content, string? contentHash = null) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { Root = Repositories.RepositoryDiscovery.Normalize(root), Provider = "codex",
            options.Model, options.ReasoningEffort, Prompt = QwenPrompt.Version, QwenPrompt.System, Hash = contentHash ?? ContentHash(content) }))));

    public string? Read(string key)
    {
        try
        {
            string path = Path.Combine(directory, key + ".json");
            if (!File.Exists(path)) return null;
            var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path));
            return entry is { Message.Length: > 0 } && entry.Key == key ? entry.Message : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { AppLog.Write("读取本地总结缓存失败", ex); return null; }
    }

    public void Save(string key, string message)
    {
        string temporary = Path.Combine(directory, key + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Entry(key, message)));
            File.Move(temporary, Path.Combine(directory, key + ".json"), overwrite: true);
            foreach (var old in new DirectoryInfo(directory).GetFiles("*.json").OrderByDescending(file => file.LastWriteTimeUtc).Skip(100)) old.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write("保存本地总结缓存失败", ex); }
        finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } }
    }

    private sealed record Entry(string Key, string Message);
}
