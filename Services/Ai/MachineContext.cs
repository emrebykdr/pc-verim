using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcVerim.Services.Ai;

/// <summary>
/// Asistana gönderilecek makine özeti. Her öğeye kısa bir kimlik verir (a0, p3, s2, v1, w0);
/// model sadece bu kimliklerle öneri yapar, işlemi kod bu kimlikten bulup yapar.
/// Klasör yolları ve dosya içerikleri gönderilmez.
/// </summary>
public sealed class MachineContext
{
    public Dictionary<string, InstalledApp> Apps { get; } = new();
    public Dictionary<string, StartupItem> Startup { get; } = new();
    public Dictionary<string, ServiceItem> Services { get; } = new();
    public Dictionary<string, ProcSample> Processes { get; } = new();
    public Dictionary<string, PowerScheme> Schemes { get; } = new();

    public string StorageJson { get; private set; } = "";
    public string PerformanceJson { get; private set; } = "";

    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static long Mb(long bytes) => bytes / (1024 * 1024);
    private static double Gb(long bytes) => Math.Round(bytes / 1024d / 1024 / 1024, 1);

    public static async Task<MachineContext> BuildStorageAsync(string aboutMe, IProgress<string>? progress)
    {
        var ctx = new MachineContext();
        await ctx.AddStorageAsync(aboutMe, progress);
        return ctx;
    }

    public static async Task<MachineContext> BuildPerformanceAsync(string aboutMe, IProgress<string>? progress)
    {
        var ctx = new MachineContext();
        await ctx.AddPerformanceAsync(aboutMe, progress);
        return ctx;
    }

    /// <summary>Sohbet için ikisi birden. Uygulama boyutları henüz ölçülmediyse beklemez.</summary>
    public static async Task<MachineContext> BuildFullAsync(string aboutMe, IProgress<string>? progress)
    {
        var ctx = new MachineContext();
        await ctx.AddPerformanceAsync(aboutMe, progress);
        await ctx.AddStorageAsync(aboutMe, progress, waitForSizes: false);
        return ctx;
    }

    private async Task AddStorageAsync(string aboutMe, IProgress<string>? progress, bool waitForSizes = true)
    {
        List<InstalledApp> apps;
        if (AppsService.TryGetMeasured(out var measured)) apps = measured;
        else if (waitForSizes)
        {
            progress?.Report("Kurulu uygulamalar ve boyutları okunuyor… (ilk seferde 1 dakika kadar sürebilir)");
            apps = await AppsService.GetMeasuredAsync();
        }
        else
        {
            apps = await Task.Run(AppsService.Load);
            _ = AppsService.GetMeasuredAsync(); // arka planda ölçülsün
        }

        var items = new List<object>();
        int i = 0;
        foreach (var a in apps.Where(a => !a.IsSystemComponent).OrderByDescending(a => a.Size))
        {
            var id = "a" + i++;
            Apps[id] = a;
            items.Add(new
            {
                id,
                name = a.Name,
                publisher = NullIfEmpty(a.Publisher),
                version = NullIfEmpty(a.Version),
                size_mb = a.Size > 0 ? Mb(a.Size) : (long?)null,
                installed_or_updated = a.InstallDate?.ToString("yyyy-MM-dd"),
                last_opened = a.LastUsed?.ToString("yyyy-MM-dd"),
                open_count = a.RunCount > 0 ? a.RunCount : (int?)null,
                category = NullIfEmpty(a.Category),
                app_note = NullIfEmpty(a.Note)
            });
        }

        object? disk = null;
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
            disk = new
            {
                drive = d.Name.TrimEnd('\\'),
                total_gb = Gb(d.TotalSize),
                free_gb = Gb(d.AvailableFreeSpace),
                used_pct = (int)Math.Round(100.0 * (d.TotalSize - d.AvailableFreeSpace) / d.TotalSize)
            };
        }
        catch { }

        var caches = Cleanup.Last?
            .Where(t => t.Size > 100L * 1024 * 1024)
            .OrderByDescending(t => t.Size)
            .Select(t => new { name = t.Name, size_mb = Mb(t.Size), risk = t.Careful ? "dikkat" : "güvenli" })
            .ToList();

