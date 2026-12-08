using Carrier.Core.Link;
using Carrier.Core.Protocol;

namespace Carrier.Core.Tests.Link;

public class HostLinkClientTests
{
    private static HostFrame Reply(HostFrame request, byte[] payload) =>
        new((byte)(request.Command | HostCommand.ResponseFlag), request.Sequence, payload);

    [Fact]
    public async Task Handshake_parses_device_info()
    {
        var device = new FakeDevice { Handler = r => r.Command == HostCommand.Hello ? [Reply(r, FakeDevice.InfoPayload())] : [] };
        await using var client = new HostLinkClient(device);

        DeviceInfo info = await client.HandshakeAsync();

        Assert.Equal(DeviceHardware.Esp32, info.Hardware);
        Assert.Equal("7C10AB12", info.NodeIdText);
        Assert.Equal("0.1.0", info.FirmwareVersion);
        Assert.True(info.Capabilities.HasFlag(DeviceCapabilities.Ble));
        Assert.Equal(new byte[] { 0 }, device.Received[0].Payload);
    }

    [Fact]
    public async Task Handshake_retries_while_the_board_boots()
    {
        int hellos = 0;
        var device = new FakeDevice
        {
            Handler = r => ++hellos < 3 ? [] : [Reply(r, FakeDevice.InfoPayload())],
        };
        await using var client = new HostLinkClient(device);

        DeviceInfo info = await client.HandshakeAsync();

        Assert.Equal(3, hellos);
        Assert.Equal("0.1.0", info.FirmwareVersion);
    }

    [Fact]
    public async Task Handshake_rejects_unknown_protocol_versions()
    {
        var device = new FakeDevice { Handler = r => [Reply(r, FakeDevice.InfoPayload(protocol: 9))] };
        await using var client = new HostLinkClient(device);

        await Assert.ThrowsAsync<HostLinkException>(() => client.HandshakeAsync());
    }

    [Fact]
    public async Task Ignores_boot_garbage_before_the_response()
    {
        var device = new FakeDevice();
        device.Handler = r =>
        {
            device.EmitRaw("ets Jun  8 2016 00:22:57\r\nrst:0x1 (POWERON_RESET)\r\n\0"u8.ToArray());
            return [Reply(r, FakeDevice.InfoPayload())];
        };
        await using var client = new HostLinkClient(device);

        DeviceInfo info = await client.HandshakeAsync();

        Assert.Equal("0.1.0", info.FirmwareVersion);
    }

    [Fact]
    public async Task Round_trips_the_radio_configuration()
    {
        var expected = new RadioConfig(433_175_000, 125_000, 10, 5, 17, 0x12, 8);
        var device = new FakeDevice { Handler = r => [Reply(r, expected.Encode())] };
        await using var client = new HostLinkClient(device);

        RadioConfig config = await client.GetRadioAsync();

        Assert.Equal(expected, config);
        Assert.Equal("433,175 MHz · SF10 · 125 kHz · 17 dBm", config.Summary());
    }

    [Fact]
    public async Task Status_errors_surface_as_exceptions()
    {
        var device = new FakeDevice { Handler = r => [Reply(r, [(byte)HostStatus.InvalidParameter])] };
        await using var client = new HostLinkClient(device);

        var ex = await Assert.ThrowsAsync<HostLinkException>(() => client.SetRelayAsync(true));

        Assert.Equal(HostStatus.InvalidParameter, ex.Status);
    }

    [Fact]
    public async Task Error_events_fail_the_matching_request()
    {
        var device = new FakeDevice { Handler = r => [new HostFrame(HostCommand.EventError, 0, [(byte)HostStatus.UnknownCommand, r.Sequence])] };
        await using var client = new HostLinkClient(device);

        var ex = await Assert.ThrowsAsync<HostLinkException>(() => client.GetStatsAsync());

        Assert.Equal(HostStatus.UnknownCommand, ex.Status);
    }

    [Fact]
    public async Task Raises_received_packets()
    {
        var device = new FakeDevice();
        await using var client = new HostLinkClient(device);
        var received = new TaskCompletionSource<ReceivedPacket>();
        client.PacketReceived += (_, p) => received.TrySetResult(p);
        client.Start();

        byte[] packet = Convert.FromHexString("03" + "00" + "30" + "12AB107C" + "FFFFFFFF" + "05000000" + "12AB107C");
        device.Emit(new HostFrame(HostCommand.EventReceive, 0, [0x9E, 0xFF, 0x12, .. packet]));

        ReceivedPacket rx = await received.Task.WaitAsync(TimeSpan.FromSeconds(2));
        RadioHeader? header = RadioHeader.TryParse(rx.Packet);

        Assert.Equal(-98, rx.Rssi);
        Assert.Equal(4.5, rx.Snr);
        Assert.NotNull(header);
        Assert.Equal("BEACON", header.TypeName);
        Assert.Equal(3, header.Ttl);
        Assert.Equal(0x7C10AB12u, header.Source);
        Assert.True(header.IsBroadcast);
        Assert.Equal(5u, header.MessageId);
    }

    [Fact]
    public async Task Times_out_when_the_device_is_silent()
    {
        var device = new FakeDevice();
        await using var client = new HostLinkClient(device);

        await Assert.ThrowsAsync<TimeoutException>(() => client.HandshakeAsync(attempts: 1));
    }

    [Fact]
    public async Task Reports_disconnection_and_fails_pending_requests()
    {
        var device = new FakeDevice();
        await using var client = new HostLinkClient(device);
        var disconnected = new TaskCompletionSource<Exception?>();
        client.Disconnected += (_, e) => disconnected.TrySetResult(e);

        Task<DeviceStats> pending = client.GetStatsAsync();
        device.Close();

        Exception? cause = await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.IsType<IOException>(cause);
        await Assert.ThrowsAsync<IOException>(() => pending);
    }

    [Fact]
    public async Task Encodes_addresses_with_count_prefix()
    {
        var device = new FakeDevice { Handler = r => [Reply(r, [0])] };
        await using var client = new HostLinkClient(device);

        await client.SetAddressesAsync([0xA3F2091C, 0x7E21C0B4]);

        Assert.Equal("021c09f2a3b4c0217e", Convert.ToHexStringLower(device.Received[0].Payload));
    }
}
