import { v4 as uuidv4 } from 'uuid';
import { query, isDatabaseConfigured } from './pool.js';

export interface Device {
  id: string;
  fingerprint: string;
  displayName: string;
  deviceType: string;
  permanentPublicKey: Buffer;
  isTemporary: boolean;
  createdAt: Date;
  lastSeenAt: Date;
  isOnline: boolean;
}

export interface Session {
  id: string;
  deviceId: string;
  connectionId: string;
  transportType: string;
  connectedAt: Date;
  lastActivityAt: Date;
  metadata: Record<string, any>;
}

export interface Message {
  id: string;
  senderId: string;
  recipientId: string;
  messageId: string;
  messageType: string;
  encryptedPayload: Buffer;
  payloadNonce: Buffer;
  payloadTag: Buffer;
  associatedData: Buffer | null;
  status: string;
  sentAt: Date;
  deliveredAt: Date | null;
  readAt: Date | null;
  expiresAt: Date | null;
}

export interface FileTransfer {
  id: string;
  senderId: string;
  recipientId: string;
  transferId: string;
  fileName: string;
  fileSize: number;
  mimeType: string | null;
  fileHash: string | null;
  encryptionKey: Buffer;
  keyNonce: Buffer;
  keyTag: Buffer;
  status: string;
  chunksTotal: number;
  chunksReceived: number;
  createdAt: Date;
  completedAt: Date | null;
  expiresAt: Date | null;
}

export interface VoiceMessage {
  id: string;
  senderId: string;
  recipientId: string;
  messageId: string;
  durationMs: number;
  fileSize: number;
  audioFormat: string;
  encryptionKey: Buffer;
  keyNonce: Buffer;
  keyTag: Buffer;
  status: string;
  chunksTotal: number;
  chunksReceived: number;
  createdAt: Date;
  completedAt: Date | null;
  expiresAt: Date | null;
}

export interface TrustRelationship {
  id: string;
  deviceId: string;
  trustedDeviceFingerprint: string;
  trustedDeviceName: string | null;
  trustedAt: Date;
  trustLevel: string;
}

// In-memory fallback stores (used when DATABASE_URL is not configured)
const memDevices = new Map<string, Device>();
const memSessions = new Map<string, Session>();
const memMessages = new Map<string, Message>();
const memFileTransfers = new Map<string, FileTransfer>();
const memVoiceMessages = new Map<string, VoiceMessage>();
const memTrusts = new Map<string, TrustRelationship>();
const memOfflineQueue = new Map<string, string[]>();

export class DeviceRepository {
  async create(device: Omit<Device, 'id' | 'createdAt' | 'lastSeenAt' | 'isOnline'>): Promise<Device> {
    if (!isDatabaseConfigured) {
      const now = new Date();
      const created: Device = {
        id: uuidv4(),
        fingerprint: device.fingerprint,
        displayName: device.displayName,
        deviceType: device.deviceType,
        permanentPublicKey: device.permanentPublicKey,
        isTemporary: device.isTemporary,
        createdAt: now,
        lastSeenAt: now,
        isOnline: true
      };
      memDevices.set(created.id, created);
      return created;
    }

    const result = await query<Device>(
      `INSERT INTO devices (fingerprint, display_name, device_type, permanent_public_key, is_temporary)
       VALUES ($1, $2, $3, $4, $5)
       RETURNING *`,
      [device.fingerprint, device.displayName, device.deviceType, device.permanentPublicKey, device.isTemporary]
    );
    return this.mapRow(result.rows[0]);
  }

  async findByFingerprint(fingerprint: string): Promise<Device | null> {
    if (!isDatabaseConfigured) {
      for (const dev of memDevices.values()) {
        if (dev.fingerprint === fingerprint) return dev;
      }
      return null;
    }

    const result = await query<Device>(
      'SELECT * FROM devices WHERE fingerprint = $1',
      [fingerprint]
    );
    return result.rows[0] ? this.mapRow(result.rows[0]) : null;
  }

  async findById(id: string): Promise<Device | null> {
    if (!isDatabaseConfigured) {
      return memDevices.get(id) ?? null;
    }

    const result = await query<Device>('SELECT * FROM devices WHERE id = $1', [id]);
    return result.rows[0] ? this.mapRow(result.rows[0]) : null;
  }

