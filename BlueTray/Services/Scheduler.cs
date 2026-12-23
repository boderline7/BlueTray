using BlueTray.Models;

namespace BlueTray.Services;

/// <summary>内置定时规则引擎：30 秒轮询，按规则开关蓝牙。</summary>
public sealed class Scheduler : IDisposable
{
    private readonly AppConfig _config;
    private readonly ConfigStore _store;
    private readonly RadioService _radio;
    private readonly SynchronizationContext? _uiContext;

    private System.Threading.Timer? _timer;
    private int _busy;
    private volatile bool _disposed;

    public event Action<ScheduleExecution>? Executed;

    public ScheduleRule? NextRule { get; private set; }

    public DateTime? NextRun { get; private set; }

    public Scheduler(AppConfig config, ConfigStore store, RadioService radio)
    {
        _config = config;
        _store = store;
        _radio = radio;
        _uiContext = SynchronizationContext.Current;
    }

    public void Start()
    {
        RecalculateNext(DateTime.Now);
        _timer = new System.Threading.Timer(_ => Evaluate(120), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(30));
    }

    /// <summary>从睡眠唤醒后调用：补执行当天最近一条错过的规则。</summary>
    public void OnResume() => Evaluate(300, catchUp: true);

    public void EvaluateNow() => Evaluate(120);

    public void RecalculateNext(DateTime now)
    {
        DateTime? best = null;
        ScheduleRule? bestRule = null;

        foreach (var rule in _config.Schedules.Where(r => r.Enabled))
        {
            if (!TimeSpan.TryParse(rule.Time, out var time)) continue;

            for (var dayOffset = 0; dayOffset <= 8; dayOffset++)
            {
                var candidate = now.Date.AddDays(dayOffset) + time;
                if (candidate <= now) continue;
                if (!rule.MatchesDay(candidate.DayOfWeek)) continue;
                if (best is null || candidate < best)
                {
                    best = candidate;
                    bestRule = rule;
                }

                break;
            }
        }

        NextRun = best;
        NextRule = bestRule;
    }

    public string NextRunText()
    {
        if (NextRun is null || NextRule is null) return "未设置定时";
        var prefix = NextRun.Value.Date == DateTime.Today
            ? "今天"
            : NextRun.Value.Date == DateTime.Today.AddDays(1) ? "明天" : NextRun.Value.ToString("M月d日");
        return $"{prefix} {NextRun.Value:HH:mm} {ActionText(NextRule.Action)}";
    }

    private async void Evaluate(int graceSeconds, bool catchUp = false)
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;

        try
        {
            var now = DateTime.Now;
            var today = now.ToString("yyyy-MM-dd");
            var todayDow = now.DayOfWeek;

            ScheduleRule? catchUpRule = null;
            var catchUpTime = DateTime.MinValue;

            foreach (var rule in _config.Schedules.ToList())
            {
                if (!rule.Enabled) continue;
                if (!rule.MatchesDay(todayDow)) continue;
                if (!TimeSpan.TryParse(rule.Time, out var time)) continue;
                if (now < now.Date + time) continue;
                if (rule.LastRunDate == today) continue;

                var target = now.Date + time;

                // 唤醒补执行：只取当天最晚的一条错过的规则，其余交给常规流程标记跳过。
                if (catchUp)
                {
                    if (target > catchUpTime)
                    {
                        catchUpTime = target;
                        catchUpRule = rule;
                    }

                    continue;
                }

                if ((now - target).TotalSeconds > Math.Max(120, graceSeconds))
                {
                    rule.LastRunDate = today;
                    _store.Save();
                    Report(new ScheduleExecution(now, $"{rule.Time} {rule.DaysText()}", ActionText(rule.Action),
                        false, "已错过执行时间，本次跳过"));
                    continue;
                }

                var wantOn = rule.Action == ScheduleAction.On;
                var result = await _radio
                    .SetStateAsync(wantOn, _config.Radio.SwitchTimeoutSeconds, _config.Radio.Retries)
                    .ConfigureAwait(false);

                rule.LastRunDate = today;
                _store.Save();

                Report(new ScheduleExecution(now, $"{rule.Time} {rule.DaysText()}", ActionText(rule.Action),
                    result.Success, result.Message));
            }

            if (catchUpRule is not null)
            {
                var wantOn = catchUpRule.Action == ScheduleAction.On;
                var result = await _radio
                    .SetStateAsync(wantOn, _config.Radio.SwitchTimeoutSeconds, _config.Radio.Retries)
                    .ConfigureAwait(false);

                catchUpRule.LastRunDate = today;
                _store.Save();

                Report(new ScheduleExecution(now, $"{catchUpRule.Time} {catchUpRule.DaysText()}", ActionText(catchUpRule.Action),
                    result.Success, "唤醒补执行：" + result.Message));
            }

            RecalculateNext(DateTime.Now);
        }
        catch (Exception ex)
        {
            Logger.Error("定时规则执行异常", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private void Report(ScheduleExecution execution)
    {
        Logger.History(
            $"定时 {execution.RuleText} {execution.ActionText} → {(execution.Success ? "成功" : "未执行")}：{execution.Message}");
        _uiContext?.Post(_ => Executed?.Invoke(execution), null);
    }

    private static string ActionText(ScheduleAction action) => action == ScheduleAction.On ? "开启蓝牙" : "关闭蓝牙";

    public void Dispose()
    {
        _disposed = true;
        _timer?.Dispose();
    }
}