        StorageJson = JsonSerializer.Serialize(new
        {
            today = DateTime.Now.ToString("yyyy-MM-dd"),
            user_note = NullIfEmpty(aboutMe),
            system_disk = disk,
            cleanable_caches_found_by_app = caches,
            installed_apps = items,
            hidden_from_list = "Sürücüler, çalışma zamanları (Visual C++, .NET) ve diğer sistem bileşenleri listeden çıkarıldı."
        }, Json);
    }

    private async Task AddPerformanceAsync(string aboutMe, IProgress<string>? progress)
    {
        progress?.Report("Donanım, çalışan programlar, açılış listesi ve hizmetler okunuyor…");

        var snapTask = Task.Run(SystemInfo.Collect);
        var startupTask = Task.Run(StartupService.Load);
        var servicesTask = Task.Run(() => BackgroundServices.Load(false));
        var problemsTask = Task.Run(DriverService.LoadProblems);

        // CPU yüzdesi iki ölçüm arasındaki farktan çıkar
        var monitor = new ProcessMonitor();
        var live = new LiveStats();
        live.Cpu();
        await Task.Run(monitor.Take);
        await Task.Delay(2000);
        var procs = await Task.Run(monitor.Take);
        double cpu = live.Cpu();
        var (total, avail, load) = LiveStats.Memory();

        await Task.WhenAll(snapTask, startupTask, servicesTask, problemsTask);
        var s = snapTask.Result;

        int w = 0;
        var schemes = new List<object>();
        foreach (var sc in s.Schemes)
        {
            var id = "w" + w++;
            Schemes[id] = sc;
            schemes.Add(new { id, name = sc.Name, active = s.ActiveScheme?.Id == sc.Id });
        }

        var chosen = procs.OrderByDescending(p => p.Ram).Take(25)
            .Concat(procs.Where(p => p.Cpu >= 1.5))
            .DistinctBy(p => p.Name)
            .ToList();
        int pi = 0;
        var procItems = new List<object>();
        foreach (var p in chosen)
        {
            var id = "p" + pi++;
            Processes[id] = p;
            procItems.Add(new
            {
                id,
                name = ProcessCatalog.Title(p.Name, p.Description),
                exe = p.Name,
                count = p.Count,
                ram_mb = Mb(p.Ram),
                cpu_pct = Math.Round(p.Cpu, 1),
                windows_critical = ProcessCatalog.IsProtected(p.Name) ? true : (bool?)null,
                hint = NullIfEmpty(ProcessCatalog.Hint(p.Name))
            });
        }

        int si = 0;
        var startupItems = new List<object>();
        foreach (var it in startupTask.Result)
        {
            var id = "s" + si++;
            Startup[id] = it;
            startupItems.Add(new { id, name = it.Name, enabled = it.Enabled, all_users = it.AllUsers ? true : (bool?)null });
        }

        int vi = 0;
        var serviceItems = new List<object>();
        foreach (var sv in servicesTask.Result)
        {
            var id = "v" + vi++;
            Services[id] = sv;
            serviceItems.Add(new
            {
                id,
                name = sv.DisplayName,
                company = NullIfEmpty(sv.Company),
                state = sv.IsRunning ? "running" : "stopped",
                start = sv.StartMode,
                ram_mb = sv.Ram > 0 ? Mb(sv.Ram) : (long?)null
            });
        }

        PerformanceJson = JsonSerializer.Serialize(new
        {
            today = DateTime.Now.ToString("yyyy-MM-dd"),
            user_note = NullIfEmpty(aboutMe),
            computer = new
            {
                model = s.ModelName,
                os = $"{s.OsName} {s.OsVersion}".Trim(),
                cpu = s.CpuName,
                cores = s.Cores,
                threads = s.Threads,
                ram_installed_gb = Gb(s.InstalledRam),
                ram_type = NullIfEmpty(s.RamType),
                ram_modules = s.Ram.Select(m => new { slot = m.Slot, size_gb = Gb(m.Capacity), rated_mts = m.RatedSpeed, running_mts = m.ConfiguredSpeed, sodimm = m.SoDimm }),
                ram_slots_reported = s.RamSlots,
                ram_single_channel = s.SingleChannel,
                gpus = s.Gpus.Select(g => new { name = g.ShortName, driver = g.FriendlyVersion, driver_date = g.DriverDate?.ToString("yyyy-MM-dd"), dedicated = g.IsDiscrete }),
                disks = s.Disks.Select(d => new { model = d.Model, size_gb = Gb(d.Size), type = $"{d.Bus} {d.Media}".Trim(), health = d.Health }),
                on_ac_power = s.OnAc,
                battery_pct = s.BatteryPercent,
                power_plans = schemes,
                uptime_hours = (int)s.Uptime.TotalHours,
                fast_startup = s.FastStartup
            },
            now = new
            {
                cpu_load_pct = Math.Round(cpu),
                ram_used_gb = Gb(total - avail),
                ram_total_gb = Gb(total),
                ram_load_pct = load
            },
            processes = procItems,
            startup_programs = startupItems,
            non_microsoft_services = serviceItems,
            problem_devices = problemsTask.Result.Select(p => new { name = p.Name, error_code = p.Code })
        }, Json);
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
