using System.IO;
using GitManager.Services;
using GitManager.Services.CommitMessages;

namespace GitManager.Checks;

internal static partial class Program
{
    private static async Task RunAntigravityLiveChecksAsync()
    {
        string directory = CheckDirectories.Create("AntigravityLiveChecks");
        string repo = Path.Combine(directory, "demo-repo");
        Directory.CreateDirectory(repo);
        await Git.InitializeAsync(repo);
        await Git.SaveIdentityAsync(repo, "Antigravity 校验", ChecksCommitEmail);
        await Runner.RunAsync(repo, ["remote", "add", "origin", "https://github.com/ChongyangMo/GitManager.git"]);
        await File.WriteAllTextAsync(Path.Combine(repo, "README.md"), "# Demo\n");
        await CommitAllAsync(repo, "初始提交");
        await File.WriteAllTextAsync(Path.Combine(repo, "README.md"), "# Demo\n\n新增自动同步三路独立开关说明。\n");

        var settings = new SettingsStore(Path.Combine(directory, "settings.json"));
        settings.Value.Qwen.Enabled = true;
        settings.Value.Antigravity.Enabled = true;
        settings.Value.Antigravity.Model = "gemini-4-hydrogen-low";
        settings.Value.Codex.Enabled = false;

        string? exe = AntigravityClient.FindExecutable(settings.Value.Antigravity);
        Check(exe is not null && File.Exists(exe), "自动定位到本机 agy.exe：" + exe);
        Check(await AntigravityClient.IsLoggedInAsync(exe!, default), "Antigravity CLI 已复用登录态");

        var files = await Git.ReadChangesAsync(repo);
        var generator = new CommitMessageGenerator(Git, settings);
        var result = await generator.GenerateAsync(repo, files, default);
        Check(result.Source == "Antigravity" && result.Message.Length > 0, "通过 Antigravity (gemini-4-hydrogen-low) 生成真实中文提交说明");
        Console.WriteLine("Antigravity 生成结果：" + result.Message);

        var cached = await generator.GenerateAsync(repo, files, default);
        Check(cached.Source == "本地缓存" && cached.Message == result.Message, "第二次相同改动命中 Antigravity 本地缓存");
        Console.WriteLine("Antigravity 实机总结检查通过。");
    }
}
