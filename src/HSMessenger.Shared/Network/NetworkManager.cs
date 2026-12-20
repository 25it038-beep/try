using HSMessenger.Shared.Crypto;
using HSMessenger.Shared.Identity;
using HSMessenger.Shared.Protocol;
using HSMessenger.Shared.Session;

namespace HSMessenger.Shared.Network;

/// <summary>
/// Manages network transports and intelligent switching.
/// </summary>
public sealed class NetworkManager : IDisposable, IAsyncDisposable
{
    private readonly IdentityStore _identityStore;
    private readonly SessionManager _sessionManager;
    private readonly LocalDiscovery _localDiscovery;
    private readonly LocalTcpTransport _localTransport;
    private readonly RenderWebSocketTransport? _renderTransport;
    private readonly CancellationTokenSource _cts = new();
    private Task? _monitorTask;
    private TransportType _preferredTransport = TransportType.LocalTcp;
    private NetworkStatus _currentStatus = NetworkStatus.Offline;
    private bool _disposed;

    public event Action<NetworkStatus>? StatusChanged;
    public event Action<DiscoveredDevice>? DeviceDiscovered;
    public event Action<string>? DeviceLost;
    public event Action<ProtocolFrame, TransportType>? FrameReceived;
    public event Action<TransportType, bool, string?>? TransportConnectionChanged;
    public event Action<string, TrustDecision>? TrustRequired;

    public NetworkStatus CurrentStatus => _currentStatus;
    public TransportType PreferredTransport => _preferredTransport;
    public bool IsLocalAvailable => _localTransport.IsConnected || _localDiscovery.GetDiscoveredDevices().Count > 0;
    public bool IsInternetAvailable => _renderTransport?.IsConnected == true;

    public HSMessenger.Shared.Session.Session? GetSession(string remoteFingerprint, TransportType transport) =>
        _sessionManager.GetSession(remoteFingerprint, transport);

    public NetworkManager(IdentityStore identityStore, string? renderServerUrl = null)
    {
        _identityStore = identityStore;
        _sessionManager = new SessionManager();

        var localIdentity = _identityStore.LocalIdentity;
        _localTransport = new LocalTcpTransport(0); // Auto-assign port
        _localTransport.StartAsync().GetAwaiter().GetResult();

        _localDiscovery = new LocalDiscovery(
            _localTransport.ListeningPort,
            localIdentity.DisplayName,
            localIdentity.DeviceType,
            localIdentity.PermanentFingerprint,
            localIdentity.IsTemporary);
        _localDiscovery.Start();

        if (!string.IsNullOrEmpty(renderServerUrl))
        {
            _renderTransport = new RenderWebSocketTransport(renderServerUrl, localIdentity.PermanentFingerprint);
        }

        SetupEventHandlers();
    }

    private void SetupEventHandlers()
    {
        _localTransport.FrameReceived += OnLocalFrameReceived;
        _localTransport.ConnectionChanged += (connected, endpoint) =>
        {
            TransportConnectionChanged?.Invoke(TransportType.LocalTcp, connected, endpoint);
            UpdateNetworkStatus();
        };

        _localDiscovery.DeviceDiscovered += OnDeviceDiscovered;
        _localDiscovery.DeviceLost += OnDeviceLost;

        if (_renderTransport != null)
        {
            _renderTransport.FrameReceived += OnRenderFrameReceived;
            _renderTransport.ConnectionChanged += (connected, endpoint) =>
            {
                TransportConnectionChanged?.Invoke(TransportType.RenderWebSocket, connected, endpoint);
                UpdateNetworkStatus();
            };
        }
    }

    private void OnDeviceDiscovered(DiscoveredDevice device)
    {
        // Check if we trust this device
        device.IsTrusted = _identityStore.IsTrusted(device.Fingerprint);
        DeviceDiscovered?.Invoke(device);
    }

    private void OnDeviceLost(string fingerprint)
    {
        DeviceLost?.Invoke(fingerprint);
    }

    private async ValueTask OnLocalFrameReceived(ProtocolFrame frame, CancellationToken ct)
    {
        await ProcessFrame(frame, TransportType.LocalTcp, ct);
    }

    private async ValueTask OnRenderFrameReceived(ProtocolFrame frame, CancellationToken ct)
    {
        await ProcessFrame(frame, TransportType.RenderWebSocket, ct);
    }

