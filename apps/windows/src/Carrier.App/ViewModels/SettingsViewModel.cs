using System.Collections.ObjectModel;
using System.Reflection;
using Carrier.App.Services;
using Carrier.Transport.Ble;
using Carrier.Transport.Serial;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;

namespace Carrier.App.ViewModels;

/// <summary>A Carrier device found over Bluetooth, as listed in Settings.</summary>
public sealed partial class BleDeviceItem(BleDeviceInfo info) : ObservableObject
{
    public ulong Address { get; } = info.Address;

    public string Name { get; } = info.Name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    public partial short Rssi { get; set; } = info.Rssi;

    public string DisplayName => $"{Name} · {Rssi} dBm";

    public override string ToString() => DisplayName;
}

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ThemeService _theme;
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private BleScanner? _scanner;

    public SettingsViewModel(ThemeService theme, DeviceService device)
    {
        _theme = theme;
        Device = device;
        ModeIndex = (int)theme.Mode;
        RefreshPorts();
        Device.PropertyChanged += OnDevicePropertyChanged;
        _ = StartBleScanAsync();
    }

    /// <summary>Stops listening to the device service and scanning; call when the page is left.</summary>
    public void Detach()
    {
        Device.PropertyChanged -= OnDevicePropertyChanged;
        _scanner?.Dispose();
        _scanner = null;
    }

    private void OnDevicePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DeviceService.State))
        {
            ConnectUsbCommand.NotifyCanExecuteChanged();
            ConnectBleCommand.NotifyCanExecuteChanged();
            DisconnectCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Carrier devices advertising over Bluetooth LE, strongest first as they appear.</summary>
    public ObservableCollection<BleDeviceItem> BleDevices { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectBleCommand))]
    public partial BleDeviceItem? SelectedBleDevice { get; set; }

    /// <summary>Description of the Bluetooth card: scanning, or why Bluetooth cannot be used.</summary>
    [ObservableProperty]
    public partial string BleStatus { get; set; } = "Procurando dispositivos Carrier por perto… Só placas ESP32 têm Bluetooth.";

    private async Task StartBleScanAsync()
    {
        if (await BleScanner.CheckAvailabilityAsync() is { } why)
        {
            BleStatus = why;
            return;
        }

        var scanner = new BleScanner();
        scanner.DeviceFound += (_, info) => _dispatcher.TryEnqueue(() => OnBleDeviceFound(info));
        scanner.Stopped += (_, why) => _dispatcher.TryEnqueue(() => BleStatus = why);
        try
        {
            scanner.Start();
            _scanner = scanner;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            scanner.Dispose();
            BleStatus = "Não foi possível procurar dispositivos Bluetooth.";
        }
    }

    private void OnBleDeviceFound(BleDeviceInfo info)
    {
        if (_scanner is null)
        {
            return;
        }

        if (BleDevices.FirstOrDefault(d => d.Address == info.Address) is { } known)
        {
            known.Rssi = info.Rssi;
            return;
        }

        var item = new BleDeviceItem(info);
        BleDevices.Add(item);
        SelectedBleDevice ??= item;
    }

    public DeviceService Device { get; }

    /// <summary>Index into System / Light / Dark, matching <see cref="AppearanceMode"/>.</summary>
    [ObservableProperty]
    public partial int ModeIndex { get; set; }

    /// <summary>Only Fluent is available for now; Radio and Mesh are listed but disabled.</summary>
    public int ThemeIndex => (int)_theme.Theme;

    public ObservableCollection<SerialPortInfo> Ports { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectUsbCommand))]
    public partial SerialPortInfo? SelectedPort { get; set; }

    public bool NotificationsEnabled
    {
        get => App.Notifications.Enabled;
        set
        {
            App.Notifications.Enabled = value;
            OnPropertyChanged();
        }
    }

    public bool CloseToTray
    {
        get => App.Settings.Current.CloseToTray;
        set
        {
            App.Settings.Update(s => s with { CloseToTray = value });
            OnPropertyChanged();
        }
    }

    public string VersionText { get; } = $"Versão {App.Updates.CurrentVersion} (beta) · protocolo v0";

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

    private bool CanConnectUsb() => Device.IsDisconnected && SelectedPort is not null;

    [RelayCommand(CanExecute = nameof(CanConnectUsb))]
    private async Task ConnectUsbAsync()
    {
        if (SelectedPort is { } port)
        {
            await Device.ConnectAsync(port.PortName);
        }
    }

    private bool CanConnectBle() => Device.IsDisconnected && SelectedBleDevice is not null;

    [RelayCommand(CanExecute = nameof(CanConnectBle))]
    private async Task ConnectBleAsync()
    {
        if (SelectedBleDevice is { } device)
        {
            await Device.ConnectBleAsync(device.Address, device.Name);
        }
    }

    private bool CanDisconnect() => Device.IsConnected;

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private async Task DisconnectAsync()
    {
        // An explicit disconnect also stops the automatic reconnection at startup.
        Device.ForgetPort();
        await Device.DisconnectAsync();
    }
}
