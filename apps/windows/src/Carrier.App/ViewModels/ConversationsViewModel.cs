using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Carrier.App.Services;
using Carrier.Core.Messaging;
using Carrier.Core.Protocol;
using Carrier.Voice;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;

namespace Carrier.App.ViewModels;

public sealed partial class ConversationsViewModel : ObservableObject, IDisposable
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("pt-BR");

    private readonly MessagingService _messaging;
    private readonly Dictionary<Guid, MessageViewModel> _messagesById = [];
    private VoiceRecorder? _recorder;
    private VoicePlayer? _player;

    public ConversationsViewModel(DeviceService device, MessagingService messaging)
    {
        Device = device;
        device.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DeviceService.Radio))
            {
                OnPropertyChanged(nameof(RecordingCodec));
            }
        };
        _messaging = messaging;

        foreach (ContactEntry contact in messaging.Contacts)
        {
            AddConversation(contact);
        }

        messaging.Contacts.CollectionChanged += OnContactsChanged;
        messaging.MessageAdded += OnMessageAdded;
        messaging.MessageUpdated += OnMessageUpdated;
        messaging.MessageReplaced += OnMessageReplaced;
        messaging.SendProgress += OnSendProgress;
        messaging.ReceiveProgress += OnReceiveProgress;
        messaging.PropertyChanged += OnMessagingPropertyChanged;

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
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial ConversationViewModel? SelectedConversation { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DraftInfo), nameof(ShowMicButton), nameof(ShowSendButton))]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string Draft { get; set; } = string.Empty;

    // --- Voice messages (PROTOCOL.md §5.5, D-021) ---

    /// <summary>The microphone replaces the send button while the draft is empty.</summary>
    public bool ShowMicButton => string.IsNullOrEmpty(Draft);

    public bool ShowSendButton => !ShowMicButton;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsComposing))]
    public partial bool IsRecording { get; private set; }

    public bool IsComposing => !IsRecording;

    /// <summary>"0:04 / 0:30".</summary>
    [ObservableProperty]
    public partial string RecordingTime { get; private set; } = string.Empty;

    /// <summary>Microphone level, 0–100.</summary>
    [ObservableProperty]
    public partial double RecordingLevel { get; private set; }

    /// <summary>Radio cost of what has been recorded, e.g. "1,5 KB · 7 pacotes".</summary>
    [ObservableProperty]
    public partial string RecordingCost { get; private set; } = string.Empty;

    /// <summary>More than 7 packets (over ~10 s): shown as a warning.</summary>
    [ObservableProperty]
    public partial bool RecordingCostIsHigh { get; private set; }

    /// <summary>"Codec 2 a 1200 bit/s".</summary>
    public string RecordingCodec => VoiceMode == VoiceMode.Mode1200 ? "Codec 2 a 1200 bit/s" : "Codec 2 a 700 bit/s (SF11–SF12)";

    private int SpreadingFactor => (Device.Radio ?? RadioConfig.Default).SpreadingFactor;

    private VoiceMode VoiceMode => VoiceContent.ModeFor(SpreadingFactor);

    private int VoiceLimitSeconds => VoiceContent.MaxSecondsFor(SpreadingFactor);

    private VoicePlayer Player
    {
        get
        {
            if (_player is null)
            {
                _player = new VoicePlayer(DispatcherQueue.GetForCurrentThread());
                _player.PropertyChanged += OnPlayerPropertyChanged;
            }

            return _player;
        }
    }

    /// <summary>Starts recording; returns an error message in Portuguese, or <c>null</c>.</summary>
    public string? StartRecording()
    {
        if (SelectedConversation is null || !_messaging.HasIdentity || IsRecording)
        {
            return null;
        }

        _player?.Stop();
        if (_recorder is null)
        {
            _recorder = new VoiceRecorder(DispatcherQueue.GetForCurrentThread());
            _recorder.PropertyChanged += OnRecorderPropertyChanged;
        }

        if (_recorder.Start(VoiceLimitSeconds, () => SendRecording()) is { } error)
        {
            return error;
        }

        OnPropertyChanged(nameof(RecordingCodec));
        UpdateRecording();
        IsRecording = true;
        return null;
    }

    [RelayCommand]
    private void CancelRecording()
    {
        _recorder?.Cancel();
        IsRecording = false;
    }

    /// <summary>Stops recording and sends it, unless it is shorter than half a second (an accidental click).</summary>
    [RelayCommand]
    private void SendRecording()
    {
        if (_recorder is null || !IsRecording)
        {
            return;
        }

        short[] samples = _recorder.Stop();
        IsRecording = false;
        if (samples.Length < VoiceContent.SampleRate / 2 || SelectedConversation is not { } conversation)
        {
            return;
        }

        int maxFrames = VoiceLimitSeconds * 1000 / VoiceContent.FrameMs;
        if (VoiceCodec.Encode(samples, VoiceMode, maxFrames) is { } voice)
        {
            _messaging.SendVoice(conversation.AddressValue, voice);
        }
    }

    /// <summary>Plays the voice message, or stops it if it is playing.</summary>
    public void TogglePlayback(MessageViewModel message)
    {
        if (message.VoicePath is not { } path
            || MessagingService.LoadVoice(new MessageRecord { Text = string.Empty, VoiceFile = Path.GetFileName(path) }) is not { } voice)
        {
            return;
        }

        Player.Toggle(message.Id, voice);
    }

    private void OnRecorderPropertyChanged(object? sender, PropertyChangedEventArgs e) => UpdateRecording();

    private void UpdateRecording()
    {
        if (_recorder is null)
        {
            return;
        }

        int ms = (int)_recorder.Elapsed.TotalMilliseconds;
        RecordingTime = $"{MessageRecord.FormatDuration(ms)} / {MessageRecord.FormatDuration(VoiceLimitSeconds * 1000)}";
        RecordingLevel = _recorder.Level * 100;
        int frames = Math.Clamp(ms / VoiceContent.FrameMs, 1, VoiceLimitSeconds * 1000 / VoiceContent.FrameMs);
        int bytes = VoiceContent.ContentLength(frames, VoiceMode);
        int packets = PacketBudget.PacketsFor(bytes);
        RecordingCost = $"{FormatSize(bytes)} · {packets} {(packets == 1 ? "pacote" : "pacotes")}";
        RecordingCostIsHigh = packets > 7;
    }

    private Guid? _playingId;

    public void Dispose()
    {
        _recorder?.Dispose();
        _player?.Dispose();
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_player is null)
        {
            return;
        }

        if (_playingId is { } previous && previous != _player.Playing && _messagesById.TryGetValue(previous, out MessageViewModel? old))
        {
            old.IsPlaying = false;
            old.PlayProgress = 0;
        }

        _playingId = _player.Playing;
        if (_playingId is { } id && _messagesById.TryGetValue(id, out MessageViewModel? current))
        {
            current.IsPlaying = true;
            current.PlayProgress = _player.Progress * 100;
        }
    }

    public DeviceService Device { get; }

    public bool HasSelection => SelectedConversation is not null;

    public string EmptyTitle => !_messaging.HasIdentity
        ? "Crie sua identidade"
        : Conversations.Count == 0 ? "Nenhum contato ainda" : "Escolha uma conversa";

    public string EmptyDescription => !_messaging.HasIdentity
        ? "Em Configurações → Minha identidade. Ela gera as chaves que cifram suas conversas; nada sai deste computador."
        : Conversations.Count == 0
            ? "Em Contatos, troque códigos com outra pessoa. Depois, a conversa aparece aqui."
            : "As mensagens são cifradas de ponta a ponta e viajam pelo rádio LoRa.";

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

    partial void OnSelectedConversationChanged(ConversationViewModel? value)
    {
        if (value is not null)
        {
            value.UnreadCount = 0;
        }
    }

    private bool CanSend() =>
        SelectedConversation is not null
        && _messaging.HasIdentity
        && !string.IsNullOrWhiteSpace(Draft)
        && PacketBudget.PacketsFor(PacketBudget.TextPlaintextLength(Draft.Trim())) <= PacketBudget.MaxFragments;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private void Send()
    {
        if (SelectedConversation is not { } conversation)
        {
            return;
        }

        _messaging.SendText(conversation.AddressValue, Draft.Trim());
        Draft = string.Empty;
    }

    private void OnContactsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (ContactEntry contact in e.NewItems?.OfType<ContactEntry>() ?? [])
        {
            if (Conversations.FirstOrDefault(c => c.AddressValue == contact.Address) is { } existing)
            {
                // Replaced entry, e.g. after the safety number was verified.
                existing.IsVerified = contact.Verified;
                continue;
            }

            AddConversation(contact);
        }

        ApplyFilter();
        SelectedConversation ??= Conversations.FirstOrDefault();
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyDescription));
    }

    private void OnMessagingPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MessagingService.Me))
        {
            OnPropertyChanged(nameof(EmptyTitle));
            OnPropertyChanged(nameof(EmptyDescription));
            SendCommand.NotifyCanExecuteChanged();
        }
    }

    private void OnMessageAdded(object? sender, MessageRecord record)
    {
        if (Conversations.FirstOrDefault(c => c.AddressValue == record.Contact) is not { } conversation)
        {
            return;
        }

        Append(conversation, record);
        if (!record.Outgoing)
        {
            conversation.ReceivingText = string.Empty;
        }

        if (!record.Outgoing && !ReferenceEquals(conversation, SelectedConversation))
        {
            conversation.UnreadCount++;
        }

        // Most recent conversation first.
        int index = Conversations.IndexOf(conversation);
        if (index > 0)
        {
            Conversations.Move(index, 0);
            ApplyFilter();
        }
    }

    private void OnMessageUpdated(object? sender, MessageRecord record)
    {
        if (!_messagesById.TryGetValue(record.Id, out MessageViewModel? message))
        {
            return;
        }

        if (record.Status == MessageStatus.Sending && message.IsTransferring)
        {
            // OnSendProgress keeps the fragment count in the caption.
            return;
        }

        message.IsTransferring = false;
        message.Meta = Meta(record);
    }

    private void OnMessageReplaced(object? sender, MessageRecord record)
    {
        if (!_messagesById.TryGetValue(record.Id, out MessageViewModel? old)
            || Conversations.FirstOrDefault(c => c.Messages.Contains(old)) is not { } conversation)
        {
            return;
        }

        int index = conversation.Messages.IndexOf(old);
        MessageViewModel message = Create(record);
        _messagesById[record.Id] = message;
        conversation.Messages[index] = message;
        if (!message.IsOutgoing && record.Detail is null)
        {
            conversation.ReceivingText = string.Empty;
        }
    }

    private void OnSendProgress(object? sender, (Guid Id, int Sent, int ToSend, int Attempt) progress)
    {
        if (!_messagesById.TryGetValue(progress.Id, out MessageViewModel? message) || progress.ToSend == 0)
        {
            return;
        }

        int current = Math.Min(progress.Sent + 1, progress.ToSend);
        string verb = progress.Attempt > 1 ? "Reenviando" : "Enviando";
        message.IsTransferring = true;
        message.Progress = 100.0 * progress.Sent / progress.ToSend;
        message.Meta = $"{verb} pedaço {current} de {progress.ToSend}…";
    }

    private async void OnReceiveProgress(object? sender, Carrier.Core.Messaging.IncomingProgress progress)
    {
        if (Conversations.FirstOrDefault(c => c.AddressValue == progress.From) is not { } conversation)
        {
            return;
        }

        string text = $"Recebendo de {conversation.Name}: pedaço {progress.Received} de {progress.Count}…";
        conversation.ReceivingText = text;

        // Clear it if the rest never arrives.
        await Task.Delay(TimeSpan.FromSeconds(60));
        if (conversation.ReceivingText == text)
        {
            conversation.ReceivingText = string.Empty;
        }
    }

    private void AddConversation(ContactEntry contact)
    {
        var conversation = new ConversationViewModel
        {
            Name = contact.Name,
            Address = contact.AddressText,
            AddressValue = contact.Address,
            IsVerified = contact.Verified,
            Reachability = $"endereço {contact.AddressText}",
        };

        foreach (MessageRecord record in _messaging.Messages.Where(m => m.Contact == contact.Address))
        {
            Append(conversation, record);
        }

        Conversations.Add(conversation);
    }

    private void Append(ConversationViewModel conversation, MessageRecord record)
    {
        MessageViewModel message = Create(record);
        _messagesById[record.Id] = message;
        conversation.Messages.Add(message);
        string summary = record.Summary;
        conversation.LastMessage = record.Outgoing ? $"Você: {summary}" : summary;
        conversation.LastActivity = record.Timestamp.ToLocalTime().Date == DateTime.Today
            ? record.Timestamp.ToLocalTime().ToString("HH:mm", Culture)
            : record.Timestamp.ToLocalTime().ToString("dd/MM", Culture);
    }

    private static MessageViewModel Create(MessageRecord record)
    {
        // Small radio images are shown at up to twice their size, within a bubble's width.
        double scale = record.IsImage ? Math.Min(2.0, ImageBubbleWidth / Math.Max(1, record.ImageWidth)) : 1;
        return new MessageViewModel
        {
            Id = record.Id,
            Direction = record.Outgoing ? MessageDirection.Outgoing : MessageDirection.Incoming,
            Kind = record.IsVoice ? MessageKind.Voice : record.IsImage ? MessageKind.Image : MessageKind.Text,
            VoicePath = record.VoicePath,
            VoiceDuration = MessageRecord.FormatDuration(record.VoiceMs),
            VoiceBars = record.IsVoice ? VoiceBars(record) : [],
            Text = record.Text,
            ImagePath = record.ImagePath,
            PixelWidth = record.ImageWidth,
            PixelHeight = record.ImageHeight,
            PhotoDetails = record.IsImage
                ? $"{record.Timestamp.ToLocalTime().ToString("dd/MM HH:mm", Culture)} · {record.ImageWidth} × {record.ImageHeight} · {FormatSize(record.ImageBytes)}"
                : string.Empty,
            ImageWidth = record.ImageWidth * scale,
            ImageHeight = record.ImageHeight * scale,
            ImageDescription = record.IsImage
                ? $"Foto de {record.ImageWidth} × {record.ImageHeight} pixels, {FormatSize(record.ImageBytes)}"
                : string.Empty,
            Meta = Meta(record),
        };
    }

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

    private const double ImageBubbleWidth = 288;

    /// <summary>Waveform of a voice message: 12–40 bars, 4–24 px tall.</summary>
    private static double[] VoiceBars(MessageRecord record)
    {
        if (MessagingService.LoadVoice(record) is not { } voice)
        {
            return [];
        }

        int bars = Math.Clamp(voice.DurationMs / 500, 12, 40);
        return [.. VoiceCodec.Levels(VoiceCodec.Decode(voice), bars).Select(l => 4 + (l * 20.0))];
    }

    /// <summary>Size in the UI's style, e.g. "2,9 KB" or "870 B".</summary>
    public static string FormatSize(int bytes) => bytes < 1024
        ? $"{bytes} B"
        : string.Create(Culture, $"{bytes / 1024.0:0.0} KB");

    /// <summary>Caption under a bubble, e.g. "14:02 · via 2 saltos · −71 dBm" or "14:03 · Entregue".</summary>
    private static string Meta(MessageRecord record)
    {
        string time = record.Timestamp.ToLocalTime().ToString("HH:mm", Culture);
        if (record.IsImage)
        {
            time = $"{time} · {FormatSize(record.ImageBytes)}";
        }

        if (!record.Outgoing)
        {
            string route = record.Hops switch
            {
                null or 0 => "direto",
                1 => "via 1 salto",
                int hops => $"via {hops} saltos",
            };
            string received = record.Rssi is short rssi ? $"{time} · {route} · {rssi} dBm" : $"{time} · {route}";
            return record.Detail is { } detail ? $"{received} · {detail}" : received;
        }

        string status = record.Status switch
        {
            MessageStatus.Sending when record.Detail is not null => $"Reenviando ({record.Detail})…",
            MessageStatus.Sending => "Enviando…",
            MessageStatus.AwaitingAck => "Enviada · aguardando confirmação",
            MessageStatus.Delivered => "Entregue",
            MessageStatus.NotConfirmed => "Sem confirmação de entrega",
            _ => $"Não enviada: {record.Detail ?? "erro desconhecido."}",
        };
        return $"{time} · {status}";
    }
}
