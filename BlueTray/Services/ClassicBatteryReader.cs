using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace BlueTray.Services;

/// <summary>
/// 读取经典蓝牙（HFP 音频）设备的电量。
/// Windows 11 设置页显示的耳机/麦克风电量来自 HFP 电池上报，存放在设备的
/// PnP 属性 {104EA319-6EE2-4701-BD47-8DDBF425BBE5},2（DEVPROP_TYPE_BYTE）上。
/// </summary>
internal static class ClassicBatteryReader
{
    private static readonly Guid BthPropertyGuid = new("104EA319-6EE2-4701-BD47-8DDBF425BBE5");
    private const uint BatteryPid = 2;
    private const uint DevPropTypeByte = 0x11;
    private const uint DevPropTypeUInt16 = 0x12;
    private const uint DevPropTypeUInt32 = 0x3;
    private const string HfpPrefix = @"BTHENUM\{0000111E-";

    /// <summary>返回 地址（12 位十六进制，无冒号）→ 电量。</summary>
    public static Dictionary<string, int> ReadAll()
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (CM_Get_Device_ID_List_SizeW(out var size, null, 0) != 0 || size == 0) return result;

            var buffer = new char[size];
            if (CM_Get_Device_ID_ListW(null, buffer, size, 0) != 0) return result;

            foreach (var instanceId in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!instanceId.StartsWith(HfpPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (CM_Locate_DevNodeW(out var devInst, instanceId, 0) != 0) continue;

                var key = new DevPropKey { FormatId = BthPropertyGuid, PropertyId = BatteryPid };
                var data = new byte[4];
                uint sizeBytes = (uint)data.Length;
                var cr = CM_Get_DevNode_PropertyW(devInst, ref key, out var type, data, ref sizeBytes, 0);
                if (cr != 0) continue;

                var value = type switch
                {
                    DevPropTypeByte when sizeBytes >= 1 => (int)data[0],
                    DevPropTypeUInt16 when sizeBytes >= 2 => (int)BitConverter.ToUInt16(data, 0),
                    DevPropTypeUInt32 when sizeBytes >= 1 => (int)BitConverter.ToUInt32(data, 0),
                    _ => -1
                };
                if (value < 0 || value > 100) continue;

                var match = Regex.Match(instanceId, "([0-9A-F]{12})_[0-9A-Z]+$", RegexOptions.IgnoreCase);
                if (match.Success) result[match.Groups[1].Value] = value;
            }
        }
        catch (Exception ex)
        {
            Logger.Info("经典蓝牙电量读取失败：" + ex.Message);
        }

        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_SizeW(out uint bufferLen, string? filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_ListW(string? filter, char[] buffer, uint bufferLen, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DevPropKey propertyKey,
        out uint propertyType, byte[] propertyBuffer, ref uint propertyBufferSize, uint flags);
}
