using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PcVerim.Helpers;

namespace PcVerim.Services;

public sealed record AdviceAction(string Text, ICommand Command);

public sealed class Advice
{
    public Level Level { get; init; }
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public List<AdviceAction> Actions { get; } = new();

    public Brush Brush => Theme.For(Level);
    public string Glyph => Level switch
    {
        Level.Bad => "\uE783",
        Level.Warn => "\uE7BA",
        Level.Info => "\uE946",
        _ => "\uE73E"
    };
    public Visibility ActionsVisibility => Actions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Advice With(string text, Action action)
    {
        Actions.Add(new AdviceAction(text, new RelayCommand(action)));
        return this;
    }
}

public sealed record HwRow(string Label, string Value, string Note = "", Level? NoteLevel = null)
{
    public Brush NoteBrush => NoteLevel is { } l ? Theme.For(l) : Theme.Brush("MutedBrush");
    public Visibility NoteVisibility => string.IsNullOrEmpty(Note) ? Visibility.Collapsed : Visibility.Visible;
}

public sealed class HealthReport
{
    public required SystemSnapshot System { get; init; }
    public required List<Advice> Advice { get; init; }
    public required List<HwRow> Hardware { get; init; }
}

public static class Advisor
{
    private static void Go(string page) => MainWindow.Current?.Navigate(page);

    public static HealthReport Run()
    {
        // Kaynaklar birbirinden bağımsız; paralel okuyunca toplam süre en yavaşı kadar olur.
        var tSnap = Task.Run(SystemInfo.Collect);
        var tStartup = Task.Run(() => Safe(StartupService.Load));
        var tServices = Task.Run(() => Safe(() => BackgroundServices.Load(false)));
        var tProblems = Task.Run(() => Safe(DriverService.LoadProblems));
        var tRam = Task.Run(() => Safe(ProcessMonitor.RamByName));
        Task.WaitAll(tSnap, tStartup, tServices, tProblems, tRam);

        var s = tSnap.Result;
        var ram = tRam.Result;
        var list = new List<Advice>();

        Try(() => PowerRule(s, list));
        Try(() => RamChannelRule(s, list));
        Try(() => DiskSpaceRule(list));
        Try(() => RamUsageRule(ram, list));
        Try(() => WslRule(ram, list));
        Try(() => StartupRule(tStartup.Result, list));
        Try(() => ServicesRule(tServices.Result, list));
        Try(() => DeviceRule(tProblems.Result, list));
        Try(() => GpuDriverRule(s, list));
        Try(() => UptimeRule(s, list));
        Try(() => DiskHealthRule(s, list));
        Try(() => StorageSenseRule(list));

        if (!list.Any(a => a.Level is Level.Bad or Level.Warn))
        {
            list.Add(new Advice
            {
                Level = Level.Good,
                Title = "Acil bir sorun görünmüyor",
                Detail = "Önemli bir sorun bulunmadı. Ara sıra buraya bakıp önerileri kontrol etmen yeterli."
            });
        }

        return new HealthReport
        {
            System = s,
            Advice = list.OrderBy(a => a.Level).ToList(),
            Hardware = BuildHardware(s)
        };
    }

    private static void Try(Action rule)
    {
        try { rule(); } catch { /* bir kural patlarsa diğerleri yine çalışsın */ }
    }

    private static List<T> Safe<T>(Func<List<T>> load)
    {
        try { return load(); } catch { return new List<T>(); }
    }

    private static void PowerRule(SystemSnapshot s, List<Advice> list)
    {
        if (s.ActiveScheme is not { } active || !s.OnAc || !PowerPlans.IsQuiet(active.Name)) return;
        var fast = s.Schemes.Where(x => PowerPlans.IsFast(x.Name)).ToList();
        bool asus = s.Manufacturer.Contains("ASUS", StringComparison.OrdinalIgnoreCase);

        var advice = new Advice
        {
            Level = Level.Warn,
            Title = "Şarjdayken sessiz modda çalışıyorsun",
            Detail = $"Etkin güç planı “{active.Name}”. Bu mod fanları sessiz tutmak için işlemciyi ve ekran kartını kısıyor. " +
                     "Bilgisayar prize takılıyken daha hızlı bir moda geçersen oyunlarda, derlemede ve emülatörde fark görürsün." +
                     (asus ? " ASUS'ta bu planlar Armoury Crate'teki modlarla aynı; oradan da değiştirebilirsin." : "")
        };
        foreach (var scheme in fast.Take(2))
        {
            var id = scheme.Id;
            var name = scheme.Name;
            advice.With($"{name} moduna geç", () =>
            {
                if (PowerPlans.SetActive(id))
                {
                    Shell.Info($"Güç planı “{name}” yapıldı.");
                    MainWindow.Current?.ReloadDashboard();
                }
                else
                {
                    Shell.Warn("Güç planı değiştirilemedi. Armoury Crate ya da Windows ayarlarından deneyebilirsin.");
                }
            });
        }
        advice.With("Güç ayarlarını aç", () => Shell.Open("ms-settings:powersleep"));
        list.Add(advice);
    }

