#!/usr/bin/env tsx
/**
 * Generate an RSA-2048 release signing key pair for HS Messenger.
 * Keep the private key ONLY in Render / GitHub Actions Secrets (`RELEASE_SIGNING_PRIVATE_KEY`).
 * Embed the SPKI public key into Install-HSMessenger.ps1 ($TrustedReleasePublicKeyPem)
 * and hs.psm1 ($script:TrustedReleasePublicKeyPem).
 */
import crypto from 'crypto';

const { publicKey, privateKey } = crypto.generateKeyPairSync('rsa', {
  modulusLength: 2048,
  publicKeyEncoding: { type: 'spki', format: 'pem' },
  privateKeyEncoding: { type: 'pkcs8', format: 'pem' }
});

console.log('=== PUBLIC KEY (SPKI PEM - safe to embed in Install-HSMessenger.ps1 & hs.psm1) ===');
console.log(publicKey.trim());
console.log('\n=== PRIVATE KEY (PKCS8 PEM - store ONLY in Render & GitHub Secret RELEASE_SIGNING_PRIVATE_KEY) ===');
console.log(privateKey.trim());
console.log('\nSingle-line escaped format (optional for env vars):');
console.log(privateKey.trim().replace(/\n/g, '\\n'));
