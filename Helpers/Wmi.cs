using System.Management;

namespace PcVerim.Helpers;

public static class Wmi
{
    public static List<Dictionary<string, object?>> Query(string wql, string scope = @"root\cimv2")
    {
        var list = new List<Dictionary<string, object?>>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, wql);
            using var results = searcher.Get();
            foreach (ManagementBaseObject mo in results)
            {
                using (mo)
                {
                    var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in mo.Properties) row[p.Name] = p.Value;
                    list.Add(row);
                }
            }
        }
        catch
        {
            // WMI bazen yetki ya da sağlayıcı yüzünden cevap vermez; boş liste dönmek yeterli.
        }
        return list;
    }

    public static string? S(this Dictionary<string, object?> row, string key) =>
        row.TryGetValue(key, out var v) && v != null ? v.ToString()?.Trim() : null;

    public static long L(this Dictionary<string, object?> row, string key)
    {
        if (!row.TryGetValue(key, out var v) || v == null) return 0;
        try { return Convert.ToInt64(v); } catch { return 0; }
    }

    public static DateTime? Dt(this Dictionary<string, object?> row, string key)
    {
        var s = row.S(key);
        if (string.IsNullOrEmpty(s)) return null;
        try { return ManagementDateTimeConverter.ToDateTime(s); } catch { return null; }
    }
}