    private static void RamChannelRule(SystemSnapshot s, List<Advice> list)
    {
        if (!s.SingleChannel) return;
        var m = s.Ram[0];
        long gb = (long)Math.Round(m.Capacity / 1024d / 1024 / 1024);
        string type = string.IsNullOrEmpty(m.Type) ? "" : m.Type + " ";
        string spec = string.Join(", ", new[]
        {
            $"{gb} GB",
            m.Type + (m.RatedSpeed > 0 ? $"-{m.RatedSpeed}" : ""),
            m.SoDimm ? "dizüstü tipi SO-DIMM" : "masaüstü tipi DIMM"
        }.Where(x => x.Trim('-') != ""));
        string slots = s.RamSlots >= 2 ? $"{s.RamSlots} yuvadan biri boş" : "ikinci yuva boş görünüyor";

        list.Add(new Advice
        {
            Level = Level.Warn,
            Title = "RAM tek kanalda çalışıyor",
            Detail = $"Bilgisayarda tek bir {gb} GB {type}modül takılı, {slots}. İşlemci iki modülle çift kanal çalışıp bellek " +
                     $"bant genişliğini iki katına çıkarabiliyor. Aynı özellikte ikinci bir modül takarsan ({spec}) RAM {gb * 2} GB olur " +
                     "ve çift kanala geçersin. Oyunlarda, emülatörde ve Docker'da en çok hissedilecek yükseltme bu."
        });
    }

    private static void DiskSpaceRule(List<Advice> list)
    {
        var sys = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        var d = new DriveInfo(sys);
        if (!d.IsReady || d.TotalSize == 0) return;
        double freePct = d.AvailableFreeSpace * 100.0 / d.TotalSize;
        if (freePct >= 20) return;

        list.Add(new Advice
        {
            Level = freePct < 10 ? Level.Bad : Level.Warn,
            Title = $"{sys.TrimEnd('\\')} diskinde {Fmt.Size(d.AvailableFreeSpace)} boş alan kaldı",
            Detail = $"Disk {Fmt.Pct(100 - freePct)} dolu. Windows güncellemeleri ve sanal bellek için en az %15 boş alan bırakmak iyi olur. " +
                     "Depolama sayfasında önbellekleri, büyük dosyaları ve eski proje klasörlerini bulabilirsin."
        }.With("Depolamaya git", () => Go("storage")));
    }

    private static void RamUsageRule(List<(string Name, long Ram, int Count)> ram, List<Advice> list)
    {
        var (total, avail, load) = LiveStats.Memory();
        if (load < 80) return;
        var top = ram.Take(4)
            .Select(p => $"{ProcessCatalog.Title(p.Name, null)} {Fmt.Size(p.Ram)}");

        list.Add(new Advice
        {
            Level = load >= 90 ? Level.Bad : Level.Warn,
            Title = $"RAM kullanımı {Fmt.Pct(load)}",
            Detail = $"{Fmt.Size(total - avail)} / {Fmt.Size(total)} dolu. RAM dolunca Windows diske yazmaya başlar ve her şey yavaşlar. " +
                     $"En çok yer tutanlar: {string.Join(", ", top)}."
        }.With("İşlemlere git", () => Go("processes")));
    }

    private static void WslRule(List<(string Name, long Ram, int Count)> ram, List<Advice> list)
    {
        var vm = ram.FirstOrDefault(p => p.Name.Equals("vmmemWSL", StringComparison.OrdinalIgnoreCase));
        if (vm.Name == null || vm.Ram < 400L * 1024 * 1024) return;

        list.Add(new Advice
        {
            Level = vm.Ram > 1536L * 1024 * 1024 ? Level.Warn : Level.Info,
            Title = $"WSL / Docker arka planda {Fmt.Size(vm.Ram)} RAM tutuyor",
            Detail = "Docker ya da WSL ile o an işin yoksa sanal makineyi kapatabilirsin; bir sonraki kullanımda kendiliğinden açılır. " +
                     "Docker Desktop açıksa önce onu kapatman iyi olur."
        }.With("WSL'yi kapat", async () => await SystemActions.ShutdownWslAsync()));
    }

