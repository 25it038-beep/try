using System.Security.Cryptography;

namespace HSMessenger.Shared.Crypto;

/// <summary>
/// Windows DPAPI-based key protection for secure key storage.
/// </summary>
public static class DpapiProtection
{
    /// <summary>
    /// Protects data using Windows DPAPI (user scope).
    /// </summary>
    /// <param name="data">Data to protect</param>
    /// <param name="entropy">Optional entropy for additional protection</param>
    /// <returns>Protected data</returns>
    public static byte[] Protect(byte[] data, byte[]? entropy = null)
    {
        return ProtectedData.Protect(data, entropy, DataProtectionScope.CurrentUser);
    }

    /// <summary>
    /// Unprotects data using Windows DPAPI (user scope).
    /// </summary>
    /// <param name="protectedData">Protected data</param>
    /// <param name="entropy">Optional entropy used during protection</param>
    /// <returns>Unprotected data</returns>
    /// <exception cref="CryptographicException">Thrown if unprotection fails</exception>
    public static byte[] Unprotect(byte[] protectedData, byte[]? entropy = null)
    {
        return ProtectedData.Unprotect(protectedData, entropy, DataProtectionScope.CurrentUser);
    }

    /// <summary>
    /// Protects a key and stores it with a label.
    /// </summary>
    /// <param name="key">Key to protect</param>
    /// <param name="label">Storage label</param>
    /// <param name="entropy">Optional entropy</param>
    public static void StoreKey(byte[] key, string label, byte[]? entropy = null)
    {
        var protectedKey = Protect(key, entropy);
        var path = GetKeyPath(label);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, protectedKey);
    }

    /// <summary>
    /// Retrieves and unprotects a key by label.
    /// </summary>
    /// <param name="label">Storage label</param>
    /// <param name="entropy">Optional entropy used during protection</param>
    /// <returns>Unprotected key, or null if not found</returns>
    public static byte[]? RetrieveKey(string label, byte[]? entropy = null)
    {
        var path = GetKeyPath(label);
        if (!File.Exists(path))
            return null;

        try
        {
            var protectedKey = File.ReadAllBytes(path);
            return Unprotect(protectedKey, entropy);
        }
        catch (CryptographicException)
        {
            // Key corrupted or entropy mismatch
            return null;
        }
    }

    /// <summary>
    /// Deletes a stored key.
    /// </summary>
    public static void DeleteKey(string label)
    {
        var path = GetKeyPath(label);
        if (File.Exists(path))
            File.Delete(path);
    }

    /// <summary>
    /// Checks if a key exists.
    /// </summary>
    public static bool KeyExists(string label)
    {
        return File.Exists(GetKeyPath(label));
    }

    /// <summary>
    /// Gets the file path for a key label.
    /// </summary>
    private static string GetKeyPath(string label)
    {
        var basePath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(basePath, "HSMessenger", "Keys", $"{label}.key");
    }

    /// <summary>
    /// Generates per-application entropy for additional protection.
    /// </summary>
    public static byte[] GenerateAppEntropy()
    {
        // Use machine-specific + user-specific data as entropy
        var machineName = Environment.MachineName;
        var userName = Environment.UserName;
        var entropy = System.Text.Encoding.UTF8.GetBytes($"HS-Messenger-{machineName}-{userName}");
        using var sha256 = SHA256.Create();
        return sha256.ComputeHash(entropy);
    }
}