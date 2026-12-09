using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Carrier.Core.Linking;

public enum LinkMessageType : byte
{
    Hello = 0x01,
    Identity = 0x02,
    Snapshot = 0x03,
    Media = 0x04,
    Done = 0x05,
    Linked = 0x06,
    Refused = 0x07,
}

public enum LinkRole : byte
{
    NewDevice = 0,
    LinkedDevice = 1,
}

public enum LinkRefusal : byte
{
    HasIdentity = 1,
    NoFreeDeviceIndex = 2,
    WrongRoleOrVersion = 3,
}

/// <summary>What the linked device hands over (PROTOCOL.md §7.4 IDENTITY). Clear it after storing.</summary>
public sealed record LinkIdentity(byte[] SigningSeed, byte[] AgreementPrivateKey, byte[] SyncKey, int DeviceIndex)
{
    public void Clear()
    {
        Array.Clear(SigningSeed);
        Array.Clear(AgreementPrivateKey);
        Array.Clear(SyncKey);
    }
}

/// <summary>Encodes and decodes the plaintext of linking frames (PROTOCOL.md §7.4).</summary>
public static class LinkMessages
{
    public const byte Version = 0;
    public const int MaxNameBytes = 64;
    public const int KeyLength = 32;

    public static byte[] Hello(LinkRole role, string name) => [(byte)LinkMessageType.Hello, Version, (byte)role, .. EncodeString(name, MaxNameBytes)];

    public static byte[] Identity(LinkIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (identity.SigningSeed.Length != KeyLength || identity.AgreementPrivateKey.Length != KeyLength || identity.SyncKey.Length != KeyLength)
        {
            throw new ArgumentException("Keys are 32 bytes.", nameof(identity));
        }

        return [(byte)LinkMessageType.Identity, .. identity.SigningSeed, .. identity.AgreementPrivateKey, .. identity.SyncKey, (byte)identity.DeviceIndex];
    }

    public static byte[] Snapshot(LinkSnapshot snapshot) =>
        [(byte)LinkMessageType.Snapshot, .. JsonSerializer.SerializeToUtf8Bytes(snapshot, LinkJsonContext.Default.LinkSnapshot)];

    public static byte[] Media(string name, ReadOnlySpan<byte> bytes) => [(byte)LinkMessageType.Media, .. EncodeString(name, 255), .. bytes];

    public static byte[] Done() => [(byte)LinkMessageType.Done];

    public static byte[] Linked() => [(byte)LinkMessageType.Linked];

    public static byte[] Refused(LinkRefusal reason) => [(byte)LinkMessageType.Refused, (byte)reason];

    public static LinkMessageType TypeOf(byte[] message) =>
        message is { Length: > 0 } ? (LinkMessageType)message[0] : throw new LinkSessionException("Empty message.");

    public static (byte Version, LinkRole Role, string Name) ReadHello(byte[] message)
    {
        Expect(message, LinkMessageType.Hello, minLength: 4);
        (string name, _) = ReadString(message, 3);
        return (message[1], (LinkRole)message[2], name);
    }

    public static LinkIdentity ReadIdentity(byte[] message)
    {
        Expect(message, LinkMessageType.Identity, minLength: 1 + (3 * KeyLength) + 1);
        int index = message[1 + (3 * KeyLength)];
        if (index >= Messaging.MessageIdRange.MaxDevices)
        {
            throw new LinkSessionException("Invalid device index.");
        }

        return new LinkIdentity(message[1..33], message[33..65], message[65..97], index);
    }

    public static LinkSnapshot ReadSnapshot(byte[] message)
    {
        Expect(message, LinkMessageType.Snapshot, minLength: 1);
        try
        {
            return JsonSerializer.Deserialize(message.AsSpan(1), LinkJsonContext.Default.LinkSnapshot)
                ?? throw new LinkSessionException("Empty snapshot.");
        }
        catch (JsonException ex)
        {
            throw new LinkSessionException("Invalid snapshot.", ex);
        }
    }

