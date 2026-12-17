#!/usr/bin/env tsx
/**
 * Create Release Package Script
 * Builds the .NET client, bundles the PowerShell 7 `hs` module inside the package,
 * creates a zip package, computes SHA-256, and signs release metadata when
 * RELEASE_SIGNING_PRIVATE_KEY is configured.
 */

import fs from 'fs';
import path from 'path';
import crypto from 'crypto';
import { execSync } from 'child_process';
import AdmZip from 'adm-zip';

const ROOT_DIR = path.join(__dirname, '..', '..', '..');
const CLIENT_DIR = path.join(ROOT_DIR, 'src', 'HSMessenger.Client');
const HS_CMD_DIR = path.join(ROOT_DIR, 'scripts', 'hs-command');
const OUTPUT_DIR = path.join(ROOT_DIR, 'build', 'output');
const PACKAGE_DIR = path.join(__dirname, '..', 'packages');

interface ReleaseInfo {
  manifestVersion: number;
  version: string;
  sha256: string;
  sizeBytes: number;
  downloadUrl: string;
  localPath: string;
  uploadedAt: string;
  moduleFiles: {
    'hs.psm1': string;
    'HSMessenger.psd1': string;
  };
  signature?: string;
  signatureAlgorithm?: string;
  notes?: string;
}

function runCommand(command: string, cwd: string = ROOT_DIR): string {
  console.log(`🔧 Running: ${command}`);
  try {
    const output = execSync(command, { cwd, encoding: 'utf-8', stdio: 'pipe' });
    return output.trim();
  } catch (error: any) {
    console.error(`❌ Command failed: ${command}`);
    console.error(error.stdout?.toString() || '');
    console.error(error.stderr?.toString() || '');
    throw error;
  }
}

function getVersion(): string {
  if (process.env.RELEASE_VERSION) {
    return process.env.RELEASE_VERSION.replace(/^v/i, '').trim();
  }
  try {
    const tag = execSync('git describe --tags --abbrev=0', { encoding: 'utf-8', cwd: ROOT_DIR }).trim();
    if (tag.startsWith('v')) return tag.substring(1);
    if (/^\d+\.\d+\.\d+/.test(tag)) return tag;
  } catch {
    // Fallback below
  }
  const pkgPath = path.join(__dirname, '..', 'package.json');
  const pkg = JSON.parse(fs.readFileSync(pkgPath, 'utf-8'));
  return pkg.version;
}

function buildClient(version: string): string {
  console.log('\n📦 Building .NET Client...');

  const publishDir = path.join(OUTPUT_DIR, 'HSMessenger');
  runCommand(`dotnet restore "${CLIENT_DIR}/HSMessenger.Client.csproj"`);
  runCommand(
    `dotnet publish "${CLIENT_DIR}/HSMessenger.Client.csproj" -c Release -r win-x64 --self-contained false -o "${publishDir}" -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:Version=${version} -p:FileVersion=${version}`
  );

  const exePath = path.join(publishDir, 'HSMessenger.exe');
  if (!fs.existsSync(exePath)) {
    throw new Error('Build failed: HSMessenger.exe not found');
  }

  // Bundle verified PowerShell 7 module files inside the signed ZIP package
  const psBundleDir = path.join(publishDir, 'powershell');
  fs.mkdirSync(psBundleDir, { recursive: true });
  for (const fileName of ['hs.psm1', 'HSMessenger.psd1']) {
    const srcFile = path.join(HS_CMD_DIR, fileName);
    if (!fs.existsSync(srcFile)) {
      throw new Error(`Missing required PowerShell module file: ${srcFile}`);
    }
    fs.copyFileSync(srcFile, path.join(psBundleDir, fileName));
  }

  console.log(`✓ Client & bundled PowerShell module prepared: v${version}`);
  return publishDir;
}

