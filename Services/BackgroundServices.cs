using System.Diagnostics;
using System.Management;
using PcVerim.Helpers;

namespace PcVerim.Services;

public sealed class ServiceItem : ObservableObject
{
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Company { get; init; } = "";
    public bool IsMicrosoft { get; init; }
    public string Advice { get; init; } = "";
    public long Ram { get; init; }
    public string RamText => Ram > 0 ? Fmt.Size(Ram) : "–";

    private string _state = "";
    public string State
    {
        get => _state;
        set { if (Set(ref _state, value)) { Raise(nameof(StateText)); Raise(nameof(IsRunning)); } }
    }

    private string _startMode = "";
    public string StartMode
    {
        get => _startMode;
        set { if (Set(ref _startMode, value)) Raise(nameof(StartModeText)); }
    }

    public bool IsRunning => _state == "Running";

    public string StateText => _state switch
    {
        "Running" => "Çalışıyor",
        "Stopped" => "Durdu",
        "Start Pending" => "Başlıyor",
        "Stop Pending" => "Duruyor",
        _ => _state
    };

    public string StartModeText => _startMode switch
    {
        "Auto" => "Otomatik",
        "Manual" => "Elle",
        "Disabled" => "Devre dışı",
        _ => _startMode
    };

    public string Subtitle => string.IsNullOrEmpty(Company) ? Name : $"{Name}  ·  {Company}";
}

public static class BackgroundServices
{
    public static List<ServiceItem> Load(bool includeMicrosoft)
    {
        var list = new List<ServiceItem>();
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var r in Wmi.Query("SELECT Name, DisplayName, State, StartMode, PathName, ProcessId FROM Win32_Service"))
        {
            string startMode = r.S("StartMode") ?? "";
            string state = r.S("State") ?? "";
            if (startMode != "Auto" && state != "Running") continue;

            string exe = CommandLine.Exe(r.S("PathName") ?? "");
            string company = "";
            try
            {
                if (File.Exists(exe)) company = FileVersionInfo.GetVersionInfo(exe).CompanyName?.Trim() ?? "";
            }
            catch { }

            bool microsoft = company.Length > 0
                ? company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)
                : exe.Length == 0 || exe.StartsWith(winDir, StringComparison.OrdinalIgnoreCase);
            if (microsoft && !includeMicrosoft) continue;

            long ram = 0;
            int pid = (int)r.L("ProcessId");
            if (pid > 0 && !exe.EndsWith("svchost.exe", StringComparison.OrdinalIgnoreCase))
            {
                try { using var p = Process.GetProcessById(pid); ram = p.WorkingSet64; } catch { }
            }

            var name = r.S("Name") ?? "";
            var display = r.S("DisplayName") ?? name;
            list.Add(new ServiceItem
            {
                Name = name,
                DisplayName = display,
                Company = company,
                IsMicrosoft = microsoft,
                Advice = microsoft ? "Windows'un parçası. Dokunma." : ServiceAdvice.For(name, display),
                Ram = ram,
                State = state,
                StartMode = startMode
            });
        }
        return list.OrderByDescending(s => s.IsRunning).ThenByDescending(s => s.Ram).ThenBy(s => s.DisplayName).ToList();
    }

    public static uint Invoke(string serviceName, string method, params object[] args)
    {
        var escaped = serviceName.Replace("\\", "\\\\").Replace("'", "\\'");
        using var mo = new ManagementObject($"Win32_Service.Name='{escaped}'");
        var result = mo.InvokeMethod(method, args);
        return Convert.ToUInt32(result);
    }

    public static string ErrorText(uint code) => code switch
    {
        0 => "Tamam.",
        2 => "Erişim reddedildi. Yönetici izni gerekiyor.",
        3 => "Bu hizmete bağlı başka hizmetler çalışıyor, önce onlar durmalı.",
        5 => "Hizmet bu komutu şu an kabul etmiyor.",
        7 => "Hizmet zamanında yanıt vermedi.",
        10 => "Hizmet zaten çalışıyor.",
        14 => "Hizmet devre dışı, önce başlangıç türünü değiştir.",
        _ => $"İşlem başarısız oldu (kod {code})."
    };
}

