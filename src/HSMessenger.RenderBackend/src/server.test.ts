import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'fs';
import os from 'os';
import path from 'path';
import crypto from 'crypto';
import http from 'http';
import AdmZip from 'adm-zip';
import FormData from 'form-data';
import WebSocket from 'ws';

const tempPkgDir = fs.mkdtempSync(path.join(os.tmpdir(), 'hs-backend-test-'));
const { publicKey, privateKey } = crypto.generateKeyPairSync('rsa', {
  modulusLength: 2048,
  publicKeyEncoding: { type: 'spki', format: 'pem' },
  privateKeyEncoding: { type: 'pkcs8', format: 'pem' }
});

process.env.HS_DISABLE_AUTO_START = '1';
process.env.PACKAGE_DIR = tempPkgDir;
process.env.RELEASE_UPLOAD_TOKEN = 'test-upload-token-12345';
process.env.RELEASE_SIGNING_PRIVATE_KEY = privateKey;
process.env.GITHUB_RELEASE_REPO = 'invalid-owner/nonexistent-repo-for-test';
process.env.DATABASE_URL = '';

// Dynamic import after env setup so server reads isolated PACKAGE_DIR & keys
let serverModule: typeof import('./server.js');
let baseUrl = '';
let wsUrl = '';

function buildValidZipBuffer(): Buffer {
  const zip = new AdmZip();
  // Minimal MZ + PE\0\0 test payload for package structure validation
  const exeStub = Buffer.alloc(2048, 0);
  exeStub[0] = 0x4d; // M
  exeStub[1] = 0x5a; // Z
  exeStub.writeInt32LE(0x80, 0x3c);
  exeStub[0x80] = 0x50; // P
  exeStub[0x81] = 0x45; // E
  zip.addFile('HSMessenger.exe', exeStub);
  zip.addFile('powershell/hs.psm1', Buffer.from('function hs { "ok" }\nExport-ModuleMember -Function hs\n'));
  zip.addFile('powershell/HSMessenger.psd1', Buffer.from("@{ RootModule = 'hs.psm1'; ModuleVersion = '1.0.0' }\n"));
  return zip.toBuffer();
}

async function uploadPackageForm(opts: {
  token?: string;
  version: string;
  sha256: string;
  packageBuf: Buffer;
}) {
  const form = new FormData();
  form.append('version', opts.version);
  form.append('sha256', opts.sha256);
  form.append('package', opts.packageBuf.toString('base64'));

  const headers: Record<string, string> = { ...form.getHeaders() };
  if (opts.token) {
    headers['Authorization'] = `Bearer ${opts.token}`;
  }

  return fetch(`${baseUrl}/api/releases/upload`, {
    method: 'POST',
    headers,
    body: new Uint8Array(form.getBuffer())
  });
}

function openWsClient(): Promise<{ ws: WebSocket; messages: any[]; waitFor: (type: string, timeoutMs?: number) => Promise<any> }> {
  return new Promise((resolve, reject) => {
    const ws = new WebSocket(wsUrl);
    const messages: any[] = [];
    const waiters: Array<{ type: string; resolve: (msg: any) => void; reject: (err: Error) => void }> = [];

    ws.on('message', (raw) => {
      const parsed = JSON.parse(raw.toString());
      const idx = waiters.findIndex((w) => w.type === parsed.type);
      if (idx >= 0) {
        const [waiter] = waiters.splice(idx, 1);
        waiter.resolve(parsed);
      } else {
        messages.push(parsed);
      }
    });

    const waitFor = (type: string, timeoutMs = 4000) => {
      const existingIdx = messages.findIndex((m) => m.type === type);
      if (existingIdx >= 0) {
        return Promise.resolve(messages.splice(existingIdx, 1)[0]);
      }
      return new Promise<any>((res, rej) => {
        const timer = setTimeout(() => {
          const i = waiters.findIndex((w) => w.resolve === wrappedResolve);
          if (i >= 0) waiters.splice(i, 1);
          rej(new Error(`Timed out waiting for WebSocket message type '${type}'`));
        }, timeoutMs);
        const wrappedResolve = (msg: any) => {
          clearTimeout(timer);
          res(msg);
        };
        waiters.push({ type, resolve: wrappedResolve, reject: rej });
      });
    };

    ws.on('open', async () => {
      await waitFor('welcome');
      resolve({ ws, messages, waitFor });
    });
    ws.on('error', reject);
  });
}

test.before(async () => {
  serverModule = await import('./server.js');
  await new Promise<void>((resolve) => {
    serverModule.server.listen(0, '127.0.0.1', () => {
      const addr = serverModule.server.address();
      assert(addr && typeof addr !== 'string');
      baseUrl = `http://127.0.0.1:${addr.port}`;
      wsUrl = `ws://127.0.0.1:${addr.port}`;
      resolve();
    });
  });
});

