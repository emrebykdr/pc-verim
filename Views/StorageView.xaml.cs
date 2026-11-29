using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using PcVerim.Helpers;
using PcVerim.Services;

namespace PcVerim.Views;

public partial class StorageView : UserControl
{
    private List<CleanupTarget> _targets = new();
    private bool _started;

    private DiskScanner? _scanner;
    private DirNode? _root, _current;
    private List<BigFile> _bigFiles = new();
    private CancellationTokenSource? _scanCts;
    private readonly DispatcherTimer _scanTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private List<JunkItem> _junk = new();
    private string _junkRoot;

    public StorageView()
    {
        InitializeComponent();
        _junkRoot = ProjectJunk.DefaultRoot();
        JunkRoot.Text = _junkRoot;
        _scanTimer.Tick += (_, _) =>
        {
            if (_scanner != null) MapStatus.Text = $"Taranıyor… {Fmt.Number(_scanner.DirsScanned)} klasör";
        };
        Loaded += async (_, _) =>
        {
            RefreshDrives();
            if (_started) return;
            _started = true;
            await LoadCleanupAsync();
        };
    }

    private void RefreshDrives()
    {
        try
        {
            Drives.ItemsSource = DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                .Select(d => new DriveRow(d))
                .ToList();
        }
        catch { }
    }

    // ---------- Hızlı temizlik ----------

