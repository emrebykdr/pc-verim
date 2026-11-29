using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using PcVerim.Helpers;
using PcVerim.Services;

namespace PcVerim.Views;

public partial class ProcessesView : UserControl
{
    private readonly ProcessMonitor _monitor = new();
    private readonly LiveStats _live = new();
    private readonly ObservableCollection<ProcGroup> _items = new();
    private readonly Dictionary<string, ProcGroup> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly ListCollectionView _view;
    private bool _busy, _paused, _sortInitialized;

    public ProcessesView()
    {
        InitializeComponent();
        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_items);
        _view.IsLiveSorting = true;
        foreach (var p in new[] { nameof(ProcGroup.Cpu), nameof(ProcGroup.Ram), nameof(ProcGroup.Count), nameof(ProcGroup.Title) })
            _view.LiveSortingProperties.Add(p);
        _view.SortDescriptions.Add(new SortDescription(nameof(ProcGroup.Ram), ListSortDirection.Descending));
        _view.Filter = o => o is ProcGroup g && Matches(g);
        ProcGrid.ItemsSource = _view;

        _timer.Tick += async (_, _) => await RefreshAsync();
        Loaded += async (_, _) =>
        {
            if (!_sortInitialized)
            {
                RamColumn.SortDirection = ListSortDirection.Descending;
                _sortInitialized = true;
            }
            _timer.Start();
            await RefreshAsync();
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    private bool Matches(ProcGroup g)
    {
        var q = Search.Text.Trim();
        return q.Length == 0 ||
               g.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
               g.Key.Contains(q, StringComparison.CurrentCultureIgnoreCase);
    }

    private async Task RefreshAsync()
    {
        if (_busy || _paused) return;
        _busy = true;
        try
        {
            var samples = await Task.Run(_monitor.Take);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in samples)
            {
                names.Add(s.Name);
                if (!_byName.TryGetValue(s.Name, out var g))
                {
                    g = new ProcGroup(s.Name);
                    _byName[s.Name] = g;
                    g.Update(s);
                    _items.Add(g);
                }
                else
                {
                    g.Update(s);
                }
            }
            foreach (var gone in _byName.Keys.Where(k => !names.Contains(k)).ToList())
            {
                _items.Remove(_byName[gone]);
                _byName.Remove(gone);
            }

            double cpu = _live.Cpu();
            var (total, avail, load) = LiveStats.Memory();
            Summary.Text = $"{_monitor.LastTotal} işlem, {_items.Count} program  •  CPU {Fmt.Pct(cpu)}  •  RAM {Fmt.Size(total - avail)} / {Fmt.Size(total)} ({Fmt.Pct(load)})";

            if (_byName.TryGetValue("vmmemWSL", out var vm) && vm.Ram > 300L * 1024 * 1024)
            {
                WslText.Text = $"WSL / Docker sanal makinesi şu an {vm.RamText} RAM tutuyor. Kullanmıyorsan kapatıp RAM'i geri alabilirsin.";
                WslBanner.Visibility = Visibility.Visible;
            }
            else
            {
                WslBanner.Visibility = Visibility.Collapsed;
            }
        }
        catch { }
        finally
        {
            _busy = false;
        }
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => _view.Refresh();

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        _paused = !_paused;
        PauseBtn.Content = _paused ? "Devam et" : "Duraklat";
    }

    private ProcGroup? Selected()
    {
        if (ProcGrid.SelectedItem is ProcGroup g) return g;
        Shell.Info("Listeden bir işlem seç.");
        return null;
    }

    private void OpenPath_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is not { } g) return;
        if (string.IsNullOrEmpty(g.Path)) Shell.Info("Bu işlemin konumu okunamadı (sistem işlemi ya da yönetici izni gerekiyor).");
        else Shell.ShowInExplorer(g.Path);
    }

    private async void Kill_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is not { } g) return;
        if (g.Protected)
        {
            Shell.Warn($"{g.Title} Windows'un çalışması için gerekli, buradan kapatılamaz.");
            return;
        }
        var count = g.Count > 1 ? $" ({g.Count} işlem)" : "";
        if (!Shell.Confirm($"{g.Title}{count} kapatılsın mı?\n\nKaydedilmemiş işler kaybolabilir.")) return;

        var (killed, failed) = await Task.Run(() => ProcessMonitor.KillAll(g.Key));
        if (failed > 0)
            Shell.Warn($"{killed} işlem kapatıldı, {failed} tanesi kapatılamadı. Yönetici izni gerekebilir.");
        await RefreshAsync();
    }

    private async void Wsl_Click(object sender, RoutedEventArgs e)
    {
        await SystemActions.ShutdownWslAsync();
        await RefreshAsync();
    }
}
