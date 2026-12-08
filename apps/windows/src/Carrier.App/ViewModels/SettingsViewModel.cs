using System.Reflection;
using Carrier.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Carrier.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ThemeService _theme;

    public SettingsViewModel(ThemeService theme)
    {
        _theme = theme;
        ModeIndex = (int)theme.Mode;
    }

    /// <summary>Index into System / Light / Dark, matching <see cref="AppearanceMode"/>.</summary>
    [ObservableProperty]
    public partial int ModeIndex { get; set; }

    /// <summary>Only Fluent is available for now; Radio and Mesh are listed but disabled.</summary>
    public int ThemeIndex => (int)_theme.Theme;

    public string VersionText { get; } =
        $"Versão {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0"} · protocolo v0";

    partial void OnModeIndexChanged(int value)
    {
        if (value is >= 0 and <= 2)
        {
            _theme.SetMode((AppearanceMode)value);
        }
    }
}
