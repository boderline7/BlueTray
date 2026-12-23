namespace BlueTray.Models;

/// <summary>某一时刻的蓝牙设备快照。</summary>
public sealed record DeviceSnapshot(
    string Id,
    string Name,
    string Address,
    int? Battery,
    bool Connected)
{
    public string ResolveName(IReadOnlyDictionary<string, string> aliases)
        => aliases.TryGetValue(Name, out var alias) && !string.IsNullOrWhiteSpace(alias) ? alias : Name;

    public string BatteryText => Battery is null ? "—" : $"{Battery}%";

    public string StateText => Connected ? "已连接" : "未连接";
}

/// <summary>一次定时规则的执行结果。</summary>
public sealed record ScheduleExecution(
    DateTime Time,
    string RuleText,
    string ActionText,
    bool Success,
    string Message);
