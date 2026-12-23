namespace BlueTray.UI;

/// <summary>隐藏消息窗口：接收第二个实例的唤起请求。</summary>
internal sealed class MessageWindow : NativeWindow, IDisposable
{
    public event Action? ShowRequested;

    public MessageWindow()
    {
        CreateHandle(new CreateParams
        {
            Caption = Program.WindowTitle,
            Style = 0,
            ExStyle = 0x00000080, // WS_EX_TOOLWINDOW，不出现在任务栏/Alt+Tab
            X = 0,
            Y = 0,
            Width = 0,
            Height = 0
        });
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Program.WM_SHOW_PANEL)
        {
            ShowRequested?.Invoke();
            return;
        }

        base.WndProc(ref m);
    }

    public void Dispose() => DestroyHandle();
}
