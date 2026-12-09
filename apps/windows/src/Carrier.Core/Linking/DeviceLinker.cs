using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Carrier.Core.Linking;

/// <summary>Linking stopped for a reason the user should see (as opposed to a stranger's failed attempt).</summary>
public sealed class LinkFailedException : Exception
{
    public LinkFailedException()
    {
    }

    public LinkFailedException(string message)
        : base(message)
    {
    }

    public LinkFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public LinkRefusal? Refusal { get; init; }
}

/// <summary>What the linked device shares. Called on a background thread.</summary>
public interface ILinkSource
{
    string DeviceName { get; }

    /// <summary>The lowest device index never used by this identity, or <c>null</c> if all 8 are taken.</summary>
    int? FreeDeviceIndex();

    /// <summary>The private keys, the sync key (created if missing) and the given index.</summary>
    LinkIdentity CreateIdentity(int deviceIndex);

    LinkSnapshot CreateSnapshot();

    /// <summary>The bytes of a media file named in the snapshot, or <c>null</c> if it is gone.</summary>
    byte[]? ReadMedia(string file);
}

/// <summary>Everything the new device received, handed to the app to store before LINKED is sent.</summary>
public sealed record LinkPackage(string FromDevice, LinkIdentity Identity, LinkSnapshot Snapshot, IReadOnlyDictionary<string, byte[]> Media);

/// <summary>The device that was linked, as the linked device records it.</summary>
public sealed record LinkedDevice(int DeviceIndex, string Name);

/// <summary>Where announcements go and which address to listen on. Tests use the loopback address.</summary>
public sealed record LinkNetwork
{
    public static LinkNetwork LocalNetworks { get; } = new();

    public static LinkNetwork Loopback { get; } = new() { AnnounceTo = [IPAddress.Loopback], ListenAddress = IPAddress.Loopback };

    /// <summary>Broadcast addresses; <c>null</c> means every local IPv4 network.</summary>
    public IReadOnlyList<IPAddress>? AnnounceTo { get; init; }

    public IPAddress ListenAddress { get; init; } = IPAddress.Any;

    public TimeSpan AnnounceInterval { get; init; } = TimeSpan.FromSeconds(2);

    internal IReadOnlyList<IPAddress> BroadcastAddresses() => AnnounceTo ?? LocalBroadcasts();

    private static List<IPAddress> LocalBroadcasts()
    {
        var addresses = new List<IPAddress> { IPAddress.Broadcast };
        foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            foreach (UnicastIPAddressInformation unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask is null)
                {
                    continue;
                }

                byte[] ip = unicast.Address.GetAddressBytes();
                byte[] mask = unicast.IPv4Mask.GetAddressBytes();
                byte[] broadcast = new byte[4];
                for (int i = 0; i < 4; i++)
                {
                    broadcast[i] = (byte)(ip[i] | ~mask[i]);
                }

                var address = new IPAddress(broadcast);
                if (!addresses.Contains(address))
                {
                    addresses.Add(address);
                }
            }
        }

        return addresses;
    }
}

