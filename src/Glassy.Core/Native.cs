using System.Runtime.InteropServices;
using System.Text;

namespace Glassy.Core;

internal static class Native
{
    // ---- ntdll ----
    [DllImport("ntdll.dll")]
    public static extern int NtQuerySystemInformation(int infoClass, IntPtr buf, int len, out int returned);
    public const int SystemProcessInformation = 5, SystemProcessorPerformanceInformation = 8;
    public const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);

    /// <summary>SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION: 48 bytes on x64. Kernel time includes idle time.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ProcPerf { public long Idle, Kernel, User, Dpc, Interrupt; public uint InterruptCount; }

    // ---- kernel32 ----
    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx s);

    // ---- volumes ----
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern uint GetDriveTypeW(string root);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool GetDiskFreeSpaceExW(string dir, out ulong available, out ulong total, out ulong free);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool GetVolumeInformationW(string root, StringBuilder name, uint nameSize, out uint serial, out uint maxComponent, out uint flags, StringBuilder fs, uint fsSize);
    [DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);
    public const uint SEM_FAILCRITICALERRORS = 1, FILE_READ_ONLY_VOLUME = 0x00080000;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetSystemCpuSetInformation(IntPtr buf, uint len, out uint returned, IntPtr process, uint flags);

    // ---- powrprof (battery) ----
    /// <summary>SYSTEM_BATTERY_STATE. Capacities and Rate are in mWh/mW; EstimatedTime (seconds) is filled by
    /// Windows only while discharging - there is no OS-provided time-to-full, so charging estimates it from Rate.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SystemBatteryState
    {
        public byte AcOnLine, BatteryPresent, Charging, Discharging;
        public byte Spare1_0, Spare1_1, Spare1_2, Spare1_3;
        public uint MaxCapacity, RemainingCapacity, Rate, EstimatedTime, DefaultAlert1, DefaultAlert2;
    }
    public const int SystemBatteryStateLevel = 5;
    [DllImport("powrprof.dll")]
    public static extern int CallNtPowerInformation(int level, IntPtr inBuf, uint inLen, ref SystemBatteryState outBuf, uint outLen);

    // ---- NVML (ships with the NVIDIA driver) ----
    [StructLayout(LayoutKind.Sequential)] public struct NvmlUtil { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] public struct NvmlMem { public ulong Total, Free, Used; }
    [DllImport("nvml.dll")] public static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] public static extern int nvmlShutdown();
    [DllImport("nvml.dll")] public static extern int nvmlDeviceGetCount_v2(out uint count);
    /// <summary>nvmlPciInfo_t: busIdLegacy[16], domain, bus, device, pciDeviceId (device id high, vendor id low), then fields not used here.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 68)] public struct NvmlPci { [FieldOffset(20)] public uint Bus; [FieldOffset(24)] public uint Device; [FieldOffset(28)] public uint PciDeviceId; }
    [DllImport("nvml.dll")] public static extern int nvmlDeviceGetPciInfo_v3(IntPtr dev, out NvmlPci pci);
    [DllImport("nvml.dll")] public static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr dev);
    [DllImport("nvml.dll")] public static extern int nvmlDeviceGetUtilizationRates(IntPtr dev, out NvmlUtil u);
    [DllImport("nvml.dll")] public static extern int nvmlDeviceGetMemoryInfo(IntPtr dev, out NvmlMem m);
    [DllImport("nvml.dll")] public static extern int nvmlDeviceGetEncoderUtilization(IntPtr dev, out uint util, out uint periodUs);
    [DllImport("nvml.dll")] public static extern int nvmlDeviceGetDecoderUtilization(IntPtr dev, out uint util, out uint periodUs);
    [DllImport("nvml.dll")] public static extern int nvmlDeviceGetPowerUsage(IntPtr dev, out uint milliwatts);
    [DllImport("nvml.dll")] public static extern int nvmlDeviceGetClockInfo(IntPtr dev, uint clockType, out uint mhz);
    [DllImport("nvml.dll", CharSet = CharSet.Ansi)] public static extern int nvmlDeviceGetName(IntPtr dev, StringBuilder name, uint len);

    // ---- gdi32 (display adapters, as the kernel knows them: LUID, PCI ids and address, memory) ----
    [StructLayout(LayoutKind.Sequential)] struct KmtEnum { public uint Count; public IntPtr Adapters; }
    [StructLayout(LayoutKind.Sequential)] struct KmtAdapter { public uint Handle; public uint LuidLow; public int LuidHigh; public uint Sources; public int Precise; }
    [StructLayout(LayoutKind.Sequential)] struct KmtQuery { public uint Handle; public int Type; public IntPtr Data; public uint Size; }
    [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref KmtEnum e);
    [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref KmtQuery q);
    [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref uint handle);
    /// <summary>Luid is spelled the way the GPU performance counters spell it in instance names.</summary>
    public readonly record struct DisplayAdapter(string Luid, string Name, uint Vendor, uint Device, uint Bus, uint Slot, ulong DedicatedBytes, ulong SharedBytes);

    /// <summary>Every adapter that renders in hardware. Leaves out the Basic Render Driver and indirect displays (RDP, USB and
    /// virtual monitors), which report the vendor and device id of the card that draws for them.</summary>
    public static unsafe List<DisplayAdapter> DisplayAdapters()
    {
        const int SegmentSize = 3, Address = 6, RegistryInfo = 8, AdapterType = 15, DeviceIds = 31;   // KMTQUERYADAPTERINFOTYPE
        const uint Render = 1, Software = 4, Indirect = 64;                                            // D3DKMT_ADAPTERTYPE
        var found = new List<DisplayAdapter>(); var e = new KmtEnum();
        if (D3DKMTEnumAdapters2(ref e) != 0 || e.Count == 0) return found;   // the first call only gives the most there can be
        var list = new KmtAdapter[e.Count];
        fixed (KmtAdapter* p = list) { e.Adapters = (IntPtr)p; if (D3DKMTEnumAdapters2(ref e) != 0) return found; }
        for (int i = 0; i < e.Count; i++)
        {
            var a = list[i];
            byte[] Ask(int type, int size)
            {
                var b = new byte[size];
                fixed (byte* p = b) { var q = new KmtQuery { Handle = a.Handle, Type = type, Data = (IntPtr)p, Size = (uint)size }; return D3DKMTQueryAdapterInfo(ref q) == 0 ? b : null; }
            }
            if (Ask(AdapterType, 4) is { } t && (BitConverter.ToUInt32(t) & (Render | Software | Indirect)) == Render && Ask(DeviceIds, 28) is { } id)
            {
                var at = Ask(Address, 12); var mem = Ask(SegmentSize, 24); var reg = Ask(RegistryInfo, 260 * 2 * 4);
                string name = reg == null ? "" : Encoding.Unicode.GetString(reg, 0, 260 * 2).Split('\0')[0];
                found.Add(new DisplayAdapter($"luid_0x{a.LuidHigh:X8}_0x{a.LuidLow:X8}", name == "" ? "GPU" : name, BitConverter.ToUInt32(id, 4), BitConverter.ToUInt32(id, 8),
                    at == null ? uint.MaxValue : BitConverter.ToUInt32(at), at == null ? 0 : BitConverter.ToUInt32(at, 4), mem == null ? 0 : BitConverter.ToUInt64(mem), mem == null ? 0 : BitConverter.ToUInt64(mem, 16)));
            }
            D3DKMTCloseAdapter(ref a.Handle);
        }
        return found;
    }

    // ---- PDH ----
    [StructLayout(LayoutKind.Sequential)] public struct PdhDouble { public uint Status; public double Value; }
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] public static extern uint PdhOpenQueryW(string src, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] public static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] public static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] public static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhDouble value);
    [DllImport("pdh.dll")] public static extern uint PdhCloseQuery(IntPtr query);
    [DllImport("pdh.dll")] public static extern uint PdhRemoveCounter(IntPtr counter);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] public static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, ref uint itemCount, IntPtr items);
    /// <summary>PDH_FMT_COUNTERVALUE_ITEM_W: instance name pointer (into the same buffer) + the formatted value.</summary>
    [StructLayout(LayoutKind.Sequential)] public struct PdhItem { public IntPtr Name; public PdhDouble Value; }
    public const uint PDH_FMT_DOUBLE = 0x200, PDH_MORE_DATA = 0x800007D2, PDH_CSTATUS_NEW_DATA = 1;
}
