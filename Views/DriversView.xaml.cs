using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PcVerim.Helpers;
using PcVerim.Services;

namespace PcVerim.Views;

public partial class DriversView : UserControl
{
    private List<DriverRow> _drivers = new();
    private ICollectionView? _view;
    private bool _started;
    private string _supportUrl = "https://www.asus.com/tr/support/download-center/";

    public DriversView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (_started) return;
            _started = true;
            await LoadAsync();
        };
    }

    private async Task LoadAsync()
    {
        var gpuTask = Task.Run(SystemInfo.Collect);
        var problemTask = Task.Run(DriverService.LoadProblems);
        var driverTask = Task.Run(DriverService.LoadDrivers);

        try
        {
            var snap = await gpuTask;
            GpuList.ItemsSource = snap.Gpus.Select(g => new GpuCard(g)).ToList();
            _supportUrl = SupportUrl(snap.Manufacturer);
            SupportBtn.Content = snap.Manufacturer.Contains("ASUS", StringComparison.OrdinalIgnoreCase)
                ? $"ASUS destek ({snap.Model.Split('_')[0]})"
                : "Üretici destek sayfası";
        }
        catch { }

        try
        {
            var problems = await problemTask;
            ProblemList.ItemsSource = problems;
            ProblemStatus.Text = problems.Count == 0
                ? "Sorunlu aygıt yok, hepsi çalışıyor."
                : $"{problems.Count} aygıt düzgün çalışmıyor.";
            ProblemStatus.Foreground = Theme.Brush(problems.Count == 0 ? "GoodBrush" : "WarnBrush");
            ProblemButtons.Visibility = problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch { }

        try
        {
            _drivers = await driverTask;
            _view = CollectionViewSource.GetDefaultView(_drivers);
            _view.Filter = o => o is DriverRow d && MatchDriver(d);
            DriverGrid.ItemsSource = _view;
            UpdateDriverStatus();
        }
        catch (Exception ex)
        {
            DriverStatus.Text = "Sürücü listesi okunamadı: " + ex.Message;
        }
    }

    private static string SupportUrl(string manufacturer)
    {
        var m = manufacturer.ToLowerInvariant();
        if (m.Contains("asus")) return "https://www.asus.com/tr/support/download-center/";
        if (m.Contains("lenovo")) return "https://pcsupport.lenovo.com/";
        if (m.Contains("hp")) return "https://support.hp.com/tr-tr/drivers";
        if (m.Contains("dell")) return "https://www.dell.com/support/home/tr-tr";
        if (m.Contains("acer")) return "https://www.acer.com/tr-tr/support";
        if (m.Contains("msi") || m.Contains("micro-star")) return "https://www.msi.com/support";
        return "ms-settings:windowsupdate";
    }

    private bool MatchDriver(DriverRow d)
    {
        if (HideMs.IsChecked == true && d.IsMicrosoft) return false;
        var q = DriverSearch.Text.Trim();
        return q.Length == 0 ||
               d.Device.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
               d.Provider.Contains(q, StringComparison.CurrentCultureIgnoreCase);
    }

    private void UpdateDriverStatus()
    {
        if (_view == null) return;
        int shown = _view.Cast<object>().Count();
        int old = _drivers.Count(d => !d.IsMicrosoft && d.AgeDays > 365 * 3);
        DriverStatus.Text = $"{_drivers.Count} sürücü, {shown} tanesi gösteriliyor. Üretici sürücülerinden {old} tanesi 3 yıldan eski; " +
                            "çoğu donanım için bu normal, sorun yoksa güncellemek şart değil.";
    }

    private void DriverFilter_Changed(object sender, RoutedEventArgs e)
    {
        _view?.Refresh();
        UpdateDriverStatus();
    }

    private void DriverSearch_Changed(object sender, TextChangedEventArgs e)
    {
        _view?.Refresh();
        UpdateDriverStatus();
    }

    private void Vendor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url }) Shell.Open(url);
    }

    private void DevMgr_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true }); }
        catch (Exception ex) { Shell.Warn(ex.Message); }
    }

    private void Support_Click(object sender, RoutedEventArgs e) => Shell.Open(_supportUrl);

    private void WuOpen_Click(object sender, RoutedEventArgs e) => Shell.Open("ms-settings:windowsupdate-optionalupdates");

    private async void WuSearch_Click(object sender, RoutedEventArgs e)
    {
        WuBtn.IsEnabled = false;
        WuList.ItemsSource = null;
        WuStatus.Text = "Windows Update'e soruluyor… Bu 1-2 dakika sürebilir.";
        WuStatus.Foreground = Theme.Brush("MutedBrush");
        try
        {
            var updates = await Task.Run(DriverService.SearchWindowsUpdate);
            WuList.ItemsSource = updates;
            if (updates.Count == 0)
            {
                WuStatus.Text = "Windows Update'te bekleyen sürücü güncellemesi yok.";
                WuStatus.Foreground = Theme.Brush("GoodBrush");
            }
            else
            {
                WuStatus.Text = $"{updates.Count} sürücü güncellemesi bekliyor. Kurmak için 'Windows Update'i aç' → Gelişmiş seçenekler → İsteğe bağlı güncellemeler.";
                WuStatus.Foreground = Theme.Brush("WarnBrush");
            }
        }
        catch (Exception ex)
        {
            WuStatus.Text = "Arama yapılamadı: " + ex.Message + " İnternet bağlantısını kontrol edip tekrar dene ya da Windows Update'i elle aç.";
            WuStatus.Foreground = Theme.Brush("WarnBrush");
        }
        finally
        {
            WuBtn.IsEnabled = true;
        }
    }
}

public sealed class GpuCard
{
    public GpuCard(GpuInfo g)
    {
        Name = g.ShortName;
        VersionText = $"Sürücü {g.FriendlyVersion}  ·  {Fmt.Date(g.DriverDate)}";
        var days = g.DriverDate is { } d ? (DateTime.Now - d).TotalDays : 0;
        AgeText = g.DriverDate == null ? "" : days > 365 ? $"{Fmt.Ago(g.DriverDate)} çıkmış, yenisi büyük ihtimalle var" : $"{Fmt.Ago(g.DriverDate)} çıkmış";
        AgeBrush = Theme.Brush(days > 365 ? "WarnBrush" : "MutedBrush");
        Url = DriverService.VendorUrl(g.Name);
        ButtonText = g.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ? "NVIDIA sürücü sayfası"
            : g.Name.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? "Intel sürücü asistanı"
            : "Üretici sürücü sayfası";
        ButtonVisibility = Url != null ? Visibility.Visible : Visibility.Collapsed;
    }

    public string Name { get; }
    public string VersionText { get; }
    public string AgeText { get; }
    public Brush AgeBrush { get; }
    public string? Url { get; }
    public string ButtonText { get; }
    public Visibility ButtonVisibility { get; }
}