    private static void StartupRule(List<StartupItem> items, List<Advice> list)
    {
        var enabled = items.Where(i => i.Enabled && !i.Name.Contains("Güvenliği")).ToList();
        if (enabled.Count < 4) return;
        var names = string.Join(", ", enabled.Take(6).Select(i => i.Name)) +
                    (enabled.Count > 6 ? $" ve {enabled.Count - 6} tane daha" : "");

        list.Add(new Advice
        {
            Level = enabled.Count >= 6 ? Level.Warn : Level.Info,
            Title = $"Açılışta {enabled.Count} program kendiliğinden başlıyor",
            Detail = $"{names}. Hemen lazım olmayanları kapatırsan bilgisayar daha çabuk açılır ve RAM boşa gitmez. Kapatmak programı silmez."
        }.With("Başlangıç listesine git", () => Go("startup")));
    }

    private static void ServicesRule(List<ServiceItem> services, List<Advice> list)
    {
        var dev = services
            .Where(x => x.StartMode == "Auto" && ServiceAdvice.IsDevServer(x.Name, x.DisplayName))
            .ToList();
        if (dev.Count == 0) return;

        list.Add(new Advice
        {
            Level = Level.Info,
            Title = "Geliştirme servisleri her açılışta çalışıyor",
            Detail = $"{string.Join(", ", dev.Select(d => d.DisplayName))} Windows'la birlikte başlıyor ve sen kullanmasan da RAM tutuyor. " +
                     "Başlangıç türünü 'Elle' yaparsan sadece ihtiyaç olduğunda çalıştırırsın."
        }.With("Hizmetlere git", () => Go("services")));
    }

    private static void DeviceRule(List<ProblemDevice> problems, List<Advice> list)
    {
        if (problems.Count == 0) return;
        var first = problems[0];

        list.Add(new Advice
        {
            Level = Level.Warn,
            Title = problems.Count == 1 ? $"Bir aygıtta sorun var: {first.Name}" : $"{problems.Count} aygıtta sorun var",
            Detail = problems.Count == 1
                ? first.Explanation
                : string.Join("\n", problems.Take(4).Select(p => $"{p.Name}: {p.Explanation}"))
        }.With("Sürücülere git", () => Go("drivers")));
    }

    private static void GpuDriverRule(SystemSnapshot s, List<Advice> list)
    {
        foreach (var g in s.Gpus.Where(g => g.DriverDate != null))
        {
            var days = (DateTime.Now - g.DriverDate!.Value).TotalDays;
            if (days < 365) continue;
            var url = DriverService.VendorUrl(g.Name);
            var advice = new Advice
            {
                Level = g.IsDiscrete ? Level.Warn : Level.Info,
                Title = $"{g.ShortName} sürücüsü 1 yıldan eski",
                Detail = $"Kurulu sürüm {g.FriendlyVersion}, tarihi {Fmt.Date(g.DriverDate)} ({Fmt.Ago(g.DriverDate)}). " +
                         (g.IsDiscrete
                             ? "Ekran kartı sürücüleri yeni oyunlar için performans düzeltmeleri ve hata gidermeleri getiriyor."
                             : "Dahili ekran kartı sürücüsünü güncellemek ekran ve video sorunlarını azaltır.")
            };
            if (url != null) advice.With("Güncel sürücüyü indir", () => Shell.Open(url));
            advice.With("Sürücülere git", () => Go("drivers"));
            list.Add(advice);
        }
    }

    private static void UptimeRule(SystemSnapshot s, List<Advice> list)
    {
        if (s.Uptime.TotalDays < 3) return;
        list.Add(new Advice
        {
            Level = s.Uptime.TotalDays >= 7 ? Level.Warn : Level.Info,
            Title = $"Son yeniden başlatmadan beri {Fmt.Span(s.Uptime)} geçti",
            Detail = "Uzun süre açık kalınca boşa tutulan bellek birikir ve bekleyen güncellemeler kurulmaz." +
                     (s.FastStartup
                         ? " Hızlı başlatma açık olduğu için 'Kapat' demek oturumu tam sıfırlamıyor; arada bir 'Yeniden başlat'ı kullan."
                         : " Arada bir yeniden başlatmak yeterli.")
        });
    }

