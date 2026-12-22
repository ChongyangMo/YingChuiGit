namespace GitManager.Services.CommitMessages;

// 设置窗口展示的总结顺位，与 CommitMessageGenerator 实际的选择顺序一致。
public static class SummaryProviderOrder
{
    public static bool AntigravityInstalled(AntigravityOptions antigravity) => antigravity.Enabled && AntigravityClient.FindExecutable(antigravity) is not null;
    public static bool CodexInstalled(CodexOptions codex) => codex.Enabled && CodexClient.FindExecutable(codex) is not null;

    public static async Task<string> DescribeAsync(QwenOptions qwen, CancellationToken token,
        CodexOptions? codex = null, AntigravityOptions? antigravity = null)
    {
        if (!qwen.Enabled) return "已关闭大模型总结，全部使用本地规则。";
        antigravity ??= new();
        string agyState;
        if (!antigravity.Enabled) agyState = "已关闭，跳过";
        else if (AntigravityClient.FindExecutable(antigravity) is not { } agyExecutable) agyState = "未安装，跳过";
        else if (await AntigravityClient.IsLoggedInAsync(agyExecutable, token)) agyState = "已登录";
        else agyState = "待登录，跳过";
        codex ??= new();
        string codexState;
        if (!codex.Enabled) codexState = "已关闭，跳过";
        else if (CodexClient.FindExecutable(codex) is not { } codexExecutable) codexState = "未安装，跳过";
        else if (await CodexClient.IsLoggedInAsync(codexExecutable, token)) codexState = "已登录";
        else codexState = "待登录，跳过";
        bool hasKey;
        try { hasKey = QwenCredentials.Read(qwen) is { Length: > 0 }; }
        catch (InvalidOperationException) { hasKey = false; }
        return $"内网：本地规则（不调用公网大模型）\n"
            + $"外网：Antigravity（{antigravity.Model} · {agyState}） → Codex（{codex.Model} · {codexState}） → 千问（{(hasKey ? "已保存 API Key" : "未填写 API Key")}）";
    }
}
