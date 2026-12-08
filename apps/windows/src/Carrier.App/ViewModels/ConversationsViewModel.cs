using System.Collections.ObjectModel;
using Carrier.App.Services;
using Carrier.Core.Protocol;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Carrier.App.ViewModels;

public sealed partial class ConversationsViewModel : ObservableObject
{
    private readonly DeviceService _device;

    public ConversationsViewModel(DeviceService device)
    {
        _device = device;

        foreach (ConversationViewModel conversation in SampleData.CreateConversations())
        {
            Conversations.Add(conversation);
        }

        ApplyFilter();
        SelectedConversation = Conversations.FirstOrDefault();
    }

    public ObservableCollection<ConversationViewModel> Conversations { get; } = [];

    /// <summary>Conversations matching <see cref="SearchText"/>.</summary>
    public ObservableCollection<ConversationViewModel> VisibleConversations { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(DraftPlaceholder))]
    public partial ConversationViewModel? SelectedConversation { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DraftInfo))]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string Draft { get; set; } = string.Empty;

    /// <summary>Conversations are still demonstration data (no identity or encryption yet).</summary>
    public bool IsDemoMode { get; } = true;

    public DeviceService Device => _device;

    public bool HasSelection => SelectedConversation is not null;

    public string DraftPlaceholder => SelectedConversation is null
        ? "Escolha uma conversa"
        : $"Mensagem para {SelectedConversation.Name}";

    /// <summary>Radio cost of the current draft, e.g. "42 B · 1 pacote".</summary>
    public string DraftInfo
    {
        get
        {
            if (string.IsNullOrEmpty(Draft))
            {
                return string.Empty;
            }

            int bytes = PacketBudget.TextPlaintextLength(Draft);
            int packets = PacketBudget.PacketsFor(bytes);
            return packets == 1 ? $"{bytes} B · 1 pacote" : $"{bytes} B · {packets} pacotes";
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        string query = SearchText.Trim();
        ConversationViewModel? selected = SelectedConversation;

        VisibleConversations.Clear();
        foreach (ConversationViewModel conversation in Conversations)
        {
            if (query.Length == 0
                || conversation.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || conversation.Address.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                VisibleConversations.Add(conversation);
            }
        }

        // Clearing the list resets the ListView selection; restore it when still visible.
        if (selected is not null && VisibleConversations.Contains(selected))
        {
            SelectedConversation = selected;
        }
    }

    partial void OnSelectedConversationChanged(ConversationViewModel? value)
    {
        if (value is not null)
        {
            value.UnreadCount = 0;
        }
    }

    private bool CanSend() => SelectedConversation is not null && !string.IsNullOrWhiteSpace(Draft);

    [RelayCommand(CanExecute = nameof(CanSend))]
    private void Send()
    {
        if (SelectedConversation is not { } conversation)
        {
            return;
        }

        string text = Draft.Trim();
        string time = DateTime.Now.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture);

        conversation.Messages.Add(new MessageViewModel
        {
            Direction = MessageDirection.Outgoing,
            Text = text,
            Meta = _device.IsConnected
                ? $"{time} · Não enviada: criptografia ainda não implementada"
                : $"{time} · Não enviada: nenhum dispositivo conectado",
        });
        conversation.LastMessage = text;
        conversation.LastActivity = time;

        Draft = string.Empty;
    }
}
