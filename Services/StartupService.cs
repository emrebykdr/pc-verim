using System.Text.RegularExpressions;
using Microsoft.Win32;
using PcVerim.Helpers;

namespace PcVerim.Services;

public enum StartupSource { UserRun, MachineRun, MachineRun32, UserFolder, CommonFolder }

public sealed class StartupItem : ObservableObject
{
    private const string ApprovedBase = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public string Name { get; init; } = "";
    public string ValueName { get; init; } = "";
    public string Command { get; init; } = "";
    public StartupSource Source { get; init; }
    public string Advice { get; set; } = "";

    private bool _enabled;
    public bool Enabled
    {
        get => _enabled;
        set { if (Set(ref _enabled, value)) Raise(nameof(StateText)); }
    }
    public string StateText => _enabled ? "Açık" : "Kapalı";

    public bool AllUsers => Source is StartupSource.MachineRun or StartupSource.MachineRun32 or StartupSource.CommonFolder;

    public string SourceText => Source switch
    {
        StartupSource.UserRun => "Kayıt defteri",
        StartupSource.MachineRun or StartupSource.MachineRun32 => "Kayıt defteri (tüm kullanıcılar)",
        StartupSource.UserFolder => "Başlangıç klasörü",
        _ => "Başlangıç klasörü (tüm kullanıcılar)"
    };

    internal RegistryHive ApprovedHive => AllUsers ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;

    internal string ApprovedPath => Source switch
    {
        StartupSource.MachineRun32 => ApprovedBase + "Run32",
        StartupSource.UserFolder or StartupSource.CommonFolder => ApprovedBase + "StartupFolder",
        _ => ApprovedBase + "Run"
    };
}

/// <summary>
/// Görev Yöneticisi'ndeki "Başlangıç uygulamaları" ile aynı kaynakları okur ve aynı yöntemle (StartupApproved) açıp kapatır.
/// Kapatmak programı silmez; istediğin zaman geri açılır.
/// </summary>
public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static List<StartupItem> Load()
    {
        var list = new List<StartupItem>();
        ReadRun(list, RegistryHive.CurrentUser, RegistryView.Registry64, StartupSource.UserRun);
        ReadRun(list, RegistryHive.LocalMachine, RegistryView.Registry64, StartupSource.MachineRun);
        ReadRun(list, RegistryHive.LocalMachine, RegistryView.Registry32, StartupSource.MachineRun32);
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupSource.UserFolder);
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StartupSource.CommonFolder);
        return list.OrderByDescending(i => i.Enabled).ThenBy(i => i.Name).ToList();
    }

    private static void ReadRun(List<StartupItem> list, RegistryHive hive, RegistryView view, StartupSource source)
    {
        try
        {
            using var b = RegistryKey.OpenBaseKey(hive, view);
            using var k = b.OpenSubKey(RunKey);
            if (k == null) return;
            foreach (var v in k.GetValueNames())
            {
                if (string.IsNullOrEmpty(v)) continue;
                var cmd = k.GetValue(v)?.ToString() ?? "";
                var item = new StartupItem { Name = PrettyName(v), ValueName = v, Command = cmd, Source = source };
                item.Enabled = IsEnabled(item);
                item.Advice = StartupAdvice.For(v, cmd);
                list.Add(item);
            }
        }
        catch { }
    }

    private static void ReadFolder(List<StartupItem> list, string dir, StartupSource source)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        try
        {
            foreach (var file in Directory.GetFiles(dir))
            {
                var fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var cmd = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutTarget(file) ?? file : file;
                var item = new StartupItem
                {
                    Name = Path.GetFileNameWithoutExtension(file),
                    ValueName = fileName,
                    Command = cmd,
                    Source = source
                };
                item.Enabled = IsEnabled(item);
                item.Advice = StartupAdvice.For(item.Name, cmd);
                list.Add(item);
            }
        }
        catch { }
    }

    private static string PrettyName(string valueName)
    {
        var n = Regex.Replace(valueName, @"_[0-9A-F]{20,}$", "", RegexOptions.IgnoreCase);
        return n switch
        {
            "MicrosoftEdgeAutoLaunch" => "Microsoft Edge",
            "SecurityHealth" => "Windows Güvenliği simgesi",
            _ => n
        };
    }

    private static string? ShortcutTarget(string lnk)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return null;
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic shortcut = shell.CreateShortcut(lnk);
            string target = shortcut.TargetPath;
            string args = shortcut.Arguments;
            if (string.IsNullOrEmpty(target)) return null;
            return string.IsNullOrEmpty(args) ? target : $"\"{target}\" {args}";
        }
        catch
        {
            return null;
        }
    }

    private static bool IsEnabled(StartupItem item)
    {
        try
        {
            using var b = RegistryKey.OpenBaseKey(item.ApprovedHive, RegistryView.Registry64);
            using var k = b.OpenSubKey(item.ApprovedPath);
            if (k?.GetValue(item.ValueName) is byte[] d && d.Length > 0) return (d[0] & 1) == 0;
        }
        catch { }
        return true;
    }

    /// <exception cref="UnauthorizedAccessException">Tüm kullanıcılara ait kayıtta yönetici izni yoksa.</exception>
    public static void SetEnabled(StartupItem item, bool enabled)
    {
        using var b = RegistryKey.OpenBaseKey(item.ApprovedHive, RegistryView.Registry64);
        using var k = b.CreateSubKey(item.ApprovedPath, true);
        var data = new byte[12];
        data[0] = enabled ? (byte)2 : (byte)3;
        if (!enabled) BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(data, 4);
        k.SetValue(item.ValueName, data, RegistryValueKind.Binary);
    }
}

public static class StartupAdvice
{
    private static bool Any(string s, params string[] keys) => keys.Any(k => s.Contains(k, StringComparison.OrdinalIgnoreCase));

    public static string For(string name, string command)
    {
        var s = name + " " + command;
        if (Any(s, "SecurityHealth")) return "Windows Güvenliği'nin simgesi. Açık kalsın.";
        if (Any(s, "steam", "EpicGames", "RiotClient", "Rockstar", "Battle.net", "EADesktop", "Ubisoft", "GalaxyClient"))
            return "Oyun başlatıcısı. Oyunu açınca kendisi başlar, açılışta gerek yok.";
        if (Any(s, "Docker")) return "Açılışta WSL sanal makinesini de başlatır ve RAM tutar. Gerektiğinde elle aç.";
        if (Any(s, "OneDrive")) return "Dosyalarını OneDrive'a eşitlemiyorsan kapatabilirsin.";
        if (Any(s, "EdgeAutoLaunch")) return "Edge'i arka planda önceden açık tutar. Kapatılabilir.";
        if (Any(s, "browser_assistant", "Browser Assistant")) return "Opera'nın yardımcı işlemi. Gerekli değil.";
        if (Any(s, "opera")) return "Tarayıcıyı Windows açılırken başlatır. Kapatılabilir.";
        if (Any(s, "ollama")) return "Model sunucusunu açılışta başlatır. Kullanacağın zaman açman yeterli.";
        if (Any(s, "Discord", "Spotify", "Telegram", "WhatsApp", "Zoom", "Teams", "Skype", "Slack"))
            return "Açılır açılmaz lazım değilse kapatılabilir.";
        if (Any(s, "GoogleDrive", "Dropbox")) return "Dosya eşitleme kullanıyorsan açık kalsın.";
        if (Any(s, "NVIDIA", "Realtek", "RtkAud", "igfx", "Intel", "ASUS", "Armoury", "Synaptics", "ELAN"))
            return "Donanım yardımcısı. Emin değilsen açık bırak.";
        return "";
    }
}
