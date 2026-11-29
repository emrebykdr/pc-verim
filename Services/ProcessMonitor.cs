using System.Diagnostics;
using System.Text;
using PcVerim.Helpers;

namespace PcVerim.Services;

public sealed record ProcSample(string Name, int Count, double Cpu, long Ram, string? Path, string? Description);

public sealed class ProcGroup(string key) : ObservableObject
{
    public string Key { get; } = key;
    public string Hint { get; } = ProcessCatalog.Hint(key);
    public bool Protected { get; } = ProcessCatalog.IsProtected(key);
    public string ExeName => Key + ".exe";

    private string _title = key;
    public string Title { get => _title; private set => Set(ref _title, value); }

    private string? _path;
    public string? Path { get => _path; private set => Set(ref _path, value); }

    private int _count;
    public int Count { get => _count; private set { if (Set(ref _count, value)) Raise(nameof(CountText)); } }

    private double _cpu;
    public double Cpu { get => _cpu; private set { if (Set(ref _cpu, value)) Raise(nameof(CpuText)); } }

    private long _ram;
    public long Ram { get => _ram; private set { if (Set(ref _ram, value)) Raise(nameof(RamText)); } }

    public string CpuText => _cpu < 0.1 ? "0" : "%" + _cpu.ToString(_cpu < 10 ? "0.0" : "0");
    public string RamText => Fmt.Size(_ram);
    public string CountText => _count > 1 ? _count.ToString() : "1";

    public void Update(ProcSample s)
    {
        Title = ProcessCatalog.Title(s.Name, s.Description);
        Path = s.Path;
        Count = s.Count;
        Cpu = Math.Round(s.Cpu, 1);
        Ram = s.Ram;
    }
}

public sealed class ProcessMonitor
{
    private readonly Dictionary<int, (TimeSpan Cpu, long Stamp)> _previous = new();
    private readonly Dictionary<string, (string? Path, string? Desc)> _meta = new(StringComparer.OrdinalIgnoreCase);

    public int LastTotal { get; private set; }

    public List<ProcSample> Take()
    {
        long now = Stopwatch.GetTimestamp();
        int cores = Environment.ProcessorCount;
        var groups = new Dictionary<string, (int Count, double Cpu, long Ram, int Pid)>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<int>();

        var processes = Process.GetProcesses();
        LastTotal = processes.Length;
        foreach (var p in processes)
        {
            try
            {
                int pid = p.Id;
                if (pid == 0) continue; // Idle
                string name = p.ProcessName;
                long ram = 0;
                try { ram = p.WorkingSet64; } catch { }

                double cpu = 0;
                try
                {
                    var t = p.TotalProcessorTime;
                    if (_previous.TryGetValue(pid, out var prev))
                    {
                        double ms = Stopwatch.GetElapsedTime(prev.Stamp, now).TotalMilliseconds;
                        if (ms > 0) cpu = Math.Max(0, (t - prev.Cpu).TotalMilliseconds / (ms * cores) * 100);
                    }
                    _previous[pid] = (t, now);
                }
                catch
                {
                    // korumalı işlemlerin süresi okunamaz
                }

                seen.Add(pid);
                groups.TryGetValue(name, out var g);
                groups[name] = (g.Count + 1, g.Cpu + cpu, g.Ram + ram, g.Pid == 0 ? pid : g.Pid);
            }
            catch { }
            finally
            {
                p.Dispose();
            }
        }

        foreach (var pid in _previous.Keys.Where(k => !seen.Contains(k)).ToList())
            _previous.Remove(pid);

        var list = new List<ProcSample>(groups.Count);
        foreach (var (name, g) in groups)
        {
            if (!_meta.TryGetValue(name, out var meta) || meta.Path == null)
            {
                meta = ReadMeta(g.Pid);
                _meta[name] = meta;
            }
            list.Add(new ProcSample(name, g.Count, Math.Min(100, g.Cpu), g.Ram, meta.Path, meta.Desc));
        }
        return list;
    }

    private static (string? Path, string? Desc) ReadMeta(int pid)
    {
        var path = ProcessPath(pid);
        string? desc = null;
        if (path != null)
        {
            try { desc = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); } catch { }
        }
        return (path, string.IsNullOrWhiteSpace(desc) ? null : desc);
    }

    public static string? ProcessPath(int pid)
    {
        var handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return Native.QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    /// <summary>CPU ölçmeden, isim başına toplam RAM.</summary>
    public static List<(string Name, long Ram, int Count)> RamByName()
    {
        var d = new Dictionary<string, (long Ram, int Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var n = p.ProcessName;
                long r = 0;
                try { r = p.WorkingSet64; } catch { }
                d.TryGetValue(n, out var a);
                d[n] = (a.Ram + r, a.Count + 1);
            }
            catch { }
            finally { p.Dispose(); }
        }
        return d.Select(kv => (kv.Key, kv.Value.Ram, kv.Value.Count)).OrderByDescending(x => x.Ram).ToList();
    }

    public static (int Killed, int Failed) KillAll(string name)
    {
        int ok = 0, fail = 0;
        foreach (var p in Process.GetProcessesByName(name))
        {
            using (p)
            {
                try { p.Kill(); ok++; } catch { fail++; }
            }
        }
        return (ok, fail);
    }
}

