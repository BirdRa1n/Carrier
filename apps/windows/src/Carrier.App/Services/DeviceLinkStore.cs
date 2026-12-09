using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Carrier.Core.Messaging;

namespace Carrier.App.Services;

/// <summary>A device that shares this identity, as listed under "Dispositivos vinculados".</summary>
public sealed record LinkedDeviceRecord
{
    public int Index { get; init; }

    public string Name { get; init; } = string.Empty;

    public DateTimeOffset LinkedAt { get; init; }
}

internal sealed record StoredDevices
{
    public int Version { get; init; } = 1;

    /// <summary>The 32-byte sync key (PROTOCOL.md §7.4), encrypted with DPAPI like the identity.</summary>
    public string? ProtectedSyncKey { get; init; }

    /// <summary>Every other device of this identity, and the indexes given out.</summary>
    public List<LinkedDeviceRecord> Devices { get; init; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(StoredDevices))]
internal sealed partial class DevicesJsonContext : JsonSerializerContext;

/// <summary>
/// The other devices of this identity and the sync key they share (devices.json, D-029). The sync
/// key is protected with DPAPI for the current Windows user, as the identity is.
/// </summary>
public sealed class DeviceLinkStore
{
    private static readonly byte[] Entropy = Encoding.ASCII.GetBytes("carrier/v0/sync-key");

    private readonly string _path;
    private readonly Lock _gate = new();
    private StoredDevices _data;

    public DeviceLinkStore(string path)
    {
        _path = path;
        _data = Load();
    }

    /// <summary>The other devices of this identity, in index order.</summary>
    public IReadOnlyList<LinkedDeviceRecord> Devices
    {
        get
        {
            lock (_gate)
            {
                return [.. _data.Devices.OrderBy(d => d.Index)];
            }
        }
    }

    /// <summary>The lowest index that neither this device nor a linked one uses (PROTOCOL.md §7.4).</summary>
    public int? FreeIndex(int ownIndex)
    {
        lock (_gate)
        {
            for (int index = 0; index < MessageIdRange.MaxDevices; index++)
            {
                if (index != ownIndex && !_data.Devices.Any(d => d.Index == index))
                {
                    return index;
                }
            }

            return null;
        }
    }

    /// <summary>The sync key, created and saved the first time a device is linked.</summary>
    public byte[] GetOrCreateSyncKey()
    {
        lock (_gate)
        {
            if (_data.ProtectedSyncKey is { } stored)
            {
                return ProtectedData.Unprotect(Convert.FromBase64String(stored), Entropy, DataProtectionScope.CurrentUser);
            }

            byte[] key = RandomNumberGenerator.GetBytes(32);
            _data = _data with { ProtectedSyncKey = Protect(key) };
            Save();
            return key;
        }
    }

    public void AddDevice(LinkedDeviceRecord device)
    {
        lock (_gate)
        {
            _data = _data with { Devices = [.. _data.Devices.Where(d => d.Index != device.Index), device] };
            Save();
        }
    }

    /// <summary>On the new device: the sync key and the devices it learned from the snapshot.</summary>
    public void Replace(ReadOnlySpan<byte> syncKey, IEnumerable<LinkedDeviceRecord> devices)
    {
        lock (_gate)
        {
            _data = new StoredDevices { ProtectedSyncKey = Protect(syncKey), Devices = [.. devices] };
            Save();
        }
    }

    /// <summary>Forgets the devices and the sync key (the identity was deleted).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _data = new StoredDevices();
            Save();
        }
    }

    private static string Protect(ReadOnlySpan<byte> key) =>
        Convert.ToBase64String(ProtectedData.Protect(key.ToArray(), Entropy, DataProtectionScope.CurrentUser));

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(_data, DevicesJsonContext.Default.StoredDevices));
    }

    private StoredDevices Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                return JsonSerializer.Deserialize(File.ReadAllText(_path), DevicesJsonContext.Default.StoredDevices) ?? new StoredDevices();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // An unreadable list starts empty; the indexes in use are still protected by the
            // msg_id ranges of the devices themselves.
        }

        return new StoredDevices();
    }
}
