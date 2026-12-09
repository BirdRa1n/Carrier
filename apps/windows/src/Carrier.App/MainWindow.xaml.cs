using System.Runtime.InteropServices;
using Carrier.App.Views;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Carrier.App;

public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string, Type> Pages = new()
    {
        ["conversations"] = typeof(ConversationsPage),
        ["network"] = typeof(NetworkPage),
        ["contacts"] = typeof(ContactsPage),
        ["settings"] = typeof(SettingsPage),
    };

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Carrier.ico"));

        if (Services.AppPaths.Profile is { } profile)
        {
            // Several profiles can run at once; tell their windows apart.
            Title = $"Carrier · {profile}";
            TitleText.Text = Title;
        }

        ResizeToDefault();

        NavView.SelectedItem = NavView.MenuItems[0];

        Activated += (_, e) => IsInForeground = e.WindowActivationState != WindowActivationState.Deactivated;

        App.Updates.UpdateReady += (_, _) => ShowUpdateBar();
        if (App.Updates.CanRestart)
        {
            ShowUpdateBar();
        }
    }

    /// <summary>The window is shown and has the focus.</summary>
    public bool IsInForeground { get; private set; }

    /// <summary>The user is looking at this contact's conversation right now.</summary>
    public bool IsViewing(uint contact) =>
        IsInForeground
        && ContentFrame.CurrentSourcePageType == typeof(ConversationsPage)
        && App.Conversations.SelectedConversation?.AddressValue == contact;

    /// <summary>Opens the Conversations page on this contact's conversation.</summary>
    public void ShowConversation(uint contact)
    {
        NavView.SelectedItem = NavView.MenuItems[0];
        if (App.Conversations.Conversations.FirstOrDefault(c => c.AddressValue == contact) is { } conversation)
        {
            App.Conversations.SelectedConversation = conversation;
        }
    }

    private void ShowUpdateBar()
    {
        UpdateBar.Message = $"A versão {App.Updates.AvailableVersion} do Carrier foi baixada. Ela é instalada quando você reiniciar o app; "
            + "se preferir, ela entra sozinha na próxima vez que o Carrier abrir.";
        UpdateBar.IsOpen = true;
    }

    private void OnRestartToUpdateClick(object sender, RoutedEventArgs e) => App.Updates.RestartToUpdate();

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    private void ResizeToDefault()
    {
        uint dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;

        int width = Math.Min((int)(1280 * scale), area.Width);
        int height = Math.Min((int)(800 * scale), area.Height);
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
            area.X + ((area.Width - width) / 2),
            area.Y + ((area.Height - height) / 2),
            width,
            height));
    }

    private void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        string tag = args.IsSettingsSelected ? "settings" : (args.SelectedItemContainer?.Tag as string ?? "conversations");
        if (Pages.TryGetValue(tag, out Type? page) && ContentFrame.CurrentSourcePageType != page)
        {
            ContentFrame.Navigate(page, null, new EntranceNavigationTransitionInfo());
        }
    }
}