test.after(async () => {
  await serverModule.closeServer();
  fs.rmSync(tempPkgDir, { recursive: true, force: true });
});

test('HTTP endpoints: root metadata, health, version, scripts, and empty release 404', async () => {
  const rootRes = await fetch(`${baseUrl}/`);
  assert.equal(rootRes.status, 200);
  const rootJson = (await rootRes.json()) as any;
  assert.equal(rootJson.organization, 'HS AI Solutions');
  assert.equal(rootJson.status, 'ok');
  assert.ok(Array.isArray(rootJson.endpoints));
  assert.ok(rootJson.endpoints.includes('/HSMessenger.psd1'));
  assert.ok(rootJson.endpoints.includes('/install.ps1'));
  assert.ok(rootJson.endpoints.includes('/hs.psm1'));

  const healthRes = await fetch(`${baseUrl}/health`);
  assert.equal(healthRes.status, 200);
  const health = (await healthRes.json()) as any;
  assert.equal(health.status, 'ok');

  const verRes = await fetch(`${baseUrl}/api/version`);
  assert.equal(verRes.status, 200);
  const ver = (await verRes.json()) as any;
  assert.equal(ver.apiVersion, '1');

  const installRes = await fetch(`${baseUrl}/install.ps1`);
  assert.equal(installRes.status, 200);
  assert.match(installRes.headers.get('content-type') || '', /charset=utf-8/i);
  const installScript = await installRes.text();
  assert.match(installScript, /https:\/\/try-ea2y\.onrender\.com/);
  assert.match(installScript, /AllowAutoRedirect = \$false/);
  assert.match(installScript, /HS_BOOTSTRAPPED_FROM_PS5/);
  assert.match(installScript, /winget/);
  assert.match(installScript, /Microsoft\.PowerShell/);
  assert.match(installScript, /https:\/\/api\.github\.com\/repos\/PowerShell\/PowerShell\/releases\/latest/);
  assert.match(installScript, /https:\/\/builds\.dotnet\.microsoft\.com\/dotnet\/release-metadata\/8\.0\/releases\.json/);
  assert.match(installScript, /Microsoft\.WindowsDesktop\.App/);
  assert.match(installScript, /Tls12/);
  // Must stay pure ASCII so Windows PowerShell 5.1 irm | iex / -File never renders mojibake
  assert.doesNotMatch(installScript, /[^\x00-\x7F]/);
  // Must NOT contain PowerShell 7-only integer 'L' suffixes (e.g. 524288000L) that fail PS 5.1 parser
  assert.doesNotMatch(installScript, /\b\d+L\b/);
  const moduleRes = await fetch(`${baseUrl}/hs.psm1`);
  assert.equal(moduleRes.status, 200);
  assert.match(moduleRes.headers.get('content-type') || '', /charset=utf-8/i);
  const moduleScript = await moduleRes.text();
  assert.match(moduleScript, /function hs/);
  assert.match(moduleScript, /Repair-HSMessenger/);
  assert.match(moduleScript, /Test-HSDotNet8DesktopRuntime/);
  assert.match(moduleScript, /-RemoveUserData/);
  assert.match(moduleScript, /User data and configuration preserved/);
  assert.match(moduleScript, /PowerShell\\Modules\\HSMessenger/);
  assert.doesNotMatch(moduleScript, /\b\d+L\b/);

  // Must wrap Where-Object in @(...) before .Count for Set-StrictMode -Version Latest safety
  for (const [label, scriptText] of [['install.ps1', installScript], ['hs.psm1', moduleScript]]) {
    for (const line of scriptText.split(/\r?\n/)) {
      if (line.includes('Where-Object') && line.includes('.Count')) {
        assert.match(line, /@\(.*Where-Object.*\}\)\.Count/, `${label} must wrap Where-Object in @(...) before .Count: ${line}`);
      }
    }
  }
  // Must NOT install unrelated dependencies
  assert.doesNotMatch(installScript, /WebView2|vc_redist|vcredist/i);

  const manifestRes = await fetch(`${baseUrl}/HSMessenger.psd1`);
  assert.equal(manifestRes.status, 200);
  assert.match(manifestRes.headers.get('content-type') || '', /charset=utf-8/i);

  const emptyReleaseRes = await fetch(`${baseUrl}/api/releases/latest`);
  assert.equal(emptyReleaseRes.status, 404);

  // Verify backend copy matches canonical scripts/hs-command sources
  const repoRoot = path.resolve(__dirname, '..', '..', '..');
  for (const [canonicalRel, backendRel] of [
    ['scripts/hs-command/Install-HSMessenger.ps1', 'src/HSMessenger.RenderBackend/scripts/Install-HSMessenger.ps1'],
    ['scripts/hs-command/hs.psm1', 'src/HSMessenger.RenderBackend/scripts/hs.psm1'],
    ['scripts/hs-command/HSMessenger.psd1', 'src/HSMessenger.RenderBackend/scripts/HSMessenger.psd1']
  ]) {
    const canonical = fs.readFileSync(path.join(repoRoot, canonicalRel), 'utf-8');
    const mirrored = fs.readFileSync(path.join(repoRoot, backendRel), 'utf-8');
    assert.equal(mirrored, canonical, `${backendRel} must stay synchronized with ${canonicalRel}`);
  }
});