    private async Task LoadCleanupAsync()
    {
        CleanScanBtn.IsEnabled = CleanRunBtn.IsEnabled = false;
        CleanStatus.Text = "Temizlenebilir alanlar hesaplanıyor… Büyük önbelleklerde biraz sürebilir.";
        try
        {
            _targets = await Task.Run(Cleanup.BuildTargets);
            CleanGrid.ItemsSource = _targets;
            await Task.WhenAll(_targets.Select(t => Task.Run(() => t.Size = Cleanup.Measure(t))));
            foreach (var t in _targets)
            {
                t.IsChecked = t.CanRun && !t.Careful && t.Size > 0;
                if (t.Locked) t.Status = "Yönetici modunda açılır";
            }
            Cleanup.Last = _targets;
            CleanGrid.Items.SortDescriptions.Clear();
            CleanGrid.Items.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(CleanupTarget.Size),
                System.ComponentModel.ListSortDirection.Descending));
            UpdateCleanSummary();
        }
        finally
        {
            CleanScanBtn.IsEnabled = CleanRunBtn.IsEnabled = true;
        }
    }

    private void UpdateCleanSummary()
    {
        var selected = _targets.Where(t => t.IsChecked).ToList();
        long all = _targets.Where(t => t.CanRun).Sum(t => Math.Max(0, t.Size));
        CleanStatus.Text = $"Bulunan: {Fmt.Size(all)}.  Seçili {selected.Count} öğe, yaklaşık {Fmt.Size(selected.Sum(t => Math.Max(0, t.Size)))}.";
    }

    private void CleanCheck_Click(object sender, RoutedEventArgs e) => UpdateCleanSummary();

    private async void CleanScan_Click(object sender, RoutedEventArgs e)
    {
        CleanScanBtn.IsEnabled = false;
        CleanStatus.Text = "Yeniden hesaplanıyor…";
        foreach (var t in _targets) { t.Size = -1; t.Status = t.Locked ? "Yönetici modunda açılır" : ""; }
        await Task.WhenAll(_targets.Select(t => Task.Run(() => t.Size = Cleanup.Measure(t))));
        UpdateCleanSummary();
        RefreshDrives();
        CleanScanBtn.IsEnabled = true;
    }

    private async void CleanRun_Click(object sender, RoutedEventArgs e)
    {
        var selected = _targets.Where(t => t.IsChecked && t.CanRun).ToList();
        if (selected.Count == 0)
        {
            Shell.Info("Önce listeden temizlenecekleri seç.");
            return;
        }

        long total = selected.Sum(t => Math.Max(0, t.Size));
        var careful = selected.Where(t => t.Careful).Select(t => t.Name).ToList();
        var msg = $"{selected.Count} öğe temizlenecek (yaklaşık {Fmt.Size(total)}).";
        if (careful.Count > 0) msg += "\n\nDikkat gerektirenler: " + string.Join(", ", careful) + ".";
        if (selected.Any(t => t.IsRecycleBin)) msg += "\n\nGeri Dönüşüm Kutusu boşaltılınca içindekiler geri alınamaz.";
        msg += "\n\nDevam edilsin mi?";
        if (!Shell.Confirm(msg)) return;

        CleanRunBtn.IsEnabled = CleanScanBtn.IsEnabled = false;
        long freed = 0;
        try
        {
            foreach (var t in selected)
            {
                t.Status = "Temizleniyor…";
                long f = await Task.Run(() => Cleanup.Clean(t));
                freed += f;
                long left = await Task.Run(() => Cleanup.Measure(t));
                t.Size = left;
                t.IsChecked = false;
                t.Status = f > 0
                    ? $"{Fmt.Size(f)} boşaldı" + (left > 1024 * 1024 ? ", kullanımdaki dosyalar atlandı" : "")
                    : left > 0 ? "Dosyalar kullanımda, silinemedi" : "Zaten boş";
            }
        }
        finally
        {
            CleanRunBtn.IsEnabled = CleanScanBtn.IsEnabled = true;
        }
        UpdateCleanSummary();
        CleanStatus.Text = $"Toplam {Fmt.Size(freed)} yer açıldı. " + CleanStatus.Text;
        RefreshDrives();
    }

    // ---------- Disk analizi ----------

    private void ScanUser_Click(object sender, RoutedEventArgs e) =>
        _ = ScanAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    private void ScanDrive_Click(object sender, RoutedEventArgs e) =>
        _ = ScanAsync(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");

    private void ScanPick_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Taranacak klasörü seç" };
        if (dlg.ShowDialog() == true) _ = ScanAsync(dlg.FolderName);
    }

    private void ScanStop_Click(object sender, RoutedEventArgs e) => _scanCts?.Cancel();

    private void SetScanning(bool scanning)
    {
        ScanUserBtn.IsEnabled = ScanDriveBtn.IsEnabled = ScanPickBtn.IsEnabled = !scanning;
        ScanStopBtn.IsEnabled = scanning;
    }

    private async Task ScanAsync(string root)
    {
        _scanCts?.Cancel();
        var cts = _scanCts = new CancellationTokenSource();
        var scanner = _scanner = new DiskScanner();
        MapGrid.ItemsSource = null;
        BigGrid.ItemsSource = null;
        MapPath.Text = root;
        MapUpBtn.IsEnabled = false;
        SetScanning(true);
        _scanTimer.Start();
        var sw = Stopwatch.StartNew();
        try
        {
            var node = await Task.Run(() => scanner.Scan(root, cts.Token));
            _root = node;
            _bigFiles = scanner.BigFiles.OrderByDescending(f => f.Size).ToList();
            MapStatus.Text = $"{Fmt.Number(scanner.DirsScanned)} klasör {sw.Elapsed.TotalSeconds:0} saniyede tarandı, toplam {Fmt.Size(node.Size)}. " +
                             "İçine girmek için klasöre çift tıkla." +
                             (Shell.IsAdmin ? "" : " Erişim izni olmayan sistem klasörleri sayılmadı.");
            ShowNode(node);
        }
        catch (OperationCanceledException)
        {
            MapStatus.Text = "Tarama durduruldu.";
        }
        finally
        {
            _scanTimer.Stop();
            SetScanning(false);
        }
    }

    private void ShowNode(DirNode node)
    {
        _current = node;
        MapPath.Text = node.Path;
        MapUpBtn.IsEnabled = node.Parent != null;

        long max = Math.Max(1, node.Size);
        var rows = node.Children.Take(300)
            .Select(c => new MapRow(c.Name, c.Path, c.Size, c.Size * 100.0 / max, c, FolderHints.For(c.Name)))
            .ToList();
        if (node.FilesSize > 0)
            rows.Add(new MapRow($"(bu klasördeki {Fmt.Number(node.FileCount)} dosya)", node.Path, node.FilesSize,
                node.FilesSize * 100.0 / max, null, ""));
        MapGrid.ItemsSource = rows.OrderByDescending(r => r.Size).ToList();

        var prefix = node.Path.TrimEnd('\\') + "\\";
        BigGrid.ItemsSource = _bigFiles
            .Where(f => f.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Take(200)
            .Select(f => new BigFileRow(f))
            .ToList();
    }

    private void MapGrid_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (MapGrid.SelectedItem is MapRow { Node: { } node } && (node.Children.Count > 0 || node.FileCount > 0))
            ShowNode(node);
    }

    private void MapUp_Click(object sender, RoutedEventArgs e)
    {
        if (_current?.Parent is { } parent) ShowNode(parent);
    }

    private void MapOpen_Click(object sender, RoutedEventArgs e)
    {
        var path = (MapGrid.SelectedItem as MapRow)?.Path ?? _current?.Path;
        Shell.ShowInExplorer(path);
    }

    private void BigOpen_Click(object sender, RoutedEventArgs e)
    {
        if (BigGrid.SelectedItem is BigFileRow r) Shell.ShowInExplorer(r.Path);
        else Shell.Info("Listeden bir dosya seç.");
    }

    private void BigDelete_Click(object sender, RoutedEventArgs e)
    {
        var rows = BigGrid.SelectedItems.OfType<BigFileRow>().ToList();
        if (rows.Count == 0)
        {
            Shell.Info("Listeden bir ya da birkaç dosya seç.");
            return;
        }
        foreach (var r in rows)
        {
            if (!FileGuard.CanDelete(r.Path, out var why))
            {
                Shell.Warn($"{r.Name}: {why}");
                return;
            }
        }

        long total = rows.Sum(r => r.Size);
        var msg = rows.Count == 1
            ? $"{rows[0].Name} ({rows[0].SizeText}) Geri Dönüşüm Kutusu'na gönderilsin mi?"
            : $"{rows.Count} dosya ({Fmt.Size(total)}) Geri Dönüşüm Kutusu'na gönderilsin mi?";
        if (rows.Any(r => r.Path.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase)))
            msg += "\n\nDİKKAT: Seçimde sanal disk (.vhdx) var. Bu WSL, Docker ya da bir sanal makinenin diski olabilir; silersen içindeki her şey gider.";
        if (!Shell.Confirm(msg)) return;

        FileOps.SendToRecycleBin(rows.Select(r => r.Path));
        int gone = 0;
        foreach (var r in rows.Where(r => !File.Exists(r.Path)))
        {
            gone++;
            _bigFiles.Remove(r.File);
            if (_root != null) DiskScanner.Subtract(_root, r.File);
        }
        if (_current != null) ShowNode(_current);
        RefreshDrives();

        if (gone < rows.Count)
            Shell.Warn($"{rows.Count - gone} dosya silinemedi. Başka bir program kullanıyor olabilir.");
        else
            MapStatus.Text = $"{gone} dosya ({Fmt.Size(total)}) çöpe gönderildi. Yerin gerçekten açılması için Geri Dönüşüm Kutusu'nu boşalt.";
    }

    // ---------- Proje çöpü ----------

    private void JunkPick_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Projelerin bulunduğu klasörü seç", InitialDirectory = _junkRoot };
        if (dlg.ShowDialog() != true) return;
        _junkRoot = dlg.FolderName;
        JunkRoot.Text = _junkRoot;
        JunkGrid.ItemsSource = null;
        _junk.Clear();
        JunkStatus.Text = "Tara'ya bas.";
    }

    private async void JunkScan_Click(object sender, RoutedEventArgs e)
    {
        JunkScanBtn.IsEnabled = JunkDeleteBtn.IsEnabled = false;
        JunkStatus.Text = "Projeler taranıyor…";
        try
        {
            var root = _junkRoot;
            _junk = await Task.Run(() => ProjectJunk.Find(root, CancellationToken.None));
            JunkGrid.ItemsSource = _junk;
            UpdateJunkSummary();
        }
        catch (Exception ex)
        {
            JunkStatus.Text = "Tarama başarısız: " + ex.Message;
        }
        finally
        {
            JunkScanBtn.IsEnabled = JunkDeleteBtn.IsEnabled = true;
        }
    }

    private void UpdateJunkSummary()
    {
        var sel = _junk.Where(j => j.IsChecked).ToList();
        JunkStatus.Text = _junk.Count == 0
            ? "Silinebilecek bir şey bulunmadı."
            : $"{_junk.Count} klasör, toplam {Fmt.Size(_junk.Sum(j => j.Size))}.  Seçili: {sel.Count} klasör, {Fmt.Size(sel.Sum(j => j.Size))}.";
    }

    private void JunkCheck_Click(object sender, RoutedEventArgs e) => UpdateJunkSummary();

    private void JunkSelectOld_Click(object sender, RoutedEventArgs e)
    {
        var cutoff = DateTime.Now.AddDays(-60);
        foreach (var j in _junk) j.IsChecked = j.LastActivity < cutoff;
        UpdateJunkSummary();
    }

    private async void JunkDelete_Click(object sender, RoutedEventArgs e)
    {
        var sel = _junk.Where(j => j.IsChecked).ToList();
        if (sel.Count == 0)
        {
            Shell.Info("Önce silinecek klasörleri işaretle.");
            return;
        }
        long total = sel.Sum(j => j.Size);
        if (!Shell.Confirm($"Seçilen {sel.Count} klasör ({Fmt.Size(total)}) kalıcı olarak silinecek, çöpe gitmeyecek.\n\n" +
                           "Bunlar projenin kaynak kodu değil; gerektiğinde npm install, dotnet build ya da pip install ile yeniden oluşur. " +
                           "Açık bir editör ya da çalışan sunucu varsa önce kapat.\n\nDevam edilsin mi?"))
            return;

        JunkScanBtn.IsEnabled = JunkDeleteBtn.IsEnabled = false;
        long freed = 0;
        int done = 0;
        foreach (var j in sel)
        {
            done++;
            JunkStatus.Text = $"Siliniyor ({done}/{sel.Count}): {j.Project}\\{j.FolderName}";
            freed += await Task.Run(() => FileOps.DeleteDirectory(j.Path));
            if (!Directory.Exists(j.Path)) _junk.Remove(j);
        }
        JunkGrid.ItemsSource = null;
        JunkGrid.ItemsSource = _junk;
        UpdateJunkSummary();
        JunkStatus.Text = $"{Fmt.Size(freed)} yer açıldı. " + JunkStatus.Text;
        JunkScanBtn.IsEnabled = JunkDeleteBtn.IsEnabled = true;
        RefreshDrives();
    }
}

