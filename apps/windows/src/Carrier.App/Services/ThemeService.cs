using Microsoft.UI;
using Microsoft.UI.Xaml;
using Windows.UI;

namespace Carrier.App.Services;

/// <summary>
/// Applies the appearance mode (System/Light/Dark) to the main window and keeps the
/// caption buttons readable. Visual themes other than Fluent are not implemented yet.
/// </summary>
public sealed class ThemeService
{
    private readonly SettingsStore _settings;
    private Window? _window;

    public ThemeService(SettingsStore settings)
    {
        _settings = settings;
    }

    public AppearanceMode Mode => _settings.Current.Mode;

    public VisualTheme Theme => _settings.Current.Theme;

    public void Attach(Window window)
    {
        _window = window;
        if (window.Content is FrameworkElement root)
        {
            root.ActualThemeChanged += (_, _) => UpdateCaptionButtons();
        }

        Apply();
    }

    public void SetMode(AppearanceMode mode)
    {
        if (mode == Mode)
        {
            return;
        }

        _settings.Update(s => s with { Mode = mode });
        Apply();
    }

    private void Apply()
    {
        if (_window?.Content is not FrameworkElement root)
        {
            return;
        }

        root.RequestedTheme = Mode switch
        {
            AppearanceMode.Light => ElementTheme.Light,
            AppearanceMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        UpdateCaptionButtons();
    }

    private void UpdateCaptionButtons()
    {
        if (_window?.Content is not FrameworkElement root)
        {
            return;
        }

        bool dark = root.ActualTheme == ElementTheme.Dark;
        var titleBar = _window.AppWindow.TitleBar;

        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
        titleBar.ButtonInactiveForegroundColor = dark ? Color.FromArgb(0xFF, 0x9A, 0x9A, 0x9A) : Color.FromArgb(0xFF, 0x75, 0x75, 0x75);
        titleBar.ButtonHoverForegroundColor = dark ? Colors.White : Colors.Black;
        titleBar.ButtonHoverBackgroundColor = dark ? Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0F, 0x00, 0x00, 0x00);
        titleBar.ButtonPressedForegroundColor = dark ? Colors.White : Colors.Black;
        titleBar.ButtonPressedBackgroundColor = dark ? Color.FromArgb(0x0B, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0A, 0x00, 0x00, 0x00);
    }
}
