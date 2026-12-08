using CommunityToolkit.Mvvm.ComponentModel;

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
    Transfer,
}

public sealed partial class MessageViewModel : ObservableObject
{
    public Guid Id { get; init; }

    public required MessageDirection Direction { get; init; }

    public MessageKind Kind { get; init; } = MessageKind.Text;

    public string Text { get; init; } = string.Empty;

    /// <summary>Caption under the bubble, e.g. "14:02 · via 2 saltos".</summary>
    [ObservableProperty]
    public partial string Meta { get; set; } = string.Empty;

    /// <summary>File name for images and transfers.</summary>
    public string FileName { get; init; } = string.Empty;

    /// <summary>Transfer progress, 0–100.</summary>
    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial string ProgressText { get; set; } = string.Empty;

    public bool IsOutgoing => Direction == MessageDirection.Outgoing;
}
