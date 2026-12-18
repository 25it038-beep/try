using System.Text.Json.Serialization;
using HSMessenger.Shared.Crypto;

namespace HSMessenger.Shared.Protocol;

/// <summary>
/// Base class for all message payloads.
/// </summary>
public abstract record MessagePayload
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Hello message - initiates connection.
/// </summary>
public record HelloPayload : MessagePayload
{
    public string DeviceName { get; init; } = "";
    public string DeviceType { get; init; } = "";
    public string PermanentFingerprint { get; init; } = "";
    public byte[] SessionPublicKey { get; init; } = Array.Empty<byte>();
    public TransportType[] SupportedTransports { get; init; } = Array.Empty<TransportType>();
    public int ProtocolVersion { get; init; } = CryptoConstants.PROTOCOL_VERSION;
}

/// <summary>
/// Hello acknowledgment.
/// </summary>
public record HelloAckPayload : MessagePayload
{
    public string DeviceName { get; init; } = "";
    public string DeviceType { get; init; } = "";
    public string PermanentFingerprint { get; init; } = "";
    public byte[] SessionPublicKey { get; init; } = Array.Empty<byte>();
    public bool RequiresTrust { get; init; }
    public TransportType AcceptedTransport { get; init; }
}

/// <summary>
/// Key exchange message (ECDH).
/// </summary>
public record KeyExchangePayload : MessagePayload
{
    public byte[] EphemeralPublicKey { get; init; } = Array.Empty<byte>();
    public byte[] Signature { get; init; } = Array.Empty<byte>(); // Signed with permanent key
    public string SenderFingerprint { get; init; } = "";
}

/// <summary>
/// Key exchange acknowledgment.
/// </summary>
public record KeyExchangeAckPayload : MessagePayload
{
    public byte[] EphemeralPublicKey { get; init; } = Array.Empty<byte>();
    public byte[] Signature { get; init; } = Array.Empty<byte>();
    public string SenderFingerprint { get; init; } = "";
}

/// <summary>
/// Session established confirmation.
/// </summary>
public record SessionEstablishedPayload : MessagePayload
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }
    public byte[]? RatchetPublicKey { get; init; } // For future double ratchet
}

/// <summary>
/// Trust request (first contact).
/// </summary>
public record TrustRequestPayload : MessagePayload
{
    public string RequesterName { get; init; } = "";
    public string RequesterFingerprint { get; init; } = "";
    public byte[] RequesterPublicKey { get; init; } = Array.Empty<byte>();
    public string Message { get; init; } = "";
}

/// <summary>
/// Trust response.
/// </summary>
public record TrustResponsePayload : MessagePayload
{
    public string ResponderFingerprint { get; init; } = "";
    public TrustDecision Decision { get; init; }
    public byte[]? ResponderPublicKey { get; init; }
}

/// <summary>
/// Identity announcement.
/// </summary>
public record IdentityAnnouncePayload : MessagePayload
{
    public string DeviceName { get; init; } = "";
    public string DeviceType { get; init; } = "";
    public string PermanentFingerprint { get; init; } = "";
    public byte[] PermanentPublicKey { get; init; } = Array.Empty<byte>();
    public bool IsTemporary { get; init; }
}

/// <summary>
/// Text message payload.
/// </summary>
public record TextMessagePayload : MessagePayload
{
    public string Content { get; init; } = "";
    public Guid ReplyToMessageId { get; init; }
    public bool IsGroup { get; init; }
}

/// <summary>
/// Message acknowledgment.
/// </summary>
public record MessageAckPayload : MessagePayload
{
    public Guid OriginalMessageId { get; init; }
    public DeliveryStatus Status { get; init; }
}

/// <summary>
/// File transfer offer.
/// </summary>
public record FileOfferPayload : MessagePayload
{
    public string FileName { get; init; } = "";
    public long FileSize { get; init; }
    public string MimeType { get; init; } = "";
    public string FileHash { get; init; } = ""; // SHA-256
    public byte[] EncryptionKey { get; init; } = Array.Empty<byte>(); // Encrypted with session key
    public byte[] FileKeyNonce { get; init; } = Array.Empty<byte>();
}

/// <summary>
/// File offer acknowledgment.
/// </summary>
public record FileOfferAckPayload : MessagePayload
{
    public Guid OfferMessageId { get; init; }
    public bool Accepted { get; init; }
    public string? SavePath { get; init; }
}

