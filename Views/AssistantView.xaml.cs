using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PcVerim.Helpers;
using PcVerim.Services;
using PcVerim.Services.Ai;

namespace PcVerim.Views;

public partial class AssistantView : UserControl
{
    private readonly AiSettings _settings = AiSettings.Load();
    private CancellationTokenSource? _cts;

    private MachineContext? _storageCtx, _perfCtx, _chatCtx;
    private readonly ObservableCollection<ChatBubble> _chat = new();
    private readonly List<ChatTurn> _history = new();
    private bool _chatBusy;

    private readonly string? _cliExe = ClaudeCliAssistant.FindExecutable();
    private bool _loadingSettings;

    public AssistantView()
    {
        InitializeComponent();
        ChatList.ItemsSource = _chat;
        AboutBox.Text = _settings.AboutMe;
        RefreshKeyStatus();

        _loadingSettings = true;
        bool useCli = UseCli;
        (useCli ? CliChoice : ApiChoice).IsChecked = true;
        _loadingSettings = false;
        ApplyBackendChoice();

        bool ready = useCli ? _cliExe != null : _settings.GetApiKey() != null;
        SettingsCard.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        Loaded += async (_, _) => await RefreshCliStatusAsync();
    }

    // ---------- Ayarlar ----------

    private bool UseCli => _settings.Backend switch
    {
        "cli" => true,
        "api" => false,
        _ => _cliExe != null || _settings.GetApiKey() == null
    };

