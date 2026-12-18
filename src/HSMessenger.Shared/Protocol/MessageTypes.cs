namespace HSMessenger.Shared.Protocol;

/// <summary>
/// Network transport types.
/// </summary>
public enum TransportType
{
    Unknown = 0,
    LocalTcp = 1,
    RenderWebSocket = 2
}

/// <summary>
/// Message types in the HS Messenger protocol.
/// </summary>
public enum MessageType : byte
{
    // Handshake & Connection
    Hello = 0x01,
    HelloAck = 0x02,
    KeyExchange = 0x03,
    KeyExchangeAck = 0x04,
    SessionEstablished = 0x05,

    // Trust & Identity
    TrustRequest = 0x10,
    TrustResponse = 0x11,
    IdentityAnnounce = 0x12,
    IdentityRequest = 0x13,

    // Messaging
    TextMessage = 0x20,
    TextMessageAck = 0x21,
    MessageDelivered = 0x22,
    MessageRead = 0x23,

    // File Transfer
    FileOffer = 0x30,
    FileOfferAck = 0x31,
    FileChunk = 0x32,
    FileChunkAck = 0x33,
    FileComplete = 0x34,

    // Voice Messages
    VoiceOffer = 0x40,
    VoiceOfferAck = 0x41,
    VoiceChunk = 0x42,
    VoiceChunkAck = 0x43,
    VoiceComplete = 0x44,

    // Discovery (Local Network)
    DiscoveryAnnounce = 0x50,
    DiscoveryRequest = 0x51,
    DiscoveryResponse = 0x52,

    // Network Switching
    NetworkStatus = 0x60,
    SwitchTransport = 0x61,
    SwitchTransportAck = 0x62,

    // Control
    Ping = 0x70,
    Pong = 0x71,
    Error = 0x7F,
    Disconnect = 0xFF
}

/// <summary>
/// Message delivery status.
/// </summary>
public enum DeliveryStatus
{
    Pending = 0,
    Sent = 1,
    Delivered = 2,
    Read = 3,
    Failed = 4
}

/// <summary>
/// Network connection status.
/// </summary>
public enum NetworkStatus
{
    Offline = 0,
    LocalOnly = 1,
    InternetOnly = 2,
    Both = 3
}

/// <summary>
/// Trust decision.
/// </summary>
public enum TrustDecision
{
    Pending = 0,
    Accepted = 1,
    Rejected = 2,
    Expired = 3
}

/// <summary>
/// Direction of a stored or displayed message.
/// </summary>
public enum MessageDirection
{
    Incoming = 0,
    Outgoing = 1
}