using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using Carrier.Core.Crypto;
using Carrier.Core.Messaging;
using Carrier.Core.Protocol;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;

namespace Carrier.App.Services;

/// <summary>A contact as shown in the UI.</summary>
public sealed record ContactEntry(string Name, PublicIdentity Identity, string SafetyNumber, bool Verified)
{
    public uint Address => Identity.Address;

    public string AddressText => Identity.AddressText;

    public string VerificationText => Verified
        ? "Verificado: o número de segurança foi comparado."
        : "Não verificado: compare o número de segurança na conversa.";
}

/// <summary>
/// The user's identity, contacts and messages, and the <see cref="Messenger"/> that moves them
/// over the connected device. Public members are used on the UI thread.
/// </summary>
public sealed partial class MessagingService : ObservableObject, IDisposable
{
    private readonly DeviceService _device;
    private readonly IdentityStore _identityStore = new(AppPaths.File("identity.json"));
    private readonly MessageIdStore _messageIds = new(AppPaths.File("msgid.txt"));
    private readonly ChatStore _chats = new(AppPaths.File("chats.json"));
    private readonly Lock _keysGate = new();
    private readonly Dictionary<uint, ConversationKey> _keys = [];
    private readonly Dictionary<uint, Guid> _outgoing = [];
    private DispatcherQueue? _dispatcher;
    private CarrierIdentity? _identity;
    private Messenger? _messenger;

    public MessagingService(DeviceService device)
    {
        _device = device;
        _device.PacketArrived += (_, packet) => _messenger?.HandlePacket(packet);
        _device.PropertyChanged += OnDevicePropertyChanged;
    }

    /// <summary>A message was added to the history (sent or received).</summary>
    public event EventHandler<MessageRecord>? MessageAdded;

    /// <summary>A received preview was replaced by the full photo (PROTOCOL.md §5.7): same <see cref="MessageRecord.Id"/>.</summary>
    public event EventHandler<MessageRecord>? MessageReplaced;

    /// <summary>The delivery status of a sent message changed.</summary>
    public event EventHandler<MessageRecord>? MessageUpdated;

    /// <summary>Fragments of a sent message went on air: (message id, sent, to send) in this attempt.</summary>
    public event EventHandler<(Guid Id, int Sent, int ToSend, int Attempt)>? SendProgress;

