using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PcVerim.Helpers;

namespace PcVerim.Services;

public sealed class InstalledApp : ObservableObject
{
    public string Name { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    public string? InstallLocation { get; init; }
    public string? UninstallString { get; init; }
    public string? DisplayIcon { get; init; }
    public long EstimatedSize { get; init; }
    public DateTime? InstallDate { get; set; }
    public string? Folder { get; set; }
    public DateTime? LastUsed { get; set; }
    public int RunCount { get; set; }
    public string Category { get; set; } = "";
    public string Note { get; set; } = "";
    public bool IsSystemComponent { get; set; }

    private long _measured;
    public long MeasuredSize
    {
        get => _measured;
        set
        {
            if (Set(ref _measured, value))
            {
                Raise(nameof(Size));
                Raise(nameof(SizeText));
            }
        }
    }

    public long Size => Math.Max(EstimatedSize, _measured);
    public string SizeText => Size > 0 ? Fmt.Size(Size) : "–";
    public string InstallDateText => Fmt.Date(InstallDate);
    public string LastUsedText => LastUsed is null ? "–" : Fmt.Ago(LastUsed);
    public string Subtitle => string.IsNullOrEmpty(Category) ? Publisher : $"{Publisher}  ·  {Category}";
}

public static class AppsService
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static List<InstalledApp> Load()
    {
        var apps = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        Read(apps, RegistryHive.LocalMachine, RegistryView.Registry64);
        Read(apps, RegistryHive.LocalMachine, RegistryView.Registry32);
        Read(apps, RegistryHive.CurrentUser, RegistryView.Registry64);

        var list = apps.Values.ToList();
        var usage = ReadUserAssist();
        foreach (var app in list)
        {
            app.Folder = ResolveFolder(app);
            if (app.Folder != null)
            {
                var prefix = app.Folder + "\\";
                var hits = usage.Where(u => u.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
                if (hits.Count > 0)
                {
                    app.LastUsed = hits.Max(h => h.Last);
                    app.RunCount = hits.Sum(h => h.Count);
                }
            }
            Classify(app);
        }
        AddCrossNotes(list);
        return list.OrderByDescending(a => a.Size).ToList();
    }

    private static Task<List<InstalledApp>>? _measured;

    /// <summary>Boyutları ölçülmüş liste; oturum boyunca bir kez hesaplanır (asistan kullanır).</summary>
    public static Task<List<InstalledApp>> GetMeasuredAsync(bool refresh = false)
    {
        if (refresh || _measured == null || _measured.IsFaulted)
        {
            _measured = Task.Run(() =>
            {
                var list = Load();
                MeasureSizes(list, CancellationToken.None);
                return list;
            });
        }
        return _measured;
    }

    public static bool TryGetMeasured(out List<InstalledApp> apps)
    {
        if (_measured is { IsCompletedSuccessfully: true })
        {
            apps = _measured.Result;
            return true;
        }
        apps = new List<InstalledApp>();
        return false;
    }

    public static bool IsStillInstalled(InstalledApp app) =>
        Load().Any(a => a.Name == app.Name && a.Version == app.Version);

    /// <summary>Kurulum kaydında boyutu olmayan uygulamaların klasörünü ölçer.</summary>
    public static void MeasureSizes(IEnumerable<InstalledApp> apps, CancellationToken ct)
    {
        var cache = new System.Collections.Concurrent.ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var todo = apps.Where(a => a.Folder != null && a.EstimatedSize < 5 * 1024 * 1024).ToList();
        Parallel.ForEach(todo, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 }, app =>
        {
            app.MeasuredSize = cache.GetOrAdd(app.Folder!, f => FileOps.DirSize(f, null, ct));
        });
    }

