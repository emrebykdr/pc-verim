using System.Windows;
using System.Windows.Controls;
using PcVerim.Helpers;
using PcVerim.Views;

namespace PcVerim;

public partial class MainWindow : Window
{
    public static MainWindow? Current { get; private set; }

    private readonly Dictionary<string, UserControl> _views = new();

    public MainWindow()
    {
        InitializeComponent();
        Current = this;
        MachineText.Text = Environment.MachineName;

        if (Shell.IsAdmin)
        {
            AdminIcon.Foreground = Theme.Brush("GoodBrush");
            AdminTitle.Text = "Yönetici modu";
            AdminText.Text = "Tüm temizlik ve hizmet ayarları kullanılabilir.";
            AdminButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            AdminIcon.Foreground = Theme.Brush("WarnBrush");
            AdminTitle.Text = "Standart mod";
            AdminText.Text = "Windows temp, güncelleme önbelleği ve hizmet ayarları yönetici izni ister.";
        }

        Loaded += (_, _) => Navigate("dashboard");
    }

    public void SetMachine(string text) => MachineText.Text = text;

    public void Navigate(string key)
    {
        foreach (var child in NavList.Children.OfType<RadioButton>())
        {
            if ((string)child.Tag == key)
            {
                child.IsChecked = true;
                return;
            }
        }
    }

    public async void ReloadDashboard()
    {
        if (_views.TryGetValue("dashboard", out var v) && v is DashboardView d)
            await d.ReloadAsync();
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string key) return;
        if (!_views.TryGetValue(key, out var view))
        {
            view = key switch
            {
                "assistant" => new AssistantView(),
                "storage" => new StorageView(),
                "apps" => new AppsView(),
                "processes" => new ProcessesView(),
                "startup" => new StartupView(),
                "services" => new ServicesView(),
                "drivers" => new DriversView(),
                _ => new DashboardView()
            };
            _views[key] = view;
        }
        Host.Content = view;
    }

    private void AdminButton_Click(object sender, RoutedEventArgs e)
    {
        if (!Shell.RestartAsAdmin())
            Shell.Warn("Yönetici izni verilmedi. Uygulama standart modda çalışmaya devam ediyor.");
    }
}