    /// <summary>A fragmented message from a contact is still arriving.</summary>
    public event EventHandler<IncomingProgress>? ReceiveProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIdentity), nameof(AddressText), nameof(ContactCode), nameof(IdentitySummary))]
    public partial PublicIdentity? Me { get; private set; }

    /// <summary>Set when identity.json exists but cannot be read (another Windows user, corrupted file).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IdentitySummary))]
    public partial string? IdentityError { get; private set; }

    public bool HasIdentity => Me is not null;

    public string AddressText => Me?.AddressText ?? string.Empty;

    public string ContactCode => Me?.ToContactCode() ?? string.Empty;

    public string IdentitySummary => Me is { } me
        ? $"Endereço {me.AddressText}. As chaves ficam protegidas pelo Windows (DPAPI) neste usuário."
        : IdentityError ?? "A identidade ainda não foi criada.";

    public ObservableCollection<ContactEntry> Contacts { get; } = [];

    public IReadOnlyList<MessageRecord> Messages => _chats.Data.Messages;

    /// <summary>Loads the identity, contacts and history. Call once on the UI thread.</summary>
    public void Attach(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;

        try
        {
            if (_identityStore.Load() is { } identity)
            {
                UseIdentity(identity);
            }
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or InvalidDataException or JsonException or FormatException)
        {
            IdentityError = "Não foi possível abrir a identidade salva neste perfil.";
        }

        foreach (ContactRecord record in _chats.Data.Contacts)
        {
            if (record.PublicKeys.Length == PublicIdentity.KeyLength * 4)
            {
                AddEntry(record, PublicIdentity.FromBytes(Convert.FromHexString(record.PublicKeys)));
            }
        }

        RefreshLinkedDevices();
    }

    public void CreateIdentity()
    {
        if (_identity is not null)
        {
            return;
        }

        CarrierIdentity identity = CarrierIdentity.Generate();
        _identityStore.Save(identity);
        IdentityError = null;
        UseIdentity(identity);

        foreach (ContactEntry contact in Contacts)
        {
            DeriveKey(contact.Identity);
        }

        _ = AnnounceAddressAsync();
        OnPropertyChanged(nameof(DevicesSummary));
    }

    /// <summary>Adds a contact from a contact code. Returns an error message, or <c>null</c> on success.</summary>
    public string? AddContact(string name, string code)
    {
        if (Me is null)
        {
            return "Crie sua identidade antes de adicionar contatos.";
        }

        name = name.Trim();
        if (name.Length == 0)
        {
            return "Dê um nome ao contato.";
        }

        if (!PublicIdentity.TryParseContactCode(code, out PublicIdentity? identity) || identity is null)
        {
            return "Código inválido. Ele começa com carrier:v0: e tem 103 letras e números depois disso.";
        }

        if (identity.Equals(Me))
        {
            return "Esse é o seu próprio código.";
        }

        if (identity.Address == Me.Address)
        {
            // A 4-byte address collision (PROTOCOL.md §6): packets for one would reach the other.
            return $"Esse código tem o mesmo endereço que o seu ({identity.AddressText}). Peça um novo código à outra pessoa.";
        }

        if (Contacts.FirstOrDefault(c => c.Address == identity.Address) is { } existing)
        {
            return existing.Identity.Equals(identity)
                ? $"{existing.Name} já está nos contatos."
                : $"O endereço {identity.AddressText} já pertence a {existing.Name}. Peça um novo código.";
        }

        var record = new ContactRecord
        {
            Name = name,
            PublicKeys = Convert.ToHexString(identity.ToBytes()),
            AddedAt = DateTimeOffset.Now,
        };
        _chats.Data.Contacts.Add(record);
        _chats.Save();
        AddEntry(record, identity);
        return null;
    }

    public ContactEntry? FindContact(uint address) => Contacts.FirstOrDefault(c => c.Address == address);

    /// <summary>Records whether the user compared the safety number with this contact.</summary>
    public void SetVerified(uint address, bool verified)
    {
        int index = Contacts.ToList().FindIndex(c => c.Address == address);
        if (index < 0 || Contacts[index].Verified == verified)
        {
            return;
        }

        ContactEntry entry = Contacts[index];
        string keys = Convert.ToHexString(entry.Identity.ToBytes());
        int stored = _chats.Data.Contacts.FindIndex(c => string.Equals(c.PublicKeys, keys, StringComparison.OrdinalIgnoreCase));
        if (stored >= 0)
        {
            _chats.Data.Contacts[stored] = _chats.Data.Contacts[stored] with { Verified = verified };
            _chats.Save();
        }

        Contacts[index] = entry with { Verified = verified };
    }

    /// <summary>Encrypts and sends <paramref name="text"/>; progress arrives through <see cref="MessageUpdated"/>.</summary>
    public MessageRecord SendText(uint to, string text)
    {
        if (_messenger is not { } messenger)
        {
            throw new InvalidOperationException("Create an identity before sending.");
        }

        OutgoingMessage outgoing = messenger.SendText(to, text);
        return Track(new MessageRecord
        {
            Contact = to,
            Outgoing = true,
            Text = text,
            Timestamp = DateTimeOffset.Now,
            MessageId = outgoing.MessageId,
            Status = ToStatus(outgoing.State),
            Detail = outgoing.FailureReason,
        });
    }

    /// <summary>Saves and sends a prepared JPEG; progress arrives through <see cref="SendProgress"/>.</summary>
    public MessageRecord SendImage(uint to, PreparedImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (_messenger is not { } messenger)
        {
            throw new InvalidOperationException("Create an identity before sending.");
        }

        var content = new ImageContent(ImageMime.Jpeg, image.Width, image.Height, image.Jpeg);
        OutgoingMessage outgoing = messenger.Send(to, MessageContent.FromImage(content));
        return Track(new MessageRecord
        {
            Contact = to,
            Outgoing = true,
            Text = string.Empty,
            ImageFile = SaveImage(content),
            ImageWidth = image.Width,
            ImageHeight = image.Height,
            ImageBytes = image.Jpeg.Length,
            Timestamp = DateTimeOffset.Now,
            MessageId = outgoing.MessageId,
            Status = ToStatus(outgoing.State),
            Detail = outgoing.FailureReason,
        });
    }

    /// <summary>Saves and sends a voice message (PROTOCOL.md §5.5); progress arrives through <see cref="SendProgress"/>.</summary>
    public MessageRecord SendVoice(uint to, VoiceContent voice)
    {
        ArgumentNullException.ThrowIfNull(voice);
        if (_messenger is not { } messenger)
        {
            throw new InvalidOperationException("Create an identity before sending.");
        }

        MessageContent content = MessageContent.FromVoice(voice);
        OutgoingMessage outgoing = messenger.Send(to, content);
        return Track(new MessageRecord
        {
            Contact = to,
            Outgoing = true,
            Text = string.Empty,
            VoiceFile = SaveVoice(content),
            VoiceMs = voice.DurationMs,
            Timestamp = DateTimeOffset.Now,
            MessageId = outgoing.MessageId,
            Status = ToStatus(outgoing.State),
            Detail = outgoing.FailureReason,
        });
    }

    /// <summary>The voice content of a message, read from its file; <c>null</c> if missing or invalid.</summary>
    public static VoiceContent? LoadVoice(MessageRecord record)
    {
        try
        {
            return record.VoicePath is { } path && File.Exists(path)
                ? new MessageContent(MessageContentType.Voice, File.ReadAllBytes(path)).Voice
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Sends an HD photo as a layered STREAM (PROTOCOL.md §5.7): the preview first, then the full
    /// layer. The sender's own bubble shows the full layer, as the receiver will see it.
    /// </summary>
    public MessageRecord SendPhoto(uint to, IReadOnlyList<PhotoLayer> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);
        if (_messenger is not { } messenger)
        {
            throw new InvalidOperationException("Create an identity before sending.");
        }

        ImageContent full = layers[^1].Image;
        OutgoingMessage outgoing = messenger.SendStream(
            to,
            [.. layers.Select(l => new StreamLayer(MessageContent.FromImage(l.Image), l.Repair))]);
        return Track(new MessageRecord
        {
            Contact = to,
            Outgoing = true,
            Text = string.Empty,
            ImageFile = SaveImage(full),
            ImageWidth = full.Width,
            ImageHeight = full.Height,
            ImageBytes = layers.Sum(l => l.Image.Data.Length),
            Timestamp = DateTimeOffset.Now,
            MessageId = outgoing.MessageId,
            Status = ToStatus(outgoing.State),
            Detail = outgoing.FailureReason,
        });
    }

    private MessageRecord Track(MessageRecord record)
    {
        _outgoing[record.MessageId] = record.Id;
        _chats.Data.Messages.Add(record);
        _chats.Save();
        MessageAdded?.Invoke(this, record);
        return record;
    }

    public void Dispose()
    {
        _messenger?.Dispose();
        _identity?.Dispose();
        lock (_keysGate)
        {
            foreach (ConversationKey key in _keys.Values)
            {
                key.Dispose();
            }

            _keys.Clear();
        }
    }

    private void UseIdentity(CarrierIdentity identity)
    {
        _identity = identity;
        Me = identity.Public;

        _messenger = new Messenger(identity, _messageIds, KeyFor);
        _messenger.MessageReceived += OnMessageReceived;
        _messenger.DeliveryChanged += OnDeliveryChanged;
        _messenger.FragmentReceived += (_, progress) => Post(() => ReceiveProgress?.Invoke(this, progress));
        ConnectMessenger();
    }

    private void AddEntry(ContactRecord record, PublicIdentity identity)
    {
        string safety = Me is { } me ? SafetyNumber.Format(me, identity) : "crie sua identidade para ver";
        Contacts.Add(new ContactEntry(record.Name, identity, safety, record.Verified));
        DeriveKey(identity);
    }

    private void DeriveKey(PublicIdentity contact)
    {
        if (_identity is null)
        {
            return;
        }

        ConversationKey key = ConversationKey.DeriveDirect(_identity, contact);
        lock (_keysGate)
        {
            _keys.Remove(contact.Address, out ConversationKey? old);
            old?.Dispose();
            _keys[contact.Address] = key;
        }
    }

    private ConversationKey? KeyFor(uint address)
    {
        lock (_keysGate)
        {
            return _keys.GetValueOrDefault(address);
        }
    }

    private void OnDevicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceService.State) or nameof(DeviceService.Radio))
        {
            ConnectMessenger();
            if (e.PropertyName == nameof(DeviceService.State) && _device.IsConnected)
            {
                _ = AnnounceAddressAsync();
            }
        }
    }

    private void ConnectMessenger()
    {
        if (_messenger is { } messenger)
        {
            messenger.Transmitter = _device.IsConnected ? _device.Transmitter : null;
            messenger.Radio = _device.Radio ?? RadioConfig.Default;
        }
    }

    private async Task AnnounceAddressAsync()
    {
        if (Me is { } me && _device.IsConnected)
        {
            await _device.SetAddressesAsync([me.Address]);
        }
    }

    private void OnMessageReceived(object? sender, IncomingMessage message)
    {
        string? text = message.Content.Text;
        ImageContent? image = message.Content.Image;
        VoiceContent? voice = message.Content.Voice;
        if (text is null && image is null && voice is null)
        {
            return;
        }

        Post(() =>
        {
            List<MessageRecord> messages = _chats.Data.Messages;
            int previous = message.LayerCount > 1
                ? messages.FindIndex(m => !m.Outgoing && m.Contact == message.From && m.MessageId == message.MessageId)
                : -1;
            if (previous >= 0)
            {
                // A higher layer of a STREAM photo: replace the preview in place.
                MessageRecord old = messages[previous];
                MessageRecord replaced = old with
                {
                    ImageFile = image is null ? old.ImageFile : SaveImage(image),
                    ImageWidth = image?.Width ?? old.ImageWidth,
                    ImageHeight = image?.Height ?? old.ImageHeight,
                    ImageBytes = old.ImageBytes + (image?.Data.Length ?? 0),
                    Detail = message.IsPreview ? PreviewDetail : null,
                };
                messages[previous] = replaced;
                _chats.Save();
                if (old.ImagePath is { } stale && stale != replaced.ImagePath)
                {
                    TryDelete(stale);
                }

                MessageReplaced?.Invoke(this, replaced);
                return;
            }

            var record = new MessageRecord
            {
                Contact = message.From,
                Outgoing = false,
                Text = text ?? string.Empty,
                ImageFile = image is null ? null : SaveImage(image),
                ImageWidth = image?.Width ?? 0,
                ImageHeight = image?.Height ?? 0,
                ImageBytes = image?.Data.Length ?? 0,
                VoiceFile = voice is null ? null : SaveVoice(message.Content),
                VoiceMs = voice?.DurationMs ?? 0,
                Timestamp = message.ReceivedAt.ToLocalTime(),
                MessageId = message.MessageId,
                Status = MessageStatus.Received,
                Detail = message.IsPreview ? PreviewDetail : null,
                Hops = message.Hops,
                Rssi = message.Rssi,
            };
            _chats.Data.Messages.Add(record);
            _chats.Save();
            MessageAdded?.Invoke(this, record);
        });
    }

    private void OnDeliveryChanged(object? sender, OutgoingMessage message)
    {
        MessageStatus status = ToStatus(message.State);
        string? detail = message.State == DeliveryState.Sending && message.Attempt > 1
            ? $"tentativa {message.Attempt}"
            : message.FailureReason;

        int sent = message.FragmentsSent;
        int toSend = message.FragmentsToSend;
        int attempt = message.Attempt;

        // Always queued: the first update can fire inside SendText, before the id is mapped.
        Post(() =>
        {
            if (!_outgoing.TryGetValue(message.MessageId, out Guid id))
            {
                return;
            }

            if (message.FragmentCount > 1 && status == MessageStatus.Sending)
            {
                SendProgress?.Invoke(this, (id, sent, toSend, attempt));
            }

            List<MessageRecord> messages = _chats.Data.Messages;
            int index = messages.FindIndex(m => m.Id == id);
            if (index < 0)
            {
                return;
            }

            MessageRecord updated = messages[index] with { Status = status, Detail = detail };
            messages[index] = updated;
            if (status is MessageStatus.Delivered or MessageStatus.NotConfirmed or MessageStatus.Failed)
            {
                _outgoing.Remove(message.MessageId);
                _chats.Save();
            }

            MessageUpdated?.Invoke(this, updated);
        });
    }

    /// <summary>Caption detail of a received preview whose full layer is still on its way.</summary>
    public const string PreviewDetail = "prévia, a foto em HD ainda está chegando";

    /// <summary>Saves the image for display. AVIF is decoded to JPEG, since WinUI cannot show it everywhere.</summary>
    private static string SaveVoice(MessageContent content)
    {
        string name = $"{Guid.NewGuid():N}.c2";
        File.WriteAllBytes(Path.Combine(AppPaths.MediaDirectory, name), content.Body);
        return name;
    }

    private static string SaveImage(ImageContent image)
    {
        byte[] data = image.Data;
        string extension = image.Mime == ImageMime.WebP ? ".webp" : ".jpg";
        if (image.Mime == ImageMime.Avif)
        {
            try
            {
                data = PhotoEncoder.ToDisplayJpeg(image.Data);
            }
            catch (ImageMagick.MagickException)
            {
                extension = ".avif";
            }
        }

        string name = $"{Guid.NewGuid():N}{extension}";
        File.WriteAllBytes(Path.Combine(AppPaths.MediaDirectory, name), data);
        return name;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover preview file is harmless.
        }
    }

    private void Post(Action action)
    {
        if (_dispatcher is null)
        {
            action();
        }
        else
        {
            _dispatcher.TryEnqueue(() => action());
        }
    }

    private static MessageStatus ToStatus(DeliveryState state) => state switch
    {
        DeliveryState.Sending => MessageStatus.Sending,
        DeliveryState.AwaitingAck => MessageStatus.AwaitingAck,
        DeliveryState.Delivered => MessageStatus.Delivered,
        DeliveryState.NotConfirmed => MessageStatus.NotConfirmed,
        _ => MessageStatus.Failed,
    };
}
