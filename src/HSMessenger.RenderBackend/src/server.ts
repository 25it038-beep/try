import WebSocket, { WebSocketServer } from 'ws';
import http from 'http';
import fs from 'fs';
import path from 'path';
import dotenv from 'dotenv';
import winston from 'winston';
import { v4 as uuidv4 } from 'uuid';
import crypto from 'crypto';

import AdmZip from 'adm-zip';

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
const PACKAGE_DIR = path.resolve(process.env.PACKAGE_DIR || path.join(__dirname, '..', 'packages'));
const INSTALLER_SCRIPT = resolveAssetPath(
  path.join(__dirname, '..', 'scripts', 'Install-HSMessenger.ps1'),
  path.join(__dirname, '..', '..', '..', 'scripts', 'hs-command', 'Install-HSMessenger.ps1')
);
const HS_MODULE_SCRIPT = resolveAssetPath(
  path.join(__dirname, '..', 'scripts', 'hs.psm1'),
  path.join(__dirname, '..', '..', '..', 'scripts', 'hs-command', 'hs.psm1')
);
const HS_MANIFEST_FILE = resolveAssetPath(
  path.join(__dirname, '..', 'scripts', 'HSMessenger.psd1'),
  path.join(__dirname, '..', '..', '..', 'scripts', 'hs-command', 'HSMessenger.psd1')
);

function resolveAssetPath(primary: string, fallback: string): string {
  return fs.existsSync(primary) ? primary : fallback;
}

function computeFileSha256(filePath: string): string | null {
  if (!fs.existsSync(filePath)) return null;
  const data = fs.readFileSync(filePath);
  return crypto.createHash('sha256').update(data).digest('hex').toLowerCase();
}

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

  const hostHeader = req.headers.host || `localhost:${PORT}`;
  const url = new URL(req.url || '/', `http://${hostHeader}`);

  try {
    // Root status
    if (url.pathname === '/') {
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({
        service: 'HS Messenger Render Backend',
        organization: 'HS AI Solutions',
        status: 'ok',
        connections: connections.size,
        timestamp: new Date().toISOString(),
        version: process.env.APP_VERSION || '1.0.0',
        endpoints: ['/health', '/api/version', '/api/releases/latest', '/install.ps1', '/hs.psm1', '/HSMessenger.psd1']
      }));
      return;
    }

    // Health check
    if (url.pathname === '/health' || url.pathname === '/api/health') {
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
          'Content-Type': 'application/x-powershell; charset=utf-8',
          'Content-Disposition': 'inline; filename="Install-HSMessenger.ps1"',
          'Cache-Control': 'no-cache'
        });
        res.end(content);
      } else {
        res.writeHead(404);
        res.end('Installer script not found');
      }
      return;
    }

    // Persistent hs PowerShell module
    if (url.pathname === '/hs.psm1') {
      if (fs.existsSync(HS_MODULE_SCRIPT)) {
        const content = fs.readFileSync(HS_MODULE_SCRIPT, 'utf-8');
        res.writeHead(200, {
          'Content-Type': 'application/x-powershell; charset=utf-8',
          'Content-Disposition': 'inline; filename="hs.psm1"',
          'Cache-Control': 'no-cache'
        });
        res.end(content);
      } else {
        res.writeHead(404);
        res.end('PowerShell module not found');
      }
      return;
    }

    // PowerShell module manifest
    if (url.pathname === '/HSMessenger.psd1') {
      if (fs.existsSync(HS_MANIFEST_FILE)) {
        const content = fs.readFileSync(HS_MANIFEST_FILE, 'utf-8');
        res.writeHead(200, {
          'Content-Type': 'application/x-powershell; charset=utf-8',
          'Content-Disposition': 'inline; filename="HSMessenger.psd1"',
          'Cache-Control': 'no-cache'
        });
        res.end(content);
      } else {
        res.writeHead(404);
        res.end('PowerShell module manifest not found');
      }
      return;
    }

    // Release info API
    if (url.pathname === '/api/releases/latest') {
      const releaseInfo = await getPublicReleaseInfo(req);
      if (releaseInfo) {
        res.writeHead(200, { 'Content-Type': 'application/json', 'Cache-Control': 'no-cache' });
        res.end(JSON.stringify(releaseInfo));
      } else {
        res.writeHead(404, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({
          error: 'No release available',
          message: 'No Windows release package has been published or uploaded to the backend yet.'
        }));
      }
      return;
    }

    // Package download
    if (url.pathname === '/api/releases/download') {
      const releaseInfo = getLocalReleaseInfo();
      if (releaseInfo && releaseInfo.localPath && fs.existsSync(releaseInfo.localPath)) {
        const fileStream = fs.createReadStream(releaseInfo.localPath);
        res.writeHead(200, {
          'Content-Type': 'application/zip',
          'Content-Disposition': `attachment; filename="HSMessenger-${releaseInfo.version}.zip"`,
          'Content-Length': releaseInfo.sizeBytes,
          'X-Checksum-SHA256': releaseInfo.sha256
        });
        fileStream.pipe(res);
      } else {
        res.writeHead(404, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ error: 'Package not found' }));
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

