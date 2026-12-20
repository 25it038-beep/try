#!/usr/bin/env ts-node
/**
 * Upload Release to Render Backend
 * Reads the local release-info.json and uploads the package to the backend.
 */

import fs from 'fs';
import path from 'path';
import FormData from 'form-data';

const PACKAGE_DIR = path.join(__dirname, '..', 'packages');
const RELEASE_INFO_FILE = path.join(PACKAGE_DIR, 'release-info.json');

interface ReleaseInfo {
  version: string;
  sha256: string;
  sizeBytes: number;
  downloadUrl: string;
  localPath: string;
  uploadedAt: string;
  signature?: string;
  signatureAlgorithm?: string;
}

async function main() {
  console.log('╔══════════════════════════════════════╗');
  console.log('║   HS Messenger Release Uploader      ║');
  console.log('╚══════════════════════════════════════╝');

  // Load release info
  if (!fs.existsSync(RELEASE_INFO_FILE)) {
    console.error('❌ No release-info.json found. Run "npm run release:create" first.');
    process.exit(1);
  }

  const releaseInfo: ReleaseInfo = JSON.parse(fs.readFileSync(RELEASE_INFO_FILE, 'utf-8'));

  const zipPath = fs.existsSync(releaseInfo.localPath)
    ? releaseInfo.localPath
    : path.join(PACKAGE_DIR, `HSMessenger-${releaseInfo.version}.zip`);

  if (!fs.existsSync(zipPath)) {
    console.error(`❌ Package file not found: ${zipPath}`);
    process.exit(1);
  }

  // Get backend URL and upload token
  const backendUrl = process.env.RENDER_BACKEND_URL || 'https://try-ea2y.onrender.com';
  const uploadToken = process.env.RELEASE_UPLOAD_TOKEN;

  if (!uploadToken) {
    console.error('❌ RELEASE_UPLOAD_TOKEN environment variable not set');
    console.error('   Set this to the same value as on the Render backend');
    process.exit(1);
  }

  console.log(`\n📤 Uploading to ${backendUrl}...`);
  console.log(`   Version: ${releaseInfo.version}`);
  console.log(`   SHA-256: ${releaseInfo.sha256}`);
  console.log(`   Size: ${(releaseInfo.sizeBytes / 1024 / 1024).toFixed(1)} MB`);

  try {
    // Read package as base64
    const packageBuffer = fs.readFileSync(zipPath);
    const packageBase64 = packageBuffer.toString('base64');

    // Create form data
    const form = new FormData();
    form.append('version', releaseInfo.version);
    form.append('sha256', releaseInfo.sha256);
    if (releaseInfo.signature) {
      form.append('signature', releaseInfo.signature);
      form.append('signatureAlgorithm', releaseInfo.signatureAlgorithm || 'RSA-SHA256');
    }
    form.append('package', packageBase64);

    // Upload
    const response = await fetch(`${backendUrl}/api/releases/upload`, {
      method: 'POST',
      headers: {
        'Authorization': `Bearer ${uploadToken}`,
        ...form.getHeaders()
      },
      body: form.getBuffer()
    });

    const result = (await response.json()) as { error?: string; downloadUrl?: string };

    if (!response.ok) {
      throw new Error(result.error || `Upload failed: ${response.status}`);
    }

    console.log('\n✓ Upload successful!');
    console.log(`   Download URL: ${backendUrl}${result.downloadUrl}`);

    // Update local release info with public URL
    releaseInfo.downloadUrl = `${backendUrl}${result.downloadUrl}`;
    fs.writeFileSync(RELEASE_INFO_FILE, JSON.stringify(releaseInfo, null, 2));

    console.log('\n╔══════════════════════════════════════╗');
    console.log('║   Release Published! 🎉              ║');
    console.log('╚══════════════════════════════════════╝');
    console.log(`\nUsers can now install with:`);
    console.log(`  irm ${backendUrl}/install.ps1 | iex`);
    console.log(`\nOr if hs command is registered:`);
    console.log(`  hs go`);

  } catch (error: any) {
    console.error('\n❌ Upload failed:', error.message);
    process.exit(1);
  }
}

main();