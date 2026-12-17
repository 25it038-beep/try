using System.Buffers;
using System.Net;
using System.Net.Sockets;
using HSMessenger.Shared.Protocol;

namespace HSMessenger.Shared.Network;

/// <summary>
/// Local TCP transport for direct device-to-device communication.
/// </summary>
public sealed class LocalTcpTransport : INetworkTransport
{
    private readonly int _port;
    private TcpListener? _listener;
    private TcpClient? _client;
    private NetworkStream? _stream;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private Task? _receiveTask;
    private bool _disposed;
    private DateTimeOffset _startedAt;

    public TransportType TransportType => TransportType.LocalTcp;
    public bool IsConnected => _client?.Connected == true && _stream != null;
    public string LocalEndpoint => _listener != null ? $"0.0.0.0:{_port}" : "disconnected";
    public string? RemoteEndpoint => _client?.Client.RemoteEndPoint?.ToString();

    public event Func<ProtocolFrame, CancellationToken, ValueTask>? FrameReceived;
    public event Action<bool, string?>? ConnectionChanged;
    public event Action<Exception>? ErrorOccurred;

    public LocalTcpTransport(int port = 0)
    {
        _port = port;
    }

    /// <summary>
    /// Starts listening for incoming connections.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_listener != null)
            return;

        _listener = new TcpListener(IPAddress.Any, _port);
        _listener.Start();
        _port = ((IPEndPoint)_listener.LocalEndpoint!).Port;
        _startedAt = DateTimeOffset.UtcNow;

        _ = AcceptLoopAsync(_cts.Token);
        ConnectionChanged?.Invoke(true, null);
    }

    /// <summary>
    /// Connects to a remote endpoint.
    /// </summary>
    public async Task ConnectAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        if (_client?.Connected == true)
            throw new InvalidOperationException("Already connected");

        _client = new TcpClient();
        await _client.ConnectAsync(host, port, cancellationToken);
        _stream = _client.GetStream();
        _startedAt = DateTimeOffset.UtcNow;

        _receiveTask = ReceiveLoopAsync(_cts.Token);
        ConnectionChanged?.Invoke(true, $"{host}:{port}");
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && _listener != null)
            {
                var client = await _listener.AcceptTcpClientAsync(cancellationToken);

                // Close existing connection if any
                if (_client?.Connected == true)
                {
                    _client.Close();
                }

                _client = client;
                _stream = _client.GetStream();
                _startedAt = DateTimeOffset.UtcNow;

                _receiveTask = ReceiveLoopAsync(cancellationToken);
                ConnectionChanged?.Invoke(true, _client.Client.RemoteEndPoint?.ToString());
            }
        }
        catch (OperationCanceledException)
        {
            // Expected
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(ex);
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        var frameBuffer = new MemoryStream();

        try
        {
            while (!cancellationToken.IsCancellationRequested && _stream != null && _client?.Connected == true)
            {
                int read;
                try
                {
                    read = await _stream.ReadAsync(buffer, cancellationToken);
                }
                catch (IOException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                if (read == 0)
                    break; // Connection closed

                frameBuffer.Write(buffer, 0, read);

                // Try to parse frames
                while (frameBuffer.Length >= ProtocolFrame.HEADER_SIZE)
                {
                    frameBuffer.Position = 0;
                    var headerBytes = new byte[ProtocolFrame.HEADER_SIZE];
                    frameBuffer.Read(headerBytes, 0, ProtocolFrame.HEADER_SIZE);

                    var frame = ProtocolFrame.FromBytes(headerBytes.Concat(new byte[0]).ToArray()); // This won't work for partial frames
                    frameBuffer.Position = 0;

                    // We need to read the full frame
                    var payloadLength = BinaryPrimitives.ReadInt32BigEndian(headerBytes.AsSpan(5 + 1 + 1 + 1));
                    var totalFrameSize = ProtocolFrame.HEADER_SIZE + payloadLength + ProtocolFrame.AUTH_TAG_SIZE;

                    if (frameBuffer.Length < totalFrameSize)
                    {
                        frameBuffer.Position = frameBuffer.Length;
                        break; // Wait for more data
                    }

                    // Read full frame
                    var frameBytes = new byte[totalFrameSize];
                    frameBuffer.Position = 0;
                    frameBuffer.Read(frameBytes, 0, totalFrameSize);

                    var parsedFrame = ProtocolFrame.FromBytes(frameBytes);
                    if (parsedFrame != null && FrameReceived != null)
                    {
                        await FrameReceived(parsedFrame, cancellationToken);
                    }

                    // Shift remaining data
                    var remaining = (int)(frameBuffer.Length - frameBuffer.Position);
                    if (remaining > 0)
                    {
                        var remainingBytes = new byte[remaining];
                        frameBuffer.Read(remainingBytes, 0, remaining);
                        frameBuffer.SetLength(0);
                        frameBuffer.Write(remainingBytes, 0, remaining);
                    }
                    else
                    {
                        frameBuffer.SetLength(0);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(ex);
        }
        finally
        {
            ConnectionChanged?.Invoke(false, "Connection lost");
        }
    }

    public async ValueTask SendAsync(ProtocolFrame frame, CancellationToken cancellationToken = default)
    {
        if (!IsConnected || _stream == null)
            throw new InvalidOperationException("Not connected");

        var frameBytes = frame.ToBytes();

        await _sendLock.WaitAsync(cancellationToken);
        try
        {
            await _stream.WriteAsync(frameBytes, cancellationToken);
            await _stream.FlushAsync(cancellationToken);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public TransportStatistics GetStatistics()
    {
        return new TransportStatistics
        {
            StartedAt = _startedAt,
            Uptime = DateTimeOffset.UtcNow - _startedAt
        };
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        _cts.Cancel();

        if (_receiveTask != null)
        {
            try { await _receiveTask; } catch { }
        }

        _stream?.Close();
        _client?.Close();
        _listener?.Stop();

        ConnectionChanged?.Invoke(false, "Stopped");
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _cts.Cancel();
            _stream?.Dispose();
            _client?.Dispose();
            _listener?.Stop();
            _sendLock.Dispose();
            _cts.Dispose();
            _disposed = true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        Dispose();
    }
}