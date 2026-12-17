import WebSocket, { WebSocketServer } from 'ws';
import http from 'http';
import fs from 'fs';
import path from 'path';
import dotenv from 'dotenv';
import winston from 'winston';
import { v4 as uuidv4 } from 'uuid';
import crypto from 'crypto';

import { query, closePool, isDatabaseConfigured } from './database/pool.js';
import {
  DeviceRepository,
  SessionRepository,
  MessageRepository,
  FileTransferRepository,
  VoiceMessageRepository,
  TrustRepository,
  OfflineQueueRepository,
  AuditRepository
} from './database/repositories.js';

dotenv.config();

const PORT = parseInt(process.env.PORT || '3000', 10);
const HEARTBEAT_INTERVAL = parseInt(process.env.WS_HEARTBEAT_INTERVAL || '30000', 10);
const MAX_MESSAGE_SIZE = parseInt(process.env.WS_MAX_MESSAGE_SIZE || '1048576', 10);
const PACKAGE_DIR = path.join(__dirname, '..', 'packages');
const INSTALLER_SCRIPT = path.join(__dirname, '..', 'scripts', 'Install-HSMessenger.ps1');

// Logger
const logger = winston.createLogger({
  level: process.env.LOG_LEVEL || 'info',
  format: winston.format.combine(
    winston.format.timestamp(),
    winston.format.json()
  ),
  transports: [
    new winston.transports.Console()
  ]
});

// Repositories
const deviceRepo = new DeviceRepository();
const sessionRepo = new SessionRepository();
const messageRepo = new MessageRepository();
const fileTransferRepo = new FileTransferRepository();
const voiceMessageRepo = new VoiceMessageRepository();
const trustRepo = new TrustRepository();
const offlineQueueRepo = new OfflineQueueRepository();
const auditRepo = new AuditRepository();

// Connection tracking
const connections = new Map<string, {
  ws: WebSocket;
  deviceId: string;
  fingerprint: string;
  lastPing: number;
}>();

// Ensure package directory exists
if (!fs.existsSync(PACKAGE_DIR)) {
  fs.mkdirSync(PACKAGE_DIR, { recursive: true });
}

// Release info file
const RELEASE_INFO_FILE = path.join(PACKAGE_DIR, 'release-info.json');

// HTTP server with API endpoints
const server = http.createServer(async (req, res) => {
  // CORS headers
  res.setHeader('Access-Control-Allow-Origin', '*');
  res.setHeader('Access-Control-Allow-Methods', 'GET, POST, OPTIONS');
  res.setHeader('Access-Control-Allow-Headers', 'Content-Type, Authorization');

  if (req.method === 'OPTIONS') {
    res.writeHead(204);
    res.end();
    return;
  }

  const url = new URL(req.url || '', `http://localhost:${PORT}`);

  try {
    // Root status
    if (url.pathname === '/') {
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({
        service: 'HS Messenger Render Backend',
        status: 'ok',
        connections: connections.size,
        timestamp: new Date().toISOString(),
        version: process.env.APP_VERSION || '1.0.0',
        endpoints: ['/health', '/api/version', '/api/releases/latest', '/install.ps1']
      }));
      return;
    }

    // Health check
    if (url.pathname === '/health') {
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({
        status: 'ok',
        connections: connections.size,
        timestamp: new Date().toISOString(),
        version: process.env.APP_VERSION || '1.0.0'
      }));
      return;
    }

    // Installer script
    if (url.pathname === '/install.ps1') {
      if (fs.existsSync(INSTALLER_SCRIPT)) {
        const content = fs.readFileSync(INSTALLER_SCRIPT, 'utf-8');
        res.writeHead(200, {
          'Content-Type': 'application/x-powershell',
          'Content-Disposition': 'inline; filename="Install-HSMessenger.ps1"'
        });
        res.end(content);
      } else {
        res.writeHead(404);
        res.end('Installer script not found');
      }
      return;
    }

    // Release info API
    if (url.pathname === '/api/releases/latest') {
      const releaseInfo = getReleaseInfo();
      if (releaseInfo) {
        res.writeHead(200, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify(releaseInfo));
      } else {
        res.writeHead(404, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ error: 'No release available' }));
      }
      return;
    }

    // Package download
    if (url.pathname === '/api/releases/download') {
      const releaseInfo = getReleaseInfo();
      if (releaseInfo && fs.existsSync(releaseInfo.localPath)) {
        const fileStream = fs.createReadStream(releaseInfo.localPath);
        res.writeHead(200, {
          'Content-Type': 'application/zip',
          'Content-Disposition': `attachment; filename="HSMessenger-${releaseInfo.version}.zip"`,
          'Content-Length': releaseInfo.sizeBytes
        });
        fileStream.pipe(res);
      } else {
        res.writeHead(404);
        res.end('Package not found');
      }
      return;
    }

    // Package upload (for CI/CD) - requires secret token
    if (url.pathname === '/api/releases/upload' && req.method === 'POST') {
      const authHeader = req.headers.authorization;
      const expectedToken = process.env.RELEASE_UPLOAD_TOKEN;

      if (!expectedToken || authHeader !== `Bearer ${expectedToken}`) {
        res.writeHead(401, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ error: 'Unauthorized' }));
        return;
      }

      await handlePackageUpload(req, res);
      return;
    }

    // Version info
    if (url.pathname === '/api/version') {
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({
        version: process.env.APP_VERSION || '1.0.0',
        apiVersion: '1',
        timestamp: new Date().toISOString()
      }));
      return;
    }

    // 404 for unknown routes
    res.writeHead(404, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({ error: 'Not found' }));
  } catch (error) {
    logger.error('HTTP request error', { error: (error as Error).message, url: req.url });
    res.writeHead(500, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({ error: 'Internal server error' }));
  }
});