  async updateLastSeen(fingerprint: string): Promise<void> {
    if (!isDatabaseConfigured) {
      const dev = await this.findByFingerprint(fingerprint);
      if (dev) {
        dev.lastSeenAt = new Date();
        dev.isOnline = true;
      }
      return;
    }

    await query(
      'UPDATE devices SET last_seen_at = NOW(), is_online = TRUE WHERE fingerprint = $1',
      [fingerprint]
    );
  }

  async setOnline(fingerprint: string, online: boolean): Promise<void> {
    if (!isDatabaseConfigured) {
      const dev = await this.findByFingerprint(fingerprint);
      if (dev) dev.isOnline = online;
      return;
    }

    await query(
      'UPDATE devices SET is_online = $1 WHERE fingerprint = $2',
      [online, fingerprint]
    );
  }

  async getOnlineDevices(): Promise<Device[]> {
    if (!isDatabaseConfigured) {
      return Array.from(memDevices.values()).filter((d) => d.isOnline);
    }

    const result = await query<Device>('SELECT * FROM devices WHERE is_online = TRUE');
    return result.rows.map(this.mapRow);
  }

  private mapRow(row: any): Device {
    return {
      id: row.id,
      fingerprint: row.fingerprint,
      displayName: row.display_name,
      deviceType: row.device_type,
      permanentPublicKey: row.permanent_public_key,
      isTemporary: row.is_temporary,
      createdAt: row.created_at,
      lastSeenAt: row.last_seen_at,
      isOnline: row.is_online
    };
  }
}

export class SessionRepository {
  async create(session: Omit<Session, 'id' | 'connectedAt' | 'lastActivityAt'>): Promise<Session> {
    if (!isDatabaseConfigured) {
      const now = new Date();
      const created: Session = {
        id: uuidv4(),
        deviceId: session.deviceId,
        connectionId: session.connectionId,
        transportType: session.transportType,
        connectedAt: now,
        lastActivityAt: now,
        metadata: session.metadata
      };
      memSessions.set(created.connectionId, created);
      return created;
    }

    const result = await query<Session>(
      `INSERT INTO sessions (device_id, connection_id, transport_type, metadata)
       VALUES ($1, $2, $3, $4)
       RETURNING *`,
      [session.deviceId, session.connectionId, session.transportType, JSON.stringify(session.metadata)]
    );
    return this.mapRow(result.rows[0]);
  }

  async findByConnectionId(connectionId: string): Promise<Session | null> {
    if (!isDatabaseConfigured) {
      return memSessions.get(connectionId) ?? null;
    }

    const result = await query<Session>(
      'SELECT * FROM sessions WHERE connection_id = $1',
      [connectionId]
    );
    return result.rows[0] ? this.mapRow(result.rows[0]) : null;
  }

  async findByDeviceId(deviceId: string): Promise<Session[]> {
    if (!isDatabaseConfigured) {
      return Array.from(memSessions.values()).filter((s) => s.deviceId === deviceId);
    }

    const result = await query<Session>(
      'SELECT * FROM sessions WHERE device_id = $1',
      [deviceId]
    );
    return result.rows.map(this.mapRow);
  }

  async updateActivity(connectionId: string): Promise<void> {
    if (!isDatabaseConfigured) {
      const session = memSessions.get(connectionId);
      if (session) session.lastActivityAt = new Date();
      return;
    }

    await query(
      'UPDATE sessions SET last_activity_at = NOW() WHERE connection_id = $1',
      [connectionId]
    );
  }

  async delete(connectionId: string): Promise<void> {
    if (!isDatabaseConfigured) {
      memSessions.delete(connectionId);
      return;
    }

    await query('DELETE FROM sessions WHERE connection_id = $1', [connectionId]);
  }

  async deleteByDeviceId(deviceId: string): Promise<void> {
    if (!isDatabaseConfigured) {
      for (const [key, session] of memSessions.entries()) {
        if (session.deviceId === deviceId) memSessions.delete(key);
      }
      return;
    }

    await query('DELETE FROM sessions WHERE device_id = $1', [deviceId]);
  }

