using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using PcVerim.Helpers;
using PcVerim.Services;

namespace PcVerim.Views;

public partial class StartupView : UserControl
{
    private List<StartupItem> _items = new();
    private bool _started;

    public StartupView()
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
        ReloadBtn.IsEnabled = false;
        try
        {
            _items = await Task.Run(StartupService.Load);
            StartGrid.ItemsSource = _items;
            UpdateSummary();
        }
        finally
        {
            ReloadBtn.IsEnabled = true;
        }
    }

    private void UpdateSummary()
    {
        int on = _items.Count(i => i.Enabled);
        Summary.Text = $"{_items.Count} kayıt, {on} tanesi açık.";
    }

    private void Switch_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not StartupItem item) return;
        bool want = item.Enabled; // bağlama değeri zaten güncelledi
        try
        {
            StartupService.SetEnabled(item, want);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            item.Enabled = !want;
            Shell.AskAdmin($"{item.Name} tüm kullanıcılar için kayıtlı; değiştirmek için yönetici izni gerekiyor.");
        }
        catch (Exception ex)
        {
            item.Enabled = !want;
            Shell.Warn("Değiştirilemedi: " + ex.Message);
        }
        UpdateSummary();
    }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private void OpenFolder_Click(object sender, RoutedEventArgs e) =>
        Shell.ShowInExplorer(Environment.GetFolderPath(Environment.SpecialFolder.Startup));

    private void TaskManager_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("taskmgr.exe", "/7 /startup") { UseShellExecute = true }); }
        catch (Exception ex) { Shell.Warn(ex.Message); }
    }
}