function getReleaseInfo() {
  if (fs.existsSync(RELEASE_INFO_FILE)) {
    try {
      const content = fs.readFileSync(RELEASE_INFO_FILE, 'utf-8');
      return JSON.parse(content);
    } catch {
      return null;
    }
  }
  return null;
}

async function handlePackageUpload(req: http.IncomingMessage, res: http.ServerResponse) {
  const chunks: Buffer[] = [];
  for await (const chunk of req) {
    chunks.push(chunk);
  }
  const body = Buffer.concat(chunks);

  // Parse multipart form data (simplified - in production use a proper parser)
  const contentType = req.headers['content-type'] || '';
  const boundaryMatch = contentType.match(/boundary=(.+)$/);
  if (!boundaryMatch) {
    res.writeHead(400, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({ error: 'Missing boundary' }));
    return;
  }

  const boundary = boundaryMatch[1];
  const parts = body.toString('binary').split(`--${boundary}`);

  let version = '';
  let sha256 = '';
  let packageBuffer: Buffer | null = null;

  for (const part of parts) {
    if (part.includes('name="version"')) {
      version = part.split('\r\n\r\n')[1]?.split('\r\n')[0]?.trim() || '';
    } else if (part.includes('name="sha256"')) {
      sha256 = part.split('\r\n\r\n')[1]?.split('\r\n')[0]?.trim() || '';
    } else if (part.includes('name="package"')) {
      const contentStart = part.indexOf('\r\n\r\n') + 4;
      const contentEnd = part.lastIndexOf('\r\n');
      if (contentStart > 3 && contentEnd > contentStart) {
        const base64Content = part.substring(contentStart, contentEnd).trim();
        packageBuffer = Buffer.from(base64Content, 'base64');
      }
    }
  }

  if (!version || !sha256 || !packageBuffer) {
    res.writeHead(400, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({ error: 'Missing required fields' }));
    return;
  }

  // Verify checksum
  const actualSha256 = crypto.createHash('sha256').update(packageBuffer).digest('hex');
  if (actualSha256 !== sha256) {
    res.writeHead(400, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({ error: 'Checksum mismatch' }));
    return;
  }

  // Save package
  const fileName = `HSMessenger-${version}.zip`;
  const filePath = path.join(PACKAGE_DIR, fileName);
  fs.writeFileSync(filePath, packageBuffer);

  // Update release info
  const releaseInfo = {
    version,
    sha256,
    sizeBytes: packageBuffer.length,
    downloadUrl: `/api/releases/download`,
    localPath: filePath,
    uploadedAt: new Date().toISOString()
  };
  fs.writeFileSync(RELEASE_INFO_FILE, JSON.stringify(releaseInfo, null, 2));

  logger.info('Package uploaded', { version, size: packageBuffer.length });

  res.writeHead(200, { 'Content-Type': 'application/json' });
  res.end(JSON.stringify({ success: true, version, downloadUrl: releaseInfo.downloadUrl }));
}

