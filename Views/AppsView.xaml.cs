using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using PcVerim.Helpers;
using PcVerim.Services;

namespace PcVerim.Views;

public partial class AppsView : UserControl
{
    private List<InstalledApp> _apps = new();
    private ICollectionView? _view;
    private string _filter = "all";
    private bool _started;
    private CancellationTokenSource? _measureCts;

    public AppsView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (_started) return;
            _started = true;
            await LoadAsync();
        };
        Unloaded += (_, _) => { };
    }

    private async Task LoadAsync()
    {
        _measureCts?.Cancel();
        ReloadBtn.IsEnabled = false;
        Summary.Text = "Kurulu uygulamalar okunuyor…";
        try
        {
            _apps = await Task.Run(AppsService.Load);
            _view = CollectionViewSource.GetDefaultView(_apps);
            _view.Filter = Matches;
            _view.SortDescriptions.Clear();
            _view.SortDescriptions.Add(new SortDescription(nameof(InstalledApp.Size), ListSortDirection.Descending));
            AppGrid.ItemsSource = _view;
            UpdateSummary(measuring: true);

            var cts = _measureCts = new CancellationTokenSource();
            var apps = _apps;
            await Task.Run(() => AppsService.MeasureSizes(apps, cts.Token));
            if (cts.IsCancellationRequested) return;
            _view.Refresh();
            UpdateSummary(measuring: false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Summary.Text = "Liste okunamadı: " + ex.Message;
        }
        finally
        {
            ReloadBtn.IsEnabled = true;
        }
    }

    private void UpdateSummary(bool measuring)
    {
        long known = _apps.Sum(a => a.Size);
        int withNote = _apps.Count(a => !string.IsNullOrEmpty(a.Note) && !a.IsSystemComponent);
        Summary.Text = $"{_apps.Count} uygulama • bilinen toplam boyut {Fmt.Size(known)} • {withNote} tanesi için öneri var" +
                       (measuring ? " • klasör boyutları ölçülüyor…" : "");
    }

    private bool Matches(object o)
    {
        if (o is not InstalledApp a) return false;
        var q = Search.Text.Trim();
        if (q.Length > 0 &&
            !a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) &&
            !a.Publisher.Contains(q, StringComparison.CurrentCultureIgnoreCase))
            return false;
        return _filter switch
        {
            "big" => a.Size >= 1024L * 1024 * 1024,
            "note" => !string.IsNullOrEmpty(a.Note) && !a.IsSystemComponent,
            "stale" => a.LastUsed is { } d && (DateTime.Now - d).TotalDays > 90,
            _ => true
        };
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => _view?.Refresh();

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag }) _filter = tag;
        _view?.Refresh();
    }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private InstalledApp? Selected()
    {
        if (AppGrid.SelectedItem is InstalledApp a) return a;
        Shell.Info("Listeden bir uygulama seç.");
        return null;
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is not { } a) return;
        var folder = a.Folder ?? a.InstallLocation;
        if (string.IsNullOrEmpty(folder)) Shell.Info("Bu uygulamanın klasörü kurulum kaydında yazmıyor.");
        else Shell.ShowInExplorer(folder);
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e) => Shell.Open("ms-settings:appsfeatures");

    private void AppGrid_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (AppGrid.SelectedItem is InstalledApp a && (a.Folder ?? a.InstallLocation) is { } f) Shell.ShowInExplorer(f);
    }

    private void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is not { } a) return;
        var msg = $"{a.Name} kaldırılsın mı?\n\nProgramın kendi kaldırma penceresi açılacak, adımları oradan takip et.";
        if (a.IsSystemComponent)
            msg = $"{a.Name} bir sistem bileşeni. Başka programlar buna ihtiyaç duyabilir ve kaldırınca çalışmayabilir.\n\nYine de kaldırılsın mı?";
        if (!Shell.Confirm(msg)) return;
        try
        {
            AppsService.Uninstall(a);
            Summary.Text = $"{a.Name} için kaldırma başlatıldı. Bitince 'Listeyi yenile'ye bas.";
        }
        catch (Exception ex)
        {
            Shell.Warn("Kaldırma başlatılamadı: " + ex.Message + "\n\nWindows ayarlarından kaldırmayı deneyebilirsin.");
        }
    }
}
