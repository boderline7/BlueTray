using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using BlueTray.Models;

namespace BlueTray.Services;

/// <summary>配置读写，损坏时备份原文件后重建默认配置。</summary>
public sealed class ConfigStore
{
    public static string AppDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlueTray");

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public string FilePath { get; } = Path.Combine(AppDir, "config.json");

    public AppConfig Config { get; private set; } = new();

    public ConfigStore()
    {
        Directory.CreateDirectory(AppDir);
        Load();
    }

    public void Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                Config = new AppConfig();
                Save();
                return;
            }

            Config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath), Options) ?? new AppConfig();
            Normalize(Config);
        }
        catch (Exception ex)
        {
            Logger.Error("读取配置失败，已备份并重建", ex);
            try
            {
                var backup = FilePath + $".bad-{DateTime.Now:yyyyMMddHHmmss}";
                File.Move(FilePath, backup, true);
            }
            catch
            {
                // 备份失败也继续用默认配置
            }

            Config = new AppConfig();
            Save();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppDir);
            var json = JsonSerializer.Serialize(Config, Options);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, true);
        }
        catch (Exception ex)
        {
            Logger.Error("保存配置失败", ex);
        }
    }

    private static void Normalize(AppConfig config)
    {
        config.Battery.PollIntervalSeconds = Math.Clamp(config.Battery.PollIntervalSeconds, 15, 600);
        config.Battery.LowBatteryThreshold = Math.Clamp(config.Battery.LowBatteryThreshold, 1, 99);
        config.Radio.SwitchTimeoutSeconds = Math.Clamp(config.Radio.SwitchTimeoutSeconds, 5, 60);
        config.Radio.Retries = Math.Clamp(config.Radio.Retries, 0, 5);
        config.Tray.RotateIntervalSeconds = Math.Clamp(config.Tray.RotateIntervalSeconds, 2, 60);
        config.Battery.Aliases ??= new Dictionary<string, string>();
        config.Schedules ??= new List<ScheduleRule>();

        foreach (var rule in config.Schedules)
        {
            rule.Time = NormalizeTime(rule.Time);
            rule.Days ??= new List<int>();
            rule.Days = rule.Days.Where(d => d is >= 0 and <= 6).Distinct().ToList();
        }
    }

    private static string NormalizeTime(string time)
        => TimeSpan.TryParse(time, out var span) ? $"{span.Hours:00}:{span.Minutes:00}" : "08:00";
}
