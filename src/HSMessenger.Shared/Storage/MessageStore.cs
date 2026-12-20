using System.Text.Json;
using HSMessenger.Shared.Crypto;
using HSMessenger.Shared.Protocol;

namespace HSMessenger.Shared.Storage;

/// <summary>
/// Local message persistence with encryption.
/// </summary>
public sealed class MessageStore : IDisposable
{
    private readonly string _storePath;
    private readonly byte[] _entropy;
    private readonly Dictionary<Guid, StoredMessage> _messages = new();
    private readonly Dictionary<Guid, FileTransfer> _fileTransfers = new();
    private readonly object _lock = new();

    public MessageStore()
    {
        var basePath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        _storePath = Path.Combine(basePath, "HSMessenger", "Messages");
        Directory.CreateDirectory(_storePath);
        _entropy = DpapiProtection.GenerateAppEntropy();
        LoadIndex();
    }

    /// <summary>
    /// Stores a message.
    /// </summary>
    public void StoreMessage(StoredMessage message)
    {
        lock (_lock)
        {
            _messages[message.Id] = message;
            SaveMessage(message);
            SaveIndex();
        }
    }

    /// <summary>
    /// Gets a message by ID.
    /// </summary>
    public StoredMessage? GetMessage(Guid id)
    {
        lock (_lock)
        {
            _messages.TryGetValue(id, out var message);
            return message;
        }
    }

    /// <summary>
    /// Gets all messages for a conversation.
    /// </summary>
    public IEnumerable<StoredMessage> GetConversation(string peerFingerprint, int limit = 100, Guid? beforeId = null)
    {
        lock (_lock)
        {
            IEnumerable<StoredMessage> query = _messages.Values
                .Where(m => m.PeerFingerprint == peerFingerprint)
                .OrderByDescending(m => m.Timestamp);

            if (beforeId.HasValue && _messages.TryGetValue(beforeId.Value, out var beforeMsg))
            {
                query = query.Where(m => m.Timestamp < beforeMsg.Timestamp);
            }

            return query.Take(limit).ToList();
        }
    }

    /// <summary>
    /// Updates message delivery status.
    /// </summary>
    public void UpdateDeliveryStatus(Guid messageId, DeliveryStatus status)
    {
        lock (_lock)
        {
            if (_messages.TryGetValue(messageId, out var message))
            {
                message.Status = status;
                SaveMessage(message);
            }
        }
    }

    /// <summary>
    /// Stores a file transfer.
    /// </summary>
    public void StoreFileTransfer(FileTransfer transfer)
    {
        lock (_lock)
        {
            _fileTransfers[transfer.Id] = transfer;
            SaveFileTransfer(transfer);
        }
    }

    /// <summary>
    /// Gets a file transfer.
    /// </summary>
    public FileTransfer? GetFileTransfer(Guid id)
    {
        lock (_lock)
        {
            _fileTransfers.TryGetValue(id, out var transfer);
            return transfer;
        }
    }

    /// <summary>
    /// Updates file transfer progress.
    /// </summary>
    public void UpdateFileTransferProgress(Guid id, long bytesTransferred, bool complete = false)
    {
        lock (_lock)
        {
            if (_fileTransfers.TryGetValue(id, out var transfer))
            {
                transfer.BytesTransferred = bytesTransferred;
                transfer.IsComplete = complete;
                if (complete) transfer.CompletedAt = DateTimeOffset.UtcNow;
                SaveFileTransfer(transfer);
            }
        }
    }

    /// <summary>
    /// Gets pending outgoing messages (for offline queue).
    /// </summary>
    public IEnumerable<StoredMessage> GetPendingMessages()
    {
        lock (_lock)
        {
            return _messages.Values
                .Where(m => m.Direction == MessageDirection.Outgoing && m.Status == DeliveryStatus.Pending)
                .OrderBy(m => m.Timestamp)
                .ToList();
        }
    }

    /// <summary>
    /// Marks messages as sent.
    /// </summary>
    public void MarkMessagesSent(IEnumerable<Guid> messageIds)
    {
        lock (_lock)
        {
            foreach (var id in messageIds)
            {
                if (_messages.TryGetValue(id, out var message))
                {
                    message.Status = DeliveryStatus.Sent;
                    SaveMessage(message);
                }
            }
        }
    }

    private void LoadIndex()
    {
        var indexPath = Path.Combine(_storePath, "index.json");
        if (!File.Exists(indexPath))
            return;

        try
        {
            var json = File.ReadAllText(indexPath);
            var index = JsonSerializer.Deserialize<MessageIndex>(json);
            if (index != null)
            {
                foreach (var msgInfo in index.Messages)
                {
                    LoadMessage(msgInfo.Id);
                }

                foreach (var transferInfo in index.FileTransfers)
                {
                    LoadFileTransfer(transferInfo.Id);
                }
            }
        }
        catch
        {
            // Ignore corrupt index
        }
    }