  private mapRow(row: any): Session {
    return {
      id: row.id,
      deviceId: row.device_id,
      connectionId: row.connection_id,
      transportType: row.transport_type,
      connectedAt: row.connected_at,
      lastActivityAt: row.last_activity_at,
      metadata: row.metadata
    };
  }
}

export class MessageRepository {
  async create(message: Omit<Message, 'id' | 'sentAt' | 'deliveredAt' | 'readAt'>): Promise<Message> {
    if (!isDatabaseConfigured) {
      const created: Message = {
        id: uuidv4(),
        senderId: message.senderId,
        recipientId: message.recipientId,
        messageId: message.messageId,
        messageType: message.messageType,
        encryptedPayload: message.encryptedPayload,
        payloadNonce: message.payloadNonce,
        payloadTag: message.payloadTag,
        associatedData: message.associatedData,
        status: message.status,
        sentAt: new Date(),
        deliveredAt: null,
        readAt: null,
        expiresAt: message.expiresAt
      };
      memMessages.set(created.id, created);
      return created;
    }

    const result = await query<Message>(
      `INSERT INTO messages (sender_id, recipient_id, message_id, message_type, encrypted_payload,
        payload_nonce, payload_tag, associated_data, status, expires_at)
       VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10)
       RETURNING *`,
      [
        message.senderId, message.recipientId, message.messageId, message.messageType,
        message.encryptedPayload, message.payloadNonce, message.payloadTag,
        message.associatedData, message.status, message.expiresAt
      ]
    );
    return this.mapRow(result.rows[0]);
  }

  async findById(id: string): Promise<Message | null> {
    if (!isDatabaseConfigured) {
      return memMessages.get(id) ?? null;
    }

    const result = await query<Message>('SELECT * FROM messages WHERE id = $1', [id]);
    return result.rows[0] ? this.mapRow(result.rows[0]) : null;
  }

  async findByMessageId(messageId: string): Promise<Message | null> {
    if (!isDatabaseConfigured) {
      for (const msg of memMessages.values()) {
        if (msg.messageId === messageId) return msg;
      }
      return null;
    }

    const result = await query<Message>('SELECT * FROM messages WHERE message_id = $1', [messageId]);
    return result.rows[0] ? this.mapRow(result.rows[0]) : null;
  }

  async getUndeliveredForRecipient(recipientId: string, limit = 100): Promise<Message[]> {
    if (!isDatabaseConfigured) {
      return Array.from(memMessages.values())
        .filter((m) => m.recipientId === recipientId && (m.status === 'pending' || m.status === 'sent'))
        .sort((a, b) => a.sentAt.getTime() - b.sentAt.getTime())
        .slice(0, limit);
    }

    const result = await query<Message>(
      `SELECT * FROM messages
       WHERE recipient_id = $1 AND status IN ('pending', 'sent')
       ORDER BY sent_at ASC
       LIMIT $2`,
      [recipientId, limit]
    );
    return result.rows.map(this.mapRow);
  }

  async updateStatus(id: string, status: string): Promise<void> {
    if (!isDatabaseConfigured) {
      const msg = memMessages.get(id);
      if (msg) {
        msg.status = status;
        if (status === 'delivered') msg.deliveredAt = new Date();
        if (status === 'read') msg.readAt = new Date();
      }
      return;
    }

    const now = new Date();
    const field = status === 'delivered' ? 'delivered_at' : status === 'read' ? 'read_at' : null;

    if (field) {
      await query(
        `UPDATE messages SET status = $1, ${field} = $2 WHERE id = $3`,
        [status, now, id]
      );
    } else {
      await query('UPDATE messages SET status = $1 WHERE id = $2', [status, id]);
    }
  }

  async markDelivered(messageId: string): Promise<void> {
    if (!isDatabaseConfigured) {
      const msg = await this.findByMessageId(messageId);
      if (msg) {
        msg.status = 'delivered';
        msg.deliveredAt = new Date();
      }
      return;
    }

    await query(
      'UPDATE messages SET status = $1, delivered_at = NOW() WHERE message_id = $2',
      ['delivered', messageId]
    );
  }

