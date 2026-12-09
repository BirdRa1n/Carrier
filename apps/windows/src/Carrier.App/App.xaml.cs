using Carrier.App.Services;
using Carrier.App.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Carrier.App;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
    }

    // Static initializers run in declaration order: dependencies come first.
    public static SettingsStore Settings { get; } = new();

    public static ThemeService Theme { get; } = new(Settings);

    public static DeviceService Device { get; } = new(Settings);

    public static MessagingService Messaging { get; } = new(Device);

    public static ConversationsViewModel Conversations { get; } = new(Device, Messaging);

    public static UpdateService Updates { get; } = new(Settings);

    public static MainWindow? MainWindow { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        DispatcherQueue dispatcher = DispatcherQueue.GetForCurrentThread();
        Device.Attach(dispatcher);
        Messaging.Attach(dispatcher);
        Updates.Attach(dispatcher);

        MainWindow = new MainWindow();
        MainWindow.Closed += async (_, _) => await Device.DisconnectAsync();
        Theme.Attach(MainWindow);
        MainWindow.Activate();

        _ = Device.TryAutoConnectAsync();
    }
}
