using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Carrier.App.ViewModels;

public enum MessageDirection
{
    Incoming,
    Outgoing,
}

public enum MessageKind
{
    Text,
    Image,
    Voice,
}

public sealed partial class MessageViewModel : ObservableObject
{
    private ImageSource? _image;

    public Guid Id { get; init; }

    public required MessageDirection Direction { get; init; }

    public MessageKind Kind { get; init; } = MessageKind.Text;

    public string Text { get; init; } = string.Empty;

    /// <summary>Caption under the bubble, e.g. "14:02 · via 2 saltos".</summary>
    [ObservableProperty]
    public partial string Meta { get; set; } = string.Empty;

    /// <summary>Full path of the image file, for image messages.</summary>
    public string? ImagePath { get; init; }

    /// <summary>The image's own size in pixels.</summary>
    public int PixelWidth { get; init; }

    public int PixelHeight { get; init; }

    /// <summary>Size and time for the photo viewer, e.g. "14:02 · 1280 × 800 · 18,8 KB".</summary>
    public string PhotoDetails { get; init; } = string.Empty;

    /// <summary>Displayed size: the image's own pixels, scaled up to fit a bubble.</summary>
    public double ImageWidth { get; init; }

    public double ImageHeight { get; init; }

    /// <summary>Loaded on first use, so long histories do not decode every image up front.</summary>
    public ImageSource? Image => _image ??= ImagePath is { } path && File.Exists(path)
        ? new BitmapImage(new Uri(path)) { DecodePixelWidth = (int)Math.Ceiling(ImageWidth * 2) }
        : null;

    /// <summary>Accessible name of the image, e.g. "Foto de 192 × 144 pixels, 2,9 KB".</summary>
    public string ImageDescription { get; init; } = string.Empty;

    /// <summary>Transfer progress of an image being sent, 0–100.</summary>
    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial bool IsTransferring { get; set; }

    public bool IsOutgoing => Direction == MessageDirection.Outgoing;

    /// <summary>Full path of the voice file (§5.5 voice content), for voice messages.</summary>
    public string? VoicePath { get; init; }

    /// <summary>"0:07".</summary>
    public string VoiceDuration { get; init; } = string.Empty;

    /// <summary>Bar heights of the waveform, in pixels.</summary>
    public IReadOnlyList<double> VoiceBars { get; init; } = [];

    /// <summary>Accessible name, e.g. "Mensagem de voz de 0:07".</summary>
    public string VoiceDescription => $"Mensagem de voz de {VoiceDuration}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayGlyph), nameof(PlayLabel))]
    public partial bool IsPlaying { get; set; }

    /// <summary>Playback position, 0–100.</summary>
    [ObservableProperty]
    public partial double PlayProgress { get; set; }

    public string PlayGlyph => IsPlaying ? "\uE769" : "\uE768";

    public string PlayLabel => IsPlaying ? "Pausar" : "Ouvir mensagem de voz";
}