    public static (string Name, byte[] Bytes) ReadMedia(byte[] message)
    {
        Expect(message, LinkMessageType.Media, minLength: 2);
        (string name, int next) = ReadString(message, 1);
        return (name, message[next..]);
    }

    public static LinkRefusal ReadRefused(byte[] message)
    {
        Expect(message, LinkMessageType.Refused, minLength: 2);
        return (LinkRefusal)message[1];
    }

    private static void Expect(byte[] message, LinkMessageType type, int minLength)
    {
        if (TypeOf(message) != type || message.Length < minLength)
        {
            throw new LinkSessionException($"Expected {type}.");
        }
    }

    private static byte[] EncodeString(string text, int maxBytes)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
        if (bytes.Length > maxBytes)
        {
            // Cut on a character boundary.
            int length = maxBytes;
            while (length > 0 && (bytes[length] & 0xC0) == 0x80)
            {
                length--;
            }

            bytes = bytes[..length];
        }

        return [(byte)bytes.Length, .. bytes];
    }

    private static (string Text, int Next) ReadString(byte[] message, int offset)
    {
        int length = message[offset];
        int end = offset + 1 + length;
        if (end > message.Length)
        {
            throw new LinkSessionException("Truncated string.");
        }

        try
        {
            return (new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(message, offset + 1, length), end);
        }
        catch (DecoderFallbackException ex)
        {
            throw new LinkSessionException("Invalid UTF-8.", ex);
        }
    }
}

/// <summary>Contacts and history handed to a new device (PROTOCOL.md §7.5).</summary>
public sealed record LinkSnapshot
{
    [JsonPropertyName("devices")]
    public List<LinkDevice> Devices { get; init; } = [];

    [JsonPropertyName("contacts")]
    public List<LinkContact> Contacts { get; init; } = [];

    [JsonPropertyName("messages")]
    public List<LinkMessage> Messages { get; init; } = [];
}

public sealed record LinkDevice
{
    [JsonPropertyName("index")]
    public int Index { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;
}

public sealed record LinkContact
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>Hex of <c>ed25519_pub || x25519_pub</c>.</summary>
    [JsonPropertyName("keys")]
    public string Keys { get; init; } = string.Empty;

    [JsonPropertyName("verified")]
    public bool Verified { get; init; }

    /// <summary>Unix milliseconds.</summary>
    [JsonPropertyName("added")]
    public long Added { get; init; }
}

public sealed record LinkMessage
{
    public const string Received = "received";
    public const string Delivered = "delivered";
    public const string NotConfirmed = "not_confirmed";
    public const string Failed = "failed";

    [JsonPropertyName("contact")]
    public uint Contact { get; init; }

    [JsonPropertyName("outgoing")]
    public bool Outgoing { get; init; }

    /// <summary>Unix milliseconds.</summary>
    [JsonPropertyName("time")]
    public long Time { get; init; }

    [JsonPropertyName("msg_id")]
    public uint MessageId { get; init; }

    [JsonPropertyName("status")]
    public string Status { get; init; } = Received;

    [JsonPropertyName("text")]
    public string Text { get; init; } = string.Empty;

    [JsonPropertyName("image")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LinkImage? Image { get; init; }

    [JsonPropertyName("voice")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LinkVoice? Voice { get; init; }
}

public sealed record LinkImage
{
    [JsonPropertyName("file")]
    public string File { get; init; } = string.Empty;

    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }

    [JsonPropertyName("bytes")]
    public int Bytes { get; init; }
}

public sealed record LinkVoice
{
    [JsonPropertyName("file")]
    public string File { get; init; } = string.Empty;

    [JsonPropertyName("ms")]
    public int Milliseconds { get; init; }
}

[JsonSerializable(typeof(LinkSnapshot))]
internal sealed partial class LinkJsonContext : JsonSerializerContext;