public static class ServiceAdvice
{
    private static bool Any(string s, params string[] keys) => keys.Any(k => s.Contains(k, StringComparison.OrdinalIgnoreCase));

    public static bool IsDevServer(string name, string display) =>
        Any(name + " " + display, "MongoDB", "postgresql", "MySQL", "MariaDB", "MSSQL", "SQL Server (", "Redis",
            "RabbitMQ", "Elasticsearch", "mosquitto", "JTAGServer", "Apache", "Tomcat", "nginx");

    public static string For(string name, string display)
    {
        var s = name + " " + display;
        if (Any(s, "MongoDB")) return "MongoDB veritabanı. Sadece proje çalıştırırken lazım. 'Elle' yaparsan açılışta RAM yemez.";
        if (Any(s, "postgresql")) return "PostgreSQL veritabanı. Sadece proje çalıştırırken lazım. 'Elle' yapılabilir.";
        if (Any(s, "MySQL", "MariaDB")) return "MySQL veritabanı. Sadece proje çalıştırırken lazım. 'Elle' yapılabilir.";
        if (Any(s, "MSSQL", "SQL Server (")) return "SQL Server. Sadece proje çalıştırırken lazım. 'Elle' yapılabilir.";
        if (Any(s, "SQLWriter")) return "SQL Server'ın yedekleme yardımcısı. Hafif bir servis.";
        if (Any(s, "mosquitto")) return "MQTT sunucusu. IoT projesi üzerinde çalışmıyorsan 'Elle' yapılabilir.";
        if (Any(s, "Redis", "RabbitMQ", "Elasticsearch")) return "Geliştirme sunucusu. Kullanmadığın zamanlar için 'Elle' yapılabilir.";
        if (Any(s, "JTAGServer")) return "Quartus'un FPGA kartı programlama servisi. Kart programlamıyorsan 'Elle' yapılabilir.";
        if (Any(s, "GlideX")) return "ASUS GlideX (telefonla ekran paylaşımı). Kullanmıyorsan 'Elle' yap ya da uygulamayı kaldır.";
        if (Any(s, "Aura Wallpaper")) return "Duvar kağıdını RGB ile eşler. Gerek yoksa 'Elle' yapılabilir.";
        if (Any(s, "LightingService")) return "Klavye RGB ışıkları. Işık efektlerini kullanmıyorsan 'Elle' yapılabilir.";
        if (Any(s, "IntelTelemetry", "IntelCollector", "ESRV_SVC", "SystemUsageReport"))
            return "Intel'in kullanım verisi toplayan servisi. Intel Computing Improvement Program kaldırılırsa gider.";
        if (Any(s, "DSAService", "DSAUpdate")) return "Intel sürücü asistanı. Ara sıra sürücü kontrolü için işe yarar.";
        if (Any(s, "PresentMon")) return "Intel'in FPS ölçüm aracı servisi. Kullanmıyorsan 'Elle' yapılabilir.";
        if (Any(s, "ArmouryCrate")) return "Fan ve performans modlarını yönetir. Açık kalsın.";
        if (Any(s, "ASUS", "ROG Live", "GameSDK", "AsusCert")) return "ASUS yazılım servisi. Emin değilsen dokunma.";
        if (Any(s, "NvContainer", "NVDisplay", "NVIDIA")) return "NVIDIA sürücü servisi. Açık kalsın.";
        if (Any(s, "WSLService")) return "WSL ve Docker için gerekli.";
        if (Any(s, "com.docker")) return "Docker. Docker Desktop açılınca kullanılır.";
        if (Any(s, "GoogleUpdater", "edgeupdate", "gupdate")) return "Tarayıcı güncelleyicisi. Güvenlik güncellemeleri için açık kalsın.";
        if (Any(s, "ClickToRunSvc")) return "Office'in çalışma ve güncelleme servisi. Office kullanıyorsan açık kalsın.";
        if (Any(s, "Steam", "EpicOnline", "Rockstar")) return "Oyun başlatıcısı servisi.";
        if (Any(s, "CoworkVMService")) return "Claude masaüstü uygulamasının servisi.";
        return "";
    }
}
