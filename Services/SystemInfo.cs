using System.Text.RegularExpressions;
using Microsoft.Win32;
using PcVerim.Helpers;

namespace PcVerim.Services;

public sealed record RamModule(string Slot, long Capacity, int RatedSpeed, int ConfiguredSpeed,
    string Manufacturer, string PartNumber, string Type, bool SoDimm);

public sealed record GpuInfo(string Name, string DriverVersion, DateTime? DriverDate, long Vram,
    int Width, int Height, int Refresh)
{
    public string FriendlyVersion => DriverService.FriendlyVersion(Name, DriverVersion);

    public bool IsDiscrete =>
        Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
        Name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase) ||
        Regex.IsMatch(Name, @"Arc\(TM\)\s*[AB]\d|Arc [AB]\d", RegexOptions.IgnoreCase);

    public string ShortName => Regex.Replace(Name, @"\((R|TM)\)", "").Replace("  ", " ").Trim();
}

public sealed record DiskInfo(string Model, string Media, string Bus, long Size, string Health, bool Healthy);

public sealed record PowerScheme(Guid Id, string Name);

public sealed class SystemSnapshot
{
    public string Manufacturer { get; set; } = "";
    public string Model { get; set; } = "";
    public string OsName { get; set; } = "";
    public string OsVersion { get; set; } = "";
    public string CpuName { get; set; } = "";
    public int Cores { get; set; }
    public int Threads { get; set; }
    public int BaseClockMhz { get; set; }
    public long VisibleRam { get; set; }
    public int RamSlots { get; set; }
    public List<RamModule> Ram { get; } = new();
    public List<GpuInfo> Gpus { get; } = new();
    public List<DiskInfo> Disks { get; } = new();
    public List<PowerScheme> Schemes { get; set; } = new();
    public PowerScheme? ActiveScheme { get; set; }
    public bool OnAc { get; set; }
    public bool HasBattery { get; set; }
    public int? BatteryPercent { get; set; }
    public TimeSpan Uptime { get; set; }
    public bool FastStartup { get; set; }
    public string BiosVersion { get; set; } = "";
    public DateTime? BiosDate { get; set; }

    public long InstalledRam
    {
        get
        {
            long sum = Ram.Sum(r => r.Capacity);
            return sum > 0 ? sum : VisibleRam;
        }
    }

    public string RamType => Ram.FirstOrDefault(r => r.Type != "")?.Type ?? "";

    /// <summary>Tek modül takılı ve boş yuva var (lehimli LPDDR değil).</summary>
    public bool SingleChannel => Ram.Count == 1 && !RamType.StartsWith("LPDDR") && RamSlots != 1;

    public string ModelName
    {
        get
        {
            var model = Model.Split('_')[0].Trim();
            var brand = Manufacturer.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (brand.StartsWith("ASUS", StringComparison.OrdinalIgnoreCase)) brand = "ASUS";
            if (brand is "" or "System" or "To" || model.StartsWith(brand, StringComparison.OrdinalIgnoreCase))
                return model;
            return $"{brand} {model}";
        }
    }
}

public static class SystemInfo
{
    public static SystemSnapshot Collect()
    {
        var s = new SystemSnapshot();

        var cs = Wmi.Query("SELECT Manufacturer, Model, TotalPhysicalMemory FROM Win32_ComputerSystem").FirstOrDefault();
        if (cs != null)
        {
            s.Manufacturer = cs.S("Manufacturer") ?? "";
            s.Model = cs.S("Model") ?? "";
            s.VisibleRam = cs.L("TotalPhysicalMemory");
        }

        var os = Wmi.Query("SELECT Caption, LastBootUpTime FROM Win32_OperatingSystem").FirstOrDefault();
        if (os != null)
        {
            s.OsName = (os.S("Caption") ?? "Windows").Replace("Microsoft ", "");
            if (os.Dt("LastBootUpTime") is { } boot) s.Uptime = DateTime.Now - boot;
        }
        try
        {
            using var cv = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var display = cv?.GetValue("DisplayVersion") as string;
            var build = cv?.GetValue("CurrentBuild") as string;
            var ubr = cv?.GetValue("UBR");
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(display)) parts.Add(display);
            if (!string.IsNullOrEmpty(build)) parts.Add($"derleme {build}{(ubr != null ? "." + ubr : "")}");
            s.OsVersion = string.Join(" • ", parts);
        }
        catch { }

        var cpus = Wmi.Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor");
        if (cpus.Count > 0)
        {
            s.CpuName = CleanCpu(cpus[0].S("Name") ?? "");
            s.Cores = (int)cpus.Sum(c => c.L("NumberOfCores"));
            s.Threads = (int)cpus.Sum(c => c.L("NumberOfLogicalProcessors"));
            s.BaseClockMhz = (int)cpus[0].L("MaxClockSpeed");
        }

