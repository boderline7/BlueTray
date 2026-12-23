using System.Diagnostics;
using BlueTray.Models;
using BlueTray.Services;
using DeviceInformation = Windows.Devices.Enumeration.DeviceInformation;
using DeviceUnpairingResultStatus = Windows.Devices.Enumeration.DeviceUnpairingResultStatus;

namespace BlueTray.UI;

/// <summary>设置窗体：设备 / 蓝牙 / 定时 / 通用。</summary>
public sealed class SettingsForm : Form
{
    private readonly ConfigStore _store;
    private readonly BatteryService _battery;
    private readonly RadioService _radio;
    private readonly Scheduler _scheduler;
    private readonly Action _onSaved;

    private readonly ListView _deviceList;
    private readonly NumericUpDown _lowThreshold;
    private readonly CheckBox _showDisconnected;
    private readonly CheckBox _rotateTray;
    private readonly NumericUpDown _rotateInterval;
    private readonly Label _deviceHint;

    private readonly Label _radioState;
    private readonly Button _radioToggle;
    private readonly NumericUpDown _timeout;
    private readonly NumericUpDown _retries;

    private readonly ListView _ruleList;
    private readonly CheckBox _ruleEnabled;
    private readonly ComboBox _ruleAction;
    private readonly DateTimePicker _ruleTime;
    private readonly CheckBox[] _dayChecks;
    private readonly Label _ruleHint;

    private readonly CheckBox _autoStart;
    private readonly CheckBox _notifyLow;
    private readonly CheckBox _notifyConnect;
    private readonly CheckBox _notifyDisconnect;
    private readonly CheckBox _notifySchedule;

    private string? _editingRuleId;
    private bool _radioBusy;
    private bool _suppressRuleEvents;
    private bool _saved;
    private bool _cancelled;

    private AppConfig Cfg => _store.Config;

    public SettingsForm(ConfigStore store, BatteryService battery, RadioService radio, Scheduler scheduler, Action onSaved)
    {
        _store = store;
        _battery = battery;
        _radio = radio;
        _scheduler = scheduler;
        _onSaved = onSaved;

        Text = "蓝牙托盘助手 - 设置";
        Font = new Font("Microsoft YaHei UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(724, 556);
        BackColor = Color.White;

        var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 6) };

        // ---------- 设备 ----------
        var devicePage = new TabPage("设备") { BackColor = Color.White, Padding = new Padding(12) };
        var tip = new Label
        {
            Text = "选中设备后可连接、断开、设为托盘显示设备、设置别名或取消配对；「添加设备」会打开系统蓝牙设置，配对完回到这里即可。",
            AutoSize = true,
            Location = new Point(12, 10),
            ForeColor = Color.FromArgb(107, 114, 128)
        };

        _deviceList = new ListView
        {
            Location = new Point(12, 36),
            Size = new Size(676, 214),
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false
        };
        _deviceList.Columns.Add("设备名称", 260);
        _deviceList.Columns.Add("电量", 70);
        _deviceList.Columns.Add("状态", 70);
        _deviceList.Columns.Add("地址", 180);
        _deviceList.Columns.Add("上次读取", 80);

        var pinButton = new Button { Text = "设为托盘设备", Location = new Point(12, 258), Size = new Size(110, 30) };
        pinButton.Click += (_, _) => PinSelectedDevice();

        var aliasButton = new Button { Text = "设置别名", Location = new Point(128, 258), Size = new Size(88, 30) };
        aliasButton.Click += (_, _) => EditAlias();

        var connectButton = new Button { Text = "连接", Location = new Point(224, 258), Size = new Size(70, 30) };
        connectButton.Click += async (_, _) => await ConnectSelectedAsync();

        var disconnectButton = new Button { Text = "断开", Location = new Point(300, 258), Size = new Size(70, 30) };
        disconnectButton.Click += (_, _) => DisconnectSelected();

