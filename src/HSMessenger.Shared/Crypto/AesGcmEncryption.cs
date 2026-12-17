using System.Security.Cryptography;

namespace HSMessenger.Shared.Crypto;

/// <summary>
/// AES-256-GCM authenticated encryption utilities.
/// </summary>
public static class AesGcmEncryption
{
    /// <summary>
    /// Encrypts data using AES-256-GCM.
    /// </summary>
    /// <param name="plaintext">Data to encrypt</param>
    /// <param name="key">32-byte encryption key</param>
    /// <param name="nonce">12-byte nonce (must be unique per key)</param>
    /// <param name="associatedData">Optional associated data for authentication</param>
    /// <returns>Ciphertext with authentication tag appended</returns>
    public static byte[] Encrypt(byte[] plaintext, byte[] key, byte[] nonce, byte[]? associatedData = null)
    {
        ValidateParameters(key, nonce);

        var ciphertext = new byte[plaintext.Length + CryptoConstants.GCM_TAG_SIZE];
        var tag = new byte[CryptoConstants.GCM_TAG_SIZE];

        using var aes = new AesGcm(key, CryptoConstants.GCM_TAG_SIZE);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);

        // Append tag to ciphertext
        var result = new byte[ciphertext.Length + tag.Length];
        Buffer.BlockCopy(ciphertext, 0, result, 0, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, result, ciphertext.Length, tag.Length);

        return result;
    }

    /// <summary>
    /// Decrypts data using AES-256-GCM.
    /// </summary>
    /// <param name="ciphertextWithTag">Ciphertext with authentication tag appended</param>
    /// <param name="key">32-byte encryption key</param>
    /// <param name="nonce">12-byte nonce</param>
    /// <param name="associatedData">Optional associated data for authentication</param>
    /// <returns>Decrypted plaintext</returns>
    /// <exception cref="CryptographicException">Thrown if authentication fails</exception>
    public static byte[] Decrypt(byte[] ciphertextWithTag, byte[] key, byte[] nonce, byte[]? associatedData = null)
    {
        ValidateParameters(key, nonce);

        if (ciphertextWithTag.Length < CryptoConstants.GCM_TAG_SIZE)
            throw new ArgumentException("Ciphertext too short to contain authentication tag", nameof(ciphertextWithTag));

        var ciphertextLength = ciphertextWithTag.Length - CryptoConstants.GCM_TAG_SIZE;
        var ciphertext = new byte[ciphertextLength];
        var tag = new byte[CryptoConstants.GCM_TAG_SIZE];

        Buffer.BlockCopy(ciphertextWithTag, 0, ciphertext, 0, ciphertextLength);
        Buffer.BlockCopy(ciphertextWithTag, ciphertextLength, tag, 0, CryptoConstants.GCM_TAG_SIZE);

        var plaintext = new byte[ciphertextLength];

        using var aes = new AesGcm(key, CryptoConstants.GCM_TAG_SIZE);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);

        return plaintext;
    }

    /// <summary>
    /// Generates a cryptographically random nonce.
    /// </summary>
    public static byte[] GenerateNonce()
    {
        var nonce = new byte[CryptoConstants.GCM_NONCE_SIZE];
        RandomNumberGenerator.Fill(nonce);
        return nonce;
    }

    /// <summary>
    /// Generates a cryptographically random key.
    /// </summary>
    public static byte[] GenerateKey()
    {
        var key = new byte[CryptoConstants.AES_KEY_SIZE_BYTES];
        RandomNumberGenerator.Fill(key);
        return key;
    }

    /// <summary>
    /// Generates a cryptographically random salt.
    /// </summary>
    public static byte[] GenerateSalt()
    {
        var salt = new byte[CryptoConstants.HKDF_SALT_SIZE];
        RandomNumberGenerator.Fill(salt);
        return salt;
    }

    private static void ValidateParameters(byte[] key, byte[] nonce)
    {
        if (key.Length != CryptoConstants.AES_KEY_SIZE_BYTES)
            throw new ArgumentException($"Key must be {CryptoConstants.AES_KEY_SIZE_BYTES} bytes", nameof(key));

        if (nonce.Length != CryptoConstants.GCM_NONCE_SIZE)
            throw new ArgumentException($"Nonce must be {CryptoConstants.GCM_NONCE_SIZE} bytes", nameof(nonce));
    }
}