    private void Backend_Checked(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings || CliChoice == null) return;
        _settings.Backend = CliChoice.IsChecked == true ? "cli" : "api";
        _settings.Save();
        ApplyBackendChoice();
    }

    private void ApplyBackendChoice()
    {
        bool cli = CliChoice.IsChecked == true;
        CliPanel.Visibility = cli ? Visibility.Visible : Visibility.Collapsed;
        KeyPanel.Visibility = cli ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool _cliChecked;

    private async Task RefreshCliStatusAsync()
    {
        if (_cliChecked) return;
        _cliChecked = true;
        if (_cliExe == null)
        {
            CliStatus.Text = "Bu bilgisayarda Claude Code bulunamadı. Kurmak için PowerShell'de: npm install -g @anthropic-ai/claude-code";
            CliStatus.Foreground = Theme.Brush("WarnBrush");
            CliTestBtn.IsEnabled = false;
            return;
        }
        var version = await ClaudeCliAssistant.VersionAsync(_cliExe);
        CliStatus.Text = version != null
            ? $"Claude Code bulundu ({version}). Analizler Claude aboneliğinin kullanım hakkından düşer, ayrıca ücret ödenmez."
            : "Claude Code bulundu ama çalıştırılamadı. Bir terminalde 'claude' yazıp kontrol et.";
        CliStatus.Foreground = Theme.Brush(version != null ? "GoodBrush" : "WarnBrush");
    }

    private async void CliTest_Click(object sender, RoutedEventArgs e)
    {
        if (_cliExe == null) return;
        CliTestBtn.IsEnabled = false;
        CliStatus.Text = "Claude'a soruluyor… (10-20 saniye)";
        CliStatus.Foreground = Theme.Brush("MutedBrush");
        try
        {
            var answer = await new ClaudeCliAssistant(_cliExe).PingAsync(CancellationToken.None);
            CliStatus.Text = $"Bağlantı çalışıyor. Claude'un cevabı: “{answer.Trim()}”" + Hint();
            CliStatus.Foreground = Theme.Brush("GoodBrush");
        }
        catch (AssistantException ex)
        {
            CliStatus.Text = ex.Message;
            CliStatus.Foreground = Theme.Brush("WarnBrush");
        }
        finally
        {
            CliTestBtn.IsEnabled = true;
        }
    }

    private void RefreshKeyStatus()
    {
        KeyStatus.Text = _settings.KeySource switch
        {
            "kayıtlı" => "Anahtar kayıtlı. Değiştirmek için yenisini yazıp kaydet.",
            "ortam değişkeni" => "ANTHROPIC_API_KEY ortam değişkeni kullanılıyor.",
            _ => "Henüz anahtar yok. console.anthropic.com'dan bir API anahtarı alıp buraya yapıştır."
        };
        KeyStatus.Foreground = Theme.Brush(_settings.KeySource == "yok" ? "WarnBrush" : "GoodBrush");
    }

    private void SettingsToggle_Click(object sender, RoutedEventArgs e) =>
        SettingsCard.Visibility = SettingsCard.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Password.Trim();
        if (key.Length < 20)
        {
            Shell.Warn("Bu bir API anahtarına benzemiyor. Anthropic anahtarları 'sk-ant-' ile başlar.");
            return;
        }
        _settings.SetApiKey(key);
        _settings.Save();
        KeyBox.Clear();
        RefreshKeyStatus();
        SettingsCard.Visibility = Visibility.Collapsed;
    }

    private void ClearKey_Click(object sender, RoutedEventArgs e)
    {
        _settings.SetApiKey(null);
        _settings.Save();
        RefreshKeyStatus();
    }

    private void GetKey_Click(object sender, RoutedEventArgs e) => Shell.Open("https://console.anthropic.com/settings/keys");

    private void SaveAbout_Click(object sender, RoutedEventArgs e)
    {
        _settings.AboutMe = AboutBox.Text.Trim();
        _settings.Save();
        // Yeni bilgi sonraki analizde kullanılsın
        _storageCtx = _perfCtx = _chatCtx = null;
        Shell.Info("Kaydedildi. Sonraki analizlerde bu bilgi kullanılacak.");
    }

    private string Hint() =>
        CliChoice.IsChecked == true && ClaudeCliAssistant.UpgradeHint is { } h ? "\n" + h : "";

    private IAssistantBackend? Assistant()
    {
        if (CliChoice.IsChecked == true)
        {
            if (_cliExe != null) return new ClaudeCliAssistant(_cliExe);
            SettingsCard.Visibility = Visibility.Visible;
            Shell.Info("Claude Code bu bilgisayarda bulunamadı. Ayarlar'dan API anahtarı seçeneğine geçebilir ya da Claude Code'u kurabilirsin.");
            return null;
        }
        var key = _settings.GetApiKey();
        if (key != null) return new ClaudeAssistant(key);
        SettingsCard.Visibility = Visibility.Visible;
        Shell.Info("Asistanı kullanmak için önce Ayarlar'dan bir Claude API anahtarı kaydet ya da Claude Code seçeneğine geç.");
        return null;
    }

    private static Progress<string> ProgressTo(TextBlock target) => new(s => target.Text = s);

    // ---------- Yer aç ----------

    private async void AnalyzeStorage_Click(object sender, RoutedEventArgs e)
    {
        if (Assistant() is not { } ai) return;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        StorageBtn.IsEnabled = false;
        CandidateList.ItemsSource = null;
        StorageSummary.Visibility = StorageTipsPanel.Visibility = Visibility.Collapsed;
        var started = DateTime.Now;
        try
        {
            _storageCtx = await MachineContext.BuildStorageAsync(_settings.AboutMe, ProgressTo(StorageStatus));
            StorageStatus.Text = "Claude uygulamalarını inceliyor… (yarım dakika kadar sürebilir)";
            var advice = await ai.AnalyzeStorageAsync(_storageCtx, cts.Token);

            var cards = new List<CandidateCard>();
            foreach (var c in advice.Candidates)
            {
                // Model sadece listedeki kimlikleri kullanabilir; sistem bileşenleri zaten listede yok.
                if (!_storageCtx.Apps.TryGetValue(c.AppId, out var app) || app.IsSystemComponent) continue;
                if (cards.Any(x => x.App == app)) continue;
                cards.Add(new CandidateCard(app, c));
            }
            CandidateList.ItemsSource = cards;
            StorageSummary.Text = advice.Summary;
            StorageSummary.Visibility = Visibility.Visible;
            StorageTips.ItemsSource = advice.OtherTips;
            StorageTipsPanel.Visibility = advice.OtherTips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            long total = cards.Sum(c => c.App.Size);
            StorageStatus.Text = cards.Count == 0
                ? "Kaldırılması önerilen bir uygulama çıkmadı."
                : $"{cards.Count} öneri, hepsini kaldırırsan yaklaşık {Fmt.Size(total)} açılır. Her biri için evet ya da hayır de.";
            StorageStatus.Text += Hint();
        }
        catch (AssistantException ex)
        {
            StorageStatus.Text = ex.Message;
        }
        catch (OperationCanceledException)
        {
            StorageStatus.Text = "İptal edildi.";
        }
        catch (Exception ex)
        {
            StorageStatus.Text = "Analiz yapılamadı: " + ex.Message;
        }
        finally
        {
            StorageBtn.IsEnabled = true;
            StorageBtn.Content = "Yeniden analiz et";
        }
    }

    private void CandidateNo_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CandidateCard card) return;
        card.SetState("Tamam, dokunmadım.", "MutedBrush", answered: true);
    }

    private async void CandidateYes_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CandidateCard card) return;
        try
        {
            AppsService.Uninstall(card.App);
        }
        catch (Exception ex)
        {
            card.SetState("Kaldırma başlatılamadı: " + ex.Message + " Windows Ayarlar > Uygulamalar'dan kaldırabilirsin.", "BadBrush", answered: false);
            return;
        }
        card.SetState("Kaldırma penceresi açıldı. Adımları orada tamamla; bitince burada göreceksin.", "InfoBrush", answered: true);

        // Kaldırma bitti mi diye 15 dakika boyunca ara ara bak
        var until = DateTime.Now.AddMinutes(15);
        while (DateTime.Now < until)
        {
            await Task.Delay(4000);
            bool still = await Task.Run(() => AppsService.IsStillInstalled(card.App));
            if (!still)
            {
                card.SetState($"Kaldırıldı. Yaklaşık {card.SizeText} yer açıldı.", "GoodBrush", answered: true);
                _ = AppsService.GetMeasuredAsync(refresh: true);
                return;
            }
        }
        card.SetState("Kaldırma tamamlanmadı ya da iptal edildi. İstersen tekrar dene.", "WarnBrush", answered: false);
    }

    // ---------- RAM ve CPU ----------

    private async void AnalyzePerf_Click(object sender, RoutedEventArgs e)
    {
        if (Assistant() is not { } ai) return;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        PerfBtn.IsEnabled = false;
        ActionList.ItemsSource = null;
        PerfSummary.Visibility = Visibility.Collapsed;
        try
        {
            _perfCtx = await MachineContext.BuildPerformanceAsync(_settings.AboutMe, ProgressTo(PerfStatus));
            PerfStatus.Text = "Claude bilgisayarını inceliyor… (yarım dakika kadar sürebilir)";
            var advice = await ai.AnalyzePerformanceAsync(_perfCtx, cts.Token);

            var cards = advice.Actions.Select(a => new ActionCard(a, _perfCtx)).ToList();
            ActionList.ItemsSource = cards;
            PerfSummary.Text = advice.Summary;
            PerfSummary.Visibility = Visibility.Visible;
            int applicable = cards.Count(c => c.CanApply);
            PerfStatus.Text = $"{cards.Count} öneri. {applicable} tanesini buradan tek tıkla uygulayabilirsin, diğerleri için adımları izle." + Hint();
        }
        catch (AssistantException ex)
        {
            PerfStatus.Text = ex.Message;
        }
        catch (OperationCanceledException)
        {
            PerfStatus.Text = "İptal edildi.";
        }
        catch (Exception ex)
        {
            PerfStatus.Text = "Analiz yapılamadı: " + ex.Message;
        }
        finally
        {
            PerfBtn.IsEnabled = true;
            PerfBtn.Content = "Yeniden analiz et";
        }
    }

    private async void ActionApply_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ActionCard card || _perfCtx == null) return;
        try
        {
            var result = await card.ApplyAsync(_perfCtx);
            if (result != null) card.SetState(result, "GoodBrush", done: true);
        }
        catch (Exception ex)
        {
            card.SetState("Uygulanamadı: " + ex.Message, "BadBrush", done: false);
        }
    }

    // ---------- Sohbet ----------

    private void Suggestion_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Content: string text }) _ = SendAsync(text);
    }

    private void Send_Click(object sender, RoutedEventArgs e) => _ = SendAsync(ChatInput.Text);

    private void ChatInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            _ = SendAsync(ChatInput.Text);
        }
    }

    private void NewChat_Click(object sender, RoutedEventArgs e)
    {
        if (_chatBusy) return;
        _chat.Clear();
        _history.Clear();
        _chatCtx = null;
        ChatEmpty.Visibility = Visibility.Visible;
        Suggestions.Visibility = Visibility.Visible;
    }

    private async Task SendAsync(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || _chatBusy) return;
        if (Assistant() is not { } ai) return;

        _chatBusy = true;
        SendBtn.IsEnabled = false;
        ChatInput.Text = "";
        ChatEmpty.Visibility = Visibility.Collapsed;
        Suggestions.Visibility = Visibility.Collapsed;

        _chat.Add(new ChatBubble(true, text));
        var reply = new ChatBubble(false, "…");
        _chat.Add(reply);
        ScrollChat();

        try
        {
            if (_chatCtx == null)
            {
                reply.Text = "Bilgisayarının özeti çıkarılıyor…";
                _chatCtx = await MachineContext.BuildFullAsync(_settings.AboutMe, null);
            }
            reply.Text = "Düşünüyor…";
            _history.Add(new ChatTurn(true, text));

            var sb = new System.Text.StringBuilder();
            await ai.ChatAsync(_chatCtx, _history, chunk =>
            {
                sb.Append(chunk);
                reply.Text = sb.ToString();
                ScrollChat();
            }, CancellationToken.None);

            _history.Add(new ChatTurn(false, sb.ToString()));
        }
        catch (Exception ex)
        {
            reply.Text = ex is AssistantException ? ex.Message : "Bir sorun oldu: " + ex.Message;
            reply.IsError = true;
            // Başarısız soruyu geçmişten çıkar ki sonraki istek bozulmasın
            if (_history.Count > 0 && _history[^1].IsUser) _history.RemoveAt(_history.Count - 1);
        }
        finally
        {
            _chatBusy = false;
            SendBtn.IsEnabled = true;
            ChatInput.Focus();
        }
    }

    private void ScrollChat() =>
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => ChatScroll.ScrollToEnd());
}