        var addDeviceButton = new Button { Text = "添加设备…", Location = new Point(378, 258), Size = new Size(96, 30) };
        addDeviceButton.Click += (_, _) => OpenBluetoothSettings();

        var unpairButton = new Button { Text = "取消配对", Location = new Point(482, 258), Size = new Size(96, 30) };
        unpairButton.Click += async (_, _) => await UnpairSelectedAsync();

        _deviceHint = new Label
        {
            Text = "「断开」会立即释放链路，系统可能随后自动重连；「连接」对低功耗设备有效，经典音频设备由系统自动连接。",
            Location = new Point(12, 294),
            Size = new Size(670, 40),
            ForeColor = Color.FromArgb(107, 114, 128)
        };

        var lowLabel = new Label { Text = "低电量提醒阈值", AutoSize = true, Location = new Point(12, 344) };
        _lowThreshold = new NumericUpDown
        {
            Location = new Point(126, 340),
            Size = new Size(64, 26),
            Minimum = 1,
            Maximum = 99
        };
        var lowUnit = new Label { Text = "%", AutoSize = true, Location = new Point(196, 344) };

        _showDisconnected = new CheckBox
        {
            Text = "在面板中显示未连接的设备",
            AutoSize = true,
            Location = new Point(12, 378)
        };

        _rotateTray = new CheckBox
        {
            Text = "两台设备时轮播托盘电量（关闭后只显示置顶设备）",
            AutoSize = true,
            Location = new Point(12, 406)
        };

        var rotateIntervalLabel = new Label { Text = "切换间隔", AutoSize = true, Location = new Point(348, 408) };
        _rotateInterval = new NumericUpDown
        {
            Location = new Point(416, 404),
            Size = new Size(60, 26),
            Minimum = 2,
            Maximum = 60
        };
        var rotateIntervalUnit = new Label { Text = "秒", AutoSize = true, Location = new Point(482, 408) };

        devicePage.Controls.AddRange(new Control[]
        {
            tip, _deviceList, pinButton, aliasButton, connectButton, disconnectButton, addDeviceButton, unpairButton,
            _deviceHint, lowLabel, _lowThreshold, lowUnit, _showDisconnected, _rotateTray,
            rotateIntervalLabel, _rotateInterval, rotateIntervalUnit
        });

        // ---------- 蓝牙 ----------
        var radioPage = new TabPage("蓝牙") { BackColor = Color.White, Padding = new Padding(12) };
        var stateTitle = new Label { Text = "当前状态", AutoSize = true, Location = new Point(12, 18) };
        _radioState = new Label
        {
            Text = "读取中…",
            AutoSize = true,
            Location = new Point(90, 18),
            Font = new Font(Font, FontStyle.Bold)
        };

        _radioToggle = new Button { Text = "切换蓝牙", Location = new Point(12, 48), Size = new Size(120, 32) };
        _radioToggle.Click += async (_, _) => await ToggleRadioAsync();

        var timeoutLabel = new Label { Text = "切换超时（秒）", AutoSize = true, Location = new Point(12, 102) };
        _timeout = new NumericUpDown { Location = new Point(126, 98), Size = new Size(70, 26), Minimum = 5, Maximum = 60 };

        var retryLabel = new Label { Text = "失败重试次数", AutoSize = true, Location = new Point(12, 138) };
        _retries = new NumericUpDown { Location = new Point(126, 134), Size = new Size(70, 26), Minimum = 0, Maximum = 5 };

        var radioHint = new Label
        {
            Text = "调用系统无线电接口，效果等同于「设置 - 蓝牙」中的开关，无需管理员权限。\r\n" +
                   "Windows 11 上切换可能需要数秒，请等待状态同步后再操作。",
            Location = new Point(12, 184),
            Size = new Size(660, 70),
            ForeColor = Color.FromArgb(107, 114, 128)
        };

        radioPage.Controls.AddRange(new Control[]
        {
            stateTitle, _radioState, _radioToggle, timeoutLabel, _timeout, retryLabel, _retries, radioHint
        });

        // ---------- 定时 ----------
        var schedulePage = new TabPage("定时") { BackColor = Color.White, Padding = new Padding(12) };
        _ruleList = new ListView
        {
            Location = new Point(12, 12),
            Size = new Size(676, 186),
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false
        };
        _ruleList.Columns.Add("启用", 50);
        _ruleList.Columns.Add("时间", 70);
        _ruleList.Columns.Add("动作", 90);
        _ruleList.Columns.Add("重复", 200);
        _ruleList.Columns.Add("上次执行", 100);
        _ruleList.SelectedIndexChanged += (_, _) => LoadSelectedRule();

        _ruleEnabled = new CheckBox { Text = "启用该规则", AutoSize = true, Location = new Point(12, 216) };

        var actionLabel = new Label { Text = "动作", AutoSize = true, Location = new Point(12, 250) };
        _ruleAction = new ComboBox
        {
            Location = new Point(56, 246),
            Size = new Size(110, 26),
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        _ruleAction.Items.AddRange(new object[] { "开启蓝牙", "关闭蓝牙" });

        var timeLabel = new Label { Text = "时间", AutoSize = true, Location = new Point(188, 250) };
        _ruleTime = new DateTimePicker
        {
            Location = new Point(232, 246),
            Size = new Size(96, 26),
            Format = DateTimePickerFormat.Custom,
            CustomFormat = "HH:mm",
            ShowUpDown = true
        };

        var daysLabel = new Label { Text = "重复", AutoSize = true, Location = new Point(346, 250) };
        string[] dayNames = { "日", "一", "二", "三", "四", "五", "六" };
        _dayChecks = new CheckBox[7];
        for (var i = 0; i < 7; i++)
        {
            _dayChecks[i] = new CheckBox
            {
                Text = dayNames[i],
                AutoSize = true,
                Location = new Point(392 + i * 40, 250)
            };
            schedulePage.Controls.Add(_dayChecks[i]);
        }

        var everyDay = new Button { Text = "每天", Location = new Point(392, 282), Size = new Size(58, 26) };
        everyDay.Click += (_, _) => SetDays(Enumerable.Range(0, 7));

        var workDay = new Button { Text = "工作日", Location = new Point(456, 282), Size = new Size(70, 26) };
        workDay.Click += (_, _) => SetDays(new[] { 1, 2, 3, 4, 5 });

        var weekend = new Button { Text = "周末", Location = new Point(532, 282), Size = new Size(58, 26) };
        weekend.Click += (_, _) => SetDays(new[] { 0, 6 });

        var addRule = new Button { Text = "新增规则", Location = new Point(12, 324), Size = new Size(96, 30) };
        addRule.Click += (_, _) => AddRule();

        var deleteRule = new Button { Text = "删除规则", Location = new Point(116, 324), Size = new Size(96, 30) };
        deleteRule.Click += (_, _) => DeleteRule();

        _ruleHint = new Label
        {
            Text = "规则立即生效，无需点底部「保存」。按下方动作、时间、重复日选择后点「新增规则」即可添加；要修改已有规则，请选中它点「删除规则」，再按新值新增。",
            Location = new Point(12, 362),
            Size = new Size(670, 58),
            ForeColor = Color.FromArgb(107, 114, 128)
        };

        schedulePage.Controls.AddRange(new Control[]
        {
            _ruleList, _ruleEnabled, actionLabel, _ruleAction, timeLabel, _ruleTime, daysLabel,
            everyDay, workDay, weekend, addRule, deleteRule, _ruleHint
        });

        // ---------- 通用 ----------
        var generalPage = new TabPage("通用") { BackColor = Color.White, Padding = new Padding(12) };
        _autoStart = new CheckBox { Text = "开机自动启动（写入当前用户启动项）", AutoSize = true, Location = new Point(12, 16) };

        var notifyTitle = new Label { Text = "通知", AutoSize = true, Location = new Point(12, 56), Font = new Font(Font, FontStyle.Bold) };
        _notifyLow = new CheckBox { Text = "低电量提醒", AutoSize = true, Location = new Point(24, 82) };
        _notifyConnect = new CheckBox { Text = "设备连接提醒", AutoSize = true, Location = new Point(24, 108) };
        _notifyDisconnect = new CheckBox { Text = "设备断开提醒", AutoSize = true, Location = new Point(24, 134) };
        _notifySchedule = new CheckBox { Text = "定时规则执行提醒", AutoSize = true, Location = new Point(24, 160) };

        var openDir = new Button { Text = "打开配置目录", Location = new Point(12, 206), Size = new Size(112, 30) };
        openDir.Click += (_, _) => OpenConfigFolder();

        var resetButton = new Button { Text = "恢复默认设置", Location = new Point(132, 206), Size = new Size(112, 30) };
        resetButton.Click += (_, _) => ResetDefaults();

        var manualButton = new Button { Text = "使用说明", Location = new Point(252, 206), Size = new Size(112, 30) };
        manualButton.Click += (_, _) => OpenManual();

        var pathHint = new Label
        {
            Text = $"配置文件：{_store.FilePath}\r\n程序版本：1.0.0（说明文档已内置，不会在安装目录额外生成文件）",
            Location = new Point(12, 254),
            Size = new Size(670, 50),
            ForeColor = Color.FromArgb(107, 114, 128)
        };

        generalPage.Controls.AddRange(new Control[]
        {
            _autoStart, notifyTitle, _notifyLow, _notifyConnect, _notifyDisconnect, _notifySchedule,
            openDir, resetButton, manualButton, pathHint
        });

        tabs.TabPages.Add(devicePage);
        tabs.TabPages.Add(radioPage);
        tabs.TabPages.Add(schedulePage);
        tabs.TabPages.Add(generalPage);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 52, BackColor = Color.FromArgb(249, 250, 251) };
        var saveButton = new Button { Text = "保存", Size = new Size(96, 32), Location = new Point(ClientSize.Width - 216, 10) };
        saveButton.Click += (_, _) => SaveAndClose();
        var cancelButton = new Button { Text = "取消", Size = new Size(96, 32), Location = new Point(ClientSize.Width - 112, 10) };
        cancelButton.Click += (_, _) => { _cancelled = true; Close(); };
        bottom.Controls.Add(saveButton);
        bottom.Controls.Add(cancelButton);

