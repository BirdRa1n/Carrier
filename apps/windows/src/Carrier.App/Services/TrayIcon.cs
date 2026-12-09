using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using Microsoft.UI.Xaml.Controls;

namespace Carrier.App.Services;

/// <summary>
/// The Carrier icon in the Windows notification area: a click opens the window, the menu offers
/// "Abrir o Carrier" (open) and "Sair" (quit). It keeps the app reachable while the window is closed.
/// </summary>
public sealed partial class TrayIcon : IDisposable
{
    private readonly TaskbarIcon _icon;

    public TrayIcon(string toolTip, Action open, Action exit)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(new MenuFlyoutItem { Text = "Abrir o Carrier", Command = new RelayCommand(open) });
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(new MenuFlyoutItem { Text = "Sair", Command = new RelayCommand(exit) });

        _icon = new TaskbarIcon
        {
            ToolTipText = toolTip,
            Icon = new System.Drawing.Icon(Path.Combine(AppContext.BaseDirectory, "Assets", "Carrier.ico")),
            ContextFlyout = menu,
            ContextMenuMode = ContextMenuMode.PopupMenu,
            LeftClickCommand = new RelayCommand(open),
            NoLeftClickDelay = true,
        };
        _icon.ForceCreate(enablesEfficiencyMode: false);
    }

    public string ToolTip
    {
        get => _icon.ToolTipText;
        set => _icon.ToolTipText = value;
    }

    public void Dispose() => _icon.Dispose();
}
