using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using BlueTray.Models;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace BlueTray.Services;

/// <summary>设备级连接 / 断开。断开走蓝牙驱动的 IOCTL，连接走 GATT（低功耗）或 RFCOMM（经典）。</summary>
internal static class DeviceLinkService
{
    private const uint IoctlBthDisconnectDevice = 0x0041000C; // CTL_CODE(FILE_DEVICE_BLUETOOTH=0x41, 3, METHOD_BUFFERED, FILE_ANY_ACCESS)
    private static readonly Guid BthPortInterface = new("0850302A-B344-4fda-9BE9-90576B8D46F0");

    private static readonly Dictionary<string, BluetoothLEDevice> BleCache = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsBle(DeviceSnapshot device) =>
        device.Id.StartsWith("BluetoothLE#", StringComparison.OrdinalIgnoreCase);

    public static async Task<(bool Success, string Message)> ConnectAsync(DeviceSnapshot device)
    {
        var address = ParseAddress(device.Address);
        if (address is null) return (false, "无法解析设备地址");

        try
        {
            if (IsBle(device))
            {
                var ble = await BluetoothLEDevice.FromBluetoothAddressAsync(address.Value);
                if (ble is null) return (false, "无法打开设备，可能不在范围内");

                var result = await ble.GetGattServicesAsync();
                if (result.Status != GattCommunicationStatus.Success)
                {
                    ble.Dispose();
                    return (false, $"连接失败：{result.Status}");
                }

                if (BleCache.Remove(device.Id, out var old)) old.Dispose();
                BleCache[device.Id] = ble; // 保持引用，系统才不会因为引用释放而断开
                return (true, "已连接（低功耗链路已建立）");
            }

            var classic = await BluetoothDevice.FromBluetoothAddressAsync(address.Value);
            if (classic is null) return (false, "无法打开设备，可能不在范围内");

            var services = await classic.GetRfcommServicesAsync();
            await Task.Delay(1200);
            if (classic.ConnectionStatus == BluetoothConnectionStatus.Connected)
                return (true, "已连接（经典蓝牙链路已建立）");

            return services.Error == BluetoothError.Success
                ? (false, "系统未建立链路：经典蓝牙音频设备的连接由设备端和系统控制，Windows 没有提供手动连接接口")
                : (false, $"连接未成功：{services.Error}");
        }
        catch (Exception ex)
        {
            Logger.Error("设备连接失败", ex);
            return (false, "连接失败：" + ex.Message);
        }
    }

    public static (bool Success, string Message) Disconnect(DeviceSnapshot device)
    {
        var address = ParseAddress(device.Address);
        if (address is null) return (false, "无法解析设备地址");

        if (BleCache.Remove(device.Id, out var ble)) ble.Dispose();
        var target = address.Value;

        try
        {
            using var handle = OpenRadioHandle();
            if (handle.IsInvalid) return (false, "无法打开蓝牙适配器（需要蓝牙适配器在位）");

            var ok = DeviceIoControl(handle, IoctlBthDisconnectDevice, ref target, sizeof(ulong),
                IntPtr.Zero, 0, out _, IntPtr.Zero);

            return ok
                ? (true, "已请求断开，链路将在数秒内释放")
                : (false, "断开失败：" + Marshal.GetLastWin32Error());
        }
        catch (Exception ex)
        {
            Logger.Error("设备断开失败", ex);
            return (false, "断开失败：" + ex.Message);
        }
    }

    private static ulong? ParseAddress(string text)
    {
        var digits = text.Replace(":", "").Replace("-", "").Trim();
        if (digits.Length != 12) return null;
        return ulong.TryParse(digits, System.Globalization.NumberStyles.HexNumber, null, out var value) ? value : null;
    }

    private static SafeFileHandle OpenRadioHandle()
    {
        var interfaceClass = BthPortInterface;
        var info = SetupDiGetClassDevs(ref interfaceClass, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (info == IntPtr.Zero || info == new IntPtr(-1)) return new SafeFileHandle(IntPtr.Zero, true);

        try
        {
            var data = new SpDeviceInterfaceData { Size = (uint)Marshal.SizeOf<SpDeviceInterfaceData>() };
            if (!SetupDiEnumDeviceInterfaces(info, IntPtr.Zero, ref interfaceClass, 0, ref data))
                return new SafeFileHandle(IntPtr.Zero, true);

            SetupDiGetDeviceInterfaceDetail(info, ref data, IntPtr.Zero, 0, out var required, IntPtr.Zero);
            if (required == 0) return new SafeFileHandle(IntPtr.Zero, true);

            var buffer = Marshal.AllocHGlobal((int)required);
            try
            {
                Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6); // cbSize
                if (!SetupDiGetDeviceInterfaceDetail(info, ref data, buffer, required, out _, IntPtr.Zero))
                    return new SafeFileHandle(IntPtr.Zero, true);

                var path = Marshal.PtrToStringUni(buffer + 4);
                if (string.IsNullOrEmpty(path)) return new SafeFileHandle(IntPtr.Zero, true);
                return CreateFile(path, GenericRead | GenericWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(info);
        }
    }

    private const uint DigcfPresent = 0x2;
    private const uint DigcfDeviceInterface = 0x10;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareReadWrite = 0x3;
    private const uint OpenExisting = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public uint Size;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData,
        ref Guid interfaceClassGuid, uint memberIndex, ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SpDeviceInterfaceData deviceInterfaceData,
        IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, ref ulong inBuffer,
        uint inBufferSize, IntPtr outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);
}
