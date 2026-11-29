using PcVerim.Helpers;

namespace PcVerim.Services;

public sealed record DriverRow(string Device, string Class, string Provider, string Version, DateTime? Date)
{
    public string DateText => Fmt.Date(Date);
    public string AgeText => Fmt.Ago(Date);
    public double AgeDays => Date is null ? 0 : (DateTime.Now - Date.Value).TotalDays;
    public bool IsMicrosoft => Provider.Equals("Microsoft", StringComparison.OrdinalIgnoreCase);
}

public sealed record ProblemDevice(string Name, string Class, int Code)
{
    public string Explanation => DriverService.ExplainProblem(this);
}

public sealed record WuDriverUpdate(string Title, string Provider, string Class, DateTime? Date)
{
    public string DateText => Fmt.Date(Date);
}

public static class DriverService
{
    public static List<DriverRow> LoadDrivers()
    {
        var rows = Wmi.Query("SELECT DeviceName, DeviceClass, DriverProviderName, DriverVersion, DriverDate FROM Win32_PnPSignedDriver");
        return rows
            .Where(r => !string.IsNullOrWhiteSpace(r.S("DeviceName")))
            .Select(r => new DriverRow(r.S("DeviceName")!, r.S("DeviceClass") ?? "", r.S("DriverProviderName") ?? "",
                r.S("DriverVersion") ?? "", RealDate(r.Dt("DriverDate"))))
            .GroupBy(d => d.Device + "|" + d.Version)
            .Select(g => g.First())
            .OrderBy(d => d.Date ?? DateTime.MaxValue)
            .ToList();
    }

    // Intel yonga seti INF'leri gibi bazı sürücüler tarih alanına 18.07.1968 gibi yer tutucu yazar; bunlar gerçek tarih değil.
    private static DateTime? RealDate(DateTime? d) => d is { Year: >= 1995 } ? d : null;

    public static List<ProblemDevice> LoadProblems() =>
        Wmi.Query("SELECT Name, PNPClass, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0")
            .Select(r => new ProblemDevice(r.S("Name") ?? "Bilinmeyen aygıt", r.S("PNPClass") ?? "", (int)r.L("ConfigManagerErrorCode")))
            .Where(p => p.Code is not 22 and not 45) // 22: kullanıcı kapatmış, 45: takılı değil
            .ToList();

    public static string ExplainProblem(ProblemDevice d)
    {
        if (d.Class.Equals("Firmware", StringComparison.OrdinalIgnoreCase) ||
            d.Name.Contains("UEFI", StringComparison.OrdinalIgnoreCase) ||
            d.Name.Contains("Firmware", StringComparison.OrdinalIgnoreCase))
        {
            return "Bu, BIOS/UEFI güncellemesi için kullanılan aygıt. Genelde yarım kalan ya da başarısız bir BIOS güncellemesinden sonra görülür. " +
                   "Üreticinin destek sayfasından ya da MyASUS/üretici aracından güncel BIOS'u kontrol et.";
        }
        return d.Code switch
        {
            1 => "Aygıt doğru yapılandırılmamış.",
            3 => "Sürücü bozuk olabilir.",
            10 => "Aygıt başlatılamıyor. Sürücüyü güncellemek ya da yeniden kurmak genelde çözer.",
            12 => "Aygıt için yeterli kaynak bulunamıyor.",
            14 => "Değişikliğin uygulanması için yeniden başlatma gerekiyor.",
            18 => "Sürücünün yeniden yüklenmesi gerekiyor.",
            19 => "Kayıt defterindeki aygıt bilgisi bozuk.",
            24 => "Aygıt takılı değil ya da sürücüsü eksik.",
            28 => "Sürücü yüklü değil.",
            31 => "Windows bu aygıtın sürücüsünü yükleyemedi.",
            32 => "Sürücü hizmeti devre dışı.",
            39 => "Sürücü bozuk ya da eksik.",
            43 => "Windows aygıtı bir sorun bildirdiği için durdurdu.",
            52 => "Sürücünün dijital imzası doğrulanamadı.",
            _ => $"Aygıt Yöneticisi hata kodu {d.Code}."
        };
    }

    /// <summary>Windows Update'te bekleyen sürücü güncellemelerini arar. 1-2 dakika sürebilir.</summary>
    public static List<WuDriverUpdate> SearchWindowsUpdate()
    {
        var type = Type.GetTypeFromProgID("Microsoft.Update.Session")
                   ?? throw new InvalidOperationException("Windows Update bileşenine ulaşılamadı.");
        dynamic session = Activator.CreateInstance(type)!;
        session.ClientApplicationID = "PC Verim";
        dynamic searcher = session.CreateUpdateSearcher();
        dynamic result = searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=0");
        dynamic updates = result.Updates;
        int count = updates.Count;

        var list = new List<WuDriverUpdate>();
        for (int i = 0; i < count; i++)
        {
            dynamic u = At(updates, i);
            string title = u.Title;
            string provider = "", cls = "";
            DateTime? date = null;
            try { provider = (string)u.DriverProvider ?? ""; } catch { }
            try { cls = (string)u.DriverClass ?? ""; } catch { }
            try { date = (DateTime)u.DriverVerDate; } catch { }
            list.Add(new WuDriverUpdate(title, provider, cls, date));
        }
        return list;
    }

    private static dynamic At(dynamic collection, int index)
    {
        try { return collection[index]; }
        catch { return collection.Item(index); }
    }

    /// <summary>NVIDIA'nın 32.0.15.6607 biçimini bilinen 566.07 biçimine çevirir.</summary>
    public static string FriendlyVersion(string gpuName, string version)
    {
        if (gpuName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
        {
            var p = version.Split('.');
            if (p.Length == 4)
            {
                var digits = p[2] + p[3].PadLeft(4, '0');
                if (digits.Length >= 5)
                {
                    digits = digits[^5..];
                    return $"{digits[..3]}.{digits[3..]}";
                }
            }
        }
        return version;
    }

    public static string? VendorUrl(string gpuName)
    {
        if (gpuName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return "https://www.nvidia.com/Download/index.aspx?lang=tr";
        if (gpuName.Contains("Intel", StringComparison.OrdinalIgnoreCase)) return "https://www.intel.com/content/www/us/en/support/detect.html";
        if (gpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase) || gpuName.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
            return "https://www.amd.com/en/support/download/drivers.html";
        return null;
    }
}
