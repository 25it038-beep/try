using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using HSMessenger.Shared.Protocol;

namespace HSMessenger.Shared.Network;

/// <summary>
/// Local network discovery using UDP multicast and broadcast.
/// </summary>
public sealed class LocalDiscovery : IDisposable, IAsyncDisposable
{
    private const int DISCOVERY_PORT = 54321;
    private const string MULTICAST_GROUP = "239.255.42.42";
    private const int ANNOUNCE_INTERVAL_MS = 5000;
    private const int DEVICE_TIMEOUT_MS = 30000;

    private readonly UdpClient _multicastClient;
    private readonly UdpClient _broadcastClient;
    private readonly IPEndPoint _multicastEndpoint;
    private readonly IPEndPoint _broadcastEndpoint;
    private readonly CancellationTokenSource _cts = new();
    private Task? _announceTask;
    private Task? _listenTask;
    private readonly Dictionary<string, DiscoveredDevice> _discoveredDevices = new();
    private readonly object _devicesLock = new();
    private readonly int _tcpPort;
    private readonly string _deviceName;
    private readonly string _deviceType;
    private readonly string _fingerprint;
    private readonly bool _isTemporary;
    private bool _disposed;

    public event Action<DiscoveredDevice>? DeviceDiscovered;
    public event Action<string>? DeviceLost;