    private static void Read(Dictionary<string, InstalledApp> apps, RegistryHive hive, RegistryView view)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var key = baseKey.OpenSubKey(UninstallKey);
            if (key == null) return;
            foreach (var sub in key.GetSubKeyNames())
            {
                try
                {
                    using var k = key.OpenSubKey(sub);
                    if (k == null) continue;
                    var name = (k.GetValue("DisplayName") as string)?.Trim();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                    if (k.GetValue("ParentKeyName") != null) continue;
                    if (k.GetValue("ReleaseType") is string rel && rel is "Update" or "Hotfix" or "Security Update") continue;
                    if (Regex.IsMatch(name, @"^KB\d{6,}")) continue;

                    var version = (k.GetValue("DisplayVersion") as string)?.Trim() ?? "";
                    var id = name + "|" + version;
                    if (apps.ContainsKey(id)) continue;

                    long est = 0;
                    try { est = Convert.ToInt64(k.GetValue("EstimatedSize") ?? 0) * 1024; } catch { }

                    var date = ParseInstallDate(k.GetValue("InstallDate")) ?? KeyWriteTime(k);
                    apps[id] = new InstalledApp
                    {
                        Name = name,
                        Publisher = (k.GetValue("Publisher") as string)?.Trim() ?? "",
                        Version = version,
                        InstallLocation = Clean(k.GetValue("InstallLocation") as string),
                        UninstallString = k.GetValue("UninstallString") as string,
                        DisplayIcon = k.GetValue("DisplayIcon") as string,
                        EstimatedSize = est,
                        InstallDate = date
                    };
                }
                catch { }
            }
        }
        catch { }
    }

    private static DateTime? ParseInstallDate(object? value)
    {
        var s = value?.ToString()?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        if (s.Length == 8 && DateTime.TryParseExact(s, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return d;
        if (long.TryParse(s, out var unix) && unix > 946684800 && unix < 4102444800)
            return DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime;
        return null;
    }

    private static DateTime? KeyWriteTime(RegistryKey key)
    {
        try
        {
            if (Native.RegQueryInfoKey(key.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var ft) == 0 && ft > 0)
                return DateTime.FromFileTime(ft);
        }
        catch { }
        return null;
    }

    private static string? Clean(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        int comma = p.LastIndexOf(',');
        if (comma > 2 && int.TryParse(p[(comma + 1)..].Trim(), out _)) p = p[..comma];
        return p.Trim().Trim('"').TrimEnd('\\');
    }

    private static string? ResolveFolder(InstalledApp app)
    {
        var candidates = new List<string?> { app.InstallLocation };

        var icon = Clean(app.DisplayIcon);
        if (icon != null && (icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || icon.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)))
            candidates.Add(Path.GetDirectoryName(icon));

        if (!string.IsNullOrWhiteSpace(app.UninstallString))
        {
            var exe = CommandLine.Exe(app.UninstallString);
            if (!exe.Contains("msiexec", StringComparison.OrdinalIgnoreCase))
            {
                var dir = Path.GetDirectoryName(exe);
                if (dir != null && Regex.IsMatch(Path.GetFileName(dir), @"^_?uninst", RegexOptions.IgnoreCase))
                    dir = Path.GetDirectoryName(dir);
                candidates.Add(dir);
            }
        }

        foreach (var c in candidates)
        {
            if (string.IsNullOrEmpty(c)) continue;
            var dir = c.TrimEnd('\\');
            if (IsSpecific(dir) && Directory.Exists(dir)) return dir;
        }
        return null;
    }

    private static readonly string[] GenericFolders = new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\",
    }.Select(p => p.TrimEnd('\\')).ToArray();

    private static bool IsSpecific(string dir)
    {
        if (dir.Length < 4) return false;
        if (GenericFolders.Any(g => string.Equals(g, dir, StringComparison.OrdinalIgnoreCase))) return false;
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (dir.StartsWith(win, StringComparison.OrdinalIgnoreCase)) return false;
        if (dir.Contains(@"\Package Cache", StringComparison.OrdinalIgnoreCase)) return false;
        if (dir.StartsWith(Path.GetTempPath().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return false;
        if (Regex.IsMatch(Path.GetFileName(dir), @"^\{[0-9A-F-]{36}\}$", RegexOptions.IgnoreCase)) return false;
        return true;
    }

    // Windows, Başlat menüsü ya da masaüstünden açılan programları UserAssist anahtarında tutar (ROT13 ile).
    private static List<(string Path, DateTime Last, int Count)> ReadUserAssist()
    {
        var list = new List<(string, DateTime, int)>();
        try
        {
            using var ua = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist");
            if (ua == null) return list;
            foreach (var guid in ua.GetSubKeyNames())
            {
                using var count = ua.OpenSubKey(guid + @"\Count");
                if (count == null) continue;
                foreach (var valueName in count.GetValueNames())
                {
                    if (count.GetValue(valueName) is not byte[] data || data.Length < 68) continue;
                    var path = ResolveUserAssistPath(Rot13(valueName));
                    if (path == null || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    long ft = BitConverter.ToInt64(data, 60);
                    if (ft <= 0) continue;
                    try { list.Add((path, DateTime.FromFileTime(ft), BitConverter.ToInt32(data, 4))); } catch { }
                }
            }
        }
        catch { }
        return list;
    }

    private static string Rot13(string s) => new(s.Select(c => c switch
    {
        >= 'a' and <= 'z' => (char)('a' + (c - 'a' + 13) % 26),
        >= 'A' and <= 'Z' => (char)('A' + (c - 'A' + 13) % 26),
        _ => c
    }).ToArray());

    private static string? ResolveUserAssistPath(string name)
    {
        if (name.Length > 39 && name[0] == '{' && name[37] == '}' && Guid.TryParse(name.Substring(1, 36), out var g))
        {
            var folder = FileOps.KnownFolder(g);
            return folder == null ? null : folder.TrimEnd('\\') + name[38..];
        }
        return name.Length > 2 && name[1] == ':' ? name : null;
    }

    private static bool Has(string text, params string[] keys) =>
        keys.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));

    private static void Classify(InstalledApp a)
    {
        var n = a.Name;
        var netMatch = Regex.Match(n, @"\.NET.*?(\d+)\.\d+\.\d+");
        if (Has(n, ".NET") && netMatch.Success && int.Parse(netMatch.Groups[1].Value) < 8 && Has(n, "Runtime"))
        {
            a.Category = "Çalışma zamanı";
            a.Note = "Microsoft bu sürüme artık güncelleme vermiyor. Bunu isteyen eski bir program kullanmıyorsan kaldırılabilir.";
            return;
        }
        if (Has(n, "Visual C++", "Redistributable", "Runtime", ".NET", "Windows SDK", "PhysX", "FrameView", "oneAPI",
                "Level Zero", "Web Deploy", "ODBC", "OLE DB", "CLR Types", "Compatibility Fix", "vs_", "IIS ",
                "Sürücü Paketi", "Driver Package", "Hotplug", "Python Launcher", "WebView2", "Graphics Software & Drivers"))
        {
            a.Category = "Sistem bileşeni";
            a.Note = "Başka programlar buna ihtiyaç duyar. Kaldırma.";
            a.IsSystemComponent = true;
            return;
        }
        if (Has(n, "Computing Improvement Program"))
        {
            a.Category = "Üretici yazılımı";
            a.Note = "Intel'e kullanım verisi gönderen program. Kaldırmak bir şeyi bozmaz; arka plandaki veri toplama servisleri de gider.";
            return;
        }
        if (Has(n, "GlideX"))
        {
            a.Category = "Üretici yazılımı";
            a.Note = "ASUS'un telefonla ekran paylaşma aracı. Kullanmıyorsan kaldır; arka planda servis çalıştırıyor.";
            return;
        }
        if (Has(n, "Aura Wallpaper"))
        {
            a.Category = "Üretici yazılımı";
            a.Note = "Duvar kağıdını klavye ışığıyla eşleyen ASUS aracı. Gerekmiyorsa kaldırılabilir.";
            return;
        }
        if (Has(n, "Steam", "Epic Games", "Epic Online", "Riot Client", "Rockstar", "Battle.net", "EA app", "Ubisoft", "GOG Galaxy"))
        {
            a.Category = "Oyun";
            if (!Has(n, "Epic Online Services", "Rockstar Games SDK"))
                a.Note = "Oynamıyorsan kaldırılabilir. Kurulu oyunlar da onunla gider.";
            return;
        }
        if (Regex.IsMatch(n, @"\b(Visual Studio|Git|Node\.js|Python|Go Programming|Postman|Docker|MongoDB|PostgreSQL|SQL Server|" +
                             @"Studio 3T|Compass|DB Browser|Fork|Android Studio|Arduino|Quartus|Proteus|Thonny|Spyder|Anaconda|" +
                             @"uv|Mosquitto|Antigravity|Ollama|JetBrains|IntelliJ|PyCharm)\b", RegexOptions.IgnoreCase))
        {
            a.Category = "Geliştirme";
        }
        else if (Has(n, "ASUS", "Armoury", "AURA", "ROG ", "Intel", "NVIDIA", "Realtek"))
        {
            a.Category = "Üretici yazılımı";
        }
    }

    private static void AddCrossNotes(List<InstalledApp> list)
    {
        // Birden fazla Python 3.x
        // Python'un kayıttaki sürümü 3.14.4150.0 gibi; okunur sürümü adından alıyoruz.
        static string PyVer(InstalledApp a) => Regex.Match(a.Name, @"3\.\d+\.\d+").Value;
        var pythons = list.Where(a => Regex.IsMatch(a.Name, @"^Python 3\.\d+\.\d+")).ToList();
        if (pythons.Count > 1)
        {
            var newest = pythons.OrderByDescending(p => ParseVersion(PyVer(p))).First();
            foreach (var p in pythons.Where(p => p != newest))
                p.Note = $"Birden fazla Python kurulu (en yenisi {PyVer(newest)}). Bu sürüme bağlı bir proje yoksa kaldırılabilir.";
        }

        // Birden fazla tarayıcı (Edge hariç, o Windows'un parçası)
        var browsers = list.Where(a => Regex.IsMatch(a.Name, @"^(Google Chrome|Opera( Stable| GX)?|Mozilla Firefox|Brave|Vivaldi)", RegexOptions.IgnoreCase)).ToList();
        if (browsers.Count > 1)
        {
            var names = string.Join(", ", browsers.Select(b => Regex.Replace(b.Name, @"\s+\d.*$", "")));
            foreach (var b in browsers.Where(b => string.IsNullOrEmpty(b.Note)))
                b.Note = $"Birden fazla tarayıcı kurulu ({names}). Kullanmadığını kaldırabilirsin.";
        }

        // Büyük ve uzun süredir açılmamış
        foreach (var a in list.Where(a => a.LastUsed != null && !a.IsSystemComponent))
        {
            var days = (DateTime.Now - a.LastUsed!.Value).TotalDays;
            if (days > 120 && a.Size > 300L * 1024 * 1024)
                a.Note = (a.Note + $" En son {Fmt.Ago(a.LastUsed)} açılmış.").Trim();
        }
    }

    private static Version ParseVersion(string v) =>
        System.Version.TryParse(Regex.Match(v, @"\d+(\.\d+){1,3}").Value, out var ver) ? ver : new Version(0, 0);

    public static void Uninstall(InstalledApp app)
    {
        if (string.IsNullOrWhiteSpace(app.UninstallString))
        {
            Shell.Open("ms-settings:appsfeatures");
            return;
        }
        var (file, args) = CommandLine.Split(app.UninstallString);
        if (file.Contains("msiexec", StringComparison.OrdinalIgnoreCase))
            args = Regex.Replace(args, @"/I\s*\{", "/X{", RegexOptions.IgnoreCase);
        Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
    }
}