test('Release upload validation rejects unauthorized, mismatched sha256, traversal zip, and missing exe', async () => {
  const validZip = buildValidZipBuffer();
  const validSha = crypto.createHash('sha256').update(validZip).digest('hex');

  const unauthRes = await uploadPackageForm({ version: '1.2.3', sha256: validSha, packageBuf: validZip });
  assert.equal(unauthRes.status, 401);

  const badShaRes = await uploadPackageForm({
    token: 'test-upload-token-12345',
    version: '1.2.3',
    sha256: '0'.repeat(64),
    packageBuf: validZip
  });
  assert.equal(badShaRes.status, 400);

  // Zip missing HSMessenger.exe
  const noExeZip = new AdmZip();
  noExeZip.addFile('README.txt', Buffer.from('missing exe'));
  const noExeBuf = noExeZip.toBuffer();
  const noExeSha = crypto.createHash('sha256').update(noExeBuf).digest('hex');
  const noExeRes = await uploadPackageForm({
    token: 'test-upload-token-12345',
    version: '1.2.3',
    sha256: noExeSha,
    packageBuf: noExeBuf
  });
  assert.equal(noExeRes.status, 400);

  // Path traversal entry inside zip
  const badZip = new AdmZip();
  badZip.addFile('HSMessenger.exe', Buffer.from('MZ'));
  badZip.addFile('evil.ps1', Buffer.from('evil'));
  const evilEntry = badZip.getEntry('evil.ps1');
  assert(evilEntry);
  evilEntry.entryName = '../evil.ps1';
  const badZipBuf = badZip.toBuffer();
  const badZipSha = crypto.createHash('sha256').update(badZipBuf).digest('hex');
  const traversalRes = await uploadPackageForm({
    token: 'test-upload-token-12345',
    version: '1.2.3',
    sha256: badZipSha,
    packageBuf: badZipBuf
  });
  assert.equal(traversalRes.status, 400);
});

test('Signed release lifecycle: upload, latest manifest RSA-SHA256 verification, and verified download', async () => {
  const zipBuf = buildValidZipBuffer();
  const sha256 = crypto.createHash('sha256').update(zipBuf).digest('hex');

  const uploadRes = await uploadPackageForm({
    token: 'test-upload-token-12345',
    version: '1.2.3',
    sha256,
    packageBuf: zipBuf
  });
  assert.equal(uploadRes.status, 200);
  const uploadJson = (await uploadRes.json()) as any;
  assert.equal(uploadJson.success, true);

  const latestRes = await fetch(`${baseUrl}/api/releases/latest`);
  assert.equal(latestRes.status, 200);
  const manifest = (await latestRes.json()) as any;
  assert.equal(manifest.version, '1.2.3');
  assert.equal(manifest.sha256, sha256);
  assert.equal(manifest.sizeBytes, zipBuf.length);
  assert.equal(manifest.signatureAlgorithm, 'RSA-SHA256');
  assert.ok(manifest.signature);
  assert.match(manifest.moduleFiles['hs.psm1'], /^[a-f0-9]{64}$/);
  assert.match(manifest.moduleFiles['HSMessenger.psd1'], /^[a-f0-9]{64}$/);

  // Verify RSA-SHA256 manifest signature with SPKI public key
  const canonical = `v1:${manifest.version}:${manifest.sha256}:${manifest.sizeBytes}:${manifest.downloadUrl}`;
  const validSig = crypto.verify(
    'sha256',
    Buffer.from(canonical, 'utf-8'),
    publicKey,
    Buffer.from(manifest.signature, 'base64')
  );
  assert.equal(validSig, true);

  // Tampered version fails cryptographic signature verification
  const tamperedCanonical = `v1:9.9.9:${manifest.sha256}:${manifest.sizeBytes}:${manifest.downloadUrl}`;
  const tamperedSig = crypto.verify(
    'sha256',
    Buffer.from(tamperedCanonical, 'utf-8'),
    publicKey,
    Buffer.from(manifest.signature, 'base64')
  );
  assert.equal(tamperedSig, false);

  // Download ZIP and confirm exact bytes + hash
  const dlRes = await fetch(manifest.downloadUrl);
  assert.equal(dlRes.status, 200);
  assert.equal(dlRes.headers.get('x-checksum-sha256'), sha256);
  const downloadedBuf = Buffer.from(await dlRes.arrayBuffer());
  assert.equal(downloadedBuf.length, zipBuf.length);
  assert.equal(crypto.createHash('sha256').update(downloadedBuf).digest('hex'), sha256);
});

