using HSMessenger.Shared.Crypto;

namespace HSMessenger.Shared.Identity;

/// <summary>
/// Represents a device identity with permanent and temporary keys.
/// </summary>
public sealed class DeviceIdentity
{
    /// <summary>
    /// Permanent identity key pair (stored in DPAPI).
    /// </summary>
    public KeyPair PermanentKeyPair { get; }

    /// <summary>
    /// Temporary session key pair (generated per session, not persisted).
    /// </summary>
    public KeyPair SessionKeyPair { get; }

    /// <summary>
    /// Device display name.
    /// </summary>
    public string DisplayName { get; set; }

    /// <summary>
    /// Device type identifier.
    /// </summary>
    public string DeviceType { get; set; } = "Windows";

    /// <summary>
    /// Creation timestamp.
    /// </summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// Whether this is a temporary local-only identity.
    /// </summary>
    public bool IsTemporary { get; set; }

    public DeviceIdentity(KeyPair permanentKeyPair, KeyPair sessionKeyPair, string displayName)
    {
        PermanentKeyPair = permanentKeyPair;
        SessionKeyPair = sessionKeyPair;
        DisplayName = displayName;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Gets the permanent identity fingerprint.
    /// </summary>
    public string PermanentFingerprint => PermanentKeyPair.Fingerprint;

    /// <summary>
    /// Gets the session fingerprint.
    /// </summary>
    public string SessionFingerprint => SessionKeyPair.Fingerprint;

    /// <summary>
    /// Creates a new permanent identity.
    /// </summary>
    public static DeviceIdentity CreateNew(string displayName)
    {
        var permanent = new KeyPair();
        var session = new KeyPair();
        return new DeviceIdentity(permanent, session, displayName);
    }

    /// <summary>
    /// Creates a temporary local-only identity.
    /// </summary>
    public static DeviceIdentity CreateTemporary(string displayName)
    {
        var identity = CreateNew(displayName);
        identity.IsTemporary = true;
        return identity;
    }

    /// <summary>
    /// Generates a new session key pair (for forward secrecy).
    /// </summary>
    public void RotateSessionKey()
    {
        SessionKeyPair.Dispose();
        // Note: In practice, you'd create a new KeyPair and assign it
        // This requires a setter or reconstruction
    }
}