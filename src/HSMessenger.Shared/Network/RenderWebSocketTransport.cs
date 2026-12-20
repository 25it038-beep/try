using System.Buffers;
using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;
using HSMessenger.Shared.Protocol;

namespace HSMessenger.Shared.Network;

/// <summary>
/// WebSocket transport for Render backend communication.
/// </summary>
public sealed class RenderWebSocketTransport : INetworkTransport
{
    private readonly string _serverUrl;
    private readonly string _deviceId;
    private ClientWebSocket? _webSocket;
    private readonly CancellationTokenSource _cts = new();
    private Task? _receiveTask;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private bool _disposed;
    private DateTimeOffset _startedAt;
    private long _bytesSent;
    private long _bytesReceived;
    private long _messagesSent;
    private long _messagesReceived;
    private long _errors;

    public TransportType TransportType => TransportType.RenderWebSocket;
    public bool IsConnected => _webSocket?.State == WebSocketState.Open;
    public string LocalEndpoint => _deviceId;
    public string? RemoteEndpoint => _serverUrl;

    public event Func<ProtocolFrame, CancellationToken, ValueTask>? FrameReceived;
    public event Action<bool, string?>? ConnectionChanged;
    public event Action<Exception>? ErrorOccurred;

    public RenderWebSocketTransport(string serverUrl, string deviceId)
    {
        _serverUrl = serverUrl.TrimEnd('/');
        _deviceId = deviceId;
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (IsConnected)
            return;

        _webSocket = new ClientWebSocket();
        _webSocket.Options.SetRequestHeader("User-Agent", "HS-Messenger/1.0");
        _webSocket.Options.SetRequestHeader("X-Device-ID", _deviceId);

        var uri = new Uri($"{_serverUrl.Replace("http", "ws")}/ws");
        await _webSocket.ConnectAsync(uri, cancellationToken);

        _startedAt = DateTimeOffset.UtcNow;
        _receiveTask = ReceiveLoopAsync(_cts.Token);
        ConnectionChanged?.Invoke(true, _serverUrl);
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(8192);
        var frameBuffer = new MemoryStream();

        try
        {
            while (!cancellationToken.IsCancellationRequested && _webSocket?.State == WebSocketState.Open)
            {
                WebSocketReceiveResult result;
                try
                {
                    result = await _webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (WebSocketException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await _webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", CancellationToken.None);
                    break;
                }

                frameBuffer.Write(buffer, 0, result.Count);
                Interlocked.Add(ref _bytesReceived, result.Count);
                Interlocked.Increment(ref _messagesReceived);

                // Try to parse frames
                while (frameBuffer.Length >= ProtocolFrame.HEADER_SIZE)
                {
                    frameBuffer.Position = 0;
                    var headerBytes = new byte[ProtocolFrame.HEADER_SIZE];
                    frameBuffer.Read(headerBytes, 0, ProtocolFrame.HEADER_SIZE);

                    var payloadLength = BinaryPrimitives.ReadInt32BigEndian(headerBytes.AsSpan(5 + 1 + 1 + 1));
                    var totalFrameSize = ProtocolFrame.HEADER_SIZE + payloadLength + ProtocolFrame.AUTH_TAG_SIZE;

                    if (frameBuffer.Length < totalFrameSize)
                    {
                        frameBuffer.Position = frameBuffer.Length;
                        break;
                    }

                    var frameBytes = new byte[totalFrameSize];
                    frameBuffer.Position = 0;
                    frameBuffer.Read(frameBytes, 0, totalFrameSize);

                    var parsedFrame = ProtocolFrame.FromBytes(frameBytes);
                    if (parsedFrame != null && FrameReceived != null)
                    {
                        await FrameReceived(parsedFrame, cancellationToken);
                    }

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
        catch (Exception ex)
        {
            Interlocked.Increment(ref _errors);
            ErrorOccurred?.Invoke(ex);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            ConnectionChanged?.Invoke(false, "Disconnected");
        }
    }

    public async ValueTask SendAsync(ProtocolFrame frame, CancellationToken cancellationToken = default)
    {
        if (!IsConnected || _webSocket == null)
            throw new InvalidOperationException("Not connected");

        var frameBytes = frame.ToBytes();

        await _sendLock.WaitAsync(cancellationToken);
        try
        {
            await _webSocket.SendAsync(new ArraySegment<byte>(frameBytes), WebSocketMessageType.Binary, true, cancellationToken);
            Interlocked.Add(ref _bytesSent, frameBytes.Length);
            Interlocked.Increment(ref _messagesSent);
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
            BytesSent = Interlocked.Read(ref _bytesSent),
            BytesReceived = Interlocked.Read(ref _bytesReceived),
            MessagesSent = Interlocked.Read(ref _messagesSent),
            MessagesReceived = Interlocked.Read(ref _messagesReceived),
            Errors = Interlocked.Read(ref _errors),
            StartedAt = _startedAt,
            Uptime = DateTimeOffset.UtcNow - _startedAt
        };
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        _cts.Cancel();

        if (_webSocket?.State == WebSocketState.Open)
        {
            try
            {
                await _webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client stopping", cancellationToken);
            }
            catch { }
        }

        if (_receiveTask != null)
        {
            try { await _receiveTask; } catch { }
        }

        ConnectionChanged?.Invoke(false, "Stopped");
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _cts.Cancel();
            _webSocket?.Dispose();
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