interface StoredReleaseInfo {
  version: string;
  sha256: string;
  sizeBytes: number;
  downloadUrl: string;
  localPath?: string;
  uploadedAt: string;
  signature?: string;
  signatureAlgorithm?: string;
  moduleFiles?: {
    'hs.psm1'?: string;
    'HSMessenger.psd1'?: string;
  };
}

let cachedGithubRelease: { fetchedAt: number; info: StoredReleaseInfo | null } | null = null;

function getPublicBaseUrl(req: http.IncomingMessage): string {
  if (process.env.RENDER_EXTERNAL_URL) {
    return process.env.RENDER_EXTERNAL_URL.replace(/\/+$/, '');
  }
  const host = req.headers.host;
  if (host) {
    const isLoopback = host.startsWith('localhost') || host.startsWith('127.0.0.1');
    const proto = (req.headers['x-forwarded-proto'] as string)?.split(',')[0]?.trim() || (isLoopback ? 'http' : 'https');
    return `${proto}://${host}`;
  }
  return 'https://try-ea2y.onrender.com';
}

function getLocalReleaseInfo(): StoredReleaseInfo | null {
  if (fs.existsSync(RELEASE_INFO_FILE)) {
    try {
      const content = fs.readFileSync(RELEASE_INFO_FILE, 'utf-8');
      const parsed = JSON.parse(content) as StoredReleaseInfo;
      if (parsed.localPath && fs.existsSync(parsed.localPath)) {
        return parsed;
      }
    } catch {
      return null;
    }
  }
  return null;
}

