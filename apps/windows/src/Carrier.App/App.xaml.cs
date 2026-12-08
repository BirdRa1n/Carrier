using Carrier.App.Services;
using Carrier.App.ViewModels;
using Microsoft.UI.Xaml;

namespace Carrier.App;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
    }

    public static SettingsStore Settings { get; } = new();

    public static ThemeService Theme { get; } = new(Settings);

    public static ConversationsViewModel Conversations { get; } = new();

    public static MainWindow? MainWindow { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow = new MainWindow();
        Theme.Attach(MainWindow);
        MainWindow.Activate();
    }
}