  async markRead(messageId: string): Promise<void> {
    if (!isDatabaseConfigured) {
      const msg = await this.findByMessageId(messageId);
      if (msg) {
        msg.status = 'read';
        msg.readAt = new Date();
      }
      return;
    }

    await query(
      'UPDATE messages SET status = $1, read_at = NOW() WHERE message_id = $2',
      ['read', messageId]
    );
  }

  private mapRow(row: any): Message {
    return {
      id: row.id,
      senderId: row.sender_id,
      recipientId: row.recipient_id,
      messageId: row.message_id,
      messageType: row.message_type,
      encryptedPayload: row.encrypted_payload,
      payloadNonce: row.payload_nonce,
      payloadTag: row.payload_tag,
      associatedData: row.associated_data,
      status: row.status,
      sentAt: row.sent_at,
      deliveredAt: row.delivered_at,
      readAt: row.read_at,
      expiresAt: row.expires_at
    };
  }
}

export class FileTransferRepository {
  async create(transfer: Omit<FileTransfer, 'id' | 'createdAt' | 'completedAt'>): Promise<FileTransfer> {
    if (!isDatabaseConfigured) {
      const created: FileTransfer = {
        id: uuidv4(),
        senderId: transfer.senderId,
        recipientId: transfer.recipientId,
        transferId: transfer.transferId,
        fileName: transfer.fileName,
        fileSize: transfer.fileSize,
        mimeType: transfer.mimeType,
        fileHash: transfer.fileHash,
        encryptionKey: transfer.encryptionKey,
        keyNonce: transfer.keyNonce,
        keyTag: transfer.keyTag,
        status: transfer.status,
        chunksTotal: transfer.chunksTotal,
        chunksReceived: transfer.chunksReceived,
        createdAt: new Date(),
        completedAt: null,
        expiresAt: transfer.expiresAt
      };
      memFileTransfers.set(created.transferId, created);
      return created;
    }

    const result = await query<FileTransfer>(
      `INSERT INTO file_transfers (sender_id, recipient_id, transfer_id, file_name, file_size,
        mime_type, file_hash, encryption_key, key_nonce, key_tag, status, chunks_total, expires_at)
       VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13)
       RETURNING *`,
      [
        transfer.senderId, transfer.recipientId, transfer.transferId, transfer.fileName,
        transfer.fileSize, transfer.mimeType, transfer.fileHash, transfer.encryptionKey,
        transfer.keyNonce, transfer.keyTag, transfer.status, transfer.chunksTotal, transfer.expiresAt
      ]
    );
    return this.mapRow(result.rows[0]);
  }

  async findByTransferId(transferId: string): Promise<FileTransfer | null> {
    if (!isDatabaseConfigured) {
      return memFileTransfers.get(transferId) ?? null;
    }

    const result = await query<FileTransfer>('SELECT * FROM file_transfers WHERE transfer_id = $1', [transferId]);
    return result.rows[0] ? this.mapRow(result.rows[0]) : null;
  }

  async updateProgress(transferId: string, chunksReceived: number): Promise<void> {
    if (!isDatabaseConfigured) {
      const ft = memFileTransfers.get(transferId);
      if (ft) ft.chunksReceived = chunksReceived;
      return;
    }

    await query(
      'UPDATE file_transfers SET chunks_received = $1 WHERE transfer_id = $2',
      [chunksReceived, transferId]
    );
  }

  async complete(transferId: string): Promise<void> {
    if (!isDatabaseConfigured) {
      const ft = memFileTransfers.get(transferId);
      if (ft) {
        ft.status = 'completed';
        ft.completedAt = new Date();
      }
      return;
    }

    await query(
      'UPDATE file_transfers SET status = $1, completed_at = NOW() WHERE transfer_id = $2',
      ['completed', transferId]
    );
  }

  private mapRow(row: any): FileTransfer {
    return {
      id: row.id,
      senderId: row.sender_id,
      recipientId: row.recipient_id,
      transferId: row.transfer_id,
      fileName: row.file_name,
      fileSize: row.file_size,
      mimeType: row.mime_type,
      fileHash: row.file_hash,
      encryptionKey: row.encryption_key,
      keyNonce: row.key_nonce,
      keyTag: row.key_tag,
      status: row.status,
      chunksTotal: row.chunks_total,
      chunksReceived: row.chunks_received,
      createdAt: row.created_at,
      completedAt: row.completed_at,
      expiresAt: row.expires_at
    };
  }
}