    private static void DiskHealthRule(SystemSnapshot s, List<Advice> list)
    {
        foreach (var d in s.Disks.Where(d => !d.Healthy && d.Health != "Bilinmiyor"))
        {
            list.Add(new Advice
            {
                Level = Level.Bad,
                Title = $"{d.Model} diski sorun bildiriyor",
                Detail = $"Windows bu diskin durumunu “{d.Health}” olarak görüyor. Önemli dosyalarını hemen yedekle."
            });
        }
    }

    private static void StorageSenseRule(List<Advice> list)
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy");
        if (k?.GetValue("01") is int on && on == 1) return;
        list.Add(new Advice
        {
            Level = Level.Info,
            Title = "Depolama Algısı kapalı",
            Detail = "Açarsan Windows geçici dosyaları ve uzun süre bekleyen çöp kutusunu kendisi temizler."
        }.With("Depolama Algısı ayarı", () => Shell.Open("ms-settings:storagepolicies")));
    }

    private static List<HwRow> BuildHardware(SystemSnapshot s)
    {
        var rows = new List<HwRow>
        {
            new("Sistem", s.ModelName, $"{s.OsName}{(s.OsVersion != "" ? " • " + s.OsVersion : "")}"),
            new("İşlemci", s.CpuName,
                $"{s.Cores} çekirdek, {s.Threads} iş parçacığı" + (s.BaseClockMhz > 0 ? $" • temel hız {s.BaseClockMhz / 1000.0:0.0#} GHz" : ""))
        };

        if (s.Ram.Count > 0)
        {
            var m = s.Ram[0];
            var notes = new List<string> { $"{s.Ram.Count} modül" };
            if (m.ConfiguredSpeed > 0) notes.Add($"{m.ConfiguredSpeed} MT/s'de çalışıyor");
            if (m.RatedSpeed > m.ConfiguredSpeed && m.ConfiguredSpeed > 0)
                notes.Add($"modül {m.RatedSpeed} destekliyor (dizüstülerde bu fark genelde işlemcinin sınırıdır)");
            notes.Add(s.SingleChannel ? "tek kanal" : s.Ram.Count >= 2 ? "çift kanal" : "");
            rows.Add(new HwRow("Bellek", $"{Math.Round(s.InstalledRam / 1024d / 1024 / 1024)} GB {s.RamType}".Trim(),
                string.Join(" • ", notes.Where(n => n != "")), s.SingleChannel ? Level.Warn : null));
        }

        foreach (var g in s.Gpus)
        {
            var old = g.DriverDate is { } dd && (DateTime.Now - dd).TotalDays > 365;
            var mem = g.Vram > 0 ? (g.IsDiscrete ? $"{Fmt.Size(g.Vram)} • " : "dahili • ") : "";
            rows.Add(new HwRow("Ekran kartı", g.ShortName,
                $"{mem}sürücü {g.FriendlyVersion} ({Fmt.Date(g.DriverDate)})", old ? Level.Warn : null));
        }

        foreach (var d in s.Disks)
        {
            var kind = string.Join(" ", new[] { d.Bus, d.Media }.Where(x => x != ""));
            rows.Add(new HwRow("Depolama", d.Model, $"{Fmt.Size(d.Size)} {kind} • {d.Health}", d.Healthy ? Level.Good : Level.Bad));
        }

        var screen = s.Gpus.FirstOrDefault(g => g.Width > 0);
        if (screen != null)
            rows.Add(new HwRow("Ekran", $"{screen.Width}×{screen.Height}, {screen.Refresh} Hz"));

        if (s.BiosVersion != "")
            rows.Add(new HwRow("BIOS", s.BiosVersion, Fmt.Date(s.BiosDate)));

        return rows;
    }
}

public static class SystemActions
{
    public static async Task ShutdownWslAsync()
    {
        if (!Shell.Confirm("WSL ve Docker'ın sanal makinesi kapatılacak. İçinde çalışan konteynerler ve Linux oturumları da kapanır.\n\n" +
                           "Docker Desktop açıksa önce onu kapatman iyi olur. Devam edilsin mi?"))
            return;
        var (code, output) = await Task.Run(() => Shell.Run("wsl.exe", "--shutdown", 60000));
        if (code == 0) Shell.Info("WSL kapatıldı. RAM birkaç saniye içinde boşalır.");
        else Shell.Warn("WSL kapatılamadı.\n\n" + output.Replace("\0", "").Trim());
    }
}