    private async ValueTask ProcessFrame(ProtocolFrame frame, TransportType transport, CancellationToken ct)
    {
        // Handle different message types
        switch (frame.MessageType)
        {
            case MessageType.Hello:
                await HandleHello(frame, transport, ct);
                break;

            case MessageType.HelloAck:
                await HandleHelloAck(frame, transport, ct);
                break;

            case MessageType.KeyExchange:
                await HandleKeyExchange(frame, transport, ct);
                break;

            case MessageType.KeyExchangeAck:
                await HandleKeyExchangeAck(frame, transport, ct);
                break;

            case MessageType.TrustRequest:
                await HandleTrustRequest(frame, transport, ct);
                break;

            case MessageType.TrustResponse:
                await HandleTrustResponse(frame, transport, ct);
                break;

            case MessageType.IdentityAnnounce:
                await HandleIdentityAnnounce(frame, transport, ct);
                break;

            case MessageType.TextMessage:
            case MessageType.FileOffer:
            case MessageType.FileChunk:
            case MessageType.FileComplete:
            case MessageType.VoiceOffer:
            case MessageType.VoiceChunk:
            case MessageType.VoiceComplete:
            case MessageType.TextMessageAck:
            case MessageType.MessageDelivered:
            case MessageType.MessageRead:
                // Forward to application layer
                FrameReceived?.Invoke(frame, transport);
                break;

            case MessageType.NetworkStatus:
                // Handle network status from peer
                break;

            case MessageType.SwitchTransport:
                await HandleSwitchTransport(frame, transport, ct);
                break;

            case MessageType.Ping:
                await SendPong(frame, transport, ct);
                break;
        }
    }

    private async Task HandleHello(ProtocolFrame frame, TransportType transport, CancellationToken ct)
    {
        var payload = PayloadSerializer.Deserialize(frame.Payload, MessageType.Hello) as HelloPayload;
        if (payload == null) return;

        var remoteFingerprint = payload.PermanentFingerprint;
        var isTrusted = _identityStore.IsTrusted(remoteFingerprint);

        // Create session
        var session = _sessionManager.CreateSession(remoteFingerprint, transport, false);

        // Send HelloAck
        var helloAck = new HelloAckPayload
        {
            DeviceName = _identityStore.LocalIdentity.DisplayName,
            DeviceType = _identityStore.LocalIdentity.DeviceType,
            PermanentFingerprint = _identityStore.LocalIdentity.PermanentFingerprint,
            SessionPublicKey = session.GetLocalEphemeralPublicKey(),
            RequiresTrust = !isTrusted,
            AcceptedTransport = transport
        };

        var responseFrame = new ProtocolFrame
        {
            MessageType = MessageType.HelloAck,
            Payload = PayloadSerializer.Serialize(helloAck)
        };

        await SendFrame(responseFrame, transport, ct);

        // If trust required, notify UI
        if (!isTrusted)
        {
            TrustRequired?.Invoke(remoteFingerprint, TrustDecision.Pending);
        }
    }

    private async Task HandleHelloAck(ProtocolFrame frame, TransportType transport, CancellationToken ct)
    {
        var payload = PayloadSerializer.Deserialize(frame.Payload, MessageType.HelloAck) as HelloAckPayload;
        if (payload == null) return;

        var remoteFingerprint = payload.PermanentFingerprint;
        var session = _sessionManager.GetSession(remoteFingerprint, transport);
        if (session == null) return;

        // Verify trust
        var isTrusted = _identityStore.IsTrusted(remoteFingerprint);

        if (payload.RequiresTrust && !isTrusted)
        {
            // Send trust request
            var trustRequest = new TrustRequestPayload
            {
                RequesterName = _identityStore.LocalIdentity.DisplayName,
                RequesterFingerprint = _identityStore.LocalIdentity.PermanentFingerprint,
                RequesterPublicKey = _identityStore.LocalIdentity.PermanentKeyPair.PublicKey,
                Message = $"{_identityStore.LocalIdentity.DisplayName} wants to connect"
            };

            var trustFrame = new ProtocolFrame
            {
                MessageType = MessageType.TrustRequest,
                Payload = PayloadSerializer.Serialize(trustRequest)
            };

            await SendFrame(trustFrame, transport, ct);
            TrustRequired?.Invoke(remoteFingerprint, TrustDecision.Pending);
        }
        else
        {
            // Proceed with key exchange
            await InitiateKeyExchange(session, transport, ct);
        }
    }