export class VoiceMessageRepository {
  async create(message: Omit<VoiceMessage, 'id' | 'createdAt' | 'completedAt'>): Promise<VoiceMessage> {
    if (!isDatabaseConfigured) {
      const created: VoiceMessage = {
        id: uuidv4(),
        senderId: message.senderId,
        recipientId: message.recipientId,
        messageId: message.messageId,
        durationMs: message.durationMs,
        fileSize: message.fileSize,
        audioFormat: message.audioFormat,
        encryptionKey: message.encryptionKey,
        keyNonce: message.keyNonce,
        keyTag: message.keyTag,
        status: message.status,
        chunksTotal: message.chunksTotal,
        chunksReceived: message.chunksReceived,
        createdAt: new Date(),
        completedAt: null,
        expiresAt: message.expiresAt
      };
      memVoiceMessages.set(created.messageId, created);
      return created;
    }

    const result = await query<VoiceMessage>(
      `INSERT INTO voice_messages (sender_id, recipient_id, message_id, duration_ms, file_size,
        audio_format, encryption_key, key_nonce, key_tag, status, chunks_total, expires_at)
       VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12)
       RETURNING *`,
      [
        message.senderId, message.recipientId, message.messageId, message.durationMs,
        message.fileSize, message.audioFormat, message.encryptionKey, message.keyNonce,
        message.keyTag, message.status, message.chunksTotal, message.expiresAt
      ]
    );
    return this.mapRow(result.rows[0]);
  }

  async findByMessageId(messageId: string): Promise<VoiceMessage | null> {
    if (!isDatabaseConfigured) {
      return memVoiceMessages.get(messageId) ?? null;
    }

    const result = await query<VoiceMessage>('SELECT * FROM voice_messages WHERE message_id = $1', [messageId]);
    return result.rows[0] ? this.mapRow(result.rows[0]) : null;
  }

  async updateProgress(messageId: string, chunksReceived: number): Promise<void> {
    if (!isDatabaseConfigured) {
      const vm = memVoiceMessages.get(messageId);
      if (vm) vm.chunksReceived = chunksReceived;
      return;
    }

    await query(
      'UPDATE voice_messages SET chunks_received = $1 WHERE message_id = $2',
      [chunksReceived, messageId]
    );
  }

  async complete(messageId: string): Promise<void> {
    if (!isDatabaseConfigured) {
      const vm = memVoiceMessages.get(messageId);
      if (vm) {
        vm.status = 'completed';
        vm.completedAt = new Date();
      }
      return;
    }

    await query(
      'UPDATE voice_messages SET status = $1, completed_at = NOW() WHERE message_id = $2',
      ['completed', messageId]
    );
  }

  private mapRow(row: any): VoiceMessage {
    return {
      id: row.id,
      senderId: row.sender_id,
      recipientId: row.recipient_id,
      messageId: row.message_id,
      durationMs: row.duration_ms,
      fileSize: row.file_size,
      audioFormat: row.audio_format,
      encryptionKey: row.encryption_key,
      keyNonce: row.key_nonce,
      keyTag: row.key_tag,
      status: row.status,
      chunksTotal: row.chunks_total,
      chunksReceived: row.chunks_received,
      createdAt: row.created_at,
      completedAt: row.completed_at,
      expiresAt: row.expires_at
    };
  }
}

export class TrustRepository {
  async create(trust: Omit<TrustRelationship, 'id' | 'trustedAt'>): Promise<TrustRelationship> {
    if (!isDatabaseConfigured) {
      const key = `${trust.deviceId}:${trust.trustedDeviceFingerprint}`;
      const created: TrustRelationship = {
        id: uuidv4(),
        deviceId: trust.deviceId,
        trustedDeviceFingerprint: trust.trustedDeviceFingerprint,
        trustedDeviceName: trust.trustedDeviceName,
        trustedAt: new Date(),
        trustLevel: trust.trustLevel
      };
      memTrusts.set(key, created);
      return created;
    }

    const result = await query<TrustRelationship>(
      `INSERT INTO device_trust (device_id, trusted_device_fingerprint, trusted_device_name, trust_level)
       VALUES ($1, $2, $3, $4)
       RETURNING *`,
      [trust.deviceId, trust.trustedDeviceFingerprint, trust.trustedDeviceName, trust.trustLevel]
    );
    return this.mapRow(result.rows[0]);
  }

