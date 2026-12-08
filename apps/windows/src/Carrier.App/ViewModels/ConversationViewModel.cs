using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Carrier.App.ViewModels;

public sealed partial class ConversationViewModel : ObservableObject
{
    public required string Name { get; init; }

    /// <summary>User address as shown in the UI (PROTOCOL.md §2), e.g. "A3F2091C".</summary>
    public required string Address { get; init; }

    public uint AddressValue { get; init; }

    public bool IsGroup { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    public partial bool IsVerified { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    public partial string Reachability { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LastMessage { get; set; } = string.Empty;

    /// <summary>"Recebendo de Ana: pedaço 5 de 14…" while a long message arrives; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReceiving))]
    public partial string ReceivingText { get; set; } = string.Empty;

    public bool IsReceiving => ReceivingText.Length > 0;

    [ObservableProperty]
    public partial string LastActivity { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    public partial int UnreadCount { get; set; }

    public bool HasUnread => UnreadCount > 0;

    public string Subtitle => IsVerified
        ? $"Criptografado de ponta a ponta · {Reachability}"
        : $"Chave não verificada · {Reachability}";

    public string ShortAddress => Address.Length > 4 ? Address[..4] : Address;

    public ObservableCollection<MessageViewModel> Messages { get; } = [];
}