    private async Task InitiateKeyExchange(HSMessenger.Shared.Session.Session session, TransportType transport, CancellationToken ct)
    {
        var localPermanent = _identityStore.LocalIdentity.PermanentKeyPair;
        var keyExchange = new KeyExchangePayload
        {
            EphemeralPublicKey = session.GetLocalEphemeralPublicKey(),
            Signature = localPermanent.SignData(CombineKeys(session.GetLocalEphemeralPublicKey(), session.GetLocalEphemeralPublicKey())),
            SenderFingerprint = _identityStore.LocalIdentity.PermanentFingerprint
        };

        var frame = new ProtocolFrame
        {
            MessageType = MessageType.KeyExchange,
            Payload = PayloadSerializer.Serialize(keyExchange)
        };

        await SendFrame(frame, transport, ct);
    }

    private async Task HandleKeyExchange(ProtocolFrame frame, TransportType transport, CancellationToken ct)
    {
        var payload = PayloadSerializer.Deserialize(frame.Payload, MessageType.KeyExchange) as KeyExchangePayload;
        if (payload == null) return;

        var remoteFingerprint = payload.SenderFingerprint;
        var session = _sessionManager.GetSession(remoteFingerprint, transport);
        if (session == null) return;

        var remotePermanent = _identityStore.GetTrustedDevice(remoteFingerprint)?.PublicKey;
        if (remotePermanent == null)
        {
            // Request identity
            var identityRequest = new IdentityAnnouncePayload
            {
                DeviceName = _identityStore.LocalIdentity.DisplayName,
                DeviceType = _identityStore.LocalIdentity.DeviceType,
                PermanentFingerprint = _identityStore.LocalIdentity.PermanentFingerprint,
                PermanentPublicKey = _identityStore.LocalIdentity.PermanentKeyPair.PublicKey
            };

            var requestFrame = new ProtocolFrame
            {
                MessageType = MessageType.IdentityAnnounce,
                Payload = PayloadSerializer.Serialize(identityRequest)
            };

            await SendFrame(requestFrame, transport, ct);
            return;
        }

        var localPermanent = _identityStore.LocalIdentity.PermanentKeyPair;
        var responseSignature = session.CompleteKeyExchangeResponder(
            payload.EphemeralPublicKey,
            payload.Signature,
            remotePermanent,
            localPermanent);

        var keyExchangeAck = new KeyExchangeAckPayload
        {
            EphemeralPublicKey = session.GetLocalEphemeralPublicKey(),
            Signature = responseSignature,
            SenderFingerprint = _identityStore.LocalIdentity.PermanentFingerprint
        };

        var ackFrame = new ProtocolFrame
        {
            MessageType = MessageType.KeyExchangeAck,
            Payload = PayloadSerializer.Serialize(keyExchangeAck)
        };

        await SendFrame(ackFrame, transport, ct);

        // Send session established
        var established = new SessionEstablishedPayload { Success = true };
        var establishedFrame = new ProtocolFrame
        {
            MessageType = MessageType.SessionEstablished,
            Payload = PayloadSerializer.Serialize(established)
        };

        await SendFrame(establishedFrame, transport, ct);
    }

    private async Task HandleKeyExchangeAck(ProtocolFrame frame, TransportType transport, CancellationToken ct)
    {
        var payload = PayloadSerializer.Deserialize(frame.Payload, MessageType.KeyExchangeAck) as KeyExchangeAckPayload;
        if (payload == null) return;

        var remoteFingerprint = payload.SenderFingerprint;
        var session = _sessionManager.GetSession(remoteFingerprint, transport);
        if (session == null) return;

        var remotePermanent = _identityStore.GetTrustedDevice(remoteFingerprint)?.PublicKey;
        if (remotePermanent == null) return;

        session.CompleteKeyExchangeInitiator(payload.EphemeralPublicKey, payload.Signature, remotePermanent);

        var established = new SessionEstablishedPayload { Success = true };
        var establishedFrame = new ProtocolFrame
        {
            MessageType = MessageType.SessionEstablished,
            Payload = PayloadSerializer.Serialize(established)
        };

        await SendFrame(establishedFrame, transport, ct);
    }

    private async Task HandleTrustRequest(ProtocolFrame frame, TransportType transport, CancellationToken ct)
    {
        var payload = PayloadSerializer.Deserialize(frame.Payload, MessageType.TrustRequest) as TrustRequestPayload;
        if (payload == null) return;

        // Notify UI for user decision
        TrustRequired?.Invoke(payload.RequesterFingerprint, TrustDecision.Pending);
    }

