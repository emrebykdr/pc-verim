using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PcVerim.Helpers;
using PcVerim.Services;

namespace PcVerim.Views;

public partial class DashboardView : UserControl
{
    private readonly LiveStats _live = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private SystemSnapshot? _snapshot;
    private bool _started;
    private int _ticks;

    public DashboardView()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Tick();
        Loaded += async (_, _) =>
        {
            _timer.Start();
            Tick();
            if (_started) return;
            _started = true;
            await ReloadAsync();
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    private void Tick()
    {
        double cpu = _live.Cpu();
        CpuValue.Text = Fmt.Pct(cpu);
        CpuSpark.Push(cpu);

        var (total, avail, load) = LiveStats.Memory();
        RamValue.Text = Fmt.Pct(load);
        RamSub.Text = $"{Fmt.Size(total - avail)} / {Fmt.Size(total)} kullanımda";
        RamSpark.Push(load);

        if (_ticks++ % 5 == 0)
        {
            UpdateDiskTile();
            UpdatePowerTile();
        }
    }

    private void UpdateDiskTile()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var d = new DriveInfo(root);
            if (!d.IsReady) return;
            double used = 100.0 * (d.TotalSize - d.AvailableFreeSpace) / d.TotalSize;
            DiskLabel.Text = $"Sistem diski ({root.TrimEnd('\\')})";
            DiskValue.Text = Fmt.Size(d.AvailableFreeSpace);
            DiskSub.Text = $"boş • toplam {Fmt.Size(d.TotalSize)}, {Fmt.Pct(used)} dolu";
            DiskBar.Value = used;
            DiskBar.Foreground = Theme.Brush(used >= 90 ? "BadBrush" : used >= 80 ? "WarnBrush" : "AccentBrush");
        }
        catch { }
    }

    private void UpdatePowerTile()
    {
        var (onAc, battery) = LiveStats.Power();
        PowerValue.Text = onAc ? "Prizde" : battery is { } b ? $"Pil %{b}" : "Pilde";
        if (onAc && battery is { } pct) PowerValue.Text += $" · %{pct}";

        var active = PowerPlans.Active();
        if (active is { } id)
        {
            var name = _snapshot?.Schemes.FirstOrDefault(s => s.Id == id)?.Name ?? PowerPlans.Name(id);
            PowerSub.Text = $"Güç planı: {name}";
            PowerSub.Foreground = Theme.Brush(onAc && PowerPlans.IsQuiet(name) ? "WarnBrush" : "MutedBrush");
        }
        if (_snapshot != null)
            UptimeText.Text = $"Açık kalma süresi: {Fmt.Span(_snapshot.Uptime + TimeSpan.FromSeconds(_ticks))}";
    }

    public async Task ReloadAsync()
    {
        RefreshBtn.IsEnabled = false;
        AdviceLoading.Visibility = Visibility.Visible;
        AdviceLoading.Text = "Sistem inceleniyor, birkaç saniye sürer…";
        AdviceList.ItemsSource = null;
        AdviceCount.Text = "";
        try
        {
            var report = await Task.Run(Advisor.Run);
            _snapshot = report.System;
            _ticks = 0;

            var s = report.System;
            SubTitle.Text = $"{s.ModelName}  ·  {s.OsName}";
            CpuSub.Text = s.CpuName;
            MainWindow.Current?.SetMachine($"{s.ModelName}\n{s.CpuName}");

            AdviceList.ItemsSource = report.Advice;
            int important = report.Advice.Count(a => a.Level is Level.Bad or Level.Warn);
            AdviceCount.Text = important > 0 ? $"{important} önemli, {report.Advice.Count - important} öneri" : $"{report.Advice.Count} not";
            HardwareList.ItemsSource = report.Hardware;
            AdviceLoading.Visibility = Visibility.Collapsed;

            UpdateDiskTile();
            UpdatePowerTile();
        }
        catch (Exception ex)
        {
            AdviceLoading.Text = "Bilgiler alınamadı: " + ex.Message;
        }
        finally
        {
            RefreshBtn.IsEnabled = true;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await ReloadAsync();
}