public sealed class DriveRow
{
    public DriveRow(DriveInfo d)
    {
        var label = string.IsNullOrEmpty(d.VolumeLabel) ? "" : $" ({d.VolumeLabel})";
        Title = d.Name.TrimEnd('\\') + label;
        UsedPercent = d.TotalSize > 0 ? 100.0 * (d.TotalSize - d.AvailableFreeSpace) / d.TotalSize : 0;
        FreeText = $"{Fmt.Size(d.AvailableFreeSpace)} boş";
        Detail = $"Toplam {Fmt.Size(d.TotalSize)} • {Fmt.Pct(UsedPercent)} dolu";
        Brush = Theme.Brush(UsedPercent >= 90 ? "BadBrush" : UsedPercent >= 80 ? "WarnBrush" : "AccentBrush");
    }

    public string Title { get; }
    public string FreeText { get; }
    public string Detail { get; }
    public double UsedPercent { get; }
    public Brush Brush { get; }
}

public sealed record MapRow(string Name, string Path, long Size, double Percent, DirNode? Node, string Hint)
{
    public string SizeText => Fmt.Size(Size);
    public Visibility HintVisibility => string.IsNullOrEmpty(Hint) ? Visibility.Collapsed : Visibility.Visible;
}

public sealed record BigFileRow(BigFile File)
{
    public string Path => File.Path;
    public string Name => File.Name;
    public string Folder => File.Folder;
    public long Size => File.Size;
    public DateTime Modified => File.Modified;
    public string SizeText => Fmt.Size(File.Size);
    public string DateText => Fmt.Date(File.Modified);
}