// WebSocket server
const wss = new WebSocketServer({ server, maxPayload: MAX_MESSAGE_SIZE });

wss.on('connection', async (ws, req) => {
  const connectionId = uuidv4();
  const ip = req.socket.remoteAddress || 'unknown';

  logger.info('New WebSocket connection', { connectionId, ip });

  ws.on('message', async (data: WebSocket.RawData, isBinary: boolean) => {
    try {
      const buffer = Buffer.isBuffer(data)
        ? data
        : Buffer.concat(Array.isArray(data) ? data : [Buffer.from(data)]);
      await handleMessage(connectionId, ws, buffer, isBinary);
    } catch (error) {
      logger.error('Message handling error', { connectionId, error: (error as Error).message });
      sendError(ws, 'INTERNAL_ERROR', 'Failed to process message');
    }
  });

  ws.on('close', async (code, reason) => {
    logger.info('WebSocket closed', { connectionId, code, reason: reason.toString() });
    await handleDisconnect(connectionId);
  });

  ws.on('error', (error) => {
    logger.error('WebSocket error', { connectionId, error: error.message });
  });

  // Send welcome message
  send(ws, { type: 'welcome', connectionId, serverTime: Date.now() });
});

// Start heartbeat
setInterval(() => {
  const now = Date.now();
  for (const [connectionId, conn] of connections) {
    if (now - conn.lastPing > HEARTBEAT_INTERVAL * 2) {
      logger.warn('Connection timeout', { connectionId });
      conn.ws.terminate();
      handleDisconnect(connectionId);
    } else if (conn.ws.readyState === WebSocket.OPEN) {
      conn.ws.ping();
    }
  }
}, HEARTBEAT_INTERVAL);

async function handleMessage(connectionId: string, ws: WebSocket, data: Buffer, isBinary: boolean) {
  const conn = connections.get(connectionId);
  let message: any;

  try {
    if (isBinary) {
      // Binary protocol frame - forward as-is for relay
      message = { type: 'binary', data: data.toString('base64') };
    } else {
      message = JSON.parse(data.toString());
    }
  } catch {
    sendError(ws, 'INVALID_MESSAGE', 'Invalid message format');
    return;
  }

  switch (message.type) {
    case 'register':
      await handleRegister(connectionId, ws, message);
      break;

    case 'hello':
      await handleHello(connectionId, ws, message);
      break;

    case 'key_exchange':
      await handleKeyExchange(connectionId, ws, message);
      break;

    case 'message':
      await handleRelayMessage(connectionId, ws, message);
      break;

    case 'message_ack':
      await handleMessageAck(connectionId, ws, message);
      break;

    case 'file_offer':
      await handleFileOffer(connectionId, ws, message);
      break;

    case 'file_chunk':
      await handleFileChunk(connectionId, ws, message);
      break;

    case 'voice_offer':
      await handleVoiceOffer(connectionId, ws, message);
      break;

    case 'voice_chunk':
      await handleVoiceChunk(connectionId, ws, message);
      break;

    case 'trust_request':
      await handleTrustRequest(connectionId, ws, message);
      break;

    case 'trust_response':
      await handleTrustResponse(connectionId, ws, message);
      break;

    case 'sync':
      await handleSync(connectionId, ws, message);
      break;

    case 'ping':
      send(ws, { type: 'pong', sequence: message.sequence, serverTime: Date.now() });
      if (conn) conn.lastPing = Date.now();
      break;

    default:
      sendError(ws, 'UNKNOWN_MESSAGE_TYPE', `Unknown message type: ${message.type}`);
  }
}