    private async Task HandleTrustResponse(ProtocolFrame frame, TransportType transport, CancellationToken ct)
    {
        var payload = PayloadSerializer.Deserialize(frame.Payload, MessageType.TrustResponse) as TrustResponsePayload;
        if (payload == null) return;

        if (payload.Decision == TrustDecision.Accepted)
        {
            var device = new TrustedDevice
            {
                Fingerprint = payload.ResponderFingerprint,
                DisplayName = payload.ResponderFingerprint, // Will be updated
                DeviceType = "Unknown",
                TrustedAt = DateTimeOffset.UtcNow,
                PublicKey = payload.ResponderPublicKey != null ? KeyPair.FromPublicKey(payload.ResponderPublicKey) : null
            };

            _identityStore.TrustDevice(device);

            // Restart key exchange
            var session = _sessionManager.GetSession(payload.ResponderFingerprint, transport);
            if (session != null)
            {
                await InitiateKeyExchange(session, transport, ct);
            }
        }
    }

    private async Task HandleIdentityAnnounce(ProtocolFrame frame, TransportType transport, CancellationToken ct)
    {
        var payload = PayloadSerializer.Deserialize(frame.Payload, MessageType.IdentityAnnounce) as IdentityAnnouncePayload;
        if (payload == null) return;

        var device = _identityStore.GetTrustedDevice(payload.PermanentFingerprint);
        if (device != null)
        {
            device.PublicKey?.Dispose();
            device.PublicKey = KeyPair.FromPublicKey(payload.PermanentPublicKey);
            _identityStore.TrustDevice(device);
        }
    }

    private async Task HandleSwitchTransport(ProtocolFrame frame, TransportType transport, CancellationToken ct)
    {
        var payload = PayloadSerializer.Deserialize(frame.Payload, MessageType.SwitchTransport) as SwitchTransportPayload;
        if (payload == null) return;

        var ack = new SwitchTransportAckPayload
        {
            Success = payload.TargetTransport == TransportType.LocalTcp ? IsLocalAvailable : IsInternetAvailable,
            NewTransport = payload.TargetTransport
        };

        var ackFrame = new ProtocolFrame
        {
            MessageType = MessageType.SwitchTransportAck,
            Payload = PayloadSerializer.Serialize(ack)
        };

        await SendFrame(ackFrame, transport, ct);
    }

    private async Task SendPong(ProtocolFrame frame, TransportType transport, CancellationToken ct)
    {
        var payload = PayloadSerializer.Deserialize(frame.Payload, MessageType.Ping) as PingPayload;
        if (payload == null) return;

        var pong = new PongPayload
        {
            Sequence = payload.Sequence,
            ServerTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        var pongFrame = new ProtocolFrame
        {
            MessageType = MessageType.Pong,
            Payload = PayloadSerializer.Serialize(pong)
        };

        await SendFrame(pongFrame, transport, ct);
    }

    /// <summary>
    /// Sends a frame over the specified transport.
    /// </summary>
    public async Task SendFrame(ProtocolFrame frame, TransportType transport, CancellationToken ct = default)
    {
        switch (transport)
        {
            case TransportType.LocalTcp:
                await _localTransport.SendAsync(frame, ct);
                break;

            case TransportType.RenderWebSocket:
                if (_renderTransport != null)
                    await _renderTransport.SendAsync(frame, ct);
                break;
        }
    }

    /// <summary>
    /// Sends a frame using the best available transport.
    /// </summary>
    public async Task SendFrameAuto(ProtocolFrame frame, string remoteFingerprint, CancellationToken ct = default)
    {
        // Prefer local if both devices are on LAN
        if (IsLocalAvailable)
        {
            try
            {
                await _localTransport.SendAsync(frame, ct);
                return;
            }
            catch { }
        }

        // Fall back to Render
        if (IsInternetAvailable && _renderTransport != null)
        {
            await _renderTransport.SendAsync(frame, ct);
            return;
        }

        throw new InvalidOperationException("No available transport");
    }

    /// <summary>
    /// Initiates connection to a discovered device.
    /// </summary>
    public async Task ConnectToDevice(DiscoveredDevice device, CancellationToken ct = default)
    {
        if (_localTransport.IsConnected)
        {
            // Already connected to someone else, would need multi-connection support
            return;
        }

        await _localTransport.ConnectAsync(device.EndPoint.Address.ToString(), device.EndPoint.Port, ct);

        // Send Hello
        var session = _sessionManager.CreateSession(device.Fingerprint, TransportType.LocalTcp, true);

        var hello = new HelloPayload
        {
            DeviceName = _identityStore.LocalIdentity.DisplayName,
            DeviceType = _identityStore.LocalIdentity.DeviceType,
            PermanentFingerprint = _identityStore.LocalIdentity.PermanentFingerprint,
            SessionPublicKey = session.GetLocalEphemeralPublicKey(),
            SupportedTransports = new[] { TransportType.LocalTcp, TransportType.RenderWebSocket }
        };

        var helloFrame = new ProtocolFrame
        {
            MessageType = MessageType.Hello,
            Payload = PayloadSerializer.Serialize(hello)
        };

        await _localTransport.SendAsync(helloFrame, ct);
    }

    /// <summary>
    /// Connects to Render backend with retry backoff.
    /// </summary>
    public async Task ConnectToRenderAsync(CancellationToken ct = default)
    {
        if (_renderTransport == null)
            return;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, ct);
        var delayMs = 2000;
        while (!linked.Token.IsCancellationRequested)
        {
            try
            {
                if (!_renderTransport.IsConnected)
                {
                    await _renderTransport.StartAsync(linked.Token);
                }
                return;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                try { await Task.Delay(delayMs, linked.Token); } catch { return; }
                delayMs = Math.Min(delayMs * 2, 30000);
            }
        }
    }

