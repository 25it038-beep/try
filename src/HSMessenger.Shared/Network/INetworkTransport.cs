using HSMessenger.Shared.Protocol;

namespace HSMessenger.Shared.Network;

/// <summary>
/// Interface for network transport implementations.
/// </summary>
public interface INetworkTransport : IDisposable, IAsyncDisposable
{
    /// <summary>
    /// Transport type identifier.
    /// </summary>
    TransportType TransportType { get; }

    /// <summary>
    /// Whether the transport is currently connected.
    /// </summary>
    bool IsConnected { get; }

    /// <summary>
    /// Local endpoint information.
    /// </summary>
    string LocalEndpoint { get; }

    /// <summary>
    /// Remote endpoint information (if connected).
    /// </summary>
    string? RemoteEndpoint { get; }

    /// <summary>
    /// Event raised when a frame is received.
    /// </summary>
    event Func<ProtocolFrame, CancellationToken, ValueTask>? FrameReceived;

    /// <summary>
    /// Event raised when connection state changes.
    /// </summary>
    event Action<bool, string?>? ConnectionChanged;

    /// <summary>
    /// Event raised when an error occurs.
    /// </summary>
    event Action<Exception>? ErrorOccurred;

    /// <summary>
    /// Starts the transport (listening or connecting).
    /// </summary>
    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops the transport.
    /// </summary>
    Task StopAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a frame.
    /// </summary>
    ValueTask SendAsync(ProtocolFrame frame, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets transport-specific statistics.
    /// </summary>
    TransportStatistics GetStatistics();
}

/// <summary>
/// Transport statistics.
/// </summary>
public record TransportStatistics
{
    public long BytesSent { get; init; }
    public long BytesReceived { get; init; }
    public long MessagesSent { get; init; }
    public long MessagesReceived { get; init; }
    public long Errors { get; init; }
    public TimeSpan Uptime { get; init; }
    public DateTimeOffset StartedAt { get; init; }
}