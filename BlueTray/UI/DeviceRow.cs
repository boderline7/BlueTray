using System.Drawing.Drawing2D;
using BlueTray.Models;

namespace BlueTray.UI;

internal sealed class BatteryBar : Control
{
    private int? _value;

    public BatteryBar()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor,
            true);
        Height = 6;
        BackColor = Color.Transparent;
    }

    public int? Value
    {
        get => _value;
        set
        {
            if (_value == value) return;
            _value = value;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var track = new RectangleF(0, 0, Width - 1, Height - 1);
        if (track.Width <= 0) return;

        using var trackBrush = new SolidBrush(UiColors.Track);
        using var trackPath = GraphicsExtensions.RoundedRect(track, Height / 2f);
        g.FillPath(trackBrush, trackPath);

        if (_value is not int value || value <= 0) return;

        var width = Math.Max(Height, track.Width * Math.Clamp(value, 0, 100) / 100f);
        var fill = new RectangleF(0, 0, width, track.Height);
        using var fillBrush = new SolidBrush(UiColors.ForBattery(value, true));
        using var fillPath = GraphicsExtensions.RoundedRect(fill, Height / 2f);
        g.FillPath(fillBrush, fillPath);
    }
}

/// <summary>面板中的单个设备行：状态点 + 名称 + 电量 + 进度条 + 置顶按钮。</summary>
internal sealed class DeviceRow : Panel
{
    private readonly DeviceSnapshot _device;
    private readonly Button _pinButton;
    private bool _hover;

    public event Action? PinClicked;

    public DeviceRow(DeviceSnapshot device, string displayName, bool pinned)
    {
        _device = device;
        _displayName = displayName;
        Margin = new Padding(0);
        BackColor = Color.White;
        Cursor = Cursors.Default;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

        _pinButton = new Button
        {
            Text = pinned ? "★" : "☆",
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI Symbol", 11f),
            ForeColor = pinned ? Color.FromArgb(245, 158, 11) : Color.FromArgb(156, 163, 175),
            BackColor = Color.White,
            Size = new Size(28, 26),
            TabStop = false,
            Cursor = Cursors.Hand
        };
        _pinButton.FlatAppearance.BorderSize = 0;
        _pinButton.Click += (_, _) => PinClicked?.Invoke();
        Controls.Add(_pinButton);

        Height = 48;
        Width = 300;
    }

    private readonly string _displayName;

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        _pinButton.Location = new Point(Width - 36, 8);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        BackColor = Color.FromArgb(248, 250, 252);
        _pinButton.BackColor = BackColor;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        BackColor = Color.White;
        _pinButton.BackColor = BackColor;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var dotColor = _device.Connected ? UiColors.Good : Color.FromArgb(156, 163, 175);
        using var dot = new SolidBrush(dotColor);
        g.FillEllipse(dot, 10, 20, 8, 8);

        var nameWidth = Math.Max(40, Width - 26 - 128);
        TextRenderer.DrawText(
            g, _displayName, Font,
            new Rectangle(24, 6, nameWidth, 20),
            Color.FromArgb(31, 41, 55),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

        var hint = _device.Battery is null
            ? (_device.Connected ? "电量未知" : "未连接")
            : $"{_device.Battery}%";
        var hintColor = _device.Battery is null
            ? Color.FromArgb(156, 163, 175)
            : UiColors.ForBattery(_device.Battery, true);
        TextRenderer.DrawText(
            g, hint, Font,
            new Rectangle(Width - 122, 6, 78, 20),
            hintColor,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter);

        var barRect = new Rectangle(24, 30, Math.Max(20, Width - 54), 5);
        using var track = new SolidBrush(UiColors.Track);
        using var trackPath = GraphicsExtensions.RoundedRect(barRect, 2.5f);
        g.FillPath(track, trackPath);

        if (_device.Battery is int battery && battery > 0)
        {
            var fillWidth = Math.Max(5, barRect.Width * Math.Clamp(battery, 0, 100) / 100f);
            var fillRect = new RectangleF(barRect.X, barRect.Y, fillWidth, barRect.Height);
            using var fill = new SolidBrush(UiColors.ForBattery(battery, true));
            using var fillPath = GraphicsExtensions.RoundedRect(fillRect, 2.5f);
            g.FillPath(fill, fillPath);
        }

        if (_hover && _device.Connected)
        {
            // 悬停时不做额外处理，保留简洁
        }
    }
}