/// <summary>
/// File chunk.
/// </summary>
public record FileChunkPayload : MessagePayload
{
    public Guid FileTransferId { get; init; }
    public long ChunkIndex { get; init; }
    public long TotalChunks { get; init; }
    public byte[] ChunkData { get; init; } = Array.Empty<byte>();
    public byte[] ChunkNonce { get; init; } = Array.Empty<byte>();
}

/// <summary>
/// File chunk acknowledgment.
/// </summary>
public record FileChunkAckPayload : MessagePayload
{
    public Guid FileTransferId { get; init; }
    public long ChunkIndex { get; init; }
    public bool Success { get; init; }
}

/// <summary>
/// File transfer complete.
/// </summary>
public record FileCompletePayload : MessagePayload
{
    public Guid FileTransferId { get; init; }
    public string FileHash { get; init; } = "";
    public bool Success { get; init; }
}

/// <summary>
/// Voice message offer.
/// </summary>
public record VoiceOfferPayload : MessagePayload
{
    public long DurationMs { get; init; }
    public long FileSize { get; init; }
    public string AudioFormat { get; init; } = "opus";
    public byte[] EncryptionKey { get; init; } = Array.Empty<byte>();
    public byte[] FileKeyNonce { get; init; } = Array.Empty<byte>();
}

/// <summary>
/// Voice offer acknowledgment.
/// </summary>
public record VoiceOfferAckPayload : MessagePayload
{
    public Guid OfferMessageId { get; init; }
    public bool Accepted { get; init; }
}

/// <summary>
/// Voice chunk.
/// </summary>
public record VoiceChunkPayload : MessagePayload
{
    public Guid VoiceTransferId { get; init; }
    public long ChunkIndex { get; init; }
    public long TotalChunks { get; init; }
    public byte[] ChunkData { get; init; } = Array.Empty<byte>();
    public byte[] ChunkNonce { get; init; } = Array.Empty<byte>();
}

/// <summary>
/// Voice chunk acknowledgment.
/// </summary>
public record VoiceChunkAckPayload : MessagePayload
{
    public Guid VoiceTransferId { get; init; }
    public long ChunkIndex { get; init; }
    public bool Success { get; init; }
}

/// <summary>
/// Voice transfer complete.
/// </summary>
public record VoiceCompletePayload : MessagePayload
{
    public Guid VoiceTransferId { get; init; }
    public bool Success { get; init; }
}

/// <summary>
/// Local network discovery announcement.
/// </summary>
public record DiscoveryAnnouncePayload : MessagePayload
{
    public string DeviceName { get; init; } = "";
    public string DeviceType { get; init; } = "";
    public string PermanentFingerprint { get; init; } = "";
    public int TcpPort { get; init; }
    public bool IsTemporary { get; init; }
}

/// <summary>
/// Discovery request.
/// </summary>
public record DiscoveryRequestPayload : MessagePayload
{
    public string RequesterFingerprint { get; init; } = "";
}

/// <summary>
/// Discovery response.
/// </summary>
public record DiscoveryResponsePayload : MessagePayload
{
    public string DeviceName { get; init; } = "";
    public string DeviceType { get; init; } = "";
    public string PermanentFingerprint { get; init; } = "";
    public int TcpPort { get; init; }
    public bool IsTrusted { get; init; }
}

/// <summary>
/// Network status update.
/// </summary>
public record NetworkStatusPayload : MessagePayload
{
    public NetworkStatus Status { get; init; }
    public TransportType CurrentTransport { get; init; }
    public bool LocalAvailable { get; init; }
    public bool InternetAvailable { get; init; }
}

/// <summary>
/// Transport switch request.
/// </summary>
public record SwitchTransportPayload : MessagePayload
{
    public TransportType TargetTransport { get; init; }
    public string Reason { get; init; } = "";
}

/// <summary>
/// Transport switch acknowledgment.
/// </summary>
public record SwitchTransportAckPayload : MessagePayload
{
    public bool Success { get; init; }
    public TransportType NewTransport { get; init; }
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Error payload.
/// </summary>
public record ErrorPayload : MessagePayload
{
    public string ErrorCode { get; init; } = "";
    public string Message { get; init; } = "";
    public Guid? RelatedMessageId { get; init; }
}

/// <summary>
/// Ping payload.
/// </summary>
public record PingPayload : MessagePayload
{
    public long Sequence { get; init; }
}

/// <summary>
/// Pong payload.
/// </summary>
public record PongPayload : MessagePayload
{
    public long Sequence { get; init; }
    public long ServerTime { get; init; }
}

/// <summary>
/// Disconnect payload.
/// </summary>
public record DisconnectPayload : MessagePayload
{
    public string Reason { get; init; } = "";
}