function createPackage(clientDir: string, version: string): string {
  console.log('\n📦 Creating release package...');

  if (!fs.existsSync(PACKAGE_DIR)) {
    fs.mkdirSync(PACKAGE_DIR, { recursive: true });
  }

  const zipPath = path.join(PACKAGE_DIR, `HSMessenger-${version}.zip`);
  const zip = new AdmZip();

  function addDirectoryToZip(dir: string, zipFolder: string) {
    const files = fs.readdirSync(dir);
    for (const file of files) {
      const filePath = path.join(dir, file);
      const stat = fs.statSync(filePath);
      if (stat.isDirectory()) {
        addDirectoryToZip(filePath, zipFolder ? `${zipFolder}/${file}` : file);
      } else {
        zip.addLocalFile(filePath, zipFolder);
      }
    }
  }

  addDirectoryToZip(clientDir, '');
  zip.writeZip(zipPath);

  const stats = fs.statSync(zipPath);
  console.log(`✓ Package created: ${zipPath} (${(stats.size / 1024 / 1024).toFixed(1)} MB)`);

  return zipPath;
}

function computeSha256(filePath: string): Promise<string> {
  const hash = crypto.createHash('sha256');
  const stream = fs.createReadStream(filePath);
  return new Promise((resolve, reject) => {
    stream.on('data', (chunk: Buffer | string) => hash.update(chunk));
    stream.on('end', () => resolve(hash.digest('hex').toLowerCase()));
    stream.on('error', reject);
  });
}

async function main() {
  console.log('╔══════════════════════════════════════╗');
  console.log('║   HS Messenger Release Creator       ║');
  console.log('╚══════════════════════════════════════╝');

  const version = getVersion();
  console.log(`\n📋 Version: ${version}`);

  try {
    const clientDir = buildClient(version);
    const zipPath = createPackage(clientDir, version);

    console.log('\n🔐 Computing SHA-256...');
    const sha256 = await computeSha256(zipPath);
    const sizeBytes = fs.statSync(zipPath).size;
    console.log(`✓ SHA-256: ${sha256}`);

    const backendUrl = (process.env.RENDER_BACKEND_URL || 'https://try-ea2y.onrender.com').replace(/\/+$/, '');
    const publicDownloadUrl = `${backendUrl}/api/releases/download`;

    const releaseInfo: ReleaseInfo = {
      manifestVersion: 1,
      version,
      sha256,
      sizeBytes,
      downloadUrl: publicDownloadUrl,
      localPath: zipPath,
      uploadedAt: new Date().toISOString(),
      moduleFiles: {
        'hs.psm1': await computeSha256(path.join(HS_CMD_DIR, 'hs.psm1')),
        'HSMessenger.psd1': await computeSha256(path.join(HS_CMD_DIR, 'HSMessenger.psd1'))
      }
    };

    const privateKeyPem = process.env.RELEASE_SIGNING_PRIVATE_KEY;
    if (privateKeyPem) {
      const canonical = `v1:${version}:${sha256}:${sizeBytes}:${publicDownloadUrl}`;
      const sig = crypto.sign('sha256', Buffer.from(canonical, 'utf-8'), privateKeyPem.replace(/\\n/g, '\n'));
      releaseInfo.signature = sig.toString('base64');
      releaseInfo.signatureAlgorithm = 'RSA-SHA256';
      console.log('✓ Manifest signed with RSA-SHA256');
    } else {
      console.warn('⚠ RELEASE_SIGNING_PRIVATE_KEY not set — release-info.json is unsigned unless signed by backend.');
    }

    const releaseInfoPath = path.join(PACKAGE_DIR, 'release-info.json');
    fs.writeFileSync(releaseInfoPath, JSON.stringify(releaseInfo, null, 2));
    console.log(`\n✓ Release info saved to ${releaseInfoPath}`);
  } catch (error) {
    console.error('\n❌ Release creation failed:', error);
    process.exit(1);
  }
}

main();