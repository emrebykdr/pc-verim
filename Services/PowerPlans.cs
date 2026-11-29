using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using PcVerim.Helpers;

namespace PcVerim.Services;

public static class PowerPlans
{
    private const uint AccessScheme = 16;

    public static List<PowerScheme> List()
    {
        var list = new List<PowerScheme>();
        for (uint i = 0; i < 64; i++)
        {
            var buffer = new byte[16];
            uint size = 16;
            if (Native.PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, i, buffer, ref size) != 0) break;
            var id = new Guid(buffer);
            list.Add(new PowerScheme(id, Name(id)));
        }
        return list;
    }

    public static string Name(Guid id)
    {
        try
        {
            uint size = 0;
            Native.PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, null, ref size);
            if (size == 0) return id.ToString();
            var buffer = new byte[size];
            if (Native.PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, buffer, ref size) != 0)
                return id.ToString();
            return Encoding.Unicode.GetString(buffer).TrimEnd('\0');
        }
        catch
        {
            return id.ToString();
        }
    }

    public static Guid? Active()
    {
        if (Native.PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0) return null;
        try { return Marshal.PtrToStructure<Guid>(ptr); }
        finally { Native.LocalFree(ptr); }
    }

    public static bool SetActive(Guid id) => Native.PowerSetActiveScheme(IntPtr.Zero, ref id) == 0;

    public static bool IsQuiet(string name) =>
        Regex.IsMatch(name, @"silent|sessiz|quiet|power saver|güç tasarruf|\beco\b|battery saver", RegexOptions.IgnoreCase);

    public static bool IsFast(string name) =>
        Regex.IsMatch(name, @"turbo|performance|performans|ultimate|yüksek|high", RegexOptions.IgnoreCase);
}