    private void SaveIndex()
    {
        var indexPath = Path.Combine(_storePath, "index.json");
        var index = new MessageIndex
        {
            Messages = _messages.Values.Select(m => new MessageIndexEntry
            {
                Id = m.Id,
                PeerFingerprint = m.PeerFingerprint,
                Timestamp = m.Timestamp,
                Direction = m.Direction,
                Status = m.Status
            }).ToList(),
            FileTransfers = _fileTransfers.Values.Select(f => new FileTransferIndexEntry
            {
                Id = f.Id,
                PeerFingerprint = f.PeerFingerprint,
                FileName = f.FileName,
                FileSize = f.FileSize,
                IsComplete = f.IsComplete
            }).ToList()
        };

        var json = JsonSerializer.Serialize(index, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(indexPath, json);
    }

    private void SaveMessage(StoredMessage message)
    {
        var path = Path.Combine(_storePath, $"msg_{message.Id}.json");
        var json = JsonSerializer.Serialize(message, new JsonSerializerOptions { WriteIndented = true });
        var protectedData = DpapiProtection.Protect(System.Text.Encoding.UTF8.GetBytes(json), _entropy);
        File.WriteAllBytes(path, protectedData);
    }

    private void LoadMessage(Guid id)
    {
        var path = Path.Combine(_storePath, $"msg_{id}.json");
        if (!File.Exists(path))
            return;

        try
        {
            var protectedData = File.ReadAllBytes(path);
            var json = System.Text.Encoding.UTF8.GetString(DpapiProtection.Unprotect(protectedData, _entropy));
            var message = JsonSerializer.Deserialize<StoredMessage>(json);
            if (message != null)
                _messages[message.Id] = message;
        }
        catch
        {
            // Ignore corrupt message
        }
    }

    private void SaveFileTransfer(FileTransfer transfer)
    {
        var path = Path.Combine(_storePath, $"file_{transfer.Id}.json");
        var json = JsonSerializer.Serialize(transfer, new JsonSerializerOptions { WriteIndented = true });
        var protectedData = DpapiProtection.Protect(System.Text.Encoding.UTF8.GetBytes(json), _entropy);
        File.WriteAllBytes(path, protectedData);
    }

    private void LoadFileTransfer(Guid id)
    {
        var path = Path.Combine(_storePath, $"file_{id}.json");
        if (!File.Exists(path))
            return;

        try
        {
            var protectedData = File.ReadAllBytes(path);
            var json = System.Text.Encoding.UTF8.GetString(DpapiProtection.Unprotect(protectedData, _entropy));
            var transfer = JsonSerializer.Deserialize<FileTransfer>(json);
            if (transfer != null)
                _fileTransfers[transfer.Id] = transfer;
        }
        catch
        {
            // Ignore corrupt transfer
        }
    }

    public void Dispose()
    {
        // Nothing to dispose
    }
}

/// <summary>
/// Stored message with metadata.
/// </summary>
public sealed class StoredMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PeerMessageId { get; set; } // Message ID from peer
    public string PeerFingerprint { get; set; } = "";
    public MessageDirection Direction { get; set; }
    public MessageType Type { get; set; }
    public string Content { get; set; } = ""; // Encrypted content for non-text
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public DeliveryStatus Status { get; set; } = DeliveryStatus.Pending;
    public TransportType TransportUsed { get; set; }
    public Guid? ReplyToId { get; set; }
    public bool IsEncrypted { get; set; } = true;
}

/// <summary>
/// File transfer tracking.
/// </summary>
public sealed class FileTransfer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string PeerFingerprint { get; set; } = "";
    public string FileName { get; set; } = "";
    public long FileSize { get; set; }
    public string MimeType { get; set; } = "";
    public string FileHash { get; set; } = "";
    public string LocalPath { get; set; } = "";
    public long BytesTransferred { get; set; }
    public bool IsComplete { get; set; }
    public bool IsIncoming { get; set; }
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
    public byte[]? EncryptionKey { get; set; }
    public byte[]? EncryptionNonce { get; set; }
}

internal sealed class MessageIndex
{
    public List<MessageIndexEntry> Messages { get; set; } = new();
    public List<FileTransferIndexEntry> FileTransfers { get; set; } = new();
}

internal sealed class MessageIndexEntry
{
    public Guid Id { get; set; }
    public string PeerFingerprint { get; set; } = "";
    public DateTimeOffset Timestamp { get; set; }
    public MessageDirection Direction { get; set; }
    public DeliveryStatus Status { get; set; }
}

internal sealed class FileTransferIndexEntry
{
    public Guid Id { get; set; }
    public string PeerFingerprint { get; set; } = "";
    public string FileName { get; set; } = "";
    public long FileSize { get; set; }
    public bool IsComplete { get; set; }
}