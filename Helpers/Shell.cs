using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Windows;

namespace PcVerim.Helpers;

public static class Shell
{
    public static bool IsAdmin { get; } =
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public static void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Warn("Açılamadı: " + ex.Message);
        }
    }

    public static void ShowInExplorer(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(path)) Process.Start("explorer.exe", $"\"{path}\"");
            else Warn("Konum bulunamadı:\n" + path);
        }
        catch (Exception ex)
        {
            Warn("Gezgin açılamadı: " + ex.Message);
        }
    }

    public static (int Code, string Output) Run(string file, string args, int timeoutMs = 60000)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return (-1, "Zaman aşımı");
            }
            return (p.ExitCode, stdout.Result + stderr.Result);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    public static bool RestartAsAdmin()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            Application.Current.Shutdown();
            return true;
        }
        catch (Win32Exception)
        {
            return false; // kullanıcı UAC penceresinde "Hayır" dedi
        }
    }

    public static void AskAdmin(string reason)
    {
        if (Confirm(reason + "\n\nPC Verim yönetici olarak yeniden açılsın mı?"))
            RestartAsAdmin();
    }

    public static bool Confirm(string text) =>
        MessageBox.Show(text, "PC Verim", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public static void Info(string text) =>
        MessageBox.Show(text, "PC Verim", MessageBoxButton.OK, MessageBoxImage.Information);

    public static void Warn(string text) =>
        MessageBox.Show(text, "PC Verim", MessageBoxButton.OK, MessageBoxImage.Warning);
}

public static class CommandLine
{
    /// <summary>"C:\a b\x.exe" -arg  →  (C:\a b\x.exe, -arg)</summary>
    public static (string File, string Args) Split(string command)
    {
        var cmd = Environment.ExpandEnvironmentVariables(command.Trim());
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            if (end > 0) return (cmd[1..end], cmd[(end + 1)..].Trim());
        }
        int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) return (cmd[..(exe + 4)], cmd[(exe + 4)..].Trim());
        int space = cmd.IndexOf(' ');
        return space > 0 ? (cmd[..space], cmd[(space + 1)..]) : (cmd, "");
    }

    public static string Exe(string command) => string.IsNullOrWhiteSpace(command) ? "" : Split(command).File;
}
