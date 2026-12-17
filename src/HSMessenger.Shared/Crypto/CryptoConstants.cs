namespace HSMessenger.Shared.Crypto;

/// <summary>
/// Cryptographic constants used throughout HS Messenger.
/// </summary>
public static class CryptoConstants
{
    /// <summary>
    /// ECDH curve: P-256 (secp256r1)
    /// </summary>
    public const string ECDH_CURVE = "ECDH_P256";

    /// <summary>
    /// AES-256-GCM key size in bits
    /// </summary>
    public const int AES_KEY_SIZE_BITS = 256;

    /// <summary>
    /// AES-256-GCM key size in bytes
    /// </summary>
    public const int AES_KEY_SIZE_BYTES = 32;

    /// <summary>
    /// GCM nonce size in bytes (12 bytes recommended for GCM)
    /// </summary>
    public const int GCM_NONCE_SIZE = 12;

    /// <summary>
    /// GCM authentication tag size in bytes
    /// </summary>
    public const int GCM_TAG_SIZE = 16;

    /// <summary>
    /// HKDF salt size
    /// </summary>
    public const int HKDF_SALT_SIZE = 32;

    /// <summary>
    /// HKDF info string for message encryption keys
    /// </summary>
    public static readonly byte[] HKDF_INFO_MESSAGE = "HS-Messenger-Message-Key"u8.ToArray();

    /// <summary>
    /// HKDF info string for file encryption keys
    /// </summary>
    public static readonly byte[] HKDF_INFO_FILE = "HS-Messenger-File-Key"u8.ToArray();

    /// <summary>
    /// HKDF info string for voice encryption keys
    /// </summary>
    public static readonly byte[] HKDF_INFO_VOICE = "HS-Messenger-Voice-Key"u8.ToArray();

    /// <summary>
    /// Maximum message size (1 MB)
    /// </summary>
    public const int MAX_MESSAGE_SIZE = 1024 * 1024;

    /// <summary>
    /// Maximum file size (100 MB)
    /// </summary>
    public const long MAX_FILE_SIZE = 100L * 1024 * 1024;

    /// <summary>
    /// Replay protection window (number of message IDs to track)
    /// </summary>
    public const int REPLAY_WINDOW_SIZE = 10000;

    /// <summary>
    /// Device identity key label for DPAPI
    /// </summary>
    public const string DPAPI_IDENTITY_KEY_LABEL = "HS-Messenger-Identity-Key";

    /// <summary>
    /// Device identity key label for DPAPI (backup)
    /// </summary>
    public const string DPAPI_IDENTITY_KEY_LABEL_BACKUP = "HS-Messenger-Identity-Key-Backup";

    /// <summary>
    /// Session key label for DPAPI
    /// </summary>
    public const string DPAPI_SESSION_KEY_PREFIX = "HS-Messenger-Session-";

    /// <summary>
    /// Trust record label for DPAPI
    /// </summary>
    public const string DPAPI_TRUST_PREFIX = "HS-Messenger-Trust-";

    /// <summary>
    /// Protocol version
    /// </summary>
    public const int PROTOCOL_VERSION = 1;

    /// <summary>
    /// Magic bytes for HS Messenger protocol frames
    /// </summary>
    public static readonly byte[] PROTOCOL_MAGIC = "HSMSG"u8.ToArray();
}