/// <summary>Both sides of device linking over the local network (PROTOCOL.md §7).</summary>
public static class DeviceLinker
{
    /// <summary>
    /// The linked device: listens and announces until a new device that knows the code links, the
    /// token is cancelled (the code expired) or an authenticated device refuses. Connections from
    /// anyone without the code are dropped silently and do not use up the code.
    /// </summary>
    public static async Task<LinkedDevice> OfferAsync(LinkSecret secret, ILinkSource source, LinkNetwork network, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(network);

        var listener = new TcpListener(network.ListenAddress, secret.Port);
        try
        {
            listener.Start(1);
        }
        catch (SocketException ex)
        {
            throw new LinkFailedException("The port for this code is in use. Create a new code.", ex);
        }

        using var announcing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task announcer = AnnounceAsync(secret, network, announcing.Token);
        try
        {
            while (true)
            {
                using TcpClient client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                NetworkStream stream = client.GetStream();
                SecureChannel channel;
                byte[] hello;
                try
                {
                    channel = await SecureChannel.RespondAsync(stream, secret, cancellationToken).ConfigureAwait(false);
                    hello = await channel.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is LinkSessionException or IOException or SocketException)
                {
                    continue; // Not someone with the code: drop it and keep waiting.
                }

                using (channel)
                {
                    await announcing.CancelAsync().ConfigureAwait(false);
                    return await GiveAsync(channel, hello, source, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            await announcing.CancelAsync().ConfigureAwait(false);
            listener.Stop();
            await announcer.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>
    /// The new device: waits for the linked device's announcement, connects and receives the
    /// identity, contacts and history. <paramref name="store"/> must persist everything; LINKED is
    /// sent only after it returns.
    /// </summary>
    public static async Task<LinkPackage> JoinAsync(LinkSecret secret, string deviceName, Func<LinkPackage, Task> store, LinkNetwork network, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(network);

        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(network.ListenAddress, secret.Port));

        while (true)
        {
            UdpReceiveResult datagram = await udp.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            if (!secret.IsAnnouncement(datagram.Buffer))
            {
                continue;
            }

            using var client = new TcpClient(AddressFamily.InterNetwork);
            try
            {
                await client.ConnectAsync(datagram.RemoteEndPoint.Address, secret.Port, cancellationToken).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                continue; // A stale or replayed announcement; wait for the next one.
            }

            using SecureChannel channel = await SecureChannel.InitiateAsync(client.GetStream(), secret, cancellationToken).ConfigureAwait(false);
            return await ReceiveAsync(channel, deviceName, store, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task AnnounceAsync(LinkSecret secret, LinkNetwork network, CancellationToken cancellationToken)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        while (!cancellationToken.IsCancellationRequested)
        {
            byte[] announcement = secret.CreateAnnouncement();
            foreach (IPAddress address in network.BroadcastAddresses())
            {
                try
                {
                    await udp.SendAsync(announcement, new IPEndPoint(address, secret.Port), cancellationToken).ConfigureAwait(false);
                }
                catch (SocketException)
                {
                    // An interface without a route; the others may still work.
                }
            }

            await Task.Delay(network.AnnounceInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<LinkedDevice> GiveAsync(SecureChannel channel, byte[] hello, ILinkSource source, CancellationToken cancellationToken)
    {
        (byte version, LinkRole role, string name) = LinkMessages.ReadHello(hello);
        if (version != LinkMessages.Version || role != LinkRole.NewDevice)
        {
            await channel.SendAsync(LinkMessages.Refused(LinkRefusal.WrongRoleOrVersion), cancellationToken).ConfigureAwait(false);
            throw new LinkFailedException("The other device runs an incompatible version.") { Refusal = LinkRefusal.WrongRoleOrVersion };
        }

        await channel.SendAsync(LinkMessages.Hello(LinkRole.LinkedDevice, source.DeviceName), cancellationToken).ConfigureAwait(false);

        if (source.FreeDeviceIndex() is not { } index)
        {
            await channel.SendAsync(LinkMessages.Refused(LinkRefusal.NoFreeDeviceIndex), cancellationToken).ConfigureAwait(false);
            throw new LinkFailedException("This identity is already on 8 devices.") { Refusal = LinkRefusal.NoFreeDeviceIndex };
        }

        LinkIdentity identity = source.CreateIdentity(index);
        try
        {
            await channel.SendAsync(LinkMessages.Identity(identity), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            identity.Clear();
        }

        LinkSnapshot snapshot = source.CreateSnapshot();
        await channel.SendAsync(LinkMessages.Snapshot(snapshot), cancellationToken).ConfigureAwait(false);
        foreach (string file in MediaFiles(snapshot))
        {
            if (source.ReadMedia(file) is { } bytes && bytes.Length <= SecureChannel.MaxPlaintext - 300)
            {
                await channel.SendAsync(LinkMessages.Media(file, bytes), cancellationToken).ConfigureAwait(false);
            }
        }

        await channel.SendAsync(LinkMessages.Done(), cancellationToken).ConfigureAwait(false);

        // The new device stores the whole history before it answers, which may take a while.
        byte[] reply = await channel.ReceiveAsync(cancellationToken, TimeSpan.FromMinutes(5)).ConfigureAwait(false);
        switch (LinkMessages.TypeOf(reply))
        {
            case LinkMessageType.Linked:
                return new LinkedDevice(index, name);
            case LinkMessageType.Refused:
                LinkRefusal refusal = LinkMessages.ReadRefused(reply);
                throw new LinkFailedException("The other device refused the link.") { Refusal = refusal };
            default:
                throw new LinkSessionException("Unexpected reply.");
        }
    }

    private static async Task<LinkPackage> ReceiveAsync(SecureChannel channel, string deviceName, Func<LinkPackage, Task> store, CancellationToken cancellationToken)
    {
        await channel.SendAsync(LinkMessages.Hello(LinkRole.NewDevice, deviceName), cancellationToken).ConfigureAwait(false);

        byte[] message = await channel.ReceiveAsync(cancellationToken).ConfigureAwait(false);
        if (LinkMessages.TypeOf(message) == LinkMessageType.Refused)
        {
            throw Refused(LinkMessages.ReadRefused(message));
        }

        (byte version, LinkRole role, string fromDevice) = LinkMessages.ReadHello(message);
        if (version != LinkMessages.Version || role != LinkRole.LinkedDevice)
        {
            await channel.SendAsync(LinkMessages.Refused(LinkRefusal.WrongRoleOrVersion), cancellationToken).ConfigureAwait(false);
            throw Refused(LinkRefusal.WrongRoleOrVersion);
        }

        message = await channel.ReceiveAsync(cancellationToken).ConfigureAwait(false);
        if (LinkMessages.TypeOf(message) == LinkMessageType.Refused)
        {
            throw Refused(LinkMessages.ReadRefused(message));
        }

        LinkIdentity identity = LinkMessages.ReadIdentity(message);
        Array.Clear(message);
        LinkSnapshot snapshot = LinkMessages.ReadSnapshot(await channel.ReceiveAsync(cancellationToken).ConfigureAwait(false));

        var wanted = MediaFiles(snapshot).ToHashSet(StringComparer.Ordinal);
        var media = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        while (true)
        {
            message = await channel.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            LinkMessageType type = LinkMessages.TypeOf(message);
            if (type == LinkMessageType.Done)
            {
                break;
            }

            (string file, byte[] bytes) = LinkMessages.ReadMedia(message);
            if (wanted.Contains(file))
            {
                media[file] = bytes;
            }
        }

        var package = new LinkPackage(fromDevice, identity, snapshot, media);
        await store(package).ConfigureAwait(false);
        await channel.SendAsync(LinkMessages.Linked(), cancellationToken).ConfigureAwait(false);
        return package;
    }

    private static IEnumerable<string> MediaFiles(LinkSnapshot snapshot) => snapshot.Messages
        .SelectMany(m => new[] { m.Image?.File, m.Voice?.File })
        .OfType<string>()
        .Where(f => f.Length > 0)
        .Distinct(StringComparer.Ordinal);

    private static LinkFailedException Refused(LinkRefusal refusal) => new(refusal switch
    {
        LinkRefusal.HasIdentity => "This device already has an identity.",
        LinkRefusal.NoFreeDeviceIndex => "The identity is already on 8 devices.",
        _ => "The other device runs an incompatible version.",
    })
    { Refusal = refusal };
}