// ---------- Kart modelleri ----------

public sealed class CandidateCard : ObservableObject
{
    public CandidateCard(InstalledApp app, UninstallCandidate c)
    {
        App = app;
        Reason = c.Reason;
        Question = c.Question;
        Warning = c.Warning;
        var parts = new List<string>();
        parts.Add(app.LastUsed != null ? $"Son açılma: {Fmt.Ago(app.LastUsed)}" : "Son açılma: bilinmiyor");
        if (app.InstallDate != null) parts.Add($"Kurulum: {Fmt.Date(app.InstallDate)}");
        parts.Add(c.Confidence switch { "high" => "öneri gücü: yüksek", "medium" => "öneri gücü: orta", _ => "öneri gücü: düşük" });
        Meta = string.Join("  •  ", parts);
    }

    public InstalledApp App { get; }
    public string Name => App.Name;
    public string SizeText => App.Size > 0 ? Fmt.Size(App.Size) : "";
    public string Meta { get; }
    public string Reason { get; }
    public string Question { get; }
    public string Warning { get; }
    public Visibility WarningVisibility => string.IsNullOrWhiteSpace(Warning) ? Visibility.Collapsed : Visibility.Visible;

    private bool _answered;
    public Visibility ButtonsVisibility => _answered ? Visibility.Collapsed : Visibility.Visible;

