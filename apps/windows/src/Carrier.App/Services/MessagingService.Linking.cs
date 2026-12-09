using System.Collections.ObjectModel;
using System.Globalization;
using Carrier.Core.Crypto;
using Carrier.Core.Linking;
using Carrier.Core.Messaging;

namespace Carrier.App.Services;

/// <summary>A linked device as shown in Settings.</summary>
public sealed record LinkedDeviceEntry(string Name, string Detail);

/// <summary>Device linking (PROTOCOL.md §7, D-029): copying this identity to another device, or receiving one.</summary>
public sealed partial class MessagingService
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".webp", ".avif", ".c2" };

    private readonly DeviceLinkStore _linkedDevices = new(AppPaths.File("devices.json"));

    /// <summary>The other devices of this identity.</summary>
    public ObservableCollection<LinkedDeviceEntry> LinkedDevices { get; } = [];

    /// <summary>The name other devices see for this one (only inside a link session).</summary>
    public static string DeviceName => Environment.MachineName;

    public string DevicesSummary => HasIdentity
        ? $"Este dispositivo: {DeviceName} (nº {_messageIds.DeviceIndex + 1} de {MessageIdRange.MaxDevices}). "
            + (LinkedDevices.Count == 0 ? "Nenhum outro dispositivo vinculado." : $"{LinkedDevices.Count} outro(s) vinculado(s).")
        : "Crie uma identidade ou receba a de outro dispositivo com um código de vínculo.";

    /// <summary>
    /// Offers this identity to a new device until it links or <paramref name="cancellationToken"/>
    /// is cancelled (the code expired or the user cancelled). Returns the new device.
    /// </summary>
    public async Task<LinkedDeviceRecord> OfferLinkAsync(LinkSecret secret, CancellationToken cancellationToken)
    {
        if (_identity is not { } identity)
        {
            throw new InvalidOperationException("There is no identity to link.");
        }

        // Snapshot the history on the UI thread; the session runs in the background.
        var source = new LinkSource(identity, _linkedDevices, _messageIds.DeviceIndex, BuildSnapshot(), MediaPaths());
        LinkedDevice linked = await Task.Run(() => DeviceLinker.OfferAsync(secret, source, LinkNetwork.LocalNetworks, cancellationToken), cancellationToken);

        var record = new LinkedDeviceRecord { Index = linked.DeviceIndex, Name = linked.Name, LinkedAt = DateTimeOffset.Now };
        _linkedDevices.AddDevice(record);
        RefreshLinkedDevices();
        return record;
    }

    /// <summary>
    /// Receives an identity, its contacts and history from a linked device. Only for a profile
    /// without an identity. Returns the name of the device it came from.
    /// </summary>
    public async Task<string> JoinLinkAsync(LinkSecret secret, CancellationToken cancellationToken)
    {
        if (HasIdentity)
        {
            throw new InvalidOperationException("This profile already has an identity.");
        }

        LinkPackage package = await Task.Run(
            () => DeviceLinker.JoinAsync(secret, DeviceName, StoreLinkAsync, LinkNetwork.LocalNetworks, cancellationToken),
            cancellationToken);
        _ = AnnounceAddressAsync();
        return package.FromDevice;
    }

    private void RefreshLinkedDevices()
    {
        LinkedDevices.Clear();
        foreach (LinkedDeviceRecord device in _linkedDevices.Devices)
        {
            LinkedDevices.Add(new LinkedDeviceEntry(
                device.Name.Length == 0 ? "Dispositivo sem nome" : device.Name,
                device.LinkedAt == default
                    ? $"Dispositivo nº {device.Index + 1}"
                    : $"Dispositivo nº {device.Index + 1} · vinculado em {device.LinkedAt.ToLocalTime().ToString("d", Culture)}"));
        }

        OnPropertyChanged(nameof(DevicesSummary));
    }

    private LinkSnapshot BuildSnapshot() => new()
    {
        Devices =
        [
            new LinkDevice { Index = _messageIds.DeviceIndex, Name = DeviceName },
            .. _linkedDevices.Devices.Select(d => new LinkDevice { Index = d.Index, Name = d.Name }),
        ],
        Contacts =
        [
            .. _chats.Data.Contacts.Select(c => new LinkContact
            {
                Name = c.Name,
                Keys = c.PublicKeys.ToLowerInvariant(),
                Verified = c.Verified,
                Added = c.AddedAt.ToUnixTimeMilliseconds(),
            }),
        ],
        Messages =
        [
            .. _chats.Data.Messages.Select(m => new LinkMessage
            {
                Contact = m.Contact,
                Outgoing = m.Outgoing,
                Time = m.Timestamp.ToUnixTimeMilliseconds(),
                MessageId = m.MessageId,
                Status = m.Status switch
                {
                    MessageStatus.Received => LinkMessage.Received,
                    MessageStatus.Delivered => LinkMessage.Delivered,
                    MessageStatus.Failed => LinkMessage.Failed,
                    _ => LinkMessage.NotConfirmed,
                },
                Text = m.Text,
                Image = m.ImageFile is { } image ? new LinkImage { File = image, Width = m.ImageWidth, Height = m.ImageHeight, Bytes = m.ImageBytes } : null,
                Voice = m.VoiceFile is { } voice ? new LinkVoice { File = voice, Milliseconds = m.VoiceMs } : null,
            }),
        ],
    };

    private Dictionary<string, string> MediaPaths()
    {
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (MessageRecord message in _chats.Data.Messages)
        {
            if (message.ImageFile is { } image && message.ImagePath is { } imagePath)
            {
                paths[image] = imagePath;
            }

            if (message.VoiceFile is { } voice && message.VoicePath is { } voicePath)
            {
                paths[voice] = voicePath;
            }
        }

        return paths;
    }

    /// <summary>Runs on the session's thread; LINKED is sent only after this returns.</summary>
    private async Task StoreLinkAsync(LinkPackage package)
    {
        LinkIdentity keys = package.Identity;
        CarrierIdentity identity;
        try
        {
            identity = CarrierIdentity.FromPrivateKeys(keys.SigningSeed, keys.AgreementPrivateKey);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            throw new LinkSessionException("Invalid identity keys.", ex);
        }

        // Media first, under new random names (never the sender's).
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string file, byte[] bytes) in package.Media)
        {
            string extension = Path.GetExtension(file);
            if (MediaExtensions.Contains(extension))
            {
                string name = $"{Guid.NewGuid():N}{extension.ToLowerInvariant()}";
                await File.WriteAllBytesAsync(Path.Combine(AppPaths.MediaDirectory, name), bytes);
                renamed[file] = name;
            }
        }

        var contacts = new List<(ContactRecord Record, PublicIdentity Identity)>();
        foreach (LinkContact contact in package.Snapshot.Contacts)
        {
            if (TryReadContactKeys(contact.Keys) is ({ } bytes, { } contactIdentity)
                && contactIdentity.Address != identity.Address
                && contacts.All(c => c.Identity.Address != contactIdentity.Address))
            {
                contacts.Add((new ContactRecord
                {
                    Name = contact.Name.Trim().Length == 0 ? contactIdentity.AddressText : contact.Name.Trim(),
                    PublicKeys = Convert.ToHexString(bytes),
                    AddedAt = DateTimeOffset.FromUnixTimeMilliseconds(contact.Added),
                    Verified = contact.Verified,
                }, contactIdentity));
            }
        }

        var messages = package.Snapshot.Messages
            .Where(m => contacts.Any(c => c.Identity.Address == m.Contact))
            .Select(m => new MessageRecord
            {
                Contact = m.Contact,
                Outgoing = m.Outgoing,
                Text = m.Text,
                Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(m.Time).ToLocalTime(),
                MessageId = m.MessageId,
                Status = m.Outgoing
                    ? m.Status switch
                    {
                        LinkMessage.Delivered => MessageStatus.Delivered,
                        LinkMessage.Failed => MessageStatus.Failed,
                        _ => MessageStatus.NotConfirmed,
                    }
                    : MessageStatus.Received,
                ImageFile = m.Image is { } image && renamed.TryGetValue(image.File, out string? imageName) ? imageName : null,
                ImageWidth = m.Image?.Width ?? 0,
                ImageHeight = m.Image?.Height ?? 0,
                ImageBytes = m.Image?.Bytes ?? 0,
                VoiceFile = m.Voice is { } voice && renamed.TryGetValue(voice.File, out string? voiceName) ? voiceName : null,
                VoiceMs = m.Voice?.Milliseconds ?? 0,
            })
            .OrderBy(m => m.Timestamp)
            .ToList();

        var devices = package.Snapshot.Devices
            .Where(d => d.Index != keys.DeviceIndex && d.Index is >= 0 and < MessageIdRange.MaxDevices)
            .Select(d => new LinkedDeviceRecord { Index = d.Index, Name = d.Name })
            .ToList();

        await RunOnUiAsync(() =>
        {
            if (HasIdentity)
            {
                throw new LinkSessionException("An identity was created meanwhile.");
            }

            // The identity, its range and the sync key are stored before anything is shown.
            _messageIds.StartRange(keys.DeviceIndex);
            _identityStore.Save(identity);
            _linkedDevices.Replace(keys.SyncKey, devices);
            keys.Clear();

            _chats.Data.Messages.AddRange(messages);
            foreach ((ContactRecord record, _) in contacts)
            {
                _chats.Data.Contacts.RemoveAll(c => string.Equals(c.PublicKeys, record.PublicKeys, StringComparison.OrdinalIgnoreCase));
                _chats.Data.Contacts.Add(record);
            }

            _chats.Save();

            IdentityError = null;
            UseIdentity(identity);
            foreach ((ContactRecord record, PublicIdentity contactIdentity) in contacts)
            {
                if (FindContact(contactIdentity.Address) is null)
                {
                    AddEntry(record, contactIdentity);
                }
            }

            RefreshLinkedDevices();
        });
    }

    private static (byte[]? Bytes, PublicIdentity? Identity) TryReadContactKeys(string hex)
    {
        try
        {
            if (hex.Length == PublicIdentity.KeyLength * 4)
            {
                byte[] bytes = Convert.FromHexString(hex);
                return (bytes, PublicIdentity.FromBytes(bytes));
            }
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            // A contact with damaged keys is skipped.
        }

        return (null, null);
    }

    private Task RunOnUiAsync(Action action)
    {
        if (_dispatcher is null || _dispatcher.HasThreadAccess)
        {
            action();
            return Task.CompletedTask;
        }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool queued = _dispatcher.TryEnqueue(() =>
        {
            try
            {
                action();
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });

        if (!queued)
        {
            done.SetException(new InvalidOperationException("The app is closing."));
        }

        return done.Task;
    }

    /// <summary>What the linked device shares, prepared on the UI thread and read by the session.</summary>
    private sealed class LinkSource(CarrierIdentity identity, DeviceLinkStore devices, int ownIndex, LinkSnapshot snapshot, Dictionary<string, string> media) : ILinkSource
    {
        public string DeviceName => MessagingService.DeviceName;

        public int? FreeDeviceIndex() => devices.FreeIndex(ownIndex);

        public LinkIdentity CreateIdentity(int deviceIndex)
        {
            // The index is taken as soon as the keys leave, even if the link fails afterwards:
            // an index must never be given twice (PROTOCOL.md §7.4).
            devices.AddDevice(new LinkedDeviceRecord { Index = deviceIndex, Name = string.Empty });
            (byte[] seed, byte[] agreement) = identity.ExportPrivateKeys();
            return new LinkIdentity(seed, agreement, devices.GetOrCreateSyncKey(), deviceIndex);
        }

        public LinkSnapshot CreateSnapshot() => snapshot;

        public byte[]? ReadMedia(string file)
        {
            try
            {
                return media.TryGetValue(file, out string? path) && File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
