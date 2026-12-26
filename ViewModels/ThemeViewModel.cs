using GitManager.Services;

namespace GitManager.ViewModels;

public sealed partial class MainViewModel
{
    public Task SetThemeAsync(string theme)
    {
        if (theme is not ("Dark" or "Light" or "System")) throw new InvalidOperationException("不支持的主题。");
        string previous = Settings.Value.Theme;
        Settings.Value.Theme = theme;
        try
        {
            Settings.Save();
            ThemeService.Apply(theme);
        }
        catch (Exception ex)
        {
            Settings.Value.Theme = previous;
            try { Settings.Save(); } catch { }
            ThemeService.Apply(previous);
            Status = AppLog.Clean(ex.Message);
            AppLog.Write("切换主题失败", ex);
            return Task.CompletedTask;
        }
        string name = theme switch { "Dark" => "黑夜模式", "Light" => "白天模式", _ => "跟随系统主题" };
        if (!IsBusy) Status = "已切换为" + name;
        AppLog.Write("已切换为" + name);
        return Task.CompletedTask;
    }
}
