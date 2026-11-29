using PcVerim.Helpers;

namespace PcVerim.Services;

public sealed class CleanupTarget : ObservableObject
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Category { get; init; }
    public bool Careful { get; init; }
    public bool NeedsAdmin { get; init; }
    public bool IsRecycleBin { get; init; }
    public IReadOnlyList<string> Paths { get; init; } = Array.Empty<string>();
    public TimeSpan? OlderThan { get; init; }

    public bool CanRun => !NeedsAdmin || Shell.IsAdmin;
    public bool Locked => !CanRun;
    public string RiskText => Locked ? "Yönetici gerekli" : Careful ? "Dikkat" : "Güvenli";

    private long _size = -1;
    public long Size
    {
        get => _size;
        set { if (Set(ref _size, value)) Raise(nameof(SizeText)); }
    }
    public string SizeText => _size < 0 ? "hesaplanıyor…" : _size == 0 ? "boş" : Fmt.Size(_size);

    private bool _checked;
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    internal DateTime? CutoffUtc => OlderThan is { } t ? DateTime.UtcNow - t : null;
}

public static class Cleanup
{
    /// <summary>Depolama sayfasında en son ölçülen hedefler (asistan bağlamı için).</summary>
    public static IReadOnlyList<CleanupTarget>? Last { get; set; }

