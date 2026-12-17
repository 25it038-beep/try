using System.Security.Cryptography;

namespace HSMessenger.Shared.Crypto;

/// <summary>
/// Represents an ECDH key pair (P-256 curve).
/// </summary>
public sealed class KeyPair : IDisposable
{
    private ECDiffieHellman? _privateKey;
    private bool _disposed;

    /// <summary>
    /// Gets the public key as raw bytes (uncompressed X9.62 format: 0x04 || X || Y, 65 bytes).
    /// </summary>
    public byte[] PublicKey { get; }

    /// <summary>
    /// Gets the fingerprint (SHA-256 of public key) as hex string.
    /// </summary>
    public string Fingerprint { get; }

    /// <summary>
    /// Creates a new random key pair.
    /// </summary>
    public KeyPair()
    {
        _privateKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        PublicKey = _privateKey.PublicKey.ExportSubjectPublicKeyInfo();
        Fingerprint = ComputeFingerprint(PublicKey);
    }

    /// <summary>
    /// Creates a key pair from existing private key bytes.
    /// </summary>
    /// <param name="privateKeyBytes">Raw private key bytes (32 bytes for P-256)</param>
    public KeyPair(byte[] privateKeyBytes)
    {
        if (privateKeyBytes.Length != 32)
            throw new ArgumentException("Private key must be 32 bytes for P-256", nameof(privateKeyBytes));

        _privateKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        _privateKey.ImportECPrivateKey(privateKeyBytes, out _);
        PublicKey = _privateKey.PublicKey.ExportSubjectPublicKeyInfo();
        Fingerprint = ComputeFingerprint(PublicKey);
    }

    /// <summary>
    /// Creates a key pair from existing public key bytes.
    /// </summary>
    /// <param name="publicKeyBytes">Public key in X9.62 uncompressed format (65 bytes) or SPKI format</param>
    public static KeyPair FromPublicKey(byte[] publicKeyBytes)
    {
        var kp = new KeyPair();
        kp._privateKey!.Dispose();
        kp._privateKey = null; // No private key
        kp.PublicKey = publicKeyBytes;
        kp.Fingerprint = ComputeFingerprint(publicKeyBytes);
        return kp;
    }

    /// <summary>
    /// Exports the private key as raw bytes (32 bytes).
    /// </summary>
    public byte[] ExportPrivateKey()
    {
        if (_privateKey == null)
            throw new InvalidOperationException("Private key not available (public-key only instance)");

        return _privateKey.ExportECPrivateKey();
    }

    /// <summary>
    /// Performs ECDH key agreement with another party's public key.
    /// </summary>
    /// <param name="otherPublicKey">Other party's public key (SPKI or X9.62 format)</param>
    /// <returns>Shared secret (32 bytes)</returns>
    public byte[] DeriveSharedSecret(byte[] otherPublicKey)
    {
        if (_privateKey == null)
            throw new InvalidOperationException("Private key not available for key agreement");

        using var otherKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        otherKey.ImportSubjectPublicKeyInfo(otherPublicKey, out _);
        return _privateKey.DeriveKeyMaterial(otherKey.PublicKey);
    }

    /// <summary>
    /// Derives a symmetric key from shared secret using HKDF-SHA256.
    /// </summary>
    /// <param name="sharedSecret">ECDH shared secret</param>
    /// <param name="salt">Salt (32 bytes, can be random)</param>
    /// <param name="info">Context info</param>
    /// <returns>Derived key (32 bytes for AES-256)</returns>
    public static byte[] DeriveKey(byte[] sharedSecret, byte[] salt, byte[] info)
    {
        using var hmac = new HMACSHA256(sharedSecret);
        // HKDF-Extract
        var prk = hmac.ComputeHash(salt);

        // HKDF-Expand
        using var hmacExpand = new HMACSHA256(prk);
        var output = new byte[CryptoConstants.AES_KEY_SIZE_BYTES];
        var t = new byte[0];
        var counter = 1;

        int offset = 0;
        while (offset < output.Length)
        {
            var input = new byte[t.Length + info.Length + 1];
            Buffer.BlockCopy(t, 0, input, 0, t.Length);
            Buffer.BlockCopy(info, 0, input, t.Length, info.Length);
            input[input.Length - 1] = (byte)counter;

            t = hmacExpand.ComputeHash(input);
            int copyLen = Math.Min(t.Length, output.Length - offset);
            Buffer.BlockCopy(t, 0, output, offset, copyLen);
            offset += copyLen;
            counter++;
        }

        return output;
    }

    /// <summary>
    /// Computes SHA-256 fingerprint of public key.
    /// </summary>
    public static string ComputeFingerprint(byte[] publicKey)
    {
        using var sha256 = SHA256.Create();
        var hash = sha256.ComputeHash(publicKey);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// Verifies a signature using the public key.
    /// </summary>
    public bool VerifySignature(byte[] data, byte[] signature)
    {
        if (_privateKey == null)
        {
            using var verifyKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            verifyKey.ImportSubjectPublicKeyInfo(PublicKey, out _);
            return verifyKey.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        return _privateKey.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    /// <summary>
    /// Signs data with the private key.
    /// </summary>
    public byte[] SignData(byte[] data)
    {
        if (_privateKey == null)
            throw new InvalidOperationException("Private key not available for signing");
        return _privateKey.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _privateKey?.Dispose();
            _disposed = true;
        }
    }
}