async function handleRegister(connectionId: string, ws: WebSocket, message: any) {
  const { fingerprint, displayName, deviceType, permanentPublicKey, isTemporary } = message;

  if (!fingerprint || !displayName || !permanentPublicKey) {
    sendError(ws, 'INVALID_REGISTRATION', 'Missing required fields');
    return;
  }

  let device = await deviceRepo.findByFingerprint(fingerprint);

  if (!device) {
    device = await deviceRepo.create({
      fingerprint,
      displayName,
      deviceType: deviceType || 'Unknown',
      permanentPublicKey: Buffer.from(permanentPublicKey, 'base64'),
      isTemporary: isTemporary || false
    });
    await auditRepo.log('device_registered', device.id, { fingerprint, displayName });
  } else {
    await deviceRepo.updateLastSeen(fingerprint);
  }

  // Create session
  const session = await sessionRepo.create({
    deviceId: device.id,
    connectionId,
    transportType: 'websocket',
    metadata: {}
  });

  // Track connection
  connections.set(connectionId, {
    ws,
    deviceId: device.id,
    fingerprint,
    lastPing: Date.now()
  });

  // Send queued messages
  await deliverQueuedMessages(device.id, ws);

  send(ws, {
    type: 'registered',
    deviceId: device.id,
    fingerprint: device.fingerprint,
    serverTime: Date.now()
  });

  logger.info('Device registered', { connectionId, fingerprint, deviceId: device.id });
}

async function handleHello(connectionId: string, ws: WebSocket, message: any) {
  const conn = connections.get(connectionId);
  if (!conn) {
    sendError(ws, 'NOT_REGISTERED', 'Device not registered');
    return;
  }

  const { targetFingerprint, sessionPublicKey } = message;
  if (!targetFingerprint) {
    sendError(ws, 'INVALID_HELLO', 'Missing target fingerprint');
    return;
  }

  const targetDevice = await deviceRepo.findByFingerprint(targetFingerprint);
  if (!targetDevice) {
    sendError(ws, 'DEVICE_NOT_FOUND', 'Target device not found');
    return;
  }

  // Check trust
  const trust = await trustRepo.find(conn.deviceId, targetFingerprint);
  const isTrusted = trust !== null;

  // Forward hello to target if online
  const targetConn = findConnectionByFingerprint(targetFingerprint);
  if (targetConn) {
    send(targetConn.ws, {
      type: 'hello',
      fromFingerprint: conn.fingerprint,
      fromDeviceId: conn.deviceId,
      sessionPublicKey,
      requiresTrust: !isTrusted
    });
  }

  send(ws, {
    type: 'hello_ack',
    targetFingerprint,
    requiresTrust: !isTrusted,
    targetOnline: !!targetConn
  });
}

async function handleKeyExchange(connectionId: string, ws: WebSocket, message: any) {
  const conn = connections.get(connectionId);
  if (!conn) return;

  const { targetFingerprint, ephemeralPublicKey, signature } = message;

  // Forward to target
  const targetConn = findConnectionByFingerprint(targetFingerprint);
  if (targetConn) {
    send(targetConn.ws, {
      type: 'key_exchange',
      fromFingerprint: conn.fingerprint,
      ephemeralPublicKey,
      signature
    });
  }
}

async function handleRelayMessage(connectionId: string, ws: WebSocket, message: any) {
  const conn = connections.get(connectionId);
  if (!conn) {
    sendError(ws, 'NOT_REGISTERED', 'Device not registered');
    return;
  }

  const { recipientFingerprint, messageId, messageType, encryptedPayload, payloadNonce, payloadTag, associatedData } = message;

  if (!recipientFingerprint || !messageId) {
    sendError(ws, 'INVALID_MESSAGE', 'Missing required fields');
    return;
  }

  const recipient = await deviceRepo.findByFingerprint(recipientFingerprint);
  if (!recipient) {
    sendError(ws, 'RECIPIENT_NOT_FOUND', 'Recipient device not found');
    return;
  }

  // Store message
  const expiresAt = new Date(Date.now() + 7 * 24 * 60 * 60 * 1000); // 7 days
  const storedMessage = await messageRepo.create({
    senderId: conn.deviceId,
    recipientId: recipient.id,
    messageId,
    messageType: messageType || 'text',
    encryptedPayload: Buffer.from(encryptedPayload, 'base64'),
    payloadNonce: Buffer.from(payloadNonce, 'base64'),
    payloadTag: Buffer.from(payloadTag, 'base64'),
    associatedData: associatedData ? Buffer.from(associatedData, 'base64') : null,
    status: 'pending',
    expiresAt
  });

  // Try to deliver
  const targetConn = findConnectionByFingerprint(recipientFingerprint);
  if (targetConn) {
    send(targetConn.ws, {
      type: 'message',
      messageId: storedMessage.id,
      clientMessageId: messageId,
      fromFingerprint: conn.fingerprint,
      messageType: messageType || 'text',
      encryptedPayload,
      payloadNonce,
      payloadTag,
      associatedData
    });

    await messageRepo.updateStatus(storedMessage.id, 'sent');
  } else {
    // Queue for offline delivery
    await offlineQueueRepo.enqueue(recipient.id, storedMessage.id);
  }

  // Acknowledge to sender
  send(ws, {
    type: 'message_ack',
    clientMessageId: messageId,
    serverMessageId: storedMessage.id,
    status: targetConn ? 'sent' : 'queued'
  });
}

