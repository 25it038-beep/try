using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using HSMessenger.Client.Views;
using HSMessenger.Shared.Identity;
using HSMessenger.Shared.Network;
using HSMessenger.Shared.Protocol;
using HSMessenger.Shared.Storage;

namespace HSMessenger.Client.ViewModels;

/// <summary>
/// Main application view model.
/// </summary>
public sealed class MainViewModel : ViewModelBase
{
    private readonly IdentityStore _identityStore;
    private readonly NetworkManager _networkManager;
    private readonly MessageStore _messageStore;
    private readonly ObservableCollection<ConversationItem> _conversations = new();
    private ConversationItem? _selectedConversation;
    private ConversationView? _selectedConversationView;
    private NetworkStatus _networkStatus = NetworkStatus.Offline;

    public ObservableCollection<ConversationItem> Conversations => _conversations;

    public ConversationItem? SelectedConversation
    {
        get => _selectedConversation;
        set
        {
            if (SetProperty(ref _selectedConversation, value))
            {
                UpdateConversationView();
            }
        }
    }

    public ConversationView? SelectedConversationView
    {
        get => _selectedConversationView;
        private set => SetProperty(ref _selectedConversationView, value);
    }

    public NetworkStatus NetworkStatus
    {
        get => _networkStatus;
        private set => SetProperty(ref _networkStatus, value);
    }

    public string LocalDeviceName => _identityStore.LocalIdentity.DisplayName;
    public string LocalFingerprint => _identityStore.LocalIdentity.PermanentFingerprint;

    public ICommand OpenSettingsCommand { get; }
    public ICommand NewConversationCommand { get; }

    public MainViewModel(IdentityStore identityStore, NetworkManager networkManager, MessageStore messageStore)
    {
        _identityStore = identityStore;
        _networkManager = networkManager;
        _messageStore = messageStore;

        OpenSettingsCommand = new RelayCommand(OpenSettings);
        NewConversationCommand = new RelayCommand(NewConversation);

        InitializeNetworkManager();
        LoadConversations();
    }

    private void InitializeNetworkManager()
    {
        _networkManager.StatusChanged += OnNetworkStatusChanged;
        _networkManager.DeviceDiscovered += OnDeviceDiscovered;
        _networkManager.DeviceLost += OnDeviceLost;
        _networkManager.FrameReceived += OnFrameReceived;
        _networkManager.TransportConnectionChanged += OnTransportConnectionChanged;
        _networkManager.TrustRequired += OnTrustRequired;

        // Start local discovery
        _networkManager.ConnectToRenderAsync().ConfigureAwait(false);

        // Start local TCP listener (will be started by NetworkManager)
    }

    private void LoadConversations()
    {
        // Load from message store
        var trustedDevices = _identityStore.TrustedDevices;
        foreach (var device in trustedDevices.Values)
        {
            var conversation = new ConversationItem
            {
                PeerFingerprint = device.Fingerprint,
                DisplayName = device.DisplayName,
                DeviceType = device.DeviceType,
                IsOnline = _networkManager.GetSession(device.Fingerprint, TransportType.LocalTcp)?.IsEstablished == true ||
                          _networkManager.GetSession(device.Fingerprint, TransportType.RenderWebSocket)?.IsEstablished == true,
                LastMessagePreview = "No messages yet",
                LastMessageTime = ""
            };
            _conversations.Add(conversation);
        }
    }

    private void UpdateConversationView()
    {
        if (_selectedConversation != null)
        {
            var vm = new ConversationViewModel(
                _selectedConversation.PeerFingerprint,
                _networkManager,
                _messageStore,
                _identityStore);
            SelectedConversationView = new ConversationView { DataContext = vm };
        }
        else
        {
            SelectedConversationView = null;
        }
    }

    private void OnNetworkStatusChanged(NetworkStatus status)
    {
        NetworkStatus = status;
        
        // Update conversation online status
        foreach (var conv in _conversations)
        {
            conv.IsOnline = status != NetworkStatus.Offline;
        }
    }

    private void OnDeviceDiscovered(DiscoveredDevice device)
    {
        // Check if already in conversations
        var existing = _conversations.FirstOrDefault(c => c.PeerFingerprint == device.Fingerprint);
        if (existing == null && device.IsTrusted)
        {
            _conversations.Add(new ConversationItem
            {
                PeerFingerprint = device.Fingerprint,
                DisplayName = device.DeviceName,
                DeviceType = device.DeviceType,
                IsOnline = true,
                LastMessagePreview = "Device discovered on local network",
                LastMessageTime = DateTimeOffset.UtcNow.ToLocalTime().ToString("HH:mm")
            });
        }
    }

    private void OnDeviceLost(string fingerprint)
    {
        var conv = _conversations.FirstOrDefault(c => c.PeerFingerprint == fingerprint);
        if (conv != null)
        {
            conv.IsOnline = false;
            conv.LastMessagePreview = "Device went offline";
            conv.LastMessageTime = DateTimeOffset.UtcNow.ToLocalTime().ToString("HH:mm");
        }
    }

    private async void OnFrameReceived(ProtocolFrame frame, TransportType transport)
    {
        // Handle incoming messages
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            // Find or create conversation
            var conv = _conversations.FirstOrDefault(c => c.PeerFingerprint == frame.MessageId.ToString()); // This needs fixing
        });
    }

    private void OnTransportConnectionChanged(TransportType transport, bool connected, string? endpoint)
    {
        // Update UI
    }

    private void OnTrustRequired(string fingerprint, TrustDecision decision)
    {
        // Show trust dialog
        Application.Current.Dispatcher.Invoke(() =>
        {
            var dialog = new Views.TrustDialogView
            {
                DataContext = new TrustDialogViewModel(fingerprint, _identityStore, _networkManager)
            };
            dialog.ShowDialog();
        });
    }

    private void OpenSettings()
    {
        var settingsWindow = new Views.SettingsView
        {
            DataContext = new SettingsViewModel(_identityStore, _networkManager),
            Owner = Application.Current.MainWindow
        };
        settingsWindow.ShowDialog();
    }

    private void NewConversation()
    {
        // Show device discovery dialog
    }
}

/// <summary>
/// Conversation item for the list.
/// </summary>
public sealed class ConversationItem : ViewModelBase
{
    public string PeerFingerprint { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string DeviceType { get; set; } = "";
    public bool IsOnline { get; set; }
    public string LastMessagePreview { get; set; } = "";
    public string LastMessageTime { get; set; } = "";

    public string DisplayNameInitial => DisplayName.Length > 0 ? DisplayName[0].ToString().ToUpper() : "?";
}

/// <summary>
/// Simple relay command.
/// </summary>
public sealed class RelayCommand : ICommand
{
    private readonly Action _execute;
    private readonly Func<bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

    public void Execute(object? parameter) => _execute();

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// Typed parameter relay command.
/// </summary>
public sealed class RelayCommand<T> : ICommand
{
    private readonly Action<T?> _execute;
    private readonly Func<T?, bool>? _canExecute;

    public RelayCommand(Action<T?> execute, Func<T?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter is T value ? value : default) ?? true;

    public void Execute(object? parameter) => _execute(parameter is T value ? value : default);

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}