async function getGithubReleaseInfo(): Promise<StoredReleaseInfo | null> {
  const now = Date.now();
  const cacheTtlMs = cachedGithubRelease?.info ? 5 * 60 * 1000 : 15 * 1000;
  if (cachedGithubRelease && now - cachedGithubRelease.fetchedAt < cacheTtlMs) {
    return cachedGithubRelease.info;
  }

  const repo = process.env.GITHUB_RELEASE_REPO || '25it038-beep/try';
  const apiHeaders: Record<string, string> = {
    'User-Agent': 'HS-Messenger-Backend/1.0',
    'Accept': 'application/vnd.github+json'
  };
  if (process.env.GITHUB_TOKEN) {
    apiHeaders['Authorization'] = `Bearer ${process.env.GITHUB_TOKEN}`;
  }

  try {
    const res = await fetch(`https://api.github.com/repos/${repo}/releases/latest`, { headers: apiHeaders });
    if (res.ok) {
      const release = (await res.json()) as {
        tag_name?: string;
        published_at?: string;
        assets?: Array<{ name: string; browser_download_url: string; size: number; digest?: string }>;
      };

      const assets = release.assets || [];
      const zipAsset = assets.find((a) => /^HSMessenger-.*\.zip$/i.test(a.name));
      if (zipAsset) {
        let sha256 = '';
        let signature: string | undefined;
        let signatureAlgorithm: string | undefined;
        let moduleFiles: StoredReleaseInfo['moduleFiles'];

        if (zipAsset.digest && zipAsset.digest.startsWith('sha256:')) {
          sha256 = zipAsset.digest.slice('sha256:'.length).toLowerCase();
        }

        const infoAsset = assets.find((a) => a.name === 'release-info.json');
        if (infoAsset) {
          const infoRes = await fetch(infoAsset.browser_download_url, {
            headers: { 'User-Agent': 'HS-Messenger-Backend/1.0' }
          });
          if (infoRes.ok) {
            const infoJson = (await infoRes.json()) as Partial<StoredReleaseInfo>;
            if (!sha256 && infoJson.sha256 && /^[a-f0-9]{64}$/i.test(infoJson.sha256)) {
              sha256 = infoJson.sha256.toLowerCase();
            }
            if (infoJson.signature) {
              signature = infoJson.signature;
              signatureAlgorithm = infoJson.signatureAlgorithm || 'RSA-SHA256';
            }
            if (infoJson.moduleFiles) {
              moduleFiles = infoJson.moduleFiles;
            }
          }
        }

        if (sha256 && /^[a-f0-9]{64}$/i.test(sha256)) {
          const version = (release.tag_name || '1.0.0').replace(/^v/i, '');
          const info: StoredReleaseInfo = {
            version,
            sha256,
            sizeBytes: zipAsset.size,
            downloadUrl: zipAsset.browser_download_url,
            uploadedAt: release.published_at || new Date().toISOString(),
            ...(moduleFiles ? { moduleFiles } : {}),
            ...(signature ? { signature, signatureAlgorithm } : {})
          };
          cachedGithubRelease = { fetchedAt: now, info };
          return info;
        }
      }
    }
  } catch (err) {
    logger.warn('GitHub API release lookup failed, trying direct CDN fallback', { error: (err as Error).message });
  }

  // Fallback to GitHub Releases CDN redirect (does not consume REST API rate limit)
  try {
    const infoRes = await fetch(`https://github.com/${repo}/releases/latest/download/release-info.json`, {
      headers: { 'User-Agent': 'HS-Messenger-Backend/1.0' }
    });
    if (infoRes.ok) {
      const infoJson = (await infoRes.json()) as Partial<StoredReleaseInfo>;
      const version = (infoJson.version || '').replace(/^v/i, '').trim();
      const sha256 = (infoJson.sha256 || '').toLowerCase().trim();
      const sizeBytes = Number(infoJson.sizeBytes || 0);
      if (version && /^[a-zA-Z0-9._-]+$/.test(version) && /^[a-f0-9]{64}$/.test(sha256) && sizeBytes > 0) {
        const info: StoredReleaseInfo = {
          version,
          sha256,
          sizeBytes,
          downloadUrl: `https://github.com/${repo}/releases/download/v${version}/HSMessenger-${version}.zip`,
          uploadedAt: infoJson.uploadedAt || new Date().toISOString(),
          ...(infoJson.moduleFiles ? { moduleFiles: infoJson.moduleFiles } : {}),
          ...(infoJson.signature ? { signature: infoJson.signature, signatureAlgorithm: infoJson.signatureAlgorithm || 'RSA-SHA256' } : {})
        };
        cachedGithubRelease = { fetchedAt: now, info };
        return info;
      }
    }
  } catch (err) {
    logger.warn('GitHub CDN release fallback failed', { error: (err as Error).message });
  }

  cachedGithubRelease = { fetchedAt: now, info: null };
  return null;
}