async function handleMessageAck(connectionId: string, ws: WebSocket, message: any) {
  const { serverMessageId, status } = message;

  if (serverMessageId) {
    await messageRepo.updateStatus(serverMessageId, status);

    if (status === 'delivered') {
      // Remove from offline queue
      const conn = connections.get(connectionId);
      if (conn) {
        await offlineQueueRepo.remove(conn.deviceId, serverMessageId);
      }
    }
  }
}

async function handleFileOffer(connectionId: string, ws: WebSocket, message: any) {
  const conn = connections.get(connectionId);
  if (!conn) return;

  const { recipientFingerprint, transferId, fileName, fileSize, mimeType, fileHash, encryptionKey, keyNonce, keyTag } = message;

  const recipient = await deviceRepo.findByFingerprint(recipientFingerprint);
  if (!recipient) {
    sendError(ws, 'RECIPIENT_NOT_FOUND', 'Recipient not found');
    return;
  }

  const expiresAt = new Date(Date.now() + 24 * 60 * 60 * 1000); // 24 hours
  await fileTransferRepo.create({
    senderId: conn.deviceId,
    recipientId: recipient.id,
    transferId,
    fileName,
    fileSize,
    mimeType,
    fileHash,
    encryptionKey: Buffer.from(encryptionKey, 'base64'),
    keyNonce: Buffer.from(keyNonce, 'base64'),
    keyTag: Buffer.from(keyTag, 'base64'),
    status: 'pending',
    chunksTotal: 0,
    chunksReceived: 0,
    expiresAt
  });

  const targetConn = findConnectionByFingerprint(recipientFingerprint);
  if (targetConn) {
    send(targetConn.ws, {
      type: 'file_offer',
      transferId,
      fromFingerprint: conn.fingerprint,
      fileName,
      fileSize,
      mimeType,
      fileHash,
      encryptionKey,
      keyNonce,
      keyTag
    });
  }

  send(ws, { type: 'file_offer_ack', transferId, status: targetConn ? 'sent' : 'queued' });
}

async function handleFileChunk(connectionId: string, ws: WebSocket, message: any) {
  const conn = connections.get(connectionId);
  if (!conn) return;

  const { recipientFingerprint, transferId, chunkIndex, chunkData, chunkNonce, chunkTag } = message;

  const recipient = await deviceRepo.findByFingerprint(recipientFingerprint);
  if (!recipient) return;

  if (isDatabaseConfigured) {
    // Store chunk
    await query(
      `INSERT INTO file_chunks (transfer_id, chunk_index, chunk_data, chunk_nonce, chunk_tag)
       VALUES (
         (SELECT id FROM file_transfers WHERE transfer_id = $1 AND recipient_id = $2),
         $3, $4, $5, $6
       )
       ON CONFLICT (transfer_id, chunk_index) DO UPDATE SET
         chunk_data = EXCLUDED.chunk_data,
         chunk_nonce = EXCLUDED.chunk_nonce,
         chunk_tag = EXCLUDED.chunk_tag`,
      [transferId, recipient.id, chunkIndex, Buffer.from(chunkData, 'base64'), Buffer.from(chunkNonce, 'base64'), Buffer.from(chunkTag, 'base64')]
    );
  }

  // Update progress
  await fileTransferRepo.updateProgress(transferId, chunkIndex + 1);

  // Forward to recipient
  const targetConn = findConnectionByFingerprint(recipientFingerprint);
  if (targetConn) {
    send(targetConn.ws, {
      type: 'file_chunk',
      transferId,
      chunkIndex,
      chunkData,
      chunkNonce,
      chunkTag
    });
  }

  send(ws, { type: 'file_chunk_ack', transferId, chunkIndex });
}

