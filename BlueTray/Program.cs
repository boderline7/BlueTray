using BlueTray.Services;
using BlueTray.UI;

namespace BlueTray;

internal static class Program
{
    internal const string WindowTitle = "BlueTray.MainWindow";
    internal const int WM_SHOW_PANEL = 0x8000 + 1;

    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, @"Local\BlueTray.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            var existing = NativeMethods.FindWindow(null, WindowTitle);
            if (existing != IntPtr.Zero)
                NativeMethods.PostMessage(existing, WM_SHOW_PANEL, IntPtr.Zero, IntPtr.Zero);
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // 服务在 TrayApp 构造时就要捕获 UI 线程上下文，用于把后台刷新结果投递回界面。
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

        Application.ThreadException += (_, e) => Logger.Error("UI 线程异常", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Logger.Error("未处理异常", e.ExceptionObject as Exception);

        using var context = new TrayApp();
        Application.Run(context);
    }
}
