using System.Globalization;
using BlueTray.Models;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace BlueTray.Services;

/// <summary>枚举已配对的蓝牙设备并读取电量（系统属性优先，GATT 电池服务兜底）。</summary>
public sealed class BatteryService : IDisposable
{
    // 注意：用 AEP 协议 Id 的通用 AQS 枚举在部分机器上会固定耗时约 30 秒，
    // 改用官方选择器（已配对）后仅需几十毫秒。
    private static string BleSelector => BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);

    private static string ClassicSelector => BluetoothDevice.GetDeviceSelectorFromPairingState(true);

    private static readonly string[] RequestedProperties =
    {
        "System.Devices.Aep.IsConnected",
        "System.Devices.BatteryLife",
        "System.Devices.Aep.DeviceAddress"
    };

    // 订阅通知为主；只有订阅失败的设备才退化成低频读取，所以缓存拉长到 10 分钟。
    private static readonly TimeSpan GattCacheLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan GattFailureLifetime = TimeSpan.FromSeconds(60);

    private readonly Dictionary<string, DeviceSnapshot> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int? Value, DateTime Time)> _gattCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GattSubscription> _subscriptions = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly SynchronizationContext? _uiContext;

    private readonly List<DeviceWatcher> _watchers = new();
    private System.Threading.Timer? _pollTimer;
    private int _refreshQueued;
    private volatile bool _disposed;

    public event Action? DevicesChanged;

    public IReadOnlyList<DeviceSnapshot> Devices
    {
        get
        {
            lock (_devices) return _devices.Values.OrderByDescending(d => d.Connected).ThenBy(d => d.Name).ToList();
        }
    }

    public BatteryService() => _uiContext = SynchronizationContext.Current;

    public void Start(int pollSeconds)
    {
        CreateWatcher();
        _pollTimer = new System.Threading.Timer(
            _ => _ = RefreshAsync(),
            null,
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(Math.Clamp(pollSeconds, 15, 600)));
    }

    public void UpdatePollInterval(int pollSeconds)
        => _pollTimer?.Change(TimeSpan.Zero, TimeSpan.FromSeconds(Math.Clamp(pollSeconds, 15, 600)));

    private void CreateWatcher()
    {
        foreach (var selector in new[] { BleSelector, ClassicSelector })
        {
            try
            {
                var watcher = DeviceInformation.CreateWatcher(selector, RequestedProperties, DeviceInformationKind.Device);
                watcher.Added += (_, _) => QueueRefresh();
                watcher.Updated += (_, _) => QueueRefresh();
                watcher.Removed += (_, _) => QueueRefresh();
                watcher.EnumerationCompleted += (_, _) => QueueRefresh();
                watcher.Stopped += OnWatcherStopped;
                watcher.Start();
                _watchers.Add(watcher);
            }
            catch (Exception ex)
            {
                Logger.Error("启动蓝牙设备监视失败", ex);
            }
        }

        if (_watchers.Count > 0) Logger.Info("蓝牙设备监视已启动");
    }

    private void OnWatcherStopped(DeviceWatcher sender, object args)
    {
        if (_disposed) return;
        Logger.Info("蓝牙设备监视已停止，尝试重启");
        try
        {
            sender.Start();
        }
        catch (Exception ex)
        {
            Logger.Error("重启蓝牙设备监视失败", ex);
        }
    }

    private void QueueRefresh()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(800).ConfigureAwait(false);
            Interlocked.Exchange(ref _refreshQueued, 0);
            await RefreshAsync().ConfigureAwait(false);
        });
    }

    public async Task RefreshAsync()
    {
        if (_disposed) return;
        await _refreshGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Dictionary<string, DeviceSnapshot> next = new(StringComparer.OrdinalIgnoreCase);
            var pendingGatt = new List<(string Id, string Address)>();
            // 已连接的 BLE 设备（用于判断哪些电量订阅还要保留）。
            var connectedBleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // 经典蓝牙音频设备（耳机/麦克风）的电量由 HFP 上报，Windows 设置页也是读这个值。
            var classicBattery = ClassicBatteryReader.ReadAll();

            // 第一阶段：只用系统属性，保证首屏快速出数据。
            var bleFound = await DeviceInformation
                .FindAllAsync(BleSelector, RequestedProperties, DeviceInformationKind.Device)
                .AsTask()
                .ConfigureAwait(false);
            var classicFound = await DeviceInformation
                .FindAllAsync(ClassicSelector, RequestedProperties, DeviceInformationKind.Device)
                .AsTask()
                .ConfigureAwait(false);

            foreach (var info in bleFound.Concat(classicFound))
            {
                var name = string.IsNullOrWhiteSpace(info.Name) ? "未知设备" : info.Name.Trim();
                if (IsServiceLike(name)) continue;

                var connected = GetBool(info, "System.Devices.Aep.IsConnected");
                var propBattery = GetBattery(info);
                var battery = connected ? propBattery : null;

                // 未连接一律不显示电量，避免把上次读到数值当成当前电量。
                // 已连接但系统属性没有电量时，先用上次 GATT 读到的值占位，避免托盘刷新瞬间闪回“—”。
                if (battery is null && connected && _gattCache.TryGetValue(info.Id, out var cachedBattery))
                    battery = cachedBattery.Value;

                var address = GetString(info, "System.Devices.Aep.DeviceAddress");

                // 经典蓝牙音频设备没有 BLE 电池服务，改读 HFP 电池上报值。
                if (battery is null && connected && !string.IsNullOrWhiteSpace(address))
                {
                    var hex = address.Replace(":", string.Empty);
                    if (classicBattery.TryGetValue(hex, out var hfpBattery)) battery = hfpBattery;
                }

                // 同一设备可能同时以 BLE 和经典蓝牙出现，按地址去重。
                if (!string.IsNullOrWhiteSpace(address) &&
                    next.Values.Any(d => string.Equals(d.Address, address, StringComparison.OrdinalIgnoreCase)))
                    continue;

                if (battery is null && connected && !string.IsNullOrWhiteSpace(address)
                    && info.Id.StartsWith("BluetoothLE#", StringComparison.OrdinalIgnoreCase))
                    pendingGatt.Add((info.Id, address));

                if (connected && info.Id.StartsWith("BluetoothLE#", StringComparison.OrdinalIgnoreCase))
                    connectedBleIds.Add(info.Id);

                next[info.Id] = new DeviceSnapshot(info.Id, name, address, battery, connected);
            }

            if (Publish(next)) _uiContext?.Post(_ => DevicesChanged?.Invoke(), null);

            // 第二阶段：对系统没给电量的 BLE 设备订阅电量通知（设备变化时才上报），
            // 订阅失败的才退化成低频读取，避免反复查询把设备唤醒、白耗电。
            PruneSubscriptions(connectedBleIds);

            if (pendingGatt.Count == 0) return;

            var fallback = new List<(string Id, string Address)>();
            foreach (var item in pendingGatt)
            {
                if (_subscriptions.ContainsKey(item.Id)) continue;
                if (await TrySubscribeAsync(item.Id, item.Address).ConfigureAwait(false)) continue;
                fallback.Add(item);
            }

            if (fallback.Count == 0) return;

            var gattTasks = fallback.Select(async item => (
                item.Id,
                Value: await ReadGattBatteryAsync(item.Id, item.Address).ConfigureAwait(false)));
            var gattResults = await Task.WhenAll(gattTasks).ConfigureAwait(false);

            if (_disposed) return;

            var merged = false;
            lock (_devices)
            {
                foreach (var (id, value) in gattResults)
                {
                    if (value is null) continue;
                    if (!_devices.TryGetValue(id, out var current) || !current.Connected) continue;
                    if (current.Battery == value) continue;
                    _devices[id] = current with { Battery = value };
                    merged = true;
                }
            }

            if (merged) _uiContext?.Post(_ => DevicesChanged?.Invoke(), null);
        }
        catch (Exception ex)
        {
            Logger.Error("刷新蓝牙设备列表失败", ex);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    /// <summary>订阅 BLE 电池服务（0x180F / 0x2A19）的通知，设备只在电量变化时上报，平时零查询。</summary>
    private async Task<bool> TrySubscribeAsync(string deviceId, string address)
    {
        if (!ulong.TryParse(address.Replace(":", string.Empty), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var addressValue))
            return false;

        BluetoothLEDevice? device = null;
        GattDeviceService? service = null;
        GattCharacteristic? characteristic = null;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));

            device = await BluetoothLEDevice.FromBluetoothAddressAsync(addressValue).AsTask()
                .WaitAsync(cts.Token).ConfigureAwait(false);
            if (device is null) return false;

            // 服务发现优先用系统缓存，拿不到才强制做一次空中发现。
            var services = await device
                .GetGattServicesForUuidAsync(GattServiceUuids.Battery, BluetoothCacheMode.Cached)
                .AsTask().WaitAsync(cts.Token).ConfigureAwait(false);

            if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
            {
                services = await device
                    .GetGattServicesForUuidAsync(GattServiceUuids.Battery, BluetoothCacheMode.Uncached)
                    .AsTask().WaitAsync(cts.Token).ConfigureAwait(false);
            }

            if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
            {
                device.Dispose();
                return false;
            }

            service = services.Services[0];
            var characteristics = await service
                .GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel, BluetoothCacheMode.Cached)
                .AsTask().WaitAsync(cts.Token).ConfigureAwait(false);

            if (characteristics.Status != GattCommunicationStatus.Success || characteristics.Characteristics.Count == 0)
            {
                service.Dispose();
                device.Dispose();
                return false;
            }

            characteristic = characteristics.Characteristics[0];
            var status = await characteristic
                .WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify)
                .AsTask().WaitAsync(cts.Token).ConfigureAwait(false);

            if (status != GattCommunicationStatus.Success)
            {
                service.Dispose();
                device.Dispose();
                return false;
            }

            var handler = new TypedEventHandler<GattCharacteristic, GattValueChangedEventArgs>(
                (_, args) => OnBatteryNotification(deviceId, args.CharacteristicValue));
            characteristic.ValueChanged += handler;

            _subscriptions[deviceId] = new GattSubscription(device, service, characteristic, handler);
            Logger.Info($"已订阅电量通知：{deviceId}");

            // 订阅成功后再补一次当前值，部分设备不会立刻推送。
            var read = await characteristic.ReadValueAsync(BluetoothCacheMode.Cached)
                .AsTask().WaitAsync(cts.Token).ConfigureAwait(false);
            if (read.Status == GattCommunicationStatus.Success && read.Value is not null)
            {
                var initial = DecodeBattery(read.Value);
                if (initial is not null)
                {
                    _gattCache[deviceId] = (initial, DateTime.UtcNow);
                    ApplyBattery(deviceId, initial);
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            Logger.Info($"订阅电量通知失败：{deviceId}（{ex.GetType().Name}）");
            try
            {
                characteristic?.Service?.Dispose();
                device?.Dispose();
            }
            catch
            {
                // ignore
            }

            return false;
        }
    }

    /// <summary>释放已经断开或不再需要的订阅。</summary>
    private void PruneSubscriptions(IEnumerable<string> activeIds)
    {
        var keep = new HashSet<string>(activeIds, StringComparer.OrdinalIgnoreCase);
        foreach (var id in _subscriptions.Keys.ToList())
        {
            if (keep.Contains(id)) continue;
            if (_subscriptions.Remove(id, out var subscription)) subscription.Dispose();
            _gattCache.Remove(id);
        }
    }

    private void OnBatteryNotification(string deviceId, IBuffer buffer)
    {
        if (_disposed) return;

        var value = DecodeBattery(buffer);
        if (value is null) return;

        _gattCache[deviceId] = (value, DateTime.UtcNow);
        ApplyBattery(deviceId, value);
    }

    private void ApplyBattery(string deviceId, int? value)
    {
        if (value is null) return;

        var changed = false;
        lock (_devices)
        {
            if (_devices.TryGetValue(deviceId, out var current) && current.Connected && current.Battery != value)
            {
                _devices[deviceId] = current with { Battery = value };
                changed = true;
            }
        }

        if (changed) _uiContext?.Post(_ => DevicesChanged?.Invoke(), null);
    }

    private static int? DecodeBattery(IBuffer buffer)
    {
        try
        {
            using var reader = DataReader.FromBuffer(buffer);
            var value = reader.ReadByte();
            return value <= 100 ? value : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>订阅句柄：持有设备与特征，断开时统一释放。</summary>
    private sealed class GattSubscription : IDisposable
    {
        private readonly BluetoothLEDevice _device;
        private readonly GattDeviceService _service;
        private readonly GattCharacteristic _characteristic;
        private readonly TypedEventHandler<GattCharacteristic, GattValueChangedEventArgs> _handler;

        public GattSubscription(
            BluetoothLEDevice device,
            GattDeviceService service,
            GattCharacteristic characteristic,
            TypedEventHandler<GattCharacteristic, GattValueChangedEventArgs> handler)
        {
            _device = device;
            _service = service;
            _characteristic = characteristic;
            _handler = handler;
        }

        public void Dispose()
        {
            try
            {
                _characteristic.ValueChanged -= _handler;
            }
            catch
            {
                // ignore
            }

            try
            {
                _service.Dispose();
            }
            catch
            {
                // ignore
            }

            try
            {
                _device.Dispose();
            }
            catch
            {
                // ignore
            }
        }
    }

    /// <summary>读取 BLE 电池服务（0x180F / 0x2A19），带缓存与超时。</summary>
    private async Task<int?> ReadGattBatteryAsync(string deviceId, string address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;

        if (_gattCache.TryGetValue(deviceId, out var cached))
        {
            var lifetime = cached.Value is null ? GattFailureLifetime : GattCacheLifetime;
            if (DateTime.UtcNow - cached.Time < lifetime) return cached.Value;
        }

        BluetoothLEDevice? device = null;
        try
        {
            if (!ulong.TryParse(address.Replace(":", string.Empty), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var addressValue))
                return null;

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var createTask = BluetoothLEDevice.FromBluetoothAddressAsync(addressValue).AsTask();
            device = await createTask.WaitAsync(cts.Token).ConfigureAwait(false);
            if (device is null) return CacheGatt(deviceId, null);

            var services = await device
                .GetGattServicesForUuidAsync(GattServiceUuids.Battery, BluetoothCacheMode.Uncached)
                .AsTask()
                .WaitAsync(cts.Token)
                .ConfigureAwait(false);

            if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
                return CacheGatt(deviceId, null);

            var characteristics = await services.Services[0]
                .GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel, BluetoothCacheMode.Uncached)
                .AsTask()
                .WaitAsync(cts.Token)
                .ConfigureAwait(false);

            if (characteristics.Status != GattCommunicationStatus.Success || characteristics.Characteristics.Count == 0)
                return CacheGatt(deviceId, null);

            var read = await characteristics.Characteristics[0]
                .ReadValueAsync(BluetoothCacheMode.Uncached)
                .AsTask()
                .WaitAsync(cts.Token)
                .ConfigureAwait(false);

            if (read.Status != GattCommunicationStatus.Success || read.Value is null)
                return CacheGatt(deviceId, null);

            using var reader = DataReader.FromBuffer(read.Value);
            var value = reader.ReadByte();
            return CacheGatt(deviceId, value <= 100 ? value : null);
        }
        catch (Exception ex)
        {
            Logger.Info($"GATT 读取电量失败：{deviceId}（{ex.GetType().Name}）");
            return CacheGatt(deviceId, null);
        }
        finally
        {
            device?.Dispose();
        }
    }

    private int? CacheGatt(string deviceId, int? value)
    {
        _gattCache[deviceId] = (value, DateTime.UtcNow);
        return value;
    }

    /// <summary>整体替换设备列表，返回内容是否发生变化。</summary>
    private bool Publish(Dictionary<string, DeviceSnapshot> next)
    {
        lock (_devices)
        {
            if (SameContent(_devices, next)) return false;

            var previousCount = _devices.Count;
            _devices.Clear();
            foreach (var pair in next) _devices[pair.Key] = pair.Value;

            if (previousCount != next.Count)
                Logger.Info($"设备列表更新：{next.Count} 个（已连接 {next.Values.Count(d => d.Connected)}）");
            return true;
        }
    }

    private static bool SameContent(Dictionary<string, DeviceSnapshot> a, Dictionary<string, DeviceSnapshot> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var pair in b)
        {
            if (!a.TryGetValue(pair.Key, out var old)) return false;
            if (old.Name != pair.Value.Name) return false;
            if (old.Battery != pair.Value.Battery) return false;
            if (old.Connected != pair.Value.Connected) return false;
        }
        return true;
    }

    private static bool IsServiceLike(string name)
        => name.StartsWith("Microsoft 蓝牙", StringComparison.OrdinalIgnoreCase)
           || name.StartsWith("Microsoft Bluetooth", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Bluetooth", StringComparison.OrdinalIgnoreCase);

    private static int? GetBattery(DeviceInformation info)
    {
        if (!info.Properties.TryGetValue("System.Devices.BatteryLife", out var raw) || raw is null) return null;
        try
        {
            var value = Convert.ToInt32(raw);
            return value is >= 0 and <= 100 ? value : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool GetBool(DeviceInformation info, string key)
    {
        if (!info.Properties.TryGetValue(key, out var raw) || raw is null) return false;
        try
        {
            return Convert.ToBoolean(raw);
        }
        catch
        {
            return false;
        }
    }

    private static string GetString(DeviceInformation info, string key)
        => info.Properties.TryGetValue(key, out var raw) ? raw?.ToString() ?? string.Empty : string.Empty;

    public void Dispose()
    {
        _disposed = true;
        foreach (var watcher in _watchers)
        {
            try
            {
                watcher.Stop();
            }
            catch
            {
                // ignore
            }
        }

        _pollTimer?.Dispose();

        foreach (var subscription in _subscriptions.Values) subscription.Dispose();
        _subscriptions.Clear();

        _refreshGate.Dispose();
    }
}
