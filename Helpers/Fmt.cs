using System.Globalization;

namespace PcVerim.Helpers;

public static class Fmt
{
    private static readonly CultureInfo Tr = new("tr-TR");

    public static string Size(long bytes)
    {
        if (bytes < 0) return "–";
        double b = bytes;
        const double KB = 1024, MB = KB * 1024, GB = MB * 1024, TB = GB * 1024;
        if (b < KB) return $"{bytes} B";
        if (b < MB) return (b / KB).ToString("0", Tr) + " KB";
        if (b < GB) return (b / MB).ToString("0", Tr) + " MB";
        if (b < TB) return (b / GB).ToString(b / GB < 100 ? "0.0" : "0", Tr) + " GB";
        return (b / TB).ToString("0.00", Tr) + " TB";
    }

    public static string Pct(double value) => "%" + value.ToString("0", Tr);

    public static string Date(DateTime? date) => date?.ToString("d MMM yyyy", Tr) ?? "–";

    public static string Ago(DateTime? when)
    {
        if (when is null) return "–";
        var days = (DateTime.Now - when.Value).TotalDays;
        if (days < 1) return "bugün";
        if (days < 2) return "dün";
        if (days < 30) return $"{(int)days} gün önce";
        if (days < 365) return $"{(int)(days / 30)} ay önce";
        int years = (int)(days / 365);
        int months = (int)((days - years * 365) / 30);
        return months > 0 ? $"{years} yıl {months} ay önce" : $"{years} yıl önce";
    }

    public static string Span(TimeSpan t)
    {
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays} gün {t.Hours} saat";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} saat {t.Minutes} dk";
        return $"{Math.Max(1, t.Minutes)} dk";
    }

    public static string Number(long n) => n.ToString("N0", Tr);
}
