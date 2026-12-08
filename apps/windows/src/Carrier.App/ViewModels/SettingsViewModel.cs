using System.Collections.ObjectModel;
using System.Reflection;
using Carrier.App.Services;
using Carrier.Transport.Serial;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Carrier.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ThemeService _theme;

    public SettingsViewModel(ThemeService theme, DeviceService device)
    {
        _theme = theme;
        Device = device;
        ModeIndex = (int)theme.Mode;
        RefreshPorts();
        Device.PropertyChanged += OnDevicePropertyChanged;
    }

    /// <summary>Stops listening to the device service; call when the page is left.</summary>
    public void Detach() => Device.PropertyChanged -= OnDevicePropertyChanged;

    private void OnDevicePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DeviceService.State))
        {
            ToggleConnectionCommand.NotifyCanExecuteChanged();
        }
    }

    public DeviceService Device { get; }

    /// <summary>Index into System / Light / Dark, matching <see cref="AppearanceMode"/>.</summary>
    [ObservableProperty]
    public partial int ModeIndex { get; set; }

    /// <summary>Only Fluent is available for now; Radio and Mesh are listed but disabled.</summary>
    public int ThemeIndex => (int)_theme.Theme;

    public ObservableCollection<SerialPortInfo> Ports { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleConnectionCommand))]
    public partial SerialPortInfo? SelectedPort { get; set; }

    public string VersionText { get; } =
        $"Versão {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0"} · protocolo v0";

    partial void OnModeIndexChanged(int value)
    {
        if (value is >= 0 and <= 2)
        {
            _theme.SetMode((AppearanceMode)value);
        }
    }

    [RelayCommand]
    private void RefreshPorts()
    {
        string? keep = SelectedPort?.PortName ?? Device.PortName;

        Ports.Clear();
        foreach (SerialPortInfo port in DeviceService.ListPorts())
        {
            Ports.Add(port);
        }

        SelectedPort = Ports.FirstOrDefault(p => p.PortName.Equals(keep, StringComparison.OrdinalIgnoreCase))
            ?? Ports.FirstOrDefault();
    }

    private bool CanToggleConnection() => !Device.IsBusy && (Device.IsConnected || SelectedPort is not null);

    [RelayCommand(CanExecute = nameof(CanToggleConnection))]
    private async Task ToggleConnectionAsync()
    {
        if (Device.IsConnected)
        {
            // An explicit disconnect also stops the automatic reconnection at startup.
            Device.ForgetPort();
            await Device.DisconnectAsync();
            return;
        }

        if (SelectedPort is { } port)
        {
            await Device.ConnectAsync(port.PortName);
        }
    }
}