  async find(deviceId: string, trustedFingerprint: string): Promise<TrustRelationship | null> {
    if (!isDatabaseConfigured) {
      return memTrusts.get(`${deviceId}:${trustedFingerprint}`) ?? null;
    }

    const result = await query<TrustRelationship>(
      'SELECT * FROM device_trust WHERE device_id = $1 AND trusted_device_fingerprint = $2',
      [deviceId, trustedFingerprint]
    );
    return result.rows[0] ? this.mapRow(result.rows[0]) : null;
  }

  async getTrustedDevices(deviceId: string): Promise<TrustRelationship[]> {
    if (!isDatabaseConfigured) {
      return Array.from(memTrusts.values()).filter((t) => t.deviceId === deviceId);
    }

    const result = await query<TrustRelationship>(
      'SELECT * FROM device_trust WHERE device_id = $1',
      [deviceId]
    );
    return result.rows.map(this.mapRow);
  }

  async delete(deviceId: string, trustedFingerprint: string): Promise<void> {
    if (!isDatabaseConfigured) {
      memTrusts.delete(`${deviceId}:${trustedFingerprint}`);
      return;
    }

    await query(
      'DELETE FROM device_trust WHERE device_id = $1 AND trusted_device_fingerprint = $2',
      [deviceId, trustedFingerprint]
    );
  }

  private mapRow(row: any): TrustRelationship {
    return {
      id: row.id,
      deviceId: row.device_id,
      trustedDeviceFingerprint: row.trusted_device_fingerprint,
      trustedDeviceName: row.trusted_device_name,
      trustedAt: row.trusted_at,
      trustLevel: row.trust_level
    };
  }
}

export class OfflineQueueRepository {
  async enqueue(recipientId: string, messageId: string): Promise<void> {
    if (!isDatabaseConfigured) {
      const queue = memOfflineQueue.get(recipientId) ?? [];
      if (!queue.includes(messageId)) queue.push(messageId);
      memOfflineQueue.set(recipientId, queue);
      return;
    }

    await query(
      `INSERT INTO offline_queue (recipient_id, message_id)
       VALUES ($1, $2)
       ON CONFLICT (recipient_id, message_id) DO NOTHING`,
      [recipientId, messageId]
    );
  }

  async dequeue(recipientId: string, limit = 50): Promise<string[]> {
    if (!isDatabaseConfigured) {
      const queue = memOfflineQueue.get(recipientId) ?? [];
      return queue.slice(0, limit);
    }

    const result = await query<{ message_id: string }>(
      `SELECT message_id FROM offline_queue
       WHERE recipient_id = $1
       ORDER BY queued_at ASC
       LIMIT $2`,
      [recipientId, limit]
    );
    return result.rows.map((r: { message_id: string }) => r.message_id);
  }

  async remove(recipientId: string, messageId: string): Promise<void> {
    if (!isDatabaseConfigured) {
      const queue = memOfflineQueue.get(recipientId) ?? [];
      memOfflineQueue.set(recipientId, queue.filter((id) => id !== messageId));
      return;
    }

    await query(
      'DELETE FROM offline_queue WHERE recipient_id = $1 AND message_id = $2',
      [recipientId, messageId]
    );
  }

  async getPendingCount(recipientId: string): Promise<number> {
    if (!isDatabaseConfigured) {
      return (memOfflineQueue.get(recipientId) ?? []).length;
    }

    const result = await query<{ count: string }>(
      'SELECT COUNT(*) as count FROM offline_queue WHERE recipient_id = $1',
      [recipientId]
    );
    return parseInt(result.rows[0]?.count || '0', 10);
  }
}

export class AuditRepository {
  async log(eventType: string, deviceId: string | null, details: Record<string, any>, ipAddress?: string): Promise<void> {
    if (!isDatabaseConfigured) {
      return;
    }

    await query(
      `INSERT INTO audit_log (event_type, device_id, details, ip_address)
       VALUES ($1, $2, $3, $4)`,
      [eventType, deviceId, JSON.stringify(details), ipAddress]
    );
  }
}