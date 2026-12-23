using System.Text.Json.Serialization;

namespace BlueTray.Models;

/// <summary>定时动作。</summary>
public enum ScheduleAction
{
    On,
    Off
}

public sealed class AppConfig
{
    public int Version { get; set; } = 1;

    public TrayConfig Tray { get; set; } = new();

    public BatteryConfig Battery { get; set; } = new();

    public RadioConfig Radio { get; set; } = new();

    public NotificationConfig Notifications { get; set; } = new();

    public StartupConfig Startup { get; set; } = new();

    public List<ScheduleRule> Schedules { get; set; } = new();
}

public sealed class TrayConfig
{
    /// <summary>托盘显示的主设备 Id，为空时自动选择。</summary>
    public string? DeviceId { get; set; }

    /// <summary>两台设备时是否在托盘轮播电量，关闭后只显示主设备。</summary>
    public bool Rotate { get; set; } = true;

    /// <summary>轮播切换间隔（秒），2~60。</summary>
    public int RotateIntervalSeconds { get; set; } = 4;
}

public sealed class BatteryConfig
{
    public int PollIntervalSeconds { get; set; } = 60;

    public bool ShowDisconnected { get; set; }

    public int LowBatteryThreshold { get; set; } = 20;

    /// <summary>设备别名：原始名称 → 显示名称。</summary>
    public Dictionary<string, string> Aliases { get; set; } = new();
}

public sealed class RadioConfig
{
    public int SwitchTimeoutSeconds { get; set; } = 20;

    public int Retries { get; set; } = 2;
}

public sealed class NotificationConfig
{
    public bool LowBattery { get; set; } = true;

    public bool Connect { get; set; }

    public bool Disconnect { get; set; }

    public bool Schedule { get; set; } = true;
}

public sealed class StartupConfig
{
    /// <summary>是否随系统启动，默认开启（常驻工具）。</summary>
    public bool AutoStart { get; set; } = true;
}

public sealed class ScheduleRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public bool Enabled { get; set; } = true;

    public ScheduleAction Action { get; set; } = ScheduleAction.On;

    /// <summary>24 小时制时间，格式 HH:mm。</summary>
    public string Time { get; set; } = "08:00";

    /// <summary>0=周日 … 6=周六；空列表视为每天。</summary>
    public List<int> Days { get; set; } = new();

    /// <summary>上次执行日期（yyyy-MM-dd），用于防止同一天重复执行。</summary>
    public string? LastRunDate { get; set; }

    public bool MatchesDay(DayOfWeek day) => Days.Count == 0 || Days.Contains((int)day);

    public string DaysText()
    {
        if (Days.Count == 0 || Days.Count == 7) return "每天";
        if (Days.Count == 5 && new[] { 1, 2, 3, 4, 5 }.All(Days.Contains)) return "工作日";
        if (Days.Count == 2 && Days.Contains(0) && Days.Contains(6)) return "周末";
        string[] names = { "日", "一", "二", "三", "四", "五", "六" };
        return string.Join("、", Days.OrderBy(d => d).Select(d => "周" + names[d]));
    }
}

public static class ConfigDefaults
{
    /// <summary>就地重置配置（保持对象引用，供调度器复用）。</summary>
    public static void Apply(AppConfig config)
    {
        config.Version = 1;
        config.Tray = new TrayConfig();
        config.Battery = new BatteryConfig();
        config.Radio = new RadioConfig();
        config.Notifications = new NotificationConfig();
        config.Startup = new StartupConfig();
        config.Schedules = new List<ScheduleRule>();
    }
}