async function handleVoiceOffer(connectionId: string, ws: WebSocket, message: any) {
  const conn = connections.get(connectionId);
  if (!conn) return;

  const { recipientFingerprint, messageId, durationMs, fileSize, audioFormat, encryptionKey, keyNonce, keyTag } = message;

  const recipient = await deviceRepo.findByFingerprint(recipientFingerprint);
  if (!recipient) {
    sendError(ws, 'RECIPIENT_NOT_FOUND', 'Recipient not found');
    return;
  }

  const expiresAt = new Date(Date.now() + 24 * 60 * 60 * 1000);
  await voiceMessageRepo.create({
    senderId: conn.deviceId,
    recipientId: recipient.id,
    messageId,
    durationMs,
    fileSize,
    audioFormat: audioFormat || 'opus',
    encryptionKey: Buffer.from(encryptionKey, 'base64'),
    keyNonce: Buffer.from(keyNonce, 'base64'),
    keyTag: Buffer.from(keyTag, 'base64'),
    status: 'pending',
    chunksTotal: 0,
    chunksReceived: 0,
    expiresAt
  });

  const targetConn = findConnectionByFingerprint(recipientFingerprint);
  if (targetConn) {
    send(targetConn.ws, {
      type: 'voice_offer',
      messageId,
      fromFingerprint: conn.fingerprint,
      durationMs,
      fileSize,
      audioFormat: audioFormat || 'opus',
      encryptionKey,
      keyNonce,
      keyTag
    });
  }

  send(ws, { type: 'voice_offer_ack', messageId, status: targetConn ? 'sent' : 'queued' });
}

async function handleVoiceChunk(connectionId: string, ws: WebSocket, message: any) {
  const conn = connections.get(connectionId);
  if (!conn) return;

  const { recipientFingerprint, messageId, chunkIndex, chunkData, chunkNonce, chunkTag } = message;

  const recipient = await deviceRepo.findByFingerprint(recipientFingerprint);
  if (!recipient) return;

  if (isDatabaseConfigured) {
    await query(
      `INSERT INTO voice_chunks (voice_message_id, chunk_index, chunk_data, chunk_nonce, chunk_tag)
       VALUES (
         (SELECT id FROM voice_messages WHERE message_id = $1 AND recipient_id = $2),
         $3, $4, $5, $6
       )
       ON CONFLICT (voice_message_id, chunk_index) DO UPDATE SET
         chunk_data = EXCLUDED.chunk_data,
         chunk_nonce = EXCLUDED.chunk_nonce,
         chunk_tag = EXCLUDED.chunk_tag`,
      [messageId, recipient.id, chunkIndex, Buffer.from(chunkData, 'base64'), Buffer.from(chunkNonce, 'base64'), Buffer.from(chunkTag, 'base64')]
    );
  }

  await voiceMessageRepo.updateProgress(messageId, chunkIndex + 1);

  const targetConn = findConnectionByFingerprint(recipientFingerprint);
  if (targetConn) {
    send(targetConn.ws, {
      type: 'voice_chunk',
      messageId,
      chunkIndex,
      chunkData,
      chunkNonce,
      chunkTag
    });
  }

  send(ws, { type: 'voice_chunk_ack', messageId, chunkIndex });
}

async function handleTrustRequest(connectionId: string, ws: WebSocket, message: any) {
  const conn = connections.get(connectionId);
  if (!conn) return;

  const { targetFingerprint, requesterName, requesterPublicKey, message: trustMessage } = message;

  const targetDevice = await deviceRepo.findByFingerprint(targetFingerprint);
  if (!targetDevice) {
    sendError(ws, 'DEVICE_NOT_FOUND', 'Target device not found');
    return;
  }

  const targetConn = findConnectionByFingerprint(targetFingerprint);
  if (targetConn) {
    send(targetConn.ws, {
      type: 'trust_request',
      fromFingerprint: conn.fingerprint,
      requesterName,
      requesterPublicKey,
      message: trustMessage
    });
  }

  send(ws, { type: 'trust_request_sent', targetFingerprint });
}

