using BlueTray.Models;
using BlueTray.Services;
using Windows.Devices.Radios;

namespace BlueTray.UI;

/// <summary>托盘主程序：托盘图标、面板、菜单、定时与通知的协调者。</summary>
public sealed class TrayApp : ApplicationContext
{
    private readonly ConfigStore _store;
    private readonly BatteryService _battery;
    private readonly RadioService _radio;
    private readonly Scheduler _scheduler;

    private readonly NotifyIcon _tray;
    private readonly PopupPanel _popup;
    private readonly MessageWindow _messageWindow;

    private readonly Dictionary<string, DeviceSnapshot> _previous = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _lowNotified = new(StringComparer.OrdinalIgnoreCase);

    private Icon? _icon;
    private string? _lastTrayState;
    private bool _radioBusy;
    private bool _initialized;
    private SettingsForm? _settings;

    /// <summary>多台设备时轮播电量，4 秒切换一次。</summary>
    private readonly System.Windows.Forms.Timer _trayCycle;
    private int _trayCycleIndex;

    private AppConfig Cfg => _store.Config;

    public TrayApp()
    {
        _store = new ConfigStore();
        _battery = new BatteryService();
        _radio = new RadioService();
        _scheduler = new Scheduler(_store.Config, _store, _radio);

        _popup = new PopupPanel();
        _popup.ToggleRadioRequested += async () => await ToggleRadioAsync();
        _popup.ExitRequested += ExitApp;
        _popup.RefreshRequested += async () =>
        {
            await _battery.RefreshAsync();
            await _radio.RefreshAsync();
            UpdateTray();
        };
        _popup.SettingsRequested += ShowSettings;
        _popup.PinRequested += id =>
        {
            Cfg.Tray.DeviceId = id;
            _store.Save();
            UpdateTray();
        };

        _icon = TrayIconRenderer.Create(null, true);
        // 只保留左键弹面板，不提供右键菜单。
        _tray = new NotifyIcon
        {
            Visible = true,
            Icon = _icon,
            Text = "蓝牙托盘助手"
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) TogglePopup();
        };

        _messageWindow = new MessageWindow();
        _messageWindow.ShowRequested += ShowPopup;

        _trayCycle = new System.Windows.Forms.Timer { Interval = 4000 };
        _trayCycle.Tick += (_, _) => AdvanceTrayCycle();

        _battery.DevicesChanged += OnDevicesChanged;
        _radio.StateChanged += _ => UpdateTray();
        _scheduler.Executed += OnScheduleExecuted;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;

        _battery.Start(Cfg.Battery.PollIntervalSeconds);
        _scheduler.Start();
        UpdateTray();

        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        try
        {
            // 以配置为准维护自启项：路径变化会自动修正，关闭时移除注册表项。
            StartupManager.SetEnabled(Cfg.Startup.AutoStart);
            await _radio.EnsureReadyAsync();
            _initialized = true;
            Logger.Info("程序启动完成");
        }
        catch (Exception ex)
        {
            Logger.Error("初始化失败", ex);
        }

