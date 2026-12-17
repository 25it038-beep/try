#!/usr/bin/env tsx
/**
 * Generates an RSA-2048 keypair for HS Messenger release signing.
 * Store the PRIVATE key ONLY in your CI/Render secret (`RELEASE_SIGNING_PRIVATE_KEY`).
 * Embed the PUBLIC key in `Install-HSMessenger.ps1` and `hs.psm1` (`$TrustedReleasePublicKeyPem`).
 */

import crypto from 'crypto';

const { publicKey, privateKey } = crypto.generateKeyPairSync('rsa', {
  modulusLength: 2048,
  publicKeyEncoding: { type: 'spki', format: 'pem' },
  privateKeyEncoding: { type: 'pkcs8', format: 'pem' }
});

console.log('=== PUBLIC KEY (safe to embed in Install-HSMessenger.ps1 / hs.psm1) ===\n');
console.log(publicKey);
console.log('=== PRIVATE KEY (KEEP SECRET — set as RELEASE_SIGNING_PRIVATE_KEY) ===\n');
console.log(privateKey);