async function handleTrustResponse(connectionId: string, ws: WebSocket, message: any) {
  const conn = connections.get(connectionId);
  if (!conn) return;

  const { targetFingerprint, decision, publicKey } = message;

  if (decision === 'accepted') {
    await trustRepo.create({
      deviceId: conn.deviceId,
      trustedDeviceFingerprint: targetFingerprint,
      trustedDeviceName: targetFingerprint, // Will be updated
      trustLevel: 'full'
    });

    // Also create reverse trust
    const targetDevice = await deviceRepo.findByFingerprint(targetFingerprint);
    if (targetDevice) {
      await trustRepo.create({
        deviceId: targetDevice.id,
        trustedDeviceFingerprint: conn.fingerprint,
        trustedDeviceName: conn.fingerprint,
        trustLevel: 'full'
      });
    }
  }

  const targetConn = findConnectionByFingerprint(targetFingerprint);
  if (targetConn) {
    send(targetConn.ws, {
      type: 'trust_response',
      fromFingerprint: conn.fingerprint,
      decision,
      publicKey
    });
  }
}

async function handleSync(connectionId: string, ws: WebSocket, message: any) {
  const conn = connections.get(connectionId);
  if (!conn) return;

  const { lastMessageId } = message;

  // Get undelivered messages
  const messages = await messageRepo.getUndeliveredForRecipient(conn.deviceId, 100);

  for (const msg of messages) {
    send(ws, {
      type: 'message',
      messageId: msg.id,
      clientMessageId: msg.messageId,
      fromFingerprint: (await deviceRepo.findById(msg.senderId))?.fingerprint,
      messageType: msg.messageType,
      encryptedPayload: msg.encryptedPayload.toString('base64'),
      payloadNonce: msg.payloadNonce.toString('base64'),
      payloadTag: msg.payloadTag.toString('base64'),
      associatedData: msg.associatedData?.toString('base64')
    });
  }

  send(ws, { type: 'sync_complete', count: messages.length });
}

async function deliverQueuedMessages(deviceId: string, ws: WebSocket) {
  const messageIds = await offlineQueueRepo.dequeue(deviceId, 50);

  for (const msgId of messageIds) {
    const msg = await messageRepo.findById(msgId);
    if (msg) {
      const sender = await deviceRepo.findById(msg.senderId);
      send(ws, {
        type: 'message',
        messageId: msg.id,
        clientMessageId: msg.messageId,
        fromFingerprint: sender?.fingerprint,
        messageType: msg.messageType,
        encryptedPayload: msg.encryptedPayload.toString('base64'),
        payloadNonce: msg.payloadNonce.toString('base64'),
        payloadTag: msg.payloadTag.toString('base64'),
        associatedData: msg.associatedData?.toString('base64')
      });
      await messageRepo.updateStatus(msg.id, 'sent');
    }
  }
}

async function handleDisconnect(connectionId: string) {
  const conn = connections.get(connectionId);
  if (conn) {
    await sessionRepo.delete(connectionId);
    await deviceRepo.setOnline(conn.fingerprint, false);
    connections.delete(connectionId);
  }
}

function findConnectionByFingerprint(fingerprint: string): { ws: WebSocket; deviceId: string } | null {
  for (const [_, conn] of connections) {
    if (conn.fingerprint === fingerprint && conn.ws.readyState === WebSocket.OPEN) {
      return { ws: conn.ws, deviceId: conn.deviceId };
    }
  }
  return null;
}

function send(ws: WebSocket, message: any) {
  if (ws.readyState === WebSocket.OPEN) {
    ws.send(JSON.stringify(message));
  }
}

function sendError(ws: WebSocket, code: string, message: string) {
  send(ws, { type: 'error', code, message });
}

// Graceful shutdown
async function shutdown() {
  logger.info('Shutting down...');

  for (const [connectionId, conn] of connections) {
    conn.ws.close(1001, 'Server shutting down');
  }

  await closePool();
  server.close();
  process.exit(0);
}

process.on('SIGTERM', shutdown);
process.on('SIGINT', shutdown);

// Start server
server.listen(PORT, '0.0.0.0', () => {
  logger.info(`HS Messenger Render Backend started on 0.0.0.0:${PORT}`);
  logger.info(`HTTP API available at http://0.0.0.0:${PORT}`);
  logger.info(`WebSocket available at ws://0.0.0.0:${PORT}`);
});

// Run cleanup periodically
setInterval(async () => {
  if (!isDatabaseConfigured) return;
  try {
    await query('SELECT clean_expired_data()');
  } catch (error) {
    logger.error('Cleanup error', { error: (error as Error).message });
  }
}, 60 * 60 * 1000); // Every hour