    /// <summary>
    /// Requests transport switch.
    /// </summary>
    public async Task RequestTransportSwitch(TransportType targetTransport, string reason, CancellationToken ct = default)
    {
        var payload = new SwitchTransportPayload
        {
            TargetTransport = targetTransport,
            Reason = reason
        };

        var frame = new ProtocolFrame
        {
            MessageType = MessageType.SwitchTransport,
            Payload = PayloadSerializer.Serialize(payload)
        };

        // Send on current transport
        var currentTransport = _localTransport.IsConnected ? TransportType.LocalTcp : TransportType.RenderWebSocket;
        await SendFrame(frame, currentTransport, ct);
    }

    /// <summary>
    /// Sends trust response to a device.
    /// </summary>
    public async Task SendTrustResponseAsync(string targetFingerprint, TrustDecision decision)
    {
        var payload = new TrustResponsePayload
        {
            ResponderFingerprint = _identityStore.LocalIdentity.PermanentFingerprint,
            Decision = decision,
            ResponderPublicKey = decision == TrustDecision.Accepted ? _identityStore.LocalIdentity.PermanentKeyPair.PublicKey : null
        };

        var frame = new ProtocolFrame
        {
            MessageType = MessageType.TrustResponse,
            Payload = PayloadSerializer.Serialize(payload)
        };

        // Try local first, then Render
        if (IsLocalAvailable)
        {
            try
            {
                await _localTransport.SendAsync(frame, CancellationToken.None);
                return;
            }
            catch { }
        }

        if (IsInternetAvailable && _renderTransport != null)
        {
            await _renderTransport.SendAsync(frame, CancellationToken.None);
        }
    }

    private void UpdateNetworkStatus()
    {
        var newStatus = NetworkStatus.Offline;

        if (_localTransport.IsConnected && _renderTransport?.IsConnected == true)
            newStatus = NetworkStatus.Both;
        else if (_localTransport.IsConnected)
            newStatus = NetworkStatus.LocalOnly;
        else if (_renderTransport?.IsConnected == true)
            newStatus = NetworkStatus.InternetOnly;

        if (newStatus != _currentStatus)
        {
            _currentStatus = newStatus;
            StatusChanged?.Invoke(_currentStatus);
        }
    }

    private static byte[] CombineKeys(byte[] key1, byte[] key2)
    {
        var result = new byte[key1.Length + key2.Length];
        Buffer.BlockCopy(key1, 0, result, 0, key1.Length);
        Buffer.BlockCopy(key2, 0, result, key1.Length, key2.Length);
        return result;
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _cts.Cancel();
            _monitorTask?.Wait(1000);
            _localTransport.Dispose();
            _localDiscovery.Dispose();
            _renderTransport?.Dispose();
            _sessionManager.Dispose();
            _disposed = true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();

        if (_monitorTask != null) await _monitorTask.ConfigureAwait(false);
        await _localTransport.DisposeAsync();
        await _localDiscovery.DisposeAsync();
        if (_renderTransport != null) await _renderTransport.DisposeAsync();
        _sessionManager.Dispose();

        _disposed = true;
    }
}