    private string _state = "";
    public string StateText => _state;
    public Visibility StateVisibility => _state == "" ? Visibility.Collapsed : Visibility.Visible;

    private Brush _stateBrush = Brushes.Gray;
    public Brush StateBrush => _stateBrush;

    public void SetState(string text, string brushKey, bool answered)
    {
        _state = text;
        _stateBrush = Theme.Brush(brushKey);
        _answered = answered;
        Raise(nameof(StateText));
        Raise(nameof(StateVisibility));
        Raise(nameof(StateBrush));
        Raise(nameof(ButtonsVisibility));
    }
}

public sealed class ActionCard : ObservableObject
{
    private readonly PerformanceAction _a;
    private readonly object? _target;

    public ActionCard(PerformanceAction a, MachineContext ctx)
    {
        _a = a;
        Title = a.Title;
        Why = a.Why;
        Steps = a.Steps.Select((s, i) => $"{i + 1}. {s}").ToList();

        // Hedefi sadece bizim verdiğimiz kimliklerden bul; tür ile kimlik uyuşmuyorsa düğme gösterme.
        string id = a.TargetId ?? "";
        switch (a.Kind)
        {
            case "startup_disable" when ctx.Startup.TryGetValue(id, out var st) && st.Enabled && !st.Name.Contains("Güvenliği"):
                _target = st; ApplyText = $"{st.Name}: açılışta başlamasın"; break;
            case "service_manual" when ctx.Services.TryGetValue(id, out var sv) && !sv.IsMicrosoft:
                _target = sv; ApplyText = $"{sv.DisplayName}: elle başlasın"; break;
            case "power_plan" when ctx.Schemes.TryGetValue(id, out var ps):
                _target = ps; ApplyText = $"“{ps.Name}” planına geç"; break;
            case "close_process" when ctx.Processes.TryGetValue(id, out var p) && !ProcessCatalog.IsProtected(p.Name):
                _target = p; ApplyText = $"{ProcessCatalog.Title(p.Name, p.Description)} kapat"; break;
            case "wsl_shutdown":
                _target = "wsl"; ApplyText = "WSL'yi kapat"; break;
        }
    }