        foreach (var m in Wmi.Query("SELECT DeviceLocator, Capacity, Speed, ConfiguredClockSpeed, Manufacturer, PartNumber, SMBIOSMemoryType, FormFactor FROM Win32_PhysicalMemory"))
        {
            s.Ram.Add(new RamModule(
                m.S("DeviceLocator") ?? "",
                m.L("Capacity"),
                (int)m.L("Speed"),
                (int)m.L("ConfiguredClockSpeed"),
                m.S("Manufacturer") ?? "",
                m.S("PartNumber") ?? "",
                MemType((int)m.L("SMBIOSMemoryType")),
                m.L("FormFactor") == 12));
        }
        s.RamSlots = (int)Wmi.Query("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray").Sum(a => a.L("MemoryDevices"));

        var vram = ReadVram();
        foreach (var g in Wmi.Query("SELECT Name, DriverVersion, DriverDate, AdapterRAM, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate FROM Win32_VideoController"))
        {
            var name = g.S("Name") ?? "Ekran kartı";
            long mem = vram.TryGetValue(name, out var v) ? v : g.L("AdapterRAM");
            s.Gpus.Add(new GpuInfo(name, g.S("DriverVersion") ?? "", g.Dt("DriverDate"), mem,
                (int)g.L("CurrentHorizontalResolution"), (int)g.L("CurrentVerticalResolution"), (int)g.L("CurrentRefreshRate")));
        }

        foreach (var d in Wmi.Query("SELECT FriendlyName, MediaType, BusType, Size, HealthStatus FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage"))
        {
            int health = (int)d.L("HealthStatus");
            s.Disks.Add(new DiskInfo(
                Regex.Replace(d.S("FriendlyName") ?? "Disk", @"^NVMe\s+", ""),
                (int)d.L("MediaType") switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "" },
                (int)d.L("BusType") switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", 8 => "RAID", 10 => "SAS", _ => "" },
                d.L("Size"),
                health switch { 0 => "Sağlıklı", 1 => "Uyarı veriyor", 2 => "Sağlıksız", _ => "Bilinmiyor" },
                health == 0));
        }

        var bios = Wmi.Query("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS").FirstOrDefault();
        if (bios != null)
        {
            s.BiosVersion = bios.S("SMBIOSBIOSVersion") ?? "";
            s.BiosDate = bios.Dt("ReleaseDate");
        }

        s.Schemes = PowerPlans.List();
        var active = PowerPlans.Active();
        if (active is { } a)
            s.ActiveScheme = s.Schemes.FirstOrDefault(x => x.Id == a) ?? new PowerScheme(a, PowerPlans.Name(a));

        if (Native.GetSystemPowerStatus(out var ps))
        {
            s.OnAc = ps.ACLineStatus == 1;
            s.HasBattery = ps.BatteryFlag != 255 && (ps.BatteryFlag & 128) == 0;
            if (s.HasBattery && ps.BatteryLifePercent <= 100) s.BatteryPercent = ps.BatteryLifePercent;
        }

        try
        {
            using var pk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power");
            s.FastStartup = pk?.GetValue("HiberbootEnabled") is int hb && hb == 1;
        }
        catch { }

        return s;
    }

    private static Dictionary<string, long> ReadVram()
    {
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls == null) return result;
            foreach (var sub in cls.GetSubKeyNames())
            {
                if (!int.TryParse(sub, out _)) continue;
                try
                {
                    using var k = cls.OpenSubKey(sub);
                    if (k?.GetValue("DriverDesc") is not string desc) continue;
                    long mem = k.GetValue("HardwareInformation.qwMemorySize") switch
                    {
                        long l => l,
                        byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0),
                        _ => 0
                    };
                    if (mem == 0)
                    {
                        mem = k.GetValue("HardwareInformation.MemorySize") switch
                        {
                            int i => (uint)i,
                            long l => l,
                            byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b, 0),
                            _ => 0
                        };
                    }
                    if (mem > 0) result[desc] = mem;
                }
                catch { }
            }
        }
        catch { }
        return result;
    }

    private static string CleanCpu(string name)
    {
        name = Regex.Replace(name, @"\((R|TM|r|tm)\)", "");
        name = Regex.Replace(name, @"^\d+(th|st|nd|rd) Gen\s+", "");
        name = Regex.Replace(name, @"\s+CPU\s*@.*$", "");
        name = Regex.Replace(name, @"\s+@.*$", "");
        name = Regex.Replace(name, @"\s{2,}", " ");
        return name.Trim();
    }

    private static string MemType(int t) => t switch
    {
        20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4",
        27 => "LPDDR", 28 => "LPDDR2", 29 => "LPDDR3", 30 => "LPDDR4",
        34 => "DDR5", 35 => "LPDDR5",
        _ => ""
    };
}