    public static List<CleanupTarget> BuildTargets()
    {
        string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string ra = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string temp = Path.GetTempPath().TrimEnd('\\');

        var list = new List<CleanupTarget>();
        void Add(CleanupTarget t)
        {
            if (t.IsRecycleBin || t.Paths.Any(Directory.Exists)) list.Add(t);
        }
        static string[] P(params string[] paths) => paths;

        // Windows
        Add(new() { Category = "Windows", Name = "Geçici dosyalar",
            Description = "Programların %TEMP% klasöründe unuttuğu dosyalar. Son 24 saatte değişenlere dokunulmaz.",
            Paths = P(temp), OlderThan = TimeSpan.FromDays(1) });
        Add(new() { Category = "Windows", Name = "Windows geçici dosyaları",
            Description = @"C:\Windows\Temp klasörü. Son 24 saatte değişenlere dokunulmaz.",
            Paths = P(Path.Combine(win, "Temp")), OlderThan = TimeSpan.FromDays(1), NeedsAdmin = true });
        Add(new() { Category = "Windows", Name = "Windows Update indirmeleri",
            Description = "Kurulmuş güncellemelerin indirme dosyaları. Gerekirse Windows yeniden indirir.",
            Paths = P(Path.Combine(win, @"SoftwareDistribution\Download")), NeedsAdmin = true });
        Add(new() { Category = "Windows", Name = "Teslim İyileştirme önbelleği",
            Description = "Güncellemeleri ağdaki başka bilgisayarlarla paylaşmak için tutulan kopyalar.",
            Paths = P(Path.Combine(win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache")),
            NeedsAdmin = true });
        Add(new() { Category = "Windows", Name = "Çökme dökümleri ve hata raporları",
            Description = "Çöken programların bıraktığı döküm ve rapor dosyaları.",
            Paths = P(Path.Combine(la, "CrashDumps"), Path.Combine(la, @"Microsoft\Windows\WER\ReportArchive"),
                      Path.Combine(la, @"Microsoft\Windows\WER\ReportQueue")) });
        Add(new() { Category = "Windows", Name = "Geri Dönüşüm Kutusu",
            Description = "Silip çöpe attığın dosyalar. Boşaltınca geri alınamaz.",
            IsRecycleBin = true, Careful = true });
        Add(new() { Category = "Grafik", Name = "Gölgelendirici (shader) önbelleği",
            Description = "DirectX, NVIDIA ve Intel shader önbelleği. Silinirse oyunlar ilk açılışta biraz takılabilir, sonra kendini yeniden kurar.",
            Paths = P(Path.Combine(la, "D3DSCache"), Path.Combine(la, @"NVIDIA\DXCache"), Path.Combine(la, @"NVIDIA\GLCache"),
                      Path.Combine(la, @"NVIDIA Corporation\NV_Cache"), Path.Combine(la, @"Intel\ShaderCache"), Path.Combine(la, @"AMD\DxCache")),
            Careful = true });

        // Tarayıcılar
        foreach (var (name, userData) in new[]
                 {
                     ("Chrome", Path.Combine(la, @"Google\Chrome\User Data")),
                     ("Edge", Path.Combine(la, @"Microsoft\Edge\User Data")),
                     ("Brave", Path.Combine(la, @"BraveSoftware\Brave-Browser\User Data")),
                 })
        {
            Add(new() { Category = "Tarayıcı", Name = $"{name} önbelleği",
                Description = "Sitelerin geçici kopyaları. Şifreler, geçmiş ve oturumlar silinmez. Tarayıcı açıksa bazı dosyalar atlanır.",
                Paths = ChromiumCache(userData, false) });
        }
        Add(new() { Category = "Tarayıcı", Name = "Opera önbelleği",
            Description = "Sitelerin geçici kopyaları. Şifreler, geçmiş ve oturumlar silinmez. Tarayıcı açıksa bazı dosyalar atlanır.",
            Paths = ChromiumCache(Path.Combine(la, @"Opera Software\Opera Stable"), true)
                .Concat(ChromiumCache(Path.Combine(la, @"Opera Software\Opera GX Stable"), true)).ToList() });
        Add(new() { Category = "Tarayıcı", Name = "Firefox önbelleği",
            Description = "Sitelerin geçici kopyaları. Şifreler, geçmiş ve oturumlar silinmez.",
            Paths = SafeDirs(Path.Combine(la, @"Mozilla\Firefox\Profiles")).Select(p => Path.Combine(p, "cache2")).ToList() });

        // Geliştirici önbellekleri
        Add(new() { Category = "Geliştirici", Name = "npm önbelleği",
            Description = "İndirilmiş npm paketlerinin kopyası. Silinirse sonraki npm install paketleri yeniden indirir.",
            Paths = P(Path.Combine(la, "npm-cache")) });
        Add(new() { Category = "Geliştirici", Name = "Yarn önbelleği",
            Description = "Yarn'ın indirdiği paketler. Gerekince yeniden iner.",
            Paths = P(Path.Combine(la, @"Yarn\Cache")) });
        Add(new() { Category = "Geliştirici", Name = "pip önbelleği",
            Description = "pip'in indirdiği paket dosyaları. Kurulu paketler etkilenmez.",
            Paths = P(Path.Combine(la, @"pip\cache")) });
        Add(new() { Category = "Geliştirici", Name = "uv önbelleği",
            Description = "uv'nin paket önbelleği. Mevcut sanal ortamlar çalışmaya devam eder, yeni kurulumlar yeniden indirir.",
            Paths = P(Path.Combine(la, @"uv\cache")) });
        Add(new() { Category = "Geliştirici", Name = "NuGet HTTP önbelleği",
            Description = "NuGet'in indirme önbelleği. Paket deposu ayrı, ona dokunulmaz.",
            Paths = P(Path.Combine(la, @"NuGet\v3-cache"), Path.Combine(la, @"NuGet\plugins-cache")) });
        Add(new() { Category = "Geliştirici", Name = "NuGet paket deposu",
            Description = @"~\.nuget\packages. Silinirse .NET projeleri ilk derlemede paketleri yeniden indirir; internet yoksa derlenmez.",
            Paths = P(Path.Combine(up, @".nuget\packages")), Careful = true });
        Add(new() { Category = "Geliştirici", Name = "Gradle önbelleği",
            Description = "Android/Gradle bağımlılıkları. Silinirse ilk derleme uzun sürer, her şey yeniden iner.",
            Paths = P(Path.Combine(up, @".gradle\caches")), Careful = true });
        Add(new() { Category = "Geliştirici", Name = "Eski Gradle sürümleri",
            Description = "Projelerin indirdiği Gradle dağıtımları. Hangi proje hangisini istiyorsa onu tekrar indirir.",
            Paths = P(Path.Combine(up, @".gradle\wrapper\dists")), Careful = true });
        Add(new() { Category = "Geliştirici", Name = "Go derleme önbelleği",
            Description = "go build önbelleği. Sonraki derleme biraz uzun sürer.",
            Paths = P(Path.Combine(la, "go-build")) });
        Add(new() { Category = "Geliştirici", Name = "Playwright tarayıcıları",
            Description = "Test için indirilmiş Chromium/Firefox/WebKit. Gerekince 'npx playwright install' ile geri gelir.",
            Paths = P(Path.Combine(la, "ms-playwright")), Careful = true });
        Add(new() { Category = "Geliştirici", Name = "Arduino indirme artıkları",
            Description = "Kart ve kütüphane kurulumundan kalan arşiv dosyaları. Kurulu kartlar etkilenmez.",
            Paths = P(Path.Combine(la, @"Arduino15\staging")) });

        var editorCaches = new List<string>();
        foreach (var app in new[] { "Code", "Antigravity", "Cursor", "Code - Insiders" })
            foreach (var sub in new[] { "Cache", "CachedData", "CachedExtensionVSIXs", "Code Cache", "GPUCache", "logs" })
                editorCaches.Add(Path.Combine(ra, app, sub));
        Add(new() { Category = "Geliştirici", Name = "VS Code ve benzeri editör önbellekleri",
            Description = "Editörlerin önbellek ve log klasörleri. Ayarlar ve eklentiler silinmez. Editör açıksa bazı dosyalar atlanır.",
            Paths = editorCaches.Where(Directory.Exists).ToList() });

        return list;
    }

    private static List<string> ChromiumCache(string userData, bool rootIsProfile)
    {
        var result = new List<string>();
        if (!Directory.Exists(userData)) return result;
        foreach (var top in new[] { "ShaderCache", "GrShaderCache", "GraphiteDawnCache" })
            result.Add(Path.Combine(userData, top));

        var profiles = SafeDirs(userData).Where(d =>
        {
            var n = Path.GetFileName(d);
            return n == "Default" || n.StartsWith("Profile ") || n == "Guest Profile";
        }).ToList();
        if (rootIsProfile) profiles.Add(userData);

        foreach (var p in profiles)
            foreach (var sub in new[] { "Cache", "Code Cache", "GPUCache", "DawnGraphiteCache", "DawnWebGPUCache" })
                result.Add(Path.Combine(p, sub));
        return result.Where(Directory.Exists).ToList();
    }

    private static IEnumerable<string> SafeDirs(string path)
    {
        try { return Directory.Exists(path) ? Directory.GetDirectories(path) : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    public static long Measure(CleanupTarget t)
    {
        if (t.IsRecycleBin) return FileOps.RecycleBinSize();
        return t.Paths.Sum(p => FileOps.DirSize(p, t.CutoffUtc));
    }

    public static long Clean(CleanupTarget t)
    {
        if (t.IsRecycleBin)
        {
            long before = FileOps.RecycleBinSize();
            FileOps.EmptyRecycleBin();
            return Math.Max(0, before - FileOps.RecycleBinSize());
        }
        return t.Paths.Sum(p => FileOps.DeleteContents(p, t.CutoffUtc));
    }
}