    public LocalDiscovery(int tcpPort, string deviceName, string deviceType, string fingerprint, bool isTemporary = false)
    {
        _tcpPort = tcpPort;
        _deviceName = deviceName;
        _deviceType = deviceType;
        _fingerprint = fingerprint;
        _isTemporary = isTemporary;

        _multicastEndpoint = new IPEndPoint(IPAddress.Parse(MULTICAST_GROUP), DISCOVERY_PORT);
        _broadcastEndpoint = new IPEndPoint(IPAddress.Broadcast, DISCOVERY_PORT);

        _multicastClient = new UdpClient();
        _multicastClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _multicastClient.Client.Bind(new IPEndPoint(IPAddress.Any, DISCOVERY_PORT));
        _multicastClient.JoinMulticastGroup(IPAddress.Parse(MULTICAST_GROUP));

        _broadcastClient = new UdpClient();
        _broadcastClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Broadcast, 1);
        _broadcastClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _broadcastClient.Client.Bind(new IPEndPoint(IPAddress.Any, DISCOVERY_PORT + 1));
    }

    /// <summary>
    /// Starts discovery (announcing and listening).
    /// </summary>
    public void Start()
    {
        _announceTask = AnnounceLoopAsync(_cts.Token);
        _listenTask = ListenLoopAsync(_cts.Token);

        // Cleanup task
        _ = CleanupLoopAsync(_cts.Token);
    }

    /// <summary>
    /// Sends a discovery request to find devices.
    /// </summary>
    public async Task RequestDiscoveryAsync(CancellationToken cancellationToken = default)
    {
        var request = new DiscoveryRequestPayload
        {
            RequesterFingerprint = _fingerprint
        };

        var data = JsonSerializer.SerializeToUtf8Bytes(request);
        await _multicastClient.SendAsync(data, data.Length, _multicastEndpoint, cancellationToken);
        await _broadcastClient.SendAsync(data, data.Length, _broadcastEndpoint, cancellationToken);
    }

    /// <summary>
    /// Gets all currently discovered devices.
    /// </summary>
    public IReadOnlyList<DiscoveredDevice> GetDiscoveredDevices()
    {
        lock (_devicesLock)
        {
            var now = DateTimeOffset.UtcNow;
            return _discoveredDevices.Values
                .Where(d => now - d.LastSeen < TimeSpan.FromMilliseconds(DEVICE_TIMEOUT_MS))
                .ToList();
        }
    }

    /// <summary>
    /// Gets a specific discovered device by fingerprint.
    /// </summary>
    public DiscoveredDevice? GetDevice(string fingerprint)
    {
        lock (_devicesLock)
        {
            _discoveredDevices.TryGetValue(fingerprint, out var device);
            return device;
        }
    }

    private async Task AnnounceLoopAsync(CancellationToken cancellationToken)
    {
        var announce = new DiscoveryAnnouncePayload
        {
            DeviceName = _deviceName,
            DeviceType = _deviceType,
            PermanentFingerprint = _fingerprint,
            TcpPort = _tcpPort,
            IsTemporary = _isTemporary
        };

        var data = JsonSerializer.SerializeToUtf8Bytes(announce);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await _multicastClient.SendAsync(data, data.Length, _multicastEndpoint, cancellationToken);
                await _broadcastClient.SendAsync(data, data.Length, _broadcastEndpoint, cancellationToken);
                await Task.Delay(ANNOUNCE_INTERVAL_MS, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected
        }
        catch (Exception ex)
        {
            // Log error but continue
            System.Diagnostics.Debug.WriteLine($"Discovery announce error: {ex.Message}");
        }
    }

    private async Task ListenLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                UdpReceiveResult result;
                try
                {
                    result = await _multicastClient.ReceiveAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException)
                {
                    continue;
                }

                ProcessDiscoveryMessage(result.Buffer, result.RemoteEndPoint);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected
        }
    }

    private void ProcessDiscoveryMessage(byte[] data, IPEndPoint remoteEndPoint)
    {
        try
        {
            var json = System.Text.Encoding.UTF8.GetString(data);

            // Try to parse as DiscoveryAnnounce
            var announce = JsonSerializer.Deserialize<DiscoveryAnnouncePayload>(json);
            if (announce != null && !string.IsNullOrEmpty(announce.PermanentFingerprint))
            {
                // Ignore our own announcements
                if (announce.PermanentFingerprint == _fingerprint)
                    return;

                var device = new DiscoveredDevice
                {
                    Fingerprint = announce.PermanentFingerprint,
                    DeviceName = announce.DeviceName,
                    DeviceType = announce.DeviceType,
                    EndPoint = new IPEndPoint(remoteEndPoint.Address, announce.TcpPort),
                    IsTemporary = announce.IsTemporary,
                    LastSeen = DateTimeOffset.UtcNow,
                    DiscoveredAt = DateTimeOffset.UtcNow
                };

                lock (_devicesLock)
                {
                    var isNew = !_discoveredDevices.ContainsKey(device.Fingerprint);
                    _discoveredDevices[device.Fingerprint] = device;

                    if (isNew)
                    {
                        DeviceDiscovered?.Invoke(device);
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Ignore malformed messages
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Discovery parse error: {ex.Message}");
        }
    }

    private async Task CleanupLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(10000, cancellationToken);

                var now = DateTimeOffset.UtcNow;
                var toRemove = new List<string>();

                lock (_devicesLock)
                {
                    foreach (var kvp in _discoveredDevices)
                    {
                        if (now - kvp.Value.LastSeen > TimeSpan.FromMilliseconds(DEVICE_TIMEOUT_MS))
                        {
                            toRemove.Add(kvp.Key);
                        }
                    }

                    foreach (var fingerprint in toRemove)
                    {
                        _discoveredDevices.Remove(fingerprint);
                        DeviceLost?.Invoke(fingerprint);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _cts.Cancel();

            try { _announceTask?.Wait(1000); } catch { }
            try { _listenTask?.Wait(1000); } catch { }

            try { _multicastClient.DropMulticastGroup(IPAddress.Parse(MULTICAST_GROUP)); } catch { }
            _multicastClient.Close();
            _broadcastClient.Close();

            _disposed = true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();

        if (_announceTask != null) await _announceTask.ConfigureAwait(false);
        if (_listenTask != null) await _listenTask.ConfigureAwait(false);

        try { _multicastClient.DropMulticastGroup(IPAddress.Parse(MULTICAST_GROUP)); } catch { }
        _multicastClient.Close();
        _broadcastClient.Close();

        _disposed = true;
    }
}

/// <summary>
/// Represents a discovered device on the local network.
/// </summary>
public sealed class DiscoveredDevice
{
    public string Fingerprint { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string DeviceType { get; set; } = "";
    public IPEndPoint EndPoint { get; set; } = new(IPAddress.Any, 0);
    public bool IsTemporary { get; set; }
    public DateTimeOffset LastSeen { get; set; }
    public DateTimeOffset DiscoveredAt { get; set; }
    public bool IsTrusted { get; set; }
}