async function getPublicReleaseInfo(req: http.IncomingMessage) {
  const raw = getLocalReleaseInfo() || (await getGithubReleaseInfo());
  if (!raw || !raw.version || !raw.sha256 || !raw.sizeBytes) {
    return null;
  }

  const baseUrl = getPublicBaseUrl(req);
  const downloadUrl = raw.downloadUrl.startsWith('https://') || raw.downloadUrl.startsWith('http://')
    ? raw.downloadUrl
    : `${baseUrl}${raw.downloadUrl.startsWith('/') ? '' : '/'}${raw.downloadUrl}`;

  const moduleFiles: Record<string, string> = {};
  const psm1Sha = raw.moduleFiles?.['hs.psm1'] || computeFileSha256(HS_MODULE_SCRIPT);
  const psd1Sha = raw.moduleFiles?.['HSMessenger.psd1'] || computeFileSha256(HS_MANIFEST_FILE);
  if (psm1Sha) moduleFiles['hs.psm1'] = psm1Sha;
  if (psd1Sha) moduleFiles['HSMessenger.psd1'] = psd1Sha;

  const payload: Record<string, any> = {
    manifestVersion: 1,
    version: raw.version,
    downloadUrl,
    sha256: raw.sha256.toLowerCase(),
    sizeBytes: raw.sizeBytes,
    uploadedAt: raw.uploadedAt,
    moduleFiles
  };

  const privateKeyPem = process.env.RELEASE_SIGNING_PRIVATE_KEY;
  if (privateKeyPem) {
    try {
      const canonical = `v1:${payload.version}:${payload.sha256}:${payload.sizeBytes}:${payload.downloadUrl}`;
      const signature = crypto.sign('sha256', Buffer.from(canonical, 'utf-8'), privateKeyPem.replace(/\\n/g, '\n'));
      payload.signature = signature.toString('base64');
      payload.signatureAlgorithm = 'RSA-SHA256';
    } catch (err) {
      logger.warn('Failed to sign release manifest', { error: (err as Error).message });
    }
  } else if (raw.signature) {
    payload.signature = raw.signature;
    payload.signatureAlgorithm = raw.signatureAlgorithm || 'RSA-SHA256';
  }

  return payload;
}

