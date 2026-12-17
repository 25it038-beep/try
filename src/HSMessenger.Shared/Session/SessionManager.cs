using System.Buffers.Binary;
using System.Security.Cryptography;
using HSMessenger.Shared.Crypto;
using HSMessenger.Shared.Protocol;

namespace HSMessenger.Shared.Session;

/// <summary>
/// Manages an encrypted session with a remote device.
/// </summary>
public sealed class Session : IDisposable
{
    private readonly KeyPair _localEphemeral;
    private KeyPair? _remoteEphemeral;
    private byte[]? _sharedSecret;
    private byte[]? _encryptionKey;
    private byte[]? _decryptionKey;
    private long _sendCounter = 0;
    private long _receiveCounter = 0;
    private readonly ReplayProtection _replayProtection;
    private bool _established;
    private bool _disposed;

    public Guid SessionId { get; } = Guid.NewGuid();
    public string RemoteFingerprint { get; }
    public TransportType Transport { get; }
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EstablishedAt { get; private set; }
    public bool IsEstablished => _established;
    public bool IsInitiator { get; }

    public Session(string remoteFingerprint, TransportType transport, bool isInitiator)
    {
        RemoteFingerprint = remoteFingerprint;
        Transport = transport;
        IsInitiator = isInitiator;
        _localEphemeral = new KeyPair();
        _replayProtection = new ReplayProtection();
    }

    /// <summary>
    /// Gets the local ephemeral public key for key exchange.
    /// </summary>
    public byte[] GetLocalEphemeralPublicKey()
    {
        return _localEphemeral.PublicKey;
    }

    /// <summary>
    /// Completes key exchange as initiator.
    /// </summary>
    public byte[] CompleteKeyExchangeInitiator(byte[] remoteEphemeralPublicKey, byte[] remoteSignature, KeyPair remotePermanentKey)
    {
        // Verify remote signature
        var dataToVerify = CombineKeys(_localEphemeral.PublicKey, remoteEphemeralPublicKey);
        if (!remotePermanentKey.VerifySignature(dataToVerify, remoteSignature))
            throw new CryptographicException("Invalid key exchange signature");

        _remoteEphemeral = KeyPair.FromPublicKey(remoteEphemeralPublicKey);
        DeriveKeys();

        // Create our response
        var ourDataToSign = CombineKeys(remoteEphemeralPublicKey, _localEphemeral.PublicKey);
        var ourSignature = _localEphemeral.SignData(ourDataToSign);

        _established = true;
        EstablishedAt = DateTimeOffset.UtcNow;

        return ourSignature;
    }

    /// <summary>
    /// Completes key exchange as responder.
    /// </summary>
    public byte[] CompleteKeyExchangeResponder(byte[] remoteEphemeralPublicKey, byte[] remoteSignature, KeyPair remotePermanentKey, KeyPair localPermanentKey)
    {
        // Verify remote signature
        var dataToVerify = CombineKeys(remoteEphemeralPublicKey, _localEphemeral.PublicKey);
        if (!remotePermanentKey.VerifySignature(dataToVerify, remoteSignature))
            throw new CryptographicException("Invalid key exchange signature");

        _remoteEphemeral = KeyPair.FromPublicKey(remoteEphemeralPublicKey);
        DeriveKeys();

        // Create our response
        var ourDataToSign = CombineKeys(_localEphemeral.PublicKey, remoteEphemeralPublicKey);
        var ourSignature = localPermanentKey.SignData(ourDataToSign);

        _established = true;
        EstablishedAt = DateTimeOffset.UtcNow;

        return ourSignature;
    }

    /// <summary>
    /// Derives encryption/decryption keys from shared secret.
    /// </summary>
    private void DeriveKeys()
    {
        if (_remoteEphemeral == null)
            throw new InvalidOperationException("Remote ephemeral key not set");

        _sharedSecret = _localEphemeral.DeriveSharedSecret(_remoteEphemeral.PublicKey);

        // Deterministic shared HKDF salt derived from both ephemeral public keys (lexicographically ordered)
        var localPub = _localEphemeral.PublicKey;
        var remotePub = _remoteEphemeral.PublicKey;
        var cmp = localPub.AsSpan().SequenceCompareTo(remotePub.AsSpan());
        var saltInput = cmp <= 0 ? CombineKeys(localPub, remotePub) : CombineKeys(remotePub, localPub);
        var salt = SHA256.HashData(saltInput);

        // Derive separate directional keys (initiator send=0/recv=1, responder send=1/recv=0)
        var info0 = Combine(CryptoConstants.HKDF_INFO_MESSAGE, BitConverter.GetBytes(0));
        var info1 = Combine(CryptoConstants.HKDF_INFO_MESSAGE, BitConverter.GetBytes(1));

        _encryptionKey = KeyPair.DeriveKey(_sharedSecret, salt, IsInitiator ? info0 : info1);
        _decryptionKey = KeyPair.DeriveKey(_sharedSecret, salt, IsInitiator ? info1 : info0);
    }

    /// <summary>
    /// Encrypts a message for sending.
    /// </summary>
    public byte[] EncryptMessage(byte[] plaintext, byte[]? associatedData = null)
    {
        if (!_established || _encryptionKey == null)
            throw new InvalidOperationException("Session not established");

        var nonce = GenerateNonce((uint)Interlocked.Increment(ref _sendCounter));
        var ciphertext = AesGcmEncryption.Encrypt(plaintext, _encryptionKey, nonce, associatedData);

        // Prepend nonce to ciphertext
        var result = new byte[nonce.Length + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, result, 0, nonce.Length);
        Buffer.BlockCopy(ciphertext, 0, result, nonce.Length, ciphertext.Length);

        return result;
    }

