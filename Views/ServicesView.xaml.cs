using System.Windows;
using System.Windows.Controls;
using PcVerim.Helpers;
using PcVerim.Services;

namespace PcVerim.Views;

public partial class ServicesView : UserControl
{
    private List<ServiceItem> _items = new();
    private bool _started;

    public ServicesView()
    {
        InitializeComponent();
        AdminBanner.Visibility = Shell.IsAdmin ? Visibility.Collapsed : Visibility.Visible;
        Loaded += async (_, _) =>
        {
            if (_started) return;
            _started = true;
            await LoadAsync();
        };
    }

    private async Task LoadAsync()
    {
        ReloadBtn.IsEnabled = false;
        Summary.Text = "Okunuyor…";
        try
        {
            bool all = ShowMs.IsChecked == true;
            _items = await Task.Run(() => BackgroundServices.Load(all));
            SvcGrid.ItemsSource = _items;
            int running = _items.Count(s => s.IsRunning);
            long ram = _items.Where(s => s.IsRunning).Sum(s => s.Ram);
            Summary.Text = (all ? "Windows'la başlayan ya da çalışan tüm hizmetler." : "Windows'la birlikte başlayan, Microsoft dışı hizmetler.") +
                           $"  {_items.Count} hizmet, {running} tanesi çalışıyor, toplam {Fmt.Size(ram)} RAM.";
        }
        finally
        {
            ReloadBtn.IsEnabled = true;
        }
    }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await LoadAsync();
    private async void ShowMs_Click(object sender, RoutedEventArgs e) => await LoadAsync();
    private void Admin_Click(object sender, RoutedEventArgs e) => Shell.RestartAsAdmin();

    private ServiceItem? Selected()
    {
        if (SvcGrid.SelectedItem is ServiceItem s) return s;
        Shell.Info("Listeden bir hizmet seç.");
        return null;
    }

    private bool CheckAdmin()
    {
        if (Shell.IsAdmin) return true;
        Shell.AskAdmin("Hizmetleri değiştirmek için yönetici izni gerekiyor.");
        return false;
    }

    private async Task RunAsync(ServiceItem s, string method, object[] args, Action onSuccess)
    {
        try
        {
            uint code = await Task.Run(() => BackgroundServices.Invoke(s.Name, method, args));
            if (code == 0) onSuccess();
            else Shell.Warn($"{s.DisplayName}: {BackgroundServices.ErrorText(code)}");
        }
        catch (Exception ex)
        {
            Shell.Warn($"{s.DisplayName}: {ex.Message}");
        }
    }

    private async void Manual_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is not { } s || !CheckAdmin()) return;
        if (s.IsMicrosoft && !Shell.Confirm($"{s.DisplayName} bir Windows hizmeti. Başlangıç türünü değiştirmek bazı özellikleri bozabilir. Emin misin?"))
            return;
        await RunAsync(s, "ChangeStartMode", new object[] { "Manual" }, () => s.StartMode = "Manual");
    }

    private async void Auto_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is not { } s || !CheckAdmin()) return;
        await RunAsync(s, "ChangeStartMode", new object[] { "Automatic" }, () => s.StartMode = "Auto");
    }

    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is not { } s || !CheckAdmin()) return;
        var warn = s.IsMicrosoft ? "\n\nBu bir Windows hizmeti; durdurmak bazı özellikleri geçici olarak bozabilir." : "";
        if (!Shell.Confirm($"{s.DisplayName} durdurulsun mu? Bilgisayar yeniden başlayınca başlangıç türüne göre tekrar açılabilir.{warn}")) return;
        await RunAsync(s, "StopService", Array.Empty<object>(), () => s.State = "Stopped");
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is not { } s || !CheckAdmin()) return;
        await RunAsync(s, "StartService", Array.Empty<object>(), () => s.State = "Running");
    }
}