test('WebSocket relay: register, trust handshake, online message delivery, and offline queue delivery', async () => {
  const alice = await openWsClient();
  const bob = await openWsClient();

  const aliceFp = 'ALICE_' + crypto.randomBytes(8).toString('hex');
  const bobFp = 'BOB_' + crypto.randomBytes(8).toString('hex');

  alice.ws.send(JSON.stringify({
    type: 'register',
    fingerprint: aliceFp,
    displayName: 'Alice',
    deviceType: 'Desktop',
    permanentPublicKey: Buffer.from('alice-pub').toString('base64')
  }));
  bob.ws.send(JSON.stringify({
    type: 'register',
    fingerprint: bobFp,
    displayName: 'Bob',
    deviceType: 'Desktop',
    permanentPublicKey: Buffer.from('bob-pub').toString('base64')
  }));

  await alice.waitFor('registered');
  await bob.waitFor('registered');

  // Hello before trust -> requiresTrust = true
  alice.ws.send(JSON.stringify({
    type: 'hello',
    targetFingerprint: bobFp,
    sessionPublicKey: 'alice-eph'
  }));
  const bobHello = await bob.waitFor('hello');
  assert.equal(bobHello.requiresTrust, true);
  const aliceHelloAck = await alice.waitFor('hello_ack');
  assert.equal(aliceHelloAck.requiresTrust, true);
  assert.equal(aliceHelloAck.targetOnline, true);

  // Trust request + accept
  alice.ws.send(JSON.stringify({
    type: 'trust_request',
    targetFingerprint: bobFp,
    requesterName: 'Alice',
    requesterPublicKey: 'alice-pub',
    message: 'Hi Bob'
  }));
  await bob.waitFor('trust_request');
  bob.ws.send(JSON.stringify({
    type: 'trust_response',
    targetFingerprint: aliceFp,
    decision: 'accepted',
    publicKey: 'bob-pub'
  }));
  const trustResp = await alice.waitFor('trust_response');
  assert.equal(trustResp.decision, 'accepted');

  // Online message relay (opaque ciphertext)
  const msgId1 = 'msg-online-1';
  alice.ws.send(JSON.stringify({
    type: 'message',
    recipientFingerprint: bobFp,
    messageId: msgId1,
    messageType: 'text',
    encryptedPayload: Buffer.from('ciphertext-1').toString('base64'),
    payloadNonce: Buffer.alloc(12, 1).toString('base64'),
    payloadTag: Buffer.alloc(16, 2).toString('base64')
  }));
  const ack1 = await alice.waitFor('message_ack');
  assert.equal(ack1.status, 'sent');
  const bobMsg1 = await bob.waitFor('message');
  assert.equal(bobMsg1.clientMessageId, msgId1);
  assert.equal(bobMsg1.fromFingerprint, aliceFp);

  // Disconnect Bob, send offline message, reconnect Bob and verify delivery
  bob.ws.close();
  await new Promise((r) => setTimeout(r, 80));

  const msgId2 = 'msg-offline-2';
  alice.ws.send(JSON.stringify({
    type: 'message',
    recipientFingerprint: bobFp,
    messageId: msgId2,
    messageType: 'text',
    encryptedPayload: Buffer.from('ciphertext-2').toString('base64'),
    payloadNonce: Buffer.alloc(12, 3).toString('base64'),
    payloadTag: Buffer.alloc(16, 4).toString('base64')
  }));
  const ack2 = await alice.waitFor('message_ack');
  assert.equal(ack2.status, 'queued');

  const bob2 = await openWsClient();
  bob2.ws.send(JSON.stringify({
    type: 'register',
    fingerprint: bobFp,
    displayName: 'Bob',
    deviceType: 'Desktop',
    permanentPublicKey: Buffer.from('bob-pub').toString('base64')
  }));
  const queuedMsg = await bob2.waitFor('message');
  assert.equal(queuedMsg.clientMessageId, msgId2);
  await bob2.waitFor('registered');

  alice.ws.close();
  bob2.ws.close();
});