    /// <summary>
    /// Decrypts a received message.
    /// </summary>
    public byte[] DecryptMessage(byte[] ciphertextWithNonce, byte[]? associatedData = null)
    {
        if (!_established || _decryptionKey == null)
            throw new InvalidOperationException("Session not established");

        if (ciphertextWithNonce.Length < CryptoConstants.GCM_NONCE_SIZE)
            throw new ArgumentException("Ciphertext too short");

        var nonce = new byte[CryptoConstants.GCM_NONCE_SIZE];
        var ciphertext = new byte[ciphertextWithNonce.Length - CryptoConstants.GCM_NONCE_SIZE];

        Buffer.BlockCopy(ciphertextWithNonce, 0, nonce, 0, CryptoConstants.GCM_NONCE_SIZE);
        Buffer.BlockCopy(ciphertextWithNonce, CryptoConstants.GCM_NONCE_SIZE, ciphertext, 0, ciphertext.Length);

        // Check replay protection
        var messageId = Convert.ToBase64String(nonce);
        if (_replayProtection.IsReplay(messageId))
            throw new CryptographicException("Replay attack detected");

        var plaintext = AesGcmEncryption.Decrypt(ciphertext, _decryptionKey, nonce, associatedData);
        Interlocked.Increment(ref _receiveCounter);

        return plaintext;
    }

    /// <summary>
    /// Generates a nonce from counter.
    /// </summary>
    private static byte[] GenerateNonce(uint counter)
    {
        var nonce = new byte[CryptoConstants.GCM_NONCE_SIZE];
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), counter);
        // First 4 bytes can be random or session-specific
        RandomNumberGenerator.Fill(nonce.AsSpan(0, 4));
        return nonce;
    }

    /// <summary>
    /// Creates a session key for file/voice transfer.
    /// </summary>
    public (byte[] Key, byte[] Nonce) CreateTransferKey(byte[] info)
    {
        if (_sharedSecret == null)
            throw new InvalidOperationException("Session not established");

        var salt = AesGcmEncryption.GenerateSalt();
        var key = KeyPair.DeriveKey(_sharedSecret, salt, info);
        var nonce = AesGcmEncryption.GenerateNonce();

        return (key, nonce);
    }

    /// <summary>
    /// Gets the current send counter (for debugging).
    /// </summary>
    public long SendCounter => Interlocked.Read(ref _sendCounter);

    /// <summary>
    /// Gets the current receive counter (for debugging).
    /// </summary>
    public long ReceiveCounter => Interlocked.Read(ref _receiveCounter);

    private static byte[] CombineKeys(byte[] key1, byte[] key2)
    {
        var result = new byte[key1.Length + key2.Length];
        Buffer.BlockCopy(key1, 0, result, 0, key1.Length);
        Buffer.BlockCopy(key2, 0, result, key1.Length, key2.Length);
        return result;
    }

    private static byte[] Combine(byte[] a, byte[] b)
    {
        var result = new byte[a.Length + b.Length];
        Buffer.BlockCopy(a, 0, result, 0, a.Length);
        Buffer.BlockCopy(b, 0, result, a.Length, b.Length);
        return result;
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _localEphemeral.Dispose();
            _remoteEphemeral?.Dispose();
            _replayProtection.Dispose();

            // Clear sensitive data
            if (_sharedSecret != null)
                Array.Clear(_sharedSecret, 0, _sharedSecret.Length);
            if (_encryptionKey != null)
                Array.Clear(_encryptionKey, 0, _encryptionKey.Length);
            if (_decryptionKey != null)
                Array.Clear(_decryptionKey, 0, _decryptionKey.Length);

            _disposed = true;
        }
    }
}

/// <summary>
/// Manages multiple sessions.
/// </summary>
public sealed class SessionManager : IDisposable
{
    private readonly Dictionary<string, Session> _sessions = new();
    private readonly object _lock = new();

    public Session CreateSession(string remoteFingerprint, TransportType transport, bool isInitiator)
    {
        lock (_lock)
        {
            var key = $"{remoteFingerprint}:{transport}";
            if (_sessions.TryGetValue(key, out var existing))
                return existing;

            var session = new Session(remoteFingerprint, transport, isInitiator);
            _sessions[key] = session;
            return session;
        }
    }

    public Session? GetSession(string remoteFingerprint, TransportType transport)
    {
        lock (_lock)
        {
            var key = $"{remoteFingerprint}:{transport}";
            _sessions.TryGetValue(key, out var session);
            return session;
        }
    }

    public void RemoveSession(string remoteFingerprint, TransportType transport)
    {
        lock (_lock)
        {
            var key = $"{remoteFingerprint}:{transport}";
            if (_sessions.TryGetValue(key, out var session))
            {
                session.Dispose();
                _sessions.Remove(key);
            }
        }
    }

    public IEnumerable<Session> GetAllSessions()
    {
        lock (_lock)
        {
            return _sessions.Values.ToList();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var session in _sessions.Values)
                session.Dispose();
            _sessions.Clear();
        }
    }
}