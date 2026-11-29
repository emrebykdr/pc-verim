using System.Runtime.InteropServices;
using PcVerim.Helpers;

namespace PcVerim.Services;

public sealed class LiveStats
{
    private long _idle, _kernel, _user;
    private bool _hasPrevious;

    /// <summary>Son çağrıdan bu yana toplam işlemci kullanımı (%).</summary>
    public double Cpu()
    {
        if (!Native.GetSystemTimes(out var idle, out var kernel, out var user)) return 0;
        double result = 0;
        if (_hasPrevious)
        {
            long dIdle = idle - _idle, total = (kernel - _kernel) + (user - _user);
            if (total > 0) result = Math.Clamp((total - dIdle) * 100.0 / total, 0, 100);
        }
        _idle = idle; _kernel = kernel; _user = user; _hasPrevious = true;
        return result;
    }

    public static (long Total, long Available, int LoadPercent) Memory()
    {
        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        if (!Native.GlobalMemoryStatusEx(ref m)) return (0, 0, 0);
        return ((long)m.ullTotalPhys, (long)m.ullAvailPhys, (int)m.dwMemoryLoad);
    }

    public static (bool OnAc, int? BatteryPercent) Power()
    {
        if (!Native.GetSystemPowerStatus(out var ps)) return (true, null);
        bool hasBattery = ps.BatteryFlag != 255 && (ps.BatteryFlag & 128) == 0;
        return (ps.ACLineStatus == 1, hasBattery && ps.BatteryLifePercent <= 100 ? ps.BatteryLifePercent : null);
    }
}