public static class FileGuard
{
    public static bool CanDelete(string path, out string why)
    {
        var name = System.IO.Path.GetFileName(path).ToLowerInvariant();
        if (name is "pagefile.sys" or "swapfile.sys")
        {
            why = "Bu Windows'un sanal bellek dosyası, elle silinemez.";
            return false;
        }
        if (name == "hiberfil.sys")
        {
            why = "Bu hazırda bekletme dosyası. Hazırda bekletmeyi kullanmıyorsan yönetici komut isteminde 'powercfg /h off' yazarak kaldırabilirsin; " +
                  "bu Hızlı Başlatma'yı da kapatır.";
            return false;
        }
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (path.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase))
        {
            why = "Windows klasöründeki dosyalar elle silinmemeli.";
            return false;
        }
        foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            if (!string.IsNullOrEmpty(pf) && path.StartsWith(pf + "\\", StringComparison.OrdinalIgnoreCase))
            {
                why = "Program klasöründeki dosyaları silmek programı bozar. Programı Uygulamalar sayfasından kaldır.";
                return false;
            }
        }
        try
        {
            if ((System.IO.File.GetAttributes(path) & FileAttributes.System) != 0)
            {
                why = "Bu bir sistem dosyası.";
                return false;
            }
        }
        catch { }
        why = "";
        return true;
    }
}