public static class ProcessCatalog
{
    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "LsaIso", "svchost",
        "dwm", "Memory Compression", "MsMpEng", "MpDefenderCoreService", "NisSrv", "SecurityHealthService",
        "fontdrvhost", "sihost", "ctfmon", "explorer", "spoolsv", "audiodg", "WUDFHost", "dllhost",
        "RuntimeBroker", "StartMenuExperienceHost", "SearchHost", "TextInputHost", "ShellExperienceHost",
        "conhost", "PcVerim", "Secure System", "vmcompute", "wlanext", "smartscreen"
    };

    private static readonly Dictionary<string, string> Titles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = "Google Chrome", ["msedge"] = "Microsoft Edge", ["opera"] = "Opera", ["firefox"] = "Firefox",
        ["claude"] = "Claude", ["wps"] = "WPS Office", ["vmmemWSL"] = "WSL / Docker sanal makinesi",
        ["vmmem"] = "Sanal makine (WSL/Hyper-V)", ["Memory Compression"] = "Bellek sıkıştırma",
        ["svchost"] = "Windows hizmetleri", ["MsMpEng"] = "Microsoft Defender", ["explorer"] = "Windows Gezgini",
        ["Code"] = "Visual Studio Code", ["devenv"] = "Visual Studio", ["studio64"] = "Android Studio",
        ["qemu-system-x86_64"] = "Android emülatörü", ["node"] = "Node.js", ["python"] = "Python",
        ["steamwebhelper"] = "Steam", ["mongod"] = "MongoDB", ["postgres"] = "PostgreSQL",
        ["com.docker.backend"] = "Docker Desktop (arka uç)", ["msedgewebview2"] = "Edge WebView2",
        ["Telegram"] = "Telegram", ["Discord"] = "Discord", ["Spotify"] = "Spotify",
    };

    private static readonly Dictionary<string, string> Hints = new(StringComparer.OrdinalIgnoreCase)
    {
        ["vmmemWSL"] = "WSL ve Docker'ın sanal makinesi. Kullanmıyorsan üstteki 'WSL'yi kapat' ile RAM'i geri al.",
        ["vmmem"] = "WSL ya da Hyper-V sanal makinesi.",
        ["Memory Compression"] = "Windows RAM dolunca belleği sıkıştırır. Normal, kapatılamaz.",
        ["MsMpEng"] = "Antivirüs. Tarama sırasında CPU kullanması normal.",
        ["svchost"] = "Windows hizmetlerini çalıştırır. Dokunma.",
        ["chrome"] = "Her sekme ve eklenti ayrı işlem açar. Sekme sayısını azaltmak RAM'i düşürür.",
        ["msedge"] = "Edge açık değilse bile başlangıç ayarı yüzünden arka planda çalışıyor olabilir.",
        ["msedgewebview2"] = "Başka uygulamaların içinde kullanılan tarayıcı bileşeni.",
        ["explorer"] = "Gezgin ve görev çubuğu.",
        ["dwm"] = "Pencereleri ekrana çizen Windows bileşeni.",
        ["SearchHost"] = "Başlat menüsü araması.",
        ["PhoneExperienceHost"] = "Telefon Bağlantısı uygulaması. Kullanmıyorsan ayarlardan kapatılabilir.",
        ["Widgets"] = "Pencere öğeleri. Kullanmıyorsan görev çubuğu ayarlarından kapat.",
        ["com.docker.backend"] = "Docker Desktop açıkken çalışır.",
        ["Docker Desktop"] = "Docker Desktop arayüzü.",
        ["ollama"] = "Yerel model sunucusu. Model yüklüyken çok RAM tutar.",
        ["ollama app"] = "Ollama'nın tepsi uygulaması.",
        ["mongod"] = "MongoDB sunucusu. Proje çalıştırmıyorsan gerekmez.",
        ["postgres"] = "PostgreSQL sunucusu.",
        ["mosquitto"] = "MQTT sunucusu.",
        ["node"] = "Açık kalmış bir geliştirme sunucusu olabilir.",
        ["qemu-system-x86_64"] = "Android emülatörü. Çok RAM kullanır.",
        ["OneDrive"] = "OneDrive eşitleme.",
        ["RuntimeBroker"] = "Uygulama izinlerini yöneten Windows bileşeni.",
        ["MpDefenderCoreService"] = "Microsoft Defender.",
        ["NVDisplay.Container"] = "NVIDIA sürücü servisi.",
        ["ArmouryCrate.Service"] = "Fan ve performans modlarını yönetir.",
        ["steamwebhelper"] = "Steam arayüzü. Steam kapalıyken de kalabiliyor.",
        ["EpicGamesLauncher"] = "Epic başlatıcısı.",
        ["RiotClientServices"] = "Riot başlatıcısı.",
        ["conhost"] = "Konsol penceresi barındırıcısı.",
    };

    public static bool IsProtected(string name) => ProtectedNames.Contains(name);
    public static string Hint(string name) => Hints.TryGetValue(name, out var h) ? h : "";

    public static string Title(string name, string? description) =>
        Titles.TryGetValue(name, out var t) ? t : !string.IsNullOrWhiteSpace(description) ? description! : name;
}
