using System.Buffers.Binary;
using HSMessenger.Shared.Crypto;

namespace HSMessenger.Shared.Protocol;

/// <summary>
/// Protocol frame for HS Messenger communication.
/// Frame format:
/// [Magic: 5 bytes][Version: 1 byte][Flags: 1 byte][MessageType: 1 byte][Length: 4 bytes][MessageId: 16 bytes][Payload: variable][AuthTag: 16 bytes]
/// </summary>
public sealed class ProtocolFrame
{
    public const int HEADER_SIZE = 5 + 1 + 1 + 1 + 4 + 16; // 28 bytes
    public const int AUTH_TAG_SIZE = 16;

    public byte Version { get; set; } = CryptoConstants.PROTOCOL_VERSION;
    public byte Flags { get; set; }
    public MessageType MessageType { get; set; }
    public Guid MessageId { get; set; } = Guid.NewGuid();
    public byte[] Payload { get; set; } = Array.Empty<byte>();
    public byte[]? AuthTag { get; set; }

    /// <summary>
    /// Serializes the frame to bytes (without encryption).
    /// </summary>
    public byte[] ToBytes()
    {
        var payloadLength = Payload.Length;
        var totalLength = HEADER_SIZE + payloadLength + AUTH_TAG_SIZE;
        var buffer = new byte[totalLength];
        var offset = 0;

        // Magic
        Buffer.BlockCopy(CryptoConstants.PROTOCOL_MAGIC, 0, buffer, offset, CryptoConstants.PROTOCOL_MAGIC.Length);
        offset += CryptoConstants.PROTOCOL_MAGIC.Length;

        // Version
        buffer[offset++] = Version;

        // Flags
        buffer[offset++] = Flags;

        // Message Type
        buffer[offset++] = (byte)MessageType;

        // Payload Length (big endian)
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(offset), payloadLength);
        offset += 4;

        // Message ID (16 bytes)
        var messageIdBytes = MessageId.ToByteArray();
        Buffer.BlockCopy(messageIdBytes, 0, buffer, offset, 16);
        offset += 16;

        // Payload
        Buffer.BlockCopy(Payload, 0, buffer, offset, payloadLength);
        offset += payloadLength;

        // Auth Tag (placeholder, filled after encryption)
        if (AuthTag != null && AuthTag.Length == AUTH_TAG_SIZE)
        {
            Buffer.BlockCopy(AuthTag, 0, buffer, offset, AUTH_TAG_SIZE);
        }

        return buffer;
    }

    /// <summary>
    /// Parses a frame from bytes.
    /// </summary>
    public static ProtocolFrame? FromBytes(byte[] data)
    {
        if (data.Length < HEADER_SIZE)
            return null;

        var offset = 0;

        // Check magic
        for (int i = 0; i < CryptoConstants.PROTOCOL_MAGIC.Length; i++)
        {
            if (data[offset + i] != CryptoConstants.PROTOCOL_MAGIC[i])
                return null;
        }
        offset += CryptoConstants.PROTOCOL_MAGIC.Length;

        var frame = new ProtocolFrame
        {
            Version = data[offset++],
            Flags = data[offset++],
            MessageType = (MessageType)data[offset++],
        };

        // Payload Length
        var payloadLength = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset));
        offset += 4;

        if (payloadLength < 0 || payloadLength > CryptoConstants.MAX_MESSAGE_SIZE)
            return null;

        // Message ID
        var messageIdBytes = new byte[16];
        Buffer.BlockCopy(data, offset, messageIdBytes, 0, 16);
        frame.MessageId = new Guid(messageIdBytes);
        offset += 16;

        // Payload
        if (data.Length < offset + payloadLength + AUTH_TAG_SIZE)
            return null;

        frame.Payload = new byte[payloadLength];
        Buffer.BlockCopy(data, offset, frame.Payload, 0, payloadLength);
        offset += payloadLength;

        // Auth Tag
        frame.AuthTag = new byte[AUTH_TAG_SIZE];
        Buffer.BlockCopy(data, offset, frame.AuthTag, 0, AUTH_TAG_SIZE);

        return frame;
    }

    /// <summary>
    /// Creates an encrypted frame.
    /// </summary>
    public static ProtocolFrame CreateEncrypted(MessageType type, byte[] plaintext, byte[] key, byte[] nonce, byte[]? associatedData = null)
    {
        var frame = new ProtocolFrame
        {
            MessageType = type,
            Payload = AesGcmEncryption.Encrypt(plaintext, key, nonce, associatedData)
        };

        // The auth tag is embedded in the payload (last 16 bytes)
        // Extract it for the frame header
        if (frame.Payload.Length >= AUTH_TAG_SIZE)
        {
            frame.AuthTag = new byte[AUTH_TAG_SIZE];
            Buffer.BlockCopy(frame.Payload, frame.Payload.Length - AUTH_TAG_SIZE, frame.AuthTag, 0, AUTH_TAG_SIZE);
        }

        return frame;
    }

    /// <summary>
    /// Decrypts the frame payload.
    /// </summary>
    public byte[] DecryptPayload(byte[] key, byte[] nonce, byte[]? associatedData = null)
    {
        if (Payload.Length == 0)
            return Array.Empty<byte>();

        return AesGcmEncryption.Decrypt(Payload, key, nonce, associatedData);
    }
}

/// <summary>
/// Flags for protocol frames.
/// </summary>
[Flags]
public enum FrameFlags : byte
{
    None = 0x00,
    Encrypted = 0x01,
    Compressed = 0x02,
    Fragmented = 0x04,
    Priority = 0x08,
    RequiresAck = 0x10,
    IsResponse = 0x20,
    Broadcast = 0x40
}