async function handlePackageUpload(req: http.IncomingMessage, res: http.ServerResponse) {
  const chunks: Buffer[] = [];
  for await (const chunk of req) {
    chunks.push(chunk);
  }
  const body = Buffer.concat(chunks);

  // Parse multipart form data
  const contentType = req.headers['content-type'] || '';
  const boundaryMatch = contentType.match(/boundary=(?:"([^"]+)"|([^;\s]+))/i);
  const boundary = boundaryMatch ? (boundaryMatch[1] || boundaryMatch[2]) : '';
  if (!boundary) {
    res.writeHead(400, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({ error: 'Missing boundary' }));
    return;
  }

  const parts = body.toString('binary').split(`--${boundary}`);

  let version = '';
  let sha256 = '';
  let signature = '';
  let signatureAlgorithm = '';
  let packageBuffer: Buffer | null = null;

  for (const part of parts) {
    if (part.includes('name="version"')) {
      version = part.split('\r\n\r\n')[1]?.split('\r\n')[0]?.trim() || '';
    } else if (part.includes('name="sha256"')) {
      sha256 = (part.split('\r\n\r\n')[1]?.split('\r\n')[0]?.trim() || '').toLowerCase();
    } else if (part.includes('name="signature"')) {
      signature = part.split('\r\n\r\n')[1]?.split('\r\n')[0]?.trim() || '';
    } else if (part.includes('name="signatureAlgorithm"')) {
      signatureAlgorithm = part.split('\r\n\r\n')[1]?.split('\r\n')[0]?.trim() || '';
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

  if (!/^[a-zA-Z0-9._-]+$/.test(version) || version.includes('..')) {
    res.writeHead(400, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({ error: 'Invalid version format' }));
    return;
  }

  if (!/^[a-f0-9]{64}$/.test(sha256)) {
    res.writeHead(400, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({ error: 'Invalid SHA-256 format' }));
    return;
  }

  // Verify checksum
  const actualSha256 = crypto.createHash('sha256').update(packageBuffer).digest('hex').toLowerCase();
  if (actualSha256 !== sha256) {
    res.writeHead(400, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({ error: 'Checksum mismatch' }));
    return;
  }

  // Verify ZIP archive structure and guard against path traversal / empty packages
  try {
    const zip = new AdmZip(packageBuffer);
    const entries = zip.getEntries();
    if (entries.length === 0 || entries.length > 500) {
      res.writeHead(400, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({ error: 'Invalid ZIP entry count' }));
      return;
    }
    let hasExe = false;
    for (const entry of entries) {
      const entryName = entry.entryName.replace(/\\/g, '/');
      if (entryName.startsWith('/') || /^[a-zA-Z]:/.test(entryName) || entryName.split('/').includes('..')) {
        res.writeHead(400, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ error: `Unsafe ZIP entry path: ${entry.entryName}` }));
        return;
      }
      if (entryName.toLowerCase() === 'hsmessenger.exe') {
        hasExe = true;
      }
    }
    if (!hasExe) {
      res.writeHead(400, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({ error: 'ZIP package must contain HSMessenger.exe' }));
      return;
    }
  } catch {
    res.writeHead(400, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({ error: 'Uploaded package is not a valid ZIP archive' }));
    return;
  }

  // Save package
  const fileName = `HSMessenger-${version}.zip`;
  const filePath = path.join(PACKAGE_DIR, fileName);
  fs.writeFileSync(filePath, packageBuffer);

  // Update release info
  const releaseInfo: StoredReleaseInfo = {
    version,
    sha256,
    sizeBytes: packageBuffer.length,
    downloadUrl: `/api/releases/download`,
    localPath: filePath,
    uploadedAt: new Date().toISOString(),
    ...(signature ? { signature, signatureAlgorithm: signatureAlgorithm || 'RSA-SHA256' } : {})
  };
  fs.writeFileSync(RELEASE_INFO_FILE, JSON.stringify(releaseInfo, null, 2));
  cachedGithubRelease = null;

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
const heartbeatTimer = setInterval(() => {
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
heartbeatTimer.unref();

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
async function closeServer() {
  clearInterval(heartbeatTimer);
  clearInterval(cleanupTimer);
  for (const [, conn] of connections) {
    conn.ws.close(1001, 'Server shutting down');
  }
  connections.clear();
  await closePool();
  await new Promise<void>((resolve) => {
    wss.close(() => {
      if (server.listening) {
        server.close(() => resolve());
      } else {
        resolve();
      }
    });
  });
}

async function shutdown() {
  logger.info('Shutting down...');
  await closeServer();
  process.exit(0);
}

// Run cleanup periodically
const cleanupTimer = setInterval(async () => {
  if (!isDatabaseConfigured) return;
  try {
    await query('SELECT clean_expired_data()');
  } catch (error) {
    logger.error('Cleanup error', { error: (error as Error).message });
  }
}, 60 * 60 * 1000); // Every hour
cleanupTimer.unref();

export { server, wss, connections, closeServer };

if (require.main === module && process.env.HS_DISABLE_AUTO_START !== '1') {
  process.on('SIGTERM', shutdown);
  process.on('SIGINT', shutdown);

  server.listen(PORT, '0.0.0.0', () => {
    logger.info(`HS Messenger Render Backend started on 0.0.0.0:${PORT}`);
    logger.info(`HTTP API available at http://0.0.0.0:${PORT}`);
    logger.info(`WebSocket available at ws://0.0.0.0:${PORT}`);
  });
}