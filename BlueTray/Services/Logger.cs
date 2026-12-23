using System.Text;

namespace BlueTray.Services;

/// <summary>轻量日志：全部写入同一个 app.log（2MB 滚动一次），不在磁盘上散落多个文件。</summary>
public static class Logger
{
    private static readonly object Gate = new();

    public static void Info(string message) => Append("app.log", $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [INFO ] {message}");

    public static void Error(string message, Exception? ex = null)
    {
        var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [ERROR] {message}";
        if (ex is not null) text += Environment.NewLine + ex;
        Append("app.log", text);
    }

    public static void History(string line) => Append("app.log", $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [定时] {line}");

    private static void Append(string fileName, string line)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(ConfigStore.AppDir);
                var path = Path.Combine(ConfigStore.AppDir, fileName);
                RotateIfNeeded(path);
                File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch
        {
            // 日志失败不影响主流程
        }
    }

    private static void RotateIfNeeded(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length < 2 * 1024 * 1024) return;
        var backup = path + ".1";
        if (File.Exists(backup)) File.Delete(backup);
        File.Move(path, backup);
    }
}
