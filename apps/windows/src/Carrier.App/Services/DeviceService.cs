using System.Collections.ObjectModel;
using System.Globalization;
using Carrier.Core.Link;
using Carrier.Core.Protocol;
using Carrier.Transport.Serial;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;

namespace Carrier.App.Services;

public enum DeviceConnectionState
{
    Disconnected,
    Connecting,
    Connected,
}

/// <summary>A received radio packet as shown in the Network page.</summary>
public sealed record PacketLogEntry(
    string Time,
    string Type,
    string Route,
    string MessageId,
    string Hops,
    string Signal,
    string Size);

/// <summary>A neighbor as shown in the Network page.</summary>
public sealed record NeighborEntry(string NodeId, string Signal, string LastSeen);

/// <summary>A labelled counter as shown in the Network page.</summary>
public sealed record StatEntry(string Label, string Value);

/// <summary>
/// Owns the connection to the Carrier device. All properties are updated on the UI thread.
/// </summary>
public sealed partial class DeviceService : ObservableObject
{
    private const int MaxPacketLog = 200;

    private readonly SettingsStore _settings;
    private DispatcherQueue? _dispatcher;
    private HostLinkClient? _client;

    public DeviceService(SettingsStore settings)
    {
        _settings = settings;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected), nameof(IsDisconnected), nameof(IsBusy), nameof(Title), nameof(StatusText), nameof(ShortStatus), nameof(ConnectButtonText))]
    public partial DeviceConnectionState State { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(StatusText), nameof(ShortStatus))]
    public partial DeviceInfo? Info { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RadioSummary))]
    public partial RadioConfig? Radio { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? PortName { get; private set; }

    /// <summary>Last connection error, shown until the next attempt.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? LastError { get; private set; }

    [ObservableProperty]
    public partial bool RelayEnabled { get; private set; }

    [ObservableProperty]
    public partial DeviceStats? Stats { get; private set; }

    public ObservableCollection<StatEntry> StatEntries { get; } = [];

    public ObservableCollection<NeighborEntry> Neighbors { get; } = [];

    public ObservableCollection<PacketLogEntry> Packets { get; } = [];

    public bool IsConnected => State == DeviceConnectionState.Connected;

    public bool IsDisconnected => State == DeviceConnectionState.Disconnected;

    public bool IsBusy => State == DeviceConnectionState.Connecting;

    public string ConnectButtonText => IsConnected ? "Desconectar" : "Conectar";

    public string Title => Info is { } info && IsConnected ? $"Carrier {info.HardwareName}" : "Nenhum dispositivo";

    public string StatusText => State switch
    {
        DeviceConnectionState.Connected when Info is { } info =>
            $"Conectado por USB · {PortName} · nó {info.NodeIdText} · firmware {info.FirmwareVersion} · protocolo v{info.ProtocolVersion}",
        DeviceConnectionState.Connecting => $"Conectando a {PortName}…",
        _ when LastError is not null => LastError,
        _ => "Nenhum dispositivo conectado.",
    };

    /// <summary>One-line status for compact cards.</summary>
    public string ShortStatus => State switch
    {
        DeviceConnectionState.Connected when Info is { } info => $"{PortName} · nó {info.NodeIdText} · firmware {info.FirmwareVersion}",
        DeviceConnectionState.Connecting => $"Conectando a {PortName}…",
        _ => "Conecte um Carrier pela USB em Configurações.",
    };

    public string RadioSummary => (Radio ?? RadioConfig.Default).Summary()
        + (Radio is null ? " (padrão). Todos os nós precisam usar a mesma configuração." : ". Todos os nós precisam usar a mesma configuração.");

    /// <summary>Raised on the serial reader thread for every packet the device delivers.</summary>
    public event EventHandler<ReceivedPacket>? PacketArrived;

    /// <summary>The connected device as a radio transmitter, or <c>null</c>.</summary>
    public IRadioTransmitter? Transmitter => _client;

    /// <summary>
    /// Tells the device which addresses belong to this app (PROTOCOL.md §3.3): the first is the
    /// user's own, so the device delivers its packets here and does not relay them.
    /// </summary>
    public async Task<bool> SetAddressesAsync(IReadOnlyList<uint> addresses)
    {
        if (_client is not { } client)
        {
            return false;
        }

        try
        {
            await client.SetAddressesAsync(addresses);
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or HostLinkException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Must be called on the UI thread before connecting.</summary>
    public void Attach(DispatcherQueue dispatcher) => _dispatcher = dispatcher;

    public static IReadOnlyList<SerialPortInfo> ListPorts() => SerialPortCatalog.GetPorts();

    /// <summary>Reconnects to the last used port, silently, if it is present.</summary>
    public async Task TryAutoConnectAsync()
    {
        string? last = _settings.Current.LastPort;
        if (last is null || !IsDisconnected)
        {
            return;
        }

        bool present = await Task.Run(() => ListPorts().Any(p => p.PortName.Equals(last, StringComparison.OrdinalIgnoreCase)));
        if (present)
        {
            await ConnectAsync(last, remember: false, quiet: true);
        }
    }

    public async Task ConnectAsync(string portName, bool remember = true, bool quiet = false)
    {
        if (!IsDisconnected)
        {
            return;
        }

        PortName = portName;
        LastError = null;
        State = DeviceConnectionState.Connecting;

        HostLinkClient? client = null;
        try
        {
            SerialPortLink link = await SerialPortLink.OpenAsync(portName);
            client = new HostLinkClient(link);
            client.PacketReceived += OnPacketReceived;
            client.Disconnected += OnDisconnected;

            DeviceInfo info = await client.HandshakeAsync();
            RadioConfig radio = await client.GetRadioAsync();

            _client = client;
            Info = info;
            Radio = radio;
            RelayEnabled = info.Capabilities.HasFlag(DeviceCapabilities.Relay);
            Packets.Clear();
            Neighbors.Clear();
            StatEntries.Clear();
            Stats = null;
            State = DeviceConnectionState.Connected;

            if (remember)
            {
                _settings.Update(s => s with { LastPort = portName });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or HostLinkException or InvalidOperationException or ArgumentException)
        {
            if (client is not null)
            {
                client.Disconnected -= OnDisconnected;
                await client.DisposeAsync();
            }

            State = DeviceConnectionState.Disconnected;
            LastError = quiet ? null : DescribeConnectError(portName, ex);
        }
    }

    public async Task DisconnectAsync()
    {
        if (_client is not { } client)
        {
            return;
        }

        _client = null;
        client.Disconnected -= OnDisconnected;
        await client.DisposeAsync();
        ResetConnection(error: null);
    }

    /// <summary>Stops reconnecting to the remembered port at startup.</summary>
    public void ForgetPort() => _settings.Update(s => s with { LastPort = null });

    public async Task SetRelayAsync(bool enabled)
    {
        if (_client is not { } client || enabled == RelayEnabled)
        {
            return;
        }

        try
        {
            await client.SetRelayAsync(enabled);
            RelayEnabled = enabled;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or HostLinkException or InvalidOperationException)
        {
            OnPropertyChanged(nameof(RelayEnabled));
        }
    }

    public async Task RefreshNetworkAsync()
    {
        if (_client is not { } client)
        {
            return;
        }

        try
        {
            DeviceStats stats = await client.GetStatsAsync();
            IReadOnlyList<Neighbor> neighbors = await client.GetNeighborsAsync();
            CultureInfo culture = CultureInfo.GetCultureInfo("pt-BR");

            Stats = stats;
            StatEntries.Clear();
            StatEntries.Add(new StatEntry("Recebidos", stats.Received.ToString("N0", culture)));
            StatEntries.Add(new StatEntry("Transmitidos", stats.Transmitted.ToString("N0", culture)));
            StatEntries.Add(new StatEntry("Retransmitidos", stats.Relayed.ToString("N0", culture)));
            StatEntries.Add(new StatEntry("Duplicados descartados", stats.DuplicatesDropped.ToString("N0", culture)));
            StatEntries.Add(new StatEntry("Tempo de ar (1 h)", $"{stats.AirtimeLastHour.TotalSeconds.ToString("0.#", culture)} s"));
            StatEntries.Add(new StatEntry("Ligado há", FormatDuration(stats.Uptime)));

            Neighbors.Clear();
            foreach (Neighbor neighbor in neighbors.OrderByDescending(n => n.Rssi))
            {
                Neighbors.Add(new NeighborEntry(
                    neighbor.NodeIdText,
                    $"{neighbor.Rssi} dBm · SNR {neighbor.Snr.ToString("0.##", culture)}",
                    $"há {FormatDuration(neighbor.LastSeen)}"));
            }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or HostLinkException or InvalidOperationException or HostPayloadException)
        {
            // The next refresh tries again; a dropped link is reported by OnDisconnected.
        }
    }

    private static string FormatDuration(TimeSpan span) => span.TotalDays >= 1
        ? $"{(int)span.TotalDays} d {span.Hours} h"
        : span.TotalHours >= 1
            ? $"{(int)span.TotalHours} h {span.Minutes} min"
            : span.TotalMinutes >= 1 ? $"{(int)span.TotalMinutes} min" : $"{(int)span.TotalSeconds} s";

    private static string DescribeConnectError(string port, Exception ex) => ex switch
    {
        UnauthorizedAccessException => $"{port} continua em uso por outro programa (monitor serial, IDE?). Feche-o e tente de novo.",
        TimeoutException => $"{port} abriu, mas o dispositivo não respondeu. Confira se o firmware do Carrier está gravado.",
        HostLinkException h => h.Message,
        _ => $"Não foi possível abrir {port}: {ex.Message}",
    };

    private void OnPacketReceived(object? sender, ReceivedPacket packet)
    {
        PacketArrived?.Invoke(this, packet);

        PacketLogEntry entry = ToLogEntry(packet);
        RunOnUi(() =>
        {
            Packets.Insert(0, entry);
            while (Packets.Count > MaxPacketLog)
            {
                Packets.RemoveAt(Packets.Count - 1);
            }
        });
    }

    private void OnDisconnected(object? sender, Exception? cause)
    {
        RunOnUi(() =>
        {
            if (ReferenceEquals(sender, _client))
            {
                _client = null;
                ResetConnection(cause is null ? null : $"Conexão com {PortName} perdida. O cabo foi desconectado?");
            }
        });
    }

    private void ResetConnection(string? error)
    {
        Info = null;
        Radio = null;
        Stats = null;
        StatEntries.Clear();
        Neighbors.Clear();
        State = DeviceConnectionState.Disconnected;
        LastError = error;
    }

    private void RunOnUi(Action action)
    {
        if (_dispatcher is null || _dispatcher.HasThreadAccess)
        {
            action();
        }
        else
        {
            _dispatcher.TryEnqueue(() => action());
        }
    }

    private static PacketLogEntry ToLogEntry(ReceivedPacket packet)
    {
        CultureInfo culture = CultureInfo.GetCultureInfo("pt-BR");
        string time = packet.ReceivedAt.ToLocalTime().ToString("HH:mm:ss", culture);
        string signal = $"{packet.Rssi} dBm · SNR {packet.Snr.ToString("0.##", culture)}";
        string size = $"{packet.Packet.Length} B";

        if (RadioHeader.TryParse(packet.Packet) is not { } header)
        {
            return new PacketLogEntry(time, "inválido", "—", "—", "—", signal, size);
        }

        string destination = header.IsBroadcast ? "todos" : header.Destination.ToString("X8", culture);
        string type = header.IsFragment ? $"{header.TypeName} {header.FragmentIndex + 1}/{header.FragmentCount}" : header.TypeName;

        return new PacketLogEntry(
            time,
            type,
            $"{header.Source.ToString("X8", culture)} → {destination}",
            $"#{header.MessageId}",
            $"{header.Hops} saltos · TTL {header.Ttl}",
            signal,
            size);
    }
}
