using System.Text.Json;
using System.Text.Json.Serialization;

namespace Carrier.App.Services;

/// <summary>A contact: a name and the public keys from their contact code.</summary>
public sealed record ContactRecord
{
    public required string Name { get; init; }

    /// <summary><c>ed25519_pub || x25519_pub</c> in hex.</summary>
    public required string PublicKeys { get; init; }

    public DateTimeOffset AddedAt { get; init; }

    public bool Verified { get; init; }
}

public enum MessageStatus
{
    Received,
    Sending,
    AwaitingAck,
    Delivered,
    NotConfirmed,
    Failed,
}

/// <summary>A message in the local history.</summary>
public sealed record MessageRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>Address of the contact the conversation is with.</summary>
    public uint Contact { get; init; }

    public bool Outgoing { get; init; }

    /// <summary>The text; empty for an image or a voice message.</summary>
    public required string Text { get; init; }

    /// <summary>File name of the image in <see cref="AppPaths.MediaDirectory"/>, for image messages.</summary>
    public string? ImageFile { get; init; }

    public int ImageWidth { get; init; }

    public int ImageHeight { get; init; }

    /// <summary>Size of the encoded image, in bytes.</summary>
    public int ImageBytes { get; init; }

    [JsonIgnore]
    public bool IsImage => ImageFile is not null;

    /// <summary>
    /// File name in <see cref="AppPaths.MediaDirectory"/> of a voice message: the §5.5 voice content
    /// without the content type byte (Codec 2 frames, as sent).
    /// </summary>
    public string? VoiceFile { get; init; }

    /// <summary>Length of the voice message, in milliseconds.</summary>
    public int VoiceMs { get; init; }

    [JsonIgnore]
    public bool IsVoice => VoiceFile is not null;

    [JsonIgnore]
    public string? VoicePath => VoiceFile is null ? null : Path.Combine(AppPaths.MediaDirectory, VoiceFile);

    /// <summary>One line for lists and notifications: the text, "Foto" or "Mensagem de voz · 0:07".</summary>
    [JsonIgnore]
    public string Summary => IsVoice
        ? $"Mensagem de voz · {FormatDuration(VoiceMs)}"
        : IsImage ? (string.IsNullOrWhiteSpace(Text) ? "Foto" : Text) : Text;

    /// <summary>"0:07" or "1:05".</summary>
    public static string FormatDuration(int milliseconds)
    {
        int seconds = (int)Math.Round(milliseconds / 1000.0);
        return $"{seconds / 60}:{seconds % 60:00}";
    }

    [JsonIgnore]
    public string? ImagePath => ImageFile is null ? null : Path.Combine(AppPaths.MediaDirectory, ImageFile);

    public DateTimeOffset Timestamp { get; init; }

    public uint MessageId { get; init; }

    public MessageStatus Status { get; init; }

    public string? Detail { get; init; }

    public int? Hops { get; init; }

    public short? Rssi { get; init; }
}

public sealed record ChatData
{
    public List<ContactRecord> Contacts { get; init; } = [];

    public List<MessageRecord> Messages { get; init; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ChatData))]
internal sealed partial class ChatJsonContext : JsonSerializerContext;

/// <summary>
/// Contacts and message history as JSON in the profile folder. A SQLite store (Carrier.Storage)
/// replaces this once histories grow; for v0 the whole file is rewritten on each change.
/// </summary>
public sealed class ChatStore
{
    private readonly string _path;
    private readonly Lock _gate = new();

    public ChatStore(string path)
    {
        _path = path;
        Data = Load();
    }

    public ChatData Data { get; }

    public void Save()
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(Data, ChatJsonContext.Default.ChatData));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // History is best effort; the conversation stays in memory.
            }
        }
    }

    private ChatData Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                return JsonSerializer.Deserialize(File.ReadAllText(_path), ChatJsonContext.Default.ChatData) ?? new ChatData();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // An unreadable history starts empty rather than blocking the app.
        }

        return new ChatData();
    }
}