        UpdateTray();
    }

    private DeviceSnapshot? ResolvePrimaryDevice()
    {
        var connected = _battery.Devices.Where(d => d.Connected).ToList();
        if (connected.Count == 0) return null;

        var pinnedId = Cfg.Tray.DeviceId;
        if (!string.IsNullOrWhiteSpace(pinnedId))
        {
            var pinned = connected.FirstOrDefault(d => d.Id == pinnedId);
            if (pinned is not null) return pinned;
        }

        return connected.FirstOrDefault(d => d.Battery is not null) ?? connected[0];
    }

    /// <summary>参与托盘显示的两台已连接设备（置顶设备优先，其次电量高的）。</summary>
    private List<int> ResolveTrayBatteries()
    {
        var pinnedId = Cfg.Tray.DeviceId;
        return _battery.Devices
            .Where(d => d.Connected && d.Battery is not null)
            .OrderByDescending(d => string.Equals(d.Id, pinnedId, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(d => d.Battery)
            .Take(2)
            .Select(d => d.Battery!.Value)
            .ToList();
    }

    private string BuildTooltip(DeviceSnapshot? primary)
    {
        var stateText = _radio.State switch
        {
            RadioState.On => "开",
            RadioState.Off => "关",
            RadioState.Disabled => "已禁用",
            _ => "未知"
        };

        var lines = new List<string> { $"蓝牙：{stateText}" };
        var devices = _battery.Devices
            .Where(d => d.Connected)
            .Take(4)
            .ToList();

        foreach (var device in devices)
        {
            var name = device.ResolveName(Cfg.Battery.Aliases);
            var suffix = device.Battery is null
                ? (device.Connected ? "电量未知" : "未连接")
                : $"{device.Battery}%";
            lines.Add($"{name} {suffix}");
        }

        if (primary is null) lines.Add("无设备连接");

        var text = string.Join("\n", lines);
        return text.Length <= 120 ? text : text[..120];
    }

    private void UpdateTray()
    {
        var primary = ResolvePrimaryDevice();
        var stateText = $"{primary?.Name ?? "无设备"}|{primary?.Battery}|{primary?.Connected}";
        if (stateText != _lastTrayState)
        {
            _lastTrayState = stateText;
            Logger.Info($"托盘显示：{primary?.Name ?? "无设备"} 电量={primary?.Battery?.ToString() ?? "—"} 连接={primary?.Connected}");
        }

        var radioOn = _radio.State is not (RadioState.Off or RadioState.Disabled);
        var batteries = ResolveTrayBatteries();

        // 两台及以上且开启轮播：按设置的间隔切换一台，主设备那一帧右侧带小星星。
        var rotating = Cfg.Tray.Rotate && batteries.Count >= 2;
        var intervalMs = Math.Clamp(Cfg.Tray.RotateIntervalSeconds, 2, 60) * 1000;
        if (_trayCycle.Interval != intervalMs) _trayCycle.Interval = intervalMs;

        if (!rotating)
        {
            _trayCycleIndex = 0;
            _trayCycle.Stop();
        }
        else if (!_trayCycle.Enabled)
        {
            _trayCycle.Start();
        }

        if (_trayCycleIndex >= batteries.Count) _trayCycleIndex = 0;
        var newIcon = TrayIconRenderer.Create(
            batteries.Count == 0 ? null : batteries[_trayCycleIndex],
            radioOn,
            rotating && _trayCycleIndex == 0);
        _tray.Icon = newIcon;
        _icon?.Dispose();
        _icon = newIcon;
        _tray.Text = BuildTooltip(primary);

        if (_popup.Visible) RenderPopup();
    }

    private void AdvanceTrayCycle()
    {
        var count = ResolveTrayBatteries().Count;
        if (count < 2) return;

        _trayCycleIndex = (_trayCycleIndex + 1) % count;
        UpdateTray();
    }

    private void RenderPopup()
    {
        var primary = ResolvePrimaryDevice();
        var devices = _battery.Devices
            .Where(d => Cfg.Battery.ShowDisconnected || d.Connected)
            .ToList();
        bool? radioOn = _radio.State switch
        {
            RadioState.On => true,
            RadioState.Off or RadioState.Disabled => false,
            _ => null
        };

        _popup.Render(devices, primary?.Id, Cfg.Battery.Aliases, radioOn, _radioBusy, "下次：" + _scheduler.NextRunText());
    }

    private void ShowPopup()
    {
        RenderPopup();
        _popup.ShowNearCursor();
        _popup.BringToFront();
    }

    private void TogglePopup()
    {
        if (_popup.Visible)
        {
            _popup.Hide();
            return;
        }

        ShowPopup();
    }

    private async Task ToggleRadioAsync()
    {
        if (_radioBusy) return;

        if (_radio.State is null) await _radio.EnsureReadyAsync();
        if (_radio.State is null)
        {
            _tray.ShowBalloonTip(3000, "蓝牙不可用", "未检测到蓝牙适配器", ToolTipIcon.Warning);
            return;
        }

        var wantOn = _radio.State != RadioState.On;
        _radioBusy = true;
        UpdateTray();
        if (_popup.Visible) RenderPopup();

        try
        {
            var result = await _radio.SetStateAsync(wantOn, Cfg.Radio.SwitchTimeoutSeconds, Cfg.Radio.Retries);
            Logger.Info($"手动切换蓝牙：{(result.Success ? "成功" : "失败")} - {result.Message}");
            if (!result.Success)
                _tray.ShowBalloonTip(4000, "蓝牙切换失败", result.Message, ToolTipIcon.Warning);
        }
        catch (Exception ex)
        {
            Logger.Error("手动切换蓝牙异常", ex);
        }
        finally
        {
            _radioBusy = false;
            UpdateTray();
            if (_popup.Visible) RenderPopup();
        }
    }

    private void OnDevicesChanged()
    {
        var devices = _battery.Devices;
        var threshold = Cfg.Battery.LowBatteryThreshold;

        if (_initialized)
        {
            foreach (var device in devices)
            {
                var name = device.ResolveName(Cfg.Battery.Aliases);

                if (_previous.TryGetValue(device.Id, out var old) && old.Connected != device.Connected)
                {
                    if (device.Connected && Cfg.Notifications.Connect)
                        _tray.ShowBalloonTip(3000, "设备已连接", name, ToolTipIcon.Info);
                    else if (!device.Connected && Cfg.Notifications.Disconnect)
                        _tray.ShowBalloonTip(3000, "设备已断开", name, ToolTipIcon.Info);
                }

                if (device.Battery is int battery)
                {
                    if (battery <= threshold && _lowNotified.Add(device.Id))
                        _tray.ShowBalloonTip(4000, "低电量提醒", $"{name} 剩余 {battery}%", ToolTipIcon.Warning);
                    else if (battery > threshold)
                        _lowNotified.Remove(device.Id);
                }
            }
        }

        _previous.Clear();
        foreach (var device in devices) _previous[device.Id] = device;

        UpdateTray();
    }

    private void OnScheduleExecuted(ScheduleExecution execution)
    {
        Logger.Info($"定时执行：{execution.RuleText} {execution.ActionText} → {execution.Message}");
        if (Cfg.Notifications.Schedule)
        {
            _tray.ShowBalloonTip(
                4000,
                execution.Success ? "定时任务完成" : "定时任务未执行",
                $"{execution.ActionText}（{execution.RuleText}）：{execution.Message}",
                execution.Success ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }

        UpdateTray();
    }

    private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode != Microsoft.Win32.PowerModes.Resume) return;

        Logger.Info("系统已唤醒，重新同步状态");
        _scheduler.OnResume();
        _ = _battery.RefreshAsync();
        _ = _radio.RefreshAsync();
        UpdateTray();
    }

    private void ShowSettings()
    {
        if (_settings is not null && !_settings.IsDisposed)
        {
            _settings.Activate();
            return;
        }

        _popup.Hide();
        _settings = new SettingsForm(_store, _battery, _radio, _scheduler, OnSettingsSaved);
        _settings.FormClosed += (_, _) =>
        {
            _settings = null;
            UpdateTray();
        };
        _settings.Show();
        _settings.Activate();
    }

    private void OnSettingsSaved()
    {
        _battery.UpdatePollInterval(Cfg.Battery.PollIntervalSeconds);
        UpdateTray();
    }

    private void ExitApp()
    {
        _tray.Visible = false;
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _battery.DevicesChanged -= OnDevicesChanged;
            _scheduler.Executed -= OnScheduleExecuted;

            _store.Save();
            _trayCycle.Dispose();
            _scheduler.Dispose();
            _battery.Dispose();
            _radio.Dispose();

            _tray.Visible = false;
            _tray.Dispose();
            _icon?.Dispose();
            _popup.Dispose();
            _messageWindow.Dispose();
        }

        base.Dispose(disposing);
    }
}
