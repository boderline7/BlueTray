using Windows.Devices.Radios;

namespace BlueTray.Services;

public sealed record RadioSwitchResult(bool Success, string Message, RadioState? State);

/// <summary>蓝牙无线电开关（等价于系统设置中的蓝牙开关，无需管理员）。</summary>
public sealed class RadioService : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SynchronizationContext? _uiContext;

    private Radio? _radio;
    private volatile bool _disposed;

    public event Action<RadioState?>? StateChanged;

    public bool IsReady => _radio is not null;

    public RadioState? State
    {
        get
        {
            try
            {
                return _radio?.State;
            }
            catch
            {
                return null;
            }
        }
    }

    public RadioService() => _uiContext = SynchronizationContext.Current;

    public async Task<bool> EnsureReadyAsync()
    {
        if (_radio is not null) return true;
        try
        {
            var radios = await Radio.GetRadiosAsync().AsTask().ConfigureAwait(false);
            var bluetooth = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (bluetooth is null)
            {
                Logger.Error("未找到蓝牙无线电设备，请确认本机支持蓝牙");
                return false;
            }

            _radio = bluetooth;
            _radio.StateChanged += OnRadioStateChanged;
            Logger.Info($"蓝牙适配器就绪：{bluetooth.Name}，当前状态 {bluetooth.State}");
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("初始化蓝牙无线电失败", ex);
            return false;
        }
    }

    public async Task RefreshAsync()
    {
        if (await EnsureReadyAsync().ConfigureAwait(false)) RaiseStateChanged(State);
    }

    /// <summary>切换蓝牙开关，带超时等待与重试。</summary>
    public async Task<RadioSwitchResult> SetStateAsync(bool on, int timeoutSeconds, int retries)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return new RadioSwitchResult(false, "程序正在退出", null);
            if (!await EnsureReadyAsync().ConfigureAwait(false))
                return new RadioSwitchResult(false, "未找到蓝牙适配器", null);

            var target = on ? RadioState.On : RadioState.Off;
            if (_radio!.State == target)
                return new RadioSwitchResult(true, on ? "蓝牙已是开启状态" : "蓝牙已是关闭状态", _radio.State);

            for (var attempt = 0; attempt <= retries; attempt++)
            {
                try
                {
                    var status = await _radio.SetStateAsync(target).AsTask().ConfigureAwait(false);
                    Logger.Info($"蓝牙切换请求（第 {attempt + 1} 次）：→ {target}，结果 {status}");

                    if (status == RadioAccessStatus.Allowed && await WaitForStateAsync(target, timeoutSeconds).ConfigureAwait(false))
                    {
                        RaiseStateChanged(_radio.State);
                        return new RadioSwitchResult(true, on ? "蓝牙已开启" : "蓝牙已关闭", _radio.State);
                    }

                    if (status is RadioAccessStatus.DeniedByUser or RadioAccessStatus.DeniedBySystem)
                        return new RadioSwitchResult(false, "系统拒绝了蓝牙切换请求", _radio.State);
                }
                catch (Exception ex)
                {
                    Logger.Error($"蓝牙切换异常（第 {attempt + 1} 次）", ex);
                }

                if (attempt < retries) await Task.Delay(1000).ConfigureAwait(false);
            }

            return new RadioSwitchResult(false, "蓝牙切换失败，请检查适配器或驱动状态", State);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> WaitForStateAsync(RadioState target, int timeoutSeconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(Math.Max(5, timeoutSeconds));
        while (DateTime.UtcNow < deadline)
        {
            if (_radio?.State == target) return true;
            await Task.Delay(400).ConfigureAwait(false);
        }

        return _radio?.State == target;
    }

    private void OnRadioStateChanged(Radio sender, object args)
        => RaiseStateChanged(sender.State);

    private void RaiseStateChanged(RadioState? state)
    {
        if (_disposed) return;
        _uiContext?.Post(_ => StateChanged?.Invoke(state), null);
    }

    public void Dispose()
    {
        _disposed = true;
        try
        {
            if (_radio is not null) _radio.StateChanged -= OnRadioStateChanged;
        }
        catch
        {
            // ignore
        }

        _gate.Dispose();
    }
}
