using Microsoft.Win32;

namespace BlueTray.Services;

/// <summary>开机自启（HKCU Run，无需管理员）。</summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ValueName = "BlueTray";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
        return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey, true);
        if (key is null) return;

        if (!enabled)
        {
            key.DeleteValue(ValueName, false);
            Logger.Info("开机自启：已移除注册表启动项");
            return;
        }

        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            Logger.Error("无法确定 exe 路径，取消写入自启项");
            return;
        }

        key.SetValue(ValueName, $"\"{exe}\"", RegistryValueKind.String);
        Logger.Info($"开机自启：已写入注册表 → {exe}");

        // 清掉“启动应用”里的禁用记录，否则注册表写了也不会在登录时启动。
        try
        {
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, true);
            approved?.DeleteValue(ValueName, false);
        }
        catch
        {
            // 忽略：没有权限或键不存在都不影响自启项本身。
        }
    }
}
