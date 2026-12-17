using System.Text.Json;
using HSMessenger.Shared.Crypto;

namespace HSMessenger.Shared.Identity;

/// <summary>
/// Stores and manages device identities and trust relationships.
/// </summary>
public sealed class IdentityStore : IDisposable
{
    private readonly string _storePath;
    private readonly byte[] _entropy;
    private DeviceIdentity? _localIdentity;
    private readonly Dictionary<string, TrustedDevice> _trustedDevices = new();
    private readonly object _lock = new();

    public IdentityStore()
    {
        var basePath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        _storePath = Path.Combine(basePath, "HSMessenger", "IdentityStore");
        Directory.CreateDirectory(_storePath);
        _entropy = DpapiProtection.GenerateAppEntropy();
    }

    /// <summary>
    /// Gets or creates the local device identity.
    /// </summary>
    public DeviceIdentity LocalIdentity
    {
        get
        {
            lock (_lock)
            {
                if (_localIdentity != null)
                    return _localIdentity;

                _localIdentity = LoadOrCreateIdentity();
                return _localIdentity;
            }
        }
    }

    /// <summary>
    /// Gets all trusted devices.
    /// </summary>
    public IReadOnlyDictionary<string, TrustedDevice> TrustedDevices
    {
        get
        {
            lock (_lock)
            {
                LoadTrustedDevices();
                return new Dictionary<string, TrustedDevice>(_trustedDevices);
            }
        }
    }

    /// <summary>
    /// Loads existing identity or creates a new one.
    /// </summary>
    private DeviceIdentity LoadOrCreateIdentity()
    {
        var identityPath = Path.Combine(_storePath, "identity.json");

        if (File.Exists(identityPath))
        {
            try
            {
                var json = File.ReadAllText(identityPath);
                var data = JsonSerializer.Deserialize<IdentityData>(json);
                if (data != null)
                {
                    var permanentKey = DpapiProtection.RetrieveKey(CryptoConstants.DPAPI_IDENTITY_KEY_LABEL, _entropy);
                    if (permanentKey != null)
                    {
                        var permanent = new KeyPair(permanentKey);
                        var session = new KeyPair(); // New session key each startup
                        return new DeviceIdentity(permanent, session, data.DisplayName)
                        {
                            DeviceType = data.DeviceType,
                            CreatedAt = data.CreatedAt,
                            IsTemporary = data.IsTemporary
                        };
                    }
                }
            }
            catch
            {
                // Fall through to create new
            }
        }

        // Create new identity
        var identity = DeviceIdentity.CreateNew(Environment.MachineName);
        SaveIdentity(identity);
        return identity;
    }

    /// <summary>
    /// Saves the local identity.
    /// </summary>
    private void SaveIdentity(DeviceIdentity identity)
    {
        var data = new IdentityData
        {
            DisplayName = identity.DisplayName,
            DeviceType = identity.DeviceType,
            CreatedAt = identity.CreatedAt,
            IsTemporary = identity.IsTemporary,
            PermanentFingerprint = identity.PermanentFingerprint
        };

        var json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(_storePath, "identity.json"), json);

        // Store permanent key in DPAPI
        DpapiProtection.StoreKey(identity.PermanentKeyPair.ExportPrivateKey(), CryptoConstants.DPAPI_IDENTITY_KEY_LABEL, _entropy);
    }

    /// <summary>
    /// Updates the local identity display name.
    /// </summary>
    public void UpdateDisplayName(string displayName)
    {
        lock (_lock)
        {
            LocalIdentity.DisplayName = displayName;
            SaveIdentity(LocalIdentity);
        }
    }

    /// <summary>
    /// Adds or updates a trusted device.
    /// </summary>
    public void TrustDevice(TrustedDevice device)
    {
        lock (_lock)
        {
            _trustedDevices[device.Fingerprint] = device;
            SaveTrustedDevices();
        }
    }

    /// <summary>
    /// Removes trust for a device.
    /// </summary>
    public void UntrustDevice(string fingerprint)
    {
        lock (_lock)
        {
            _trustedDevices.Remove(fingerprint);
            SaveTrustedDevices();
        }
    }

    /// <summary>
    /// Checks if a device is trusted.
    /// </summary>
    public bool IsTrusted(string fingerprint)
    {
        lock (_lock)
        {
            LoadTrustedDevices();
            return _trustedDevices.ContainsKey(fingerprint);
        }
    }

    /// <summary>
    /// Gets a trusted device by fingerprint.
    /// </summary>
    public TrustedDevice? GetTrustedDevice(string fingerprint)
    {
        lock (_lock)
        {
            LoadTrustedDevices();
            _trustedDevices.TryGetValue(fingerprint, out var device);
            return device;
        }
    }

    /// <summary>
    /// Verifies a device's identity fingerprint matches stored trust.
    /// </summary>
    public bool VerifyIdentity(string fingerprint, byte[] publicKey)
    {
        var computedFingerprint = KeyPair.ComputeFingerprint(publicKey);
        return computedFingerprint.Equals(fingerprint, StringComparison.OrdinalIgnoreCase);
    }

    private void LoadTrustedDevices()
    {
        var trustPath = Path.Combine(_storePath, "trusted_devices.json");
        if (!File.Exists(trustPath))
            return;

        try
        {
            var json = File.ReadAllText(trustPath);
            var devices = JsonSerializer.Deserialize<List<TrustedDevice>>(json);
            if (devices != null)
            {
                _trustedDevices.Clear();
                foreach (var device in devices)
                    _trustedDevices[device.Fingerprint] = device;
            }
        }
        catch
        {
            // Ignore corrupt trust store
        }
    }

    private void SaveTrustedDevices()
    {
        var trustPath = Path.Combine(_storePath, "trusted_devices.json");
        var json = JsonSerializer.Serialize(_trustedDevices.Values.ToList(), new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(trustPath, json);
    }

    public void Dispose()
    {
        LocalIdentity?.PermanentKeyPair.Dispose();
        LocalIdentity?.SessionKeyPair.Dispose();
        foreach (var device in _trustedDevices.Values)
        {
            device.PublicKey?.Dispose();
        }
    }

    private sealed class IdentityData
    {
        public string DisplayName { get; set; } = "";
        public string DeviceType { get; set; } = "";
        public DateTimeOffset CreatedAt { get; set; }
        public bool IsTemporary { get; set; }
        public string PermanentFingerprint { get; set; } = "";
    }
}

/// <summary>
/// Represents a trusted remote device.
/// </summary>
public sealed class TrustedDevice : IDisposable
{
    public string Fingerprint { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string DeviceType { get; set; } = "";
    public DateTimeOffset TrustedAt { get; set; }
    public KeyPair? PublicKey { get; set; }
    public bool IsLocalNetwork { get; set; }
    public string? LastKnownEndpoint { get; set; }

    public void Dispose()
    {
        PublicKey?.Dispose();
    }
}