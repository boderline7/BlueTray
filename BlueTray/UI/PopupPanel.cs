using BlueTray.Models;

namespace BlueTray.UI;

/// <summary>点击托盘图标弹出的面板卡片。</summary>
public sealed class PopupPanel : Form
{
    private readonly Label _stateLabel;
    private readonly Button _toggleButton;
    private readonly FlowLayoutPanel _deviceList;
    private readonly Label _footerLabel;
    private readonly Panel _header;
    private readonly Panel _footer;

    public event Action? ToggleRadioRequested;
    public event Action? RefreshRequested;
    public event Action? SettingsRequested;
    public event Action? ExitRequested;
    public event Action<string>? PinRequested;

    public PopupPanel()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.White;
        Width = 340;
        Height = 220;
        DoubleBuffered = true;
        Font = new Font("Microsoft YaHei UI", 9f);
        Padding = new Padding(1);

        _header = new Panel { Dock = DockStyle.Top, Height = 46, BackColor = Color.White };
        _header.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(229, 231, 235));
            e.Graphics.DrawLine(pen, 0, _header.Height - 1, _header.Width, _header.Height - 1);
        };

        var title = new Label
        {
            Text = "蓝牙",
            AutoSize = true,
            Location = new Point(14, 14),
            Font = new Font(Font, FontStyle.Bold)
        };

        _stateLabel = new Label
        {
            Text = "状态未知",
            AutoSize = true,
            Location = new Point(56, 14),
            ForeColor = Color.FromArgb(107, 114, 128)
        };

        _toggleButton = new Button
        {
            Text = "开启",
            Size = new Size(64, 28),
            Location = new Point(Width - 78, 9),
            FlatStyle = FlatStyle.System,
            TabStop = false,
            Cursor = Cursors.Hand
        };
        _toggleButton.Click += (_, _) => ToggleRadioRequested?.Invoke();

        _header.Controls.Add(title);
        _header.Controls.Add(_stateLabel);
        _header.Controls.Add(_toggleButton);

        _deviceList = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Color.White,
            Padding = new Padding(0, 4, 0, 4)
        };
        _deviceList.Resize += (_, _) => FitRows();

        _footer = new Panel { Dock = DockStyle.Bottom, Height = 34, BackColor = Color.FromArgb(249, 250, 251) };
        _footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(229, 231, 235));
            e.Graphics.DrawLine(pen, 0, 0, _footer.Width, 0);
        };

        _footerLabel = new Label
        {
            Location = new Point(12, 0),
            Size = new Size(Width - 164, _footer.Height),
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(75, 85, 99),
            AutoEllipsis = true
        };

        var exitLink = new LinkLabel
        {
            Text = "退出",
            AutoSize = true,
            Location = new Point(Width - 138, 9),
            LinkColor = Color.FromArgb(107, 114, 128)
        };
        exitLink.Click += (_, _) => ExitRequested?.Invoke();

        var refreshLink = new LinkLabel
        {
            Text = "刷新",
            AutoSize = true,
            Location = new Point(Width - 96, 9),
            LinkColor = Color.FromArgb(37, 99, 235)
        };
        refreshLink.Click += (_, _) => RefreshRequested?.Invoke();

        var settingsLink = new LinkLabel
        {
            Text = "设置",
            AutoSize = true,
            Location = new Point(Width - 52, 9),
            LinkColor = Color.FromArgb(37, 99, 235)
        };
        settingsLink.Click += (_, _) => SettingsRequested?.Invoke();

        _footer.Controls.Add(_footerLabel);
        _footer.Controls.Add(exitLink);
        _footer.Controls.Add(refreshLink);
        _footer.Controls.Add(settingsLink);

        Controls.Add(_deviceList);
        Controls.Add(_footer);
        Controls.Add(_header);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Color.FromArgb(209, 213, 219));
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Hide();
    }

    public void Render(
        IReadOnlyList<DeviceSnapshot> devices,
        string? primaryId,
        IReadOnlyDictionary<string, string> aliases,
        bool? radioOn,
        bool busy,
        string nextRunText)
    {
        var stateText = radioOn switch
        {
            true => "已开启",
            false => "已关闭",
            null => "状态未知"
        };
        _stateLabel.Text = stateText;
        _stateLabel.ForeColor = radioOn switch
        {
            true => UiColors.Good,
            false => Color.FromArgb(107, 114, 128),
            null => Color.FromArgb(107, 114, 128)
        };

        _toggleButton.Text = busy ? "处理中" : radioOn == true ? "关闭" : "开启";
        _toggleButton.Enabled = !busy && radioOn is not null;
        _footerLabel.Text = nextRunText;

        _deviceList.SuspendLayout();
        var rows = _deviceList.Controls.OfType<DeviceRow>().ToList();
        _deviceList.Controls.Clear();
        foreach (var row in rows) row.Dispose();

        foreach (var device in devices)
        {
            var row = new DeviceRow(device, device.ResolveName(aliases), device.Id == primaryId)
            {
                Width = RowWidth()
            };
            row.PinClicked += () => PinRequested?.Invoke(device.Id);
            _deviceList.Controls.Add(row);
        }

        if (devices.Count == 0)
        {
            _deviceList.Controls.Add(new Label
            {
                Text = "无设备连接",
                AutoSize = true,
                Margin = new Padding(14, 12, 0, 0),
                ForeColor = Color.FromArgb(156, 163, 175)
            });
        }

        _deviceList.ResumeLayout();

        var listHeight = Math.Clamp(
            devices.Count == 0 ? 44 : devices.Count * 48 + 8,
            44,
            320);
        Height = _header.Height + listHeight + _footer.Height + 2;
    }

    private int RowWidth()
    {
        var scrollbar = _deviceList.VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0;
        return Math.Max(120, _deviceList.ClientSize.Width - scrollbar - 2);
    }

    private void FitRows()
    {
        var width = RowWidth();
        foreach (var row in _deviceList.Controls.OfType<DeviceRow>()) row.Width = width;
    }

    public void ShowNearCursor()
    {
        var cursor = Cursor.Position;
        var area = Screen.FromPoint(cursor).WorkingArea;
        var x = Math.Clamp(cursor.X - Width + 60, area.Left + 8, area.Right - Width - 8);
        var y = cursor.Y - Height - 12;
        if (y < area.Top + 8) y = cursor.Y + 12;

        Location = new Point(x, y);
        Show();
        Activate();
    }
}