    public string Title { get; }
    public string Why { get; }
    public List<string> Steps { get; }
    public string ApplyText { get; } = "";
    public bool CanApply => _target != null;

    public string ImpactText => _a.Impact switch { "high" => "Etkisi yüksek", "medium" => "Etkisi orta", _ => "Etkisi düşük" };
    public Brush ImpactBrush => Theme.Brush(_a.Impact switch { "high" => "GoodBrush", "medium" => "AccentBrush", _ => "MutedBrush" });
    public Brush ImpactBack => new SolidColorBrush(_a.Impact switch
    {
        "high" => Color.FromRgb(0x16, 0x35, 0x2A),
        "medium" => Color.FromRgb(0x1E, 0x2A, 0x44),
        _ => Color.FromRgb(0x26, 0x2B, 0x35)
    });

    private bool _done;
    public Visibility ButtonVisibility => CanApply && !_done ? Visibility.Visible : Visibility.Collapsed;

    private string _state = "";
    public string StateText => _state;
    public Visibility StateVisibility => _state == "" ? Visibility.Collapsed : Visibility.Visible;
    private Brush _stateBrush = Brushes.Gray;
    public Brush StateBrush => _stateBrush;

    public void SetState(string text, string brushKey, bool done)
    {
        _state = text;
        _stateBrush = Theme.Brush(brushKey);
        _done = done;
        Raise(nameof(StateText));
        Raise(nameof(StateVisibility));
        Raise(nameof(StateBrush));
        Raise(nameof(ButtonVisibility));
    }

    /// <summary>Uygular; kullanıcı vazgeçerse null döner.</summary>
    public async Task<string?> ApplyAsync(MachineContext ctx)
    {
        switch (_target)
        {
            case StartupItem st:
                try
                {
                    StartupService.SetEnabled(st, false);
                    st.Enabled = false;
                    return "Tamam, Windows açılırken artık başlamayacak. Geri açmak için 'Açılışta başlayanlar' sayfası.";
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
                {
                    Shell.AskAdmin($"{st.Name} tüm kullanıcılar için kayıtlı; değiştirmek için yönetici izni gerekiyor.");
                    return null;
                }

            case ServiceItem sv:
                if (!Shell.IsAdmin)
                {
                    Shell.AskAdmin("Hizmetin başlangıç türünü değiştirmek için yönetici izni gerekiyor.");
                    return null;
                }
                uint code = await Task.Run(() => BackgroundServices.Invoke(sv.Name, "ChangeStartMode", "Manual"));
                if (code != 0) throw new InvalidOperationException(BackgroundServices.ErrorText(code));
                sv.StartMode = "Manual";
                return "Tamam, artık Windows'la birlikte başlamayacak. Şu an çalışıyorsa bir sonraki açılışa kadar çalışmaya devam eder.";

            case PowerScheme ps:
                if (!PowerPlans.SetActive(ps.Id)) throw new InvalidOperationException("Güç planı değiştirilemedi.");
                return $"Güç planı “{ps.Name}” yapıldı.";

            case ProcSample p:
                var title = ProcessCatalog.Title(p.Name, p.Description);
                if (!Shell.Confirm($"{title} kapatılsın mı?\n\nKaydedilmemiş işler kaybolabilir.")) return null;
                var (killed, failed) = await Task.Run(() => ProcessMonitor.KillAll(p.Name));
                return failed > 0 ? $"{killed} işlem kapandı, {failed} tanesi kapatılamadı." : $"{title} kapatıldı.";

            case "wsl":
                await SystemActions.ShutdownWslAsync();
                return "WSL kapatma komutu gönderildi.";
        }
        return null;
    }
}

public sealed class ChatBubble(bool isUser, string text) : ObservableObject
{
    public bool IsUser { get; } = isUser;

    private string _text = text;
    public string Text { get => _text; set => Set(ref _text, value); }

    private bool _isError;
    public bool IsError
    {
        get => _isError;
        set { if (Set(ref _isError, value)) Raise(nameof(Back)); }
    }

    public Brush Back => IsError ? new SolidColorBrush(Color.FromRgb(0x3A, 0x20, 0x23))
        : IsUser ? Theme.Brush("AccentSoftBrush") : Theme.Brush("Card2Brush");

    public HorizontalAlignment Align => IsUser ? HorizontalAlignment.Right : HorizontalAlignment.Left;
}
