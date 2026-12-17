using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using HSMessenger.Shared.Identity;
using HSMessenger.Shared.Network;
using HSMessenger.Shared.Protocol;
using HSMessenger.Shared.Storage;

namespace HSMessenger.Client.ViewModels;

/// <summary>
/// View model for a single conversation.
/// </summary>
public sealed class ConversationViewModel : ViewModelBase
{
    private readonly string _peerFingerprint;
    private readonly NetworkManager _networkManager;
    private readonly MessageStore _messageStore;
    private readonly IdentityStore _identityStore;
    private readonly ObservableCollection<MessageItem> _messages = new();
    private string _messageText = "";
    private bool _isSending;
    private TrustedDevice? _peerDevice;

    public ObservableCollection<MessageItem> Messages => _messages;

    public string MessageText
    {
        get => _messageText;
        set => SetProperty(ref _messageText, value);
    }

    public bool IsSending
    {
        get => _isSending;
        set => SetProperty(ref _isSending, value);
    }

    public string PeerName => _peerDevice?.DisplayName ?? _peerFingerprint[..8];
    public bool IsPeerOnline { get; private set; }
    public TransportType CurrentTransport { get; private set; }

    public ICommand SendMessageCommand { get; }
    public ICommand SendFileCommand { get; }
    public ICommand SendVoiceCommand { get; }
    public ICommand LoadMoreCommand { get; }

    public ConversationViewModel(
        string peerFingerprint,
        NetworkManager networkManager,
        MessageStore messageStore,
        IdentityStore identityStore)
    {
        _peerFingerprint = peerFingerprint;
        _networkManager = networkManager;
        _messageStore = messageStore;
        _identityStore = identityStore;

        _peerDevice = _identityStore.GetTrustedDevice(_peerFingerprint);

        SendMessageCommand = new RelayCommand(SendMessage, () => !IsSending && !string.IsNullOrWhiteSpace(MessageText));
        SendFileCommand = new RelayCommand(SendFile);
        SendVoiceCommand = new RelayCommand(SendVoice);
        LoadMoreCommand = new RelayCommand(LoadMore);

        LoadMessages();
        SubscribeToNetworkEvents();
    }

    private void SubscribeToNetworkEvents()
    {
        _networkManager.FrameReceived += OnFrameReceived;
        _networkManager.TransportConnectionChanged += OnTransportConnectionChanged;
    }

    private void LoadMessages()
    {
        var messages = _messageStore.GetConversation(_peerFingerprint, 50);
        foreach (var msg in messages.Reverse())
        {
            _messages.Add(new MessageItem
            {
                Id = msg.Id,
                Content = msg.Content,
                Timestamp = msg.Timestamp,
                Direction = msg.Direction,
                Status = msg.Status,
                IsEncrypted = msg.IsEncrypted,
                TransportUsed = msg.TransportUsed
            });
        }
    }

    private async void SendMessage()
    {
        if (string.IsNullOrWhiteSpace(MessageText) || IsSending)
            return;

        var content = MessageText;
        MessageText = "";
        IsSending = true;
        ((RelayCommand)SendMessageCommand).RaiseCanExecuteChanged();

        try
        {
            var messageId = Guid.NewGuid();
            var payload = new TextMessagePayload
            {
                Content = content,
                Timestamp = DateTimeOffset.UtcNow
            };

            var frame = new ProtocolFrame
            {
                MessageType = MessageType.TextMessage,
                MessageId = messageId,
                Payload = PayloadSerializer.Serialize(payload)
            };

            // Store locally first
            var storedMessage = new StoredMessage
            {
                Id = messageId,
                PeerMessageId = messageId,
                PeerFingerprint = _peerFingerprint,
                Direction = MessageDirection.Outgoing,
                Type = MessageType.TextMessage,
                Content = content,
                Timestamp = DateTimeOffset.UtcNow,
                Status = DeliveryStatus.Pending,
                TransportUsed = CurrentTransport
            };
            _messageStore.StoreMessage(storedMessage);

            // Add to UI immediately
            _messages.Add(new MessageItem
            {
                Id = messageId,
                Content = content,
                Timestamp = DateTimeOffset.UtcNow,
                Direction = MessageDirection.Outgoing,
                Status = DeliveryStatus.Pending,
                IsEncrypted = true
            });

            // Send via network manager
            await _networkManager.SendFrameAuto(frame, _peerFingerprint);

            // Update status
            _messageStore.UpdateDeliveryStatus(messageId, DeliveryStatus.Sent);
            var msgItem = _messages.FirstOrDefault(m => m.Id == messageId);
            if (msgItem != null) msgItem.Status = DeliveryStatus.Sent;
        }
        catch (Exception ex)
        {
            // Handle error
            var msgItem = _messages.FirstOrDefault(m => m.Content == content && m.Direction == MessageDirection.Outgoing);
            if (msgItem != null) msgItem.Status = DeliveryStatus.Failed;
        }
        finally
        {
            IsSending = false;
            ((RelayCommand)SendMessageCommand).RaiseCanExecuteChanged();
        }
    }

    private void SendFile()
    {
        // TODO: Implement file picker and transfer
    }

    private void SendVoice()
    {
        // TODO: Implement voice recording
    }

    private void LoadMore()
    {
        // TODO: Implement pagination
    }

    private void OnFrameReceived(ProtocolFrame frame, TransportType transport)
    {
        // Check if this message is for our conversation
        // This is simplified - in reality you'd match by session/peer
        Application.Current.Dispatcher.Invoke(() =>
        {
            var payload = PayloadSerializer.Deserialize(frame.Payload, frame.MessageType);
            if (payload is TextMessagePayload textPayload)
            {
                _messages.Add(new MessageItem
                {
                    Id = frame.MessageId,
                    Content = textPayload.Content,
                    Timestamp = textPayload.Timestamp,
                    Direction = MessageDirection.Incoming,
                    Status = DeliveryStatus.Delivered,
                    IsEncrypted = true,
                    TransportUsed = transport
                });
            }
        });
    }

    private void OnTransportConnectionChanged(TransportType transport, bool connected, string? endpoint)
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            IsPeerOnline = connected;
            CurrentTransport = transport;
            OnPropertyChanged(nameof(IsPeerOnline));
            OnPropertyChanged(nameof(CurrentTransport));
        });
    }
}

/// <summary>
/// Message item for the conversation view.
/// </summary>
public sealed class MessageItem : ViewModelBase
{
    public Guid Id { get; set; }
    public string Content { get; set; } = "";
    public DateTimeOffset Timestamp { get; set; }
    public MessageDirection Direction { get; set; }
    public DeliveryStatus Status { get; set; }
    public bool IsEncrypted { get; set; }
    public TransportType TransportUsed { get; set; }

    public string TimeString => Timestamp.ToLocalTime().ToString("HH:mm");
    public string StatusIcon => Status switch
    {
        DeliveryStatus.Pending => "⏳",
        DeliveryStatus.Sent => "✓",
        DeliveryStatus.Delivered => "✓✓",
        DeliveryStatus.Read => "✓✓",
        DeliveryStatus.Failed => "✗",
        _ => ""
    };
    public bool IsOutgoing => Direction == MessageDirection.Outgoing;
}