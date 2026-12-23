using System.Drawing.Drawing2D;
using System.Drawing.Text;
using BlueTray.Models;

namespace BlueTray.UI;

internal static class UiColors
{
    public static readonly Color Good = Color.FromArgb(22, 163, 74);
    public static readonly Color Warn = Color.FromArgb(217, 119, 6);
    public static readonly Color Low = Color.FromArgb(220, 38, 38);
    public static readonly Color Unknown = Color.FromArgb(107, 114, 128);
    public static readonly Color Offline = Color.FromArgb(100, 116, 139);
    public static readonly Color Track = Color.FromArgb(229, 231, 235);

    public static Color ForBattery(int? battery, bool connected, bool lightTaskbar = false)
    {
        var good = lightTaskbar ? Color.FromArgb(21, 128, 61) : Color.FromArgb(74, 222, 128);
        var warn = lightTaskbar ? Color.FromArgb(180, 83, 9) : Color.FromArgb(251, 191, 36);
        var low = lightTaskbar ? Color.FromArgb(185, 28, 28) : Color.FromArgb(248, 113, 113);
        var idle = lightTaskbar ? Color.FromArgb(71, 85, 105) : Color.FromArgb(148, 163, 184);

        if (!connected) return idle;
        if (battery is null) return idle;
        if (battery >= 60) return good;
        if (battery >= 30) return warn;
        return low;
    }
}

/// <summary>直接把电量数字画进托盘图标（Arial 字体，4 倍超采样后缩小，边缘平滑）。</summary>
internal static class TrayIconRenderer
{
    /// <summary>画托盘图标：蓝牙关闭显示「关」，无电量显示横线，否则显示一个电量数字；<paramref name="starred"/> 时右侧带一颗小星星（标记置顶设备）。</summary>
    public static Icon Create(int? battery, bool radioOn, bool starred = false)
    {
        // 托盘图标槽位就是 SmallIconSize（本机 16px），按这个尺寸直接出图最清晰。
        var size = Math.Clamp(SystemInformation.SmallIconSize.Width, 16, 48);
        var light = IsLightTaskbar();

        const int scale = 4;
        var canvasSize = size * scale;

        using var canvas = new Bitmap(canvasSize, canvasSize, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(canvas))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            using var format = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoClip
            };

            if (!radioOn)
            {
                // 蓝牙已关闭：显示「关」，与“无设备连接”的横线区分开。
                using var font = new Font("Microsoft YaHei UI", canvasSize * 0.86f, FontStyle.Bold, GraphicsUnit.Pixel);
                using var brush = new SolidBrush(light ? Color.FromArgb(120, 120, 120) : Color.FromArgb(200, 200, 200));
                var rect = new RectangleF(0, 0, canvasSize, canvasSize);
                g.DrawString("关", font, brush, rect, format);
            }
            else if (battery is null)
            {
                using var font = new Font("Arial", canvasSize * 0.92f, FontStyle.Bold, GraphicsUnit.Pixel);
                using var brush = new SolidBrush(light ? Color.FromArgb(90, 90, 90) : Color.FromArgb(210, 210, 210));
                var rect = new RectangleF(-canvasSize * 0.1f, 0, canvasSize * 1.2f, canvasSize);
                g.DrawString("—", font, brush, rect, format);
            }
            else
            {
                var text = battery.Value.ToString();
                // 置顶设备那一帧：数字左移，右侧画一颗四角闪星，用来和设备列表里的 ★ 呼应。
                using var font = new Font(
                    "Arial",
                    canvasSize * (starred ? 0.58f : 0.72f),
                    FontStyle.Bold,
                    GraphicsUnit.Pixel);
                using var brush = new SolidBrush(light ? Color.Black : Color.White);
                var rect = starred
                    ? new RectangleF(-canvasSize * 0.14f, -canvasSize * 0.02f, canvasSize * 0.94f, canvasSize * 1.04f)
                    : new RectangleF(-canvasSize * 0.1f, -canvasSize * 0.02f, canvasSize * 1.2f, canvasSize * 1.04f);
                g.DrawString(text, font, brush, rect, format);

                if (starred) DrawSparkle(g, brush, canvasSize * 0.815f, canvasSize * 0.5f, canvasSize * 0.16f);
            }
        }

        using var result = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(result))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.Clear(Color.Transparent);
            g.DrawImage(canvas, new Rectangle(0, 0, size, size));
        }

        // 轮播时图标每 4 秒重建一次，句柄必须销毁，否则会持续泄漏。
        var handle = result.GetHicon();
        try
        {
            using var icon = Icon.FromHandle(handle);
            return (Icon)icon.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);

    /// <summary>画一颗四角闪星（小尺寸下比五角星更容易辨认），用于标记置顶设备。</summary>
    private static void DrawSparkle(Graphics g, Brush brush, float centerX, float centerY, float radius)
    {
        var points = new PointF[8];
        for (var i = 0; i < points.Length; i++)
        {
            var r = i % 2 == 0 ? radius : radius * 0.26f;
            var angle = -MathF.PI / 2 + i * MathF.PI / 4;
            points[i] = new PointF(
                centerX + r * MathF.Cos(angle),
                centerY + r * MathF.Sin(angle));
        }

        g.FillPolygon(brush, points);
    }

    /// <summary>浅色任务栏用深色字，深色任务栏用亮色字，保证对比度。</summary>
    private static bool IsLightTaskbar()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is not int value || value != 0;
        }
        catch
        {
            return false;
        }
    }
}

internal static class GraphicsExtensions
{
    public static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
