using System.Collections.Concurrent;

namespace HSMessenger.Shared.Crypto;

/// <summary>
/// Replay protection using sliding window of message IDs.
/// </summary>
public sealed class ReplayProtection : IDisposable
{
    private readonly ConcurrentDictionary<string, long> _receivedMessages = new();
    private readonly ConcurrentQueue<string> _receivedOrder = new();
    private readonly ConcurrentDictionary<string, long> _sentMessages = new();
    private readonly int _windowSize;
    private readonly object _cleanupLock = new();
    private long _lastCleanup = 0;

    public ReplayProtection(int windowSize = CryptoConstants.REPLAY_WINDOW_SIZE)
    {
        _windowSize = windowSize;
    }

    /// <summary>
    /// Checks if a message ID has been received (replay detection).
    /// </summary>
    /// <param name="messageId">Message ID to check</param>
    /// <returns>True if this is a replay (already seen), false if new</returns>
    public bool IsReplay(string messageId)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // Try to add as new
        if (_receivedMessages.TryAdd(messageId, now))
        {
            _receivedOrder.Enqueue(messageId);
            while (_receivedMessages.Count > _windowSize && _receivedOrder.TryDequeue(out var oldest))
            {
                _receivedMessages.TryRemove(oldest, out _);
            }
            PeriodicCleanup(now);
            return false; // New message
        }

        // Already exists - check if it's within window (replay)
        if (_receivedMessages.TryGetValue(messageId, out var timestamp))
        {
            // If timestamp is recent, it's a replay
            if (now - timestamp < TimeSpan.FromHours(24).TotalMilliseconds)
                return true;
        }

        // Old entry, update timestamp and allow
        _receivedMessages[messageId] = now;
        PeriodicCleanup(now);
        return false;
    }

    /// <summary>
    /// Records a sent message ID for tracking.
    /// </summary>
    public void RecordSent(string messageId)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _sentMessages.TryAdd(messageId, now);
        PeriodicCleanup(now);
    }

    /// <summary>
    /// Checks if we've sent a message with this ID.
    /// </summary>
    public bool HasSent(string messageId)
    {
        return _sentMessages.ContainsKey(messageId);
    }

    /// <summary>
    /// Gets the timestamp when a message was received.
    /// </summary>
    public DateTimeOffset? GetReceivedTime(string messageId)
    {
        if (_receivedMessages.TryGetValue(messageId, out var timestamp))
            return DateTimeOffset.FromUnixTimeMilliseconds(timestamp);
        return null;
    }

    /// <summary>
    /// Gets the timestamp when a message was sent.
    /// </summary>
    public DateTimeOffset? GetSentTime(string messageId)
    {
        if (_sentMessages.TryGetValue(messageId, out var timestamp))
            return DateTimeOffset.FromUnixTimeMilliseconds(timestamp);
        return null;
    }

    /// <summary>
    /// Clears old entries periodically.
    /// </summary>
    private void PeriodicCleanup(long now)
    {
        // Only cleanup every 1000 messages
        if (Interlocked.Increment(ref _lastCleanup) % 1000 != 0)
            return;

        lock (_cleanupLock)
        {
            var cutoff = now - TimeSpan.FromHours(24).TotalMilliseconds;

            // Clean received messages
            var oldReceived = _receivedMessages
                .Where(kvp => kvp.Value < cutoff)
                .Select(kvp => kvp.Key)
                .ToList();

            foreach (var key in oldReceived)
                _receivedMessages.TryRemove(key, out _);

            // Clean sent messages
            var oldSent = _sentMessages
                .Where(kvp => kvp.Value < cutoff)
                .Select(kvp => kvp.Key)
                .ToList();

            foreach (var key in oldSent)
                _sentMessages.TryRemove(key, out _);
        }
    }

    /// <summary>
    /// Clears all tracked messages (use with caution).
    /// </summary>
    public void Clear()
    {
        _receivedMessages.Clear();
        while (_receivedOrder.TryDequeue(out _)) { }
        _sentMessages.Clear();
    }

    public void Dispose()
    {
        Clear();
    }
}