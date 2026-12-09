using Carrier.App.Services;
using Carrier.App.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Carrier.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The tray icon is disposed when the window closes, which ends the app.")]
public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => CrashLog.Write(e.Exception);
    }

    // Static initializers run in declaration order: dependencies come first.
    public static SettingsStore Settings { get; } = new();

    public static ThemeService Theme { get; } = new(Settings);

    public static DeviceService Device { get; } = new(Settings);

    public static MessagingService Messaging { get; } = new(Device);

    public static ConversationsViewModel Conversations { get; } = new(Device, Messaging);

    public static UpdateService Updates { get; } = new(Settings);

    public static NotificationService Notifications { get; } = new(Settings);

    public static MainWindow? MainWindow { get; private set; }

    private TrayIcon? _tray;
    private bool _exiting;
    private bool _trayHintShown;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        DispatcherQueue dispatcher = DispatcherQueue.GetForCurrentThread();
        Device.Attach(dispatcher);
        Messaging.Attach(dispatcher);
        Updates.Attach(dispatcher);

        Notifications.Invoked += (_, contact) => dispatcher.TryEnqueue(() => ShowMainWindow(contact));
        Notifications.Register();

        // A second launch of the same profile (Start menu, shortcut) signals us: show the window.
        SingleInstance.ShowRequested += (_, _) => dispatcher.TryEnqueue(() => ShowMainWindow(contact: null));

        MainWindow = new MainWindow();
        MainWindow.AppWindow.Closing += OnWindowClosing;
        MainWindow.Closed += async (_, _) =>
        {
            _tray?.Dispose();
            Notifications.Unregister();
            await Device.DisconnectAsync();
        };
        Theme.Attach(MainWindow);
        _tray = new TrayIcon(MainWindow.Title, () => ShowMainWindow(contact: null), Quit);

        Messaging.MessageAdded += OnMessageAdded;
        Messaging.MessageUpdated += OnMessageUpdated;
        Device.ConnectionLost += (_, error) =>
        {
            if (!MainWindow.IsInForeground)
            {
                Notifications.ShowAlert("Dispositivo desconectado", error);
            }
        };
        Updates.UpdateReady += (_, _) => Notifications.ShowAlert(
            "Atualização pronta",
            $"A versão {Updates.AvailableVersion} do Carrier foi baixada e é instalada quando o app reiniciar.");

        MainWindow.Activate();

        _ = Device.TryAutoConnectAsync();
    }

    /// <summary>Brings the window back from the notification area, optionally on a conversation.</summary>
    private static void ShowMainWindow(uint? contact)
    {
        if (MainWindow is not { } window)
        {
            return;
        }

        window.AppWindow.Show();
        window.Activate();
        if (contact is { } address)
        {
            window.ShowConversation(address);
        }
    }

    /// <summary>Closing the window hides it: Carrier keeps receiving until "Sair" (quit) in the tray menu.</summary>
    private void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exiting || !Settings.Current.CloseToTray)
        {
            return;
        }

        args.Cancel = true;
        sender.Hide();
        if (!_trayHintShown)
        {
            _trayHintShown = true;
            Notifications.ShowAlert(
                "O Carrier continua aberto",
                "Ele segue recebendo mensagens pela área de notificação. Para fechar de vez, use Sair no ícone do Carrier.");
        }
    }

    private void Quit()
    {
        _exiting = true;
        MainWindow?.Close();
    }

    private static void OnMessageAdded(object? sender, MessageRecord message)
    {
        if (!message.Outgoing && MainWindow is { } window && !window.IsViewing(message.Contact))
        {
            Notifications.ShowMessage(message, ContactName(message.Contact));
        }
    }

    private static void OnMessageUpdated(object? sender, MessageRecord message)
    {
        if (message is { Outgoing: true, Status: MessageStatus.Failed } && MainWindow is { } window && !window.IsViewing(message.Contact))
        {
            Notifications.ShowDeliveryFailed(message, ContactName(message.Contact));
        }
    }

    private static string ContactName(uint address) =>
        Messaging.FindContact(address)?.Name ?? address.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
}
