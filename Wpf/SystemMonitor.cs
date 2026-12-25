using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace DesktopWidget;

// Счётчики Windows читаются только пока открыт монитор.
internal sealed class SystemMonitor : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryInfo
    {
        public uint Size, Load;
        public ulong Total, Available, Swap, FreeSwap, Virtual, FreeVirtual, Extended;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PowerInfo
    {
        public byte Ac, Flag, Percent, Saver;
        public uint Remaining, Full;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CounterItem
    {
        public IntPtr Name;
        public uint Status;
        public double Value;
    }

    [DllImport("kernel32")] static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref MemoryInfo info);
    [DllImport("kernel32")] static extern bool GetSystemPowerStatus(out PowerInfo power);
    [DllImport("pdh.dll")] static extern uint PdhOpenQueryW(IntPtr source, UIntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint PdhAddEnglishCounterW(IntPtr query, string path, UIntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format,
        ref uint bytes, out uint count, IntPtr buffer);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);

    ulong lastTotal, lastIdle;
    IntPtr query, counter;

    double? Cpu()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        ulong total = kernel + user;
        double? value = lastTotal == 0 || lastTotal >= total ? null :
            100 - 100d * (idle - lastIdle) / (total - lastTotal);
        lastTotal = total;
        lastIdle = idle;
        return value;
    }

    double? Gpu()
    {
        const uint asDouble = 0x200;
        if (query == IntPtr.Zero)
        {
            if (PdhOpenQueryW(IntPtr.Zero, UIntPtr.Zero, out query) != 0) return null;
            if (PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", UIntPtr.Zero, out counter) != 0)
                return null;
        }
        if (counter == IntPtr.Zero || PdhCollectQueryData(query) != 0) return null;
        uint bytes = 0;
        PdhGetFormattedCounterArrayW(counter, asDouble, ref bytes, out _, IntPtr.Zero);
        if (bytes == 0 || bytes > 16_777_216) return null;
        var buffer = Marshal.AllocHGlobal((int)bytes);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, asDouble, ref bytes, out var count, buffer) != 0)
                return null;
            double? sum = null;
            int stride = Marshal.SizeOf<CounterItem>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<CounterItem>(buffer + i * stride);
                if (item.Status <= 1 && Marshal.PtrToStringUni(item.Name)?.Contains("engtype_3D") == true)
                    sum = (sum ?? 0) + item.Value;
            }
            return sum;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    double? Read(string key)
    {
        switch (key)
        {
            case "cpu": return Cpu();
            case "gpu": return Gpu();
            case "ram":
                var memory = new MemoryInfo { Size = (uint)Marshal.SizeOf<MemoryInfo>() };
                return GlobalMemoryStatusEx(ref memory) ? memory.Load : null;
            case "battery":
                return GetSystemPowerStatus(out var power) && power.Flag != 128 && power.Percent <= 100
                    ? power.Percent : null;
            case "disk":
                var disk = new DriveInfo("C");
                return 100d * (disk.TotalSize - disk.TotalFreeSpace) / disk.TotalSize;
            default: return null;
        }
    }

    public Dictionary<string,double?> Sample(string[] keys) => keys.ToDictionary(key => key, key =>
    {
        try { return Read(key) is double value && double.IsFinite(value) ? (double?)Math.Clamp(value, 0, 100) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException
            or EntryPointNotFoundException) { return null; }
    });

    public void Dispose()
    {
        if (query != IntPtr.Zero) PdhCloseQuery(query);
        query = counter = IntPtr.Zero;
    }
}