        Controls.Add(tabs);
        Controls.Add(bottom);

        LoadFromConfig();
        _battery.DevicesChanged += OnDevicesChanged;
        FormClosed += (_, _) => _battery.DevicesChanged -= OnDevicesChanged;
    }

    private void OnDevicesChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action(RefreshDeviceList));
            return;
        }
        RefreshDeviceList();
    }

    private void LoadFromConfig()
    {
        _lowThreshold.Value = Math.Clamp(Cfg.Battery.LowBatteryThreshold, 1, 99);
        _showDisconnected.Checked = Cfg.Battery.ShowDisconnected;
        _rotateTray.Checked = Cfg.Tray.Rotate;
        _rotateInterval.Value = Math.Clamp(Cfg.Tray.RotateIntervalSeconds, 2, 60);
        _timeout.Value = Math.Clamp(Cfg.Radio.SwitchTimeoutSeconds, 5, 60);
        _retries.Value = Math.Clamp(Cfg.Radio.Retries, 0, 5);
        _autoStart.Checked = Cfg.Startup.AutoStart;
        _notifyLow.Checked = Cfg.Notifications.LowBattery;
        _notifyConnect.Checked = Cfg.Notifications.Connect;
        _notifyDisconnect.Checked = Cfg.Notifications.Disconnect;
        _notifySchedule.Checked = Cfg.Notifications.Schedule;

        RefreshDeviceList();
        RefreshRuleList(_ruleList.SelectedItems.Count > 0 ? (_ruleList.SelectedItems[0].Tag as ScheduleRule)?.Id : null);
        UpdateRadioUi(_radio.State);
        _ = RefreshRadioStateAsync();
    }

    private void RefreshDeviceList()
    {
        if (_deviceList.IsDisposed) return;
        var selectedId = (_deviceList.SelectedItems.Count > 0 ? _deviceList.SelectedItems[0].Tag as DeviceSnapshot : null)?.Id;

        _deviceList.BeginUpdate();
        _deviceList.Items.Clear();

        foreach (var device in _battery.Devices)
        {
            var name = device.ResolveName(Cfg.Battery.Aliases);
            if (device.Id == Cfg.Tray.DeviceId) name = "★ " + name;
            var item = new ListViewItem(name) { Tag = device };
            item.SubItems.Add(device.BatteryText);
            item.SubItems.Add(device.StateText);
            item.SubItems.Add(device.Address);
            item.SubItems.Add(device.Connected ? "刚刚" : "—");
            if (device.Id == selectedId) item.Selected = true;
            _deviceList.Items.Add(item);
        }

        _deviceList.EndUpdate();
    }

    private void PinSelectedDevice()
    {
        if (_deviceList.SelectedItems.Count == 0)
        {
            MessageBox.Show(this, "请先选择一个设备。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_deviceList.SelectedItems[0].Tag is DeviceSnapshot device)
        {
            Cfg.Tray.DeviceId = device.Id;
            _store.Save();
            RefreshDeviceList();
        }
    }

    private async Task ConnectSelectedAsync()
    {
        if (!TryGetSelectedDevice(out var device)) return;

        _deviceHint.Text = $"正在连接「{device.Name}」…";
        Cursor = Cursors.WaitCursor;
        try
        {
            var (ok, message) = await DeviceLinkService.ConnectAsync(device);
            await _battery.RefreshAsync();
            RefreshDeviceList();
            _deviceHint.Text = $"{device.Name}：{(ok ? "连接成功" : "连接未成功")} - {message}";
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    private void DisconnectSelected()
    {
        if (!TryGetSelectedDevice(out var device)) return;

        if (!DeviceLinkService.IsBle(device) &&
            MessageBox.Show(this, $"「{device.Name}」是经典蓝牙设备，断开会同时中断正在使用的音频/输入。继续吗？",
                "断开连接", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        var (ok, message) = DeviceLinkService.Disconnect(device);
        _deviceHint.Text = $"{device.Name}：{(ok ? "已断开" : "断开失败")} - {message}";
        BeginInvoke(new Action(async () =>
        {
            await Task.Delay(1500);
            await _battery.RefreshAsync();
            RefreshDeviceList();
        }));
    }

    private bool TryGetSelectedDevice(out DeviceSnapshot device)
    {
        device = null!;
        if (_deviceList.SelectedItems.Count == 0 || _deviceList.SelectedItems[0].Tag is not DeviceSnapshot selected)
        {
            MessageBox.Show(this, "请先在列表中选择一个设备。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        device = selected;
        return true;
    }

    /// <summary>把内置的说明文档解到临时目录再用默认程序打开。</summary>
    private void OpenManual()
    {
        try
        {
            using var stream = typeof(SettingsForm).Assembly.GetManifestResourceStream("BlueTray.manual.md");
            if (stream is null)
            {
                MessageBox.Show(this, "未找到内置的使用说明。", "使用说明", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var path = Path.Combine(Path.GetTempPath(), "BlueTray-使用说明.md");
            using (var file = File.Create(path)) stream.CopyTo(file);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "打开使用说明失败：" + ex.Message, "使用说明", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OpenBluetoothSettings()
    {
        // 自己扫设备再配对不可靠（很多设备扫不到或配对失败），直接打开系统蓝牙设置，配对完成后列表会自动刷新。
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true });
            _deviceHint.Text = "已打开 Windows 蓝牙设置：在系统界面点「添加设备」完成配对，配好后这里的列表会自动出现新设备。";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "打开系统蓝牙设置失败：" + ex.Message, "添加设备", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async Task UnpairSelectedAsync()
    {
        if (_deviceList.SelectedItems.Count == 0 || _deviceList.SelectedItems[0].Tag is not DeviceSnapshot device)
        {
            MessageBox.Show(this, "请先在列表中选择要取消配对的设备。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (MessageBox.Show(this, $"确定取消与「{device.Name}」的配对吗？取消后需要重新配对才能连接。", "取消配对",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        try
        {
            var info = await DeviceInformation.CreateFromIdAsync(device.Id);
            if (info is null)
            {
                MessageBox.Show(this, "读取设备信息失败，设备可能已离线。", "取消配对", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var result = await info.Pairing.UnpairAsync();
            var text = result.Status == DeviceUnpairingResultStatus.Unpaired
                ? "已取消配对。"
                : "取消配对未完成：" + result.Status;

            if (result.Status == DeviceUnpairingResultStatus.Unpaired && device.Id == Cfg.Tray.DeviceId)
            {
                Cfg.Tray.DeviceId = null;
                _store.Save();
            }

            await _battery.RefreshAsync();
            RefreshDeviceList();
            MessageBox.Show(this, $"{device.Name}：{text}", "取消配对", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "取消配对失败：" + ex.Message, "取消配对", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void EditAlias()
    {
        if (_deviceList.SelectedItems.Count == 0 || _deviceList.SelectedItems[0].Tag is not DeviceSnapshot device)
        {
            MessageBox.Show(this, "请先选择一个设备。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Cfg.Battery.Aliases.TryGetValue(device.Name, out var current);
        var value = PromptDialog.Show(this, "设置别名", $"为「{device.Name}」设置显示名称（留空则恢复原名）：", current ?? string.Empty);
        if (value is null) return;

        if (string.IsNullOrWhiteSpace(value))
            Cfg.Battery.Aliases.Remove(device.Name);
        else
            Cfg.Battery.Aliases[device.Name] = value.Trim();

        _store.Save();
        RefreshDeviceList();
    }

    private async Task RefreshRadioStateAsync()
    {
        if (!_radio.IsReady) await _radio.EnsureReadyAsync();
        UpdateRadioUi(_radio.State);
    }

    private void UpdateRadioUi(Windows.Devices.Radios.RadioState? state)
    {
        if (state is null)
        {
            _radioState.Text = "未检测到蓝牙适配器";
            _radioState.ForeColor = UiColors.Unknown;
            _radioToggle.Text = "切换蓝牙";
            _radioToggle.Enabled = false;
            return;
        }

        var on = state == Windows.Devices.Radios.RadioState.On;
        _radioState.Text = state switch
        {
            Windows.Devices.Radios.RadioState.On => "已开启",
            Windows.Devices.Radios.RadioState.Off => "已关闭",
            Windows.Devices.Radios.RadioState.Disabled => "已禁用（硬件开关或驱动）",
            _ => "未知"
        };
        _radioState.ForeColor = on ? UiColors.Good : UiColors.Unknown;
        _radioToggle.Text = on ? "关闭蓝牙" : "打开蓝牙";
        _radioToggle.Enabled = !_radioBusy;
    }

    private async Task ToggleRadioAsync()
    {
        if (_radioBusy) return;
        var wantOn = _radio.State != Windows.Devices.Radios.RadioState.On;
        _radioBusy = true;
        _radioToggle.Enabled = false;
        _radioToggle.Text = "处理中…";
        try
        {
            var result = await _radio.SetStateAsync(wantOn, (int)_timeout.Value, (int)_retries.Value);
            UpdateRadioUi(_radio.State);
            if (!result.Success)
                MessageBox.Show(this, result.Message, "蓝牙切换失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _radioBusy = false;
            UpdateRadioUi(_radio.State);
        }
    }

    private void RefreshRuleList(string? selectId)
    {
        _suppressRuleEvents = true;
        try
        {
            _ruleList.BeginUpdate();
            _ruleList.Items.Clear();

            foreach (var rule in Cfg.Schedules)
            {
                var item = new ListViewItem(rule.Enabled ? "是" : "否") { Tag = rule };
                item.SubItems.Add(rule.Time);
                item.SubItems.Add(rule.Action == ScheduleAction.On ? "开启蓝牙" : "关闭蓝牙");
                item.SubItems.Add(rule.DaysText());
                item.SubItems.Add(rule.LastRunDate ?? "—");
                _ruleList.Items.Add(item);
            }

            _ruleList.EndUpdate();

            if (_ruleList.Items.Count > 0)
            {
                var index = 0;
                if (selectId is not null)
                {
                    for (var i = 0; i < _ruleList.Items.Count; i++)
                    {
                        if ((_ruleList.Items[i].Tag as ScheduleRule)?.Id == selectId)
                        {
                            index = i;
                            break;
                        }
                    }
                }

                _ruleList.Items[index].Selected = true;
                _ruleList.Items[index].Focused = true;
                _ruleList.EnsureVisible(index);
            }
        }
        finally
        {
            _suppressRuleEvents = false;
        }

        if (_ruleList.SelectedItems.Count > 0 && _ruleList.SelectedItems[0].Tag is ScheduleRule selected)
            LoadEditorFromRule(selected);
        else
            LoadEditorFromRule(null);
    }

    private void LoadSelectedRule()
    {
        if (_suppressRuleEvents) return;

        if (_ruleList.SelectedItems.Count == 0)
        {
            LoadEditorFromRule(null);
            return;
        }

        if (_ruleList.SelectedItems[0].Tag is ScheduleRule rule)
            LoadEditorFromRule(rule);
    }

    private void LoadEditorFromRule(ScheduleRule? rule)
    {
        _editingRuleId = rule?.Id;
        _ruleEnabled.Checked = rule?.Enabled ?? true;
        _ruleAction.SelectedIndex = rule is null || rule.Action == ScheduleAction.On ? 0 : 1;

        var time = TimeSpan.TryParse(rule?.Time, out var parsed) ? parsed : DateTime.Now.TimeOfDay;
        _ruleTime.Value = DateTime.Today + time;

        var days = rule?.Days ?? new List<int>();
        for (var i = 0; i < 7; i++) _dayChecks[i].Checked = days.Contains(i);
    }

    /// <summary>按当前编辑器内容直接新增一条规则，立即保存生效。</summary>
    private void AddRule()
    {
        var rule = new ScheduleRule
        {
            Enabled = _ruleEnabled.Checked,
            Action = _ruleAction.SelectedIndex == 0 ? ScheduleAction.On : ScheduleAction.Off,
            Time = _ruleTime.Value.ToString("HH:mm"),
            Days = Enumerable.Range(0, 7).Where(i => _dayChecks[i].Checked).ToList()
        };

        // 新规则放到最前面，添加后能立刻在列表顶部看到。
        Cfg.Schedules.Insert(0, rule);
        _editingRuleId = rule.Id;
        _store.Save();
        _scheduler.RecalculateNext(DateTime.Now);
        RefreshRuleList(rule.Id);
        _ruleHint.Text =
            $"已新增：{rule.Time} {rule.DaysText()} {(rule.Action == ScheduleAction.On ? "开启蓝牙" : "关闭蓝牙")}。" +
            $"下次执行：{_scheduler.NextRunText()}";
        _onSaved();
    }

    private void DeleteRule()
    {
        var rule = _editingRuleId is null ? null : Cfg.Schedules.FirstOrDefault(r => r.Id == _editingRuleId);
        if (rule is null)
        {
            _ruleHint.Text = "请先在上方列表中选择要删除的规则。";
            return;
        }

        if (MessageBox.Show(this, $"确定删除规则「{rule.Time} {rule.DaysText()}」吗？", "删除规则",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        Cfg.Schedules.Remove(rule);
        _editingRuleId = null;
        _store.Save();
        _scheduler.RecalculateNext(DateTime.Now);
        RefreshRuleList(null);
        _ruleHint.Text = "已删除规则。下次执行：" + _scheduler.NextRunText();
        _onSaved();
    }

    private void SetDays(IEnumerable<int> days)
    {
        var set = days.ToHashSet();
        for (var i = 0; i < 7; i++) _dayChecks[i].Checked = set.Contains(i);
    }

    private void SaveAndClose()
    {
        Cfg.Battery.LowBatteryThreshold = (int)_lowThreshold.Value;
        Cfg.Battery.ShowDisconnected = _showDisconnected.Checked;
        Cfg.Tray.Rotate = _rotateTray.Checked;
        Cfg.Tray.RotateIntervalSeconds = (int)_rotateInterval.Value;
        Cfg.Radio.SwitchTimeoutSeconds = (int)_timeout.Value;
        Cfg.Radio.Retries = (int)_retries.Value;
        Cfg.Startup.AutoStart = _autoStart.Checked;
        Cfg.Notifications.LowBattery = _notifyLow.Checked;
        Cfg.Notifications.Connect = _notifyConnect.Checked;
        Cfg.Notifications.Disconnect = _notifyDisconnect.Checked;
        Cfg.Notifications.Schedule = _notifySchedule.Checked;

        _store.Save();

        try
        {
            StartupManager.SetEnabled(Cfg.Startup.AutoStart);
        }
        catch (Exception ex)
        {
            Logger.Error("写入开机自启失败", ex);
        }

        _scheduler.RecalculateNext(DateTime.Now);
        _onSaved();
        _saved = true;
        Close();
    }

    /// <summary>点标题栏 X 关闭时按「保存」处理，避免改了自启等选项却以为已保存。</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_saved && !_cancelled && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            SaveAndClose();
            return;
        }

        base.OnFormClosing(e);
    }

    private void ResetDefaults()
    {
        if (MessageBox.Show(this, "确定恢复默认设置吗？现有定时规则也会被清空。", "恢复默认设置",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

        ConfigDefaults.Apply(Cfg);
        _store.Save();
        LoadFromConfig();
        _scheduler.RecalculateNext(DateTime.Now);
        _onSaved();
    }

    private void OpenConfigFolder()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = ConfigStore.AppDir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Logger.Error("打开配置目录失败", ex);
        }
    }
}

/// <summary>简易文本输入对话框。</summary>
internal static class PromptDialog
{
    public static string? Show(IWin32Window owner, string title, string label, string initial)
    {
        using var form = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(420, 140),
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            Font = new Font("Microsoft YaHei UI", 9f)
        };

        var text = new Label { Text = label, Location = new Point(16, 16), Size = new Size(388, 40) };
        var input = new TextBox { Text = initial, Location = new Point(16, 60), Size = new Size(388, 26) };
        var ok = new Button { Text = "确定", DialogResult = DialogResult.OK, Location = new Point(232, 98), Size = new Size(80, 28) };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new Point(324, 98), Size = new Size(80, 28) };

        form.Controls.AddRange(new Control[] { text, input, ok, cancel });
        form.AcceptButton = ok;
        form.CancelButton = cancel;

        return form.ShowDialog(owner) == DialogResult.OK ? input.Text : null;
    }
}
