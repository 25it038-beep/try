#!/usr/bin/env ts-node
/**
 * Create Release Package Script
 * Builds the .NET client, creates a zip package, computes SHA-256,
 * and prepares release artifacts for upload.
 */

import fs from 'fs';
import path from 'path';
import { fileURLToPath } from 'url';
import crypto from 'crypto';
import { execSync } from 'child_process';
import AdmZip from 'adm-zip';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);

const ROOT_DIR = path.join(__dirname, '..', '..', '..');
const CLIENT_DIR = path.join(ROOT_DIR, 'src', 'HSMessenger.Client');
const OUTPUT_DIR = path.join(ROOT_DIR, 'build', 'output');
const PACKAGE_DIR = path.join(__dirname, '..', 'packages');

interface ReleaseInfo {
  version: string;
  sha256: string;
  sizeBytes: number;
  downloadUrl: string;
  localPath: string;
  uploadedAt: string;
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
  // Try to get version from git tag
  try {
    const tag = execSync('git describe --tags --always --dirty', { encoding: 'utf-8', cwd: ROOT_DIR }).trim();
    if (tag.startsWith('v')) return tag.substring(1);
    return tag;
  } catch {
    // Fallback to package.json version
    const pkgPath = path.join(__dirname, '..', 'package.json');
    const pkg = JSON.parse(fs.readFileSync(pkgPath, 'utf-8'));
    return pkg.version;
  }
}

function buildClient(version: string): string {
  console.log('\n📦 Building .NET Client...');

  // Update version in csproj
  const csprojPath = path.join(CLIENT_DIR, 'HSMessenger.Client.csproj');
  let csproj = fs.readFileSync(csprojPath, 'utf-8');
  csproj = csproj.replace(/<Version>.*<\/Version>/, `<Version>${version}</Version>`);
  fs.writeFileSync(csprojPath, csproj);

  // Build and publish
  runCommand(`dotnet restore "${CLIENT_DIR}/HSMessenger.Client.csproj"`);
  runCommand(`dotnet publish "${CLIENT_DIR}/HSMessenger.Client.csproj" -c Release -r win-x64 --self-contained false -o "${OUTPUT_DIR}/HSMessenger" -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true`);

  const exePath = path.join(OUTPUT_DIR, 'HSMessenger', 'HSMessenger.exe');
  if (!fs.existsSync(exePath)) {
    throw new Error('Build failed: HSMessenger.exe not found');
  }

  const versionInfo = execSync(`dotnet "${CLIENT_DIR}/HSMessenger.Client.csproj" --version`, { encoding: 'utf-8', cwd: CLIENT_DIR }).trim();
  console.log(`✓ Client built: v${versionInfo}`);

  return path.join(OUTPUT_DIR, 'HSMessenger');
}

function createPackage(clientDir: string, version: string): string {
  console.log('\n📦 Creating release package...');

  if (!fs.existsSync(PACKAGE_DIR)) {
    fs.mkdirSync(PACKAGE_DIR, { recursive: true });
  }

  const zipPath = path.join(PACKAGE_DIR, `HSMessenger-${version}.zip`);
  const zip = new AdmZip();

  // Add all files from client output
  function addDirectoryToZip(dir: string, zipPath: string) {
    const files = fs.readdirSync(dir);
    for (const file of files) {
      const filePath = path.join(dir, file);
      const stat = fs.statSync(filePath);
      if (stat.isDirectory()) {
        addDirectoryToZip(filePath, path.join(zipPath, file));
      } else {
        zip.addLocalFile(filePath, zipPath);
      }
    }
  }

  addDirectoryToZip(clientDir, '');
  zip.writeZip(zipPath);

  const stats = fs.statSync(zipPath);
  console.log(`✓ Package created: ${zipPath} (${(stats.size / 1024 / 1024).toFixed(1)} MB)`);

  return zipPath;
}

function computeSha256(filePath: string): string {
  const hash = crypto.createHash('sha256');
  const stream = fs.createReadStream(filePath);
  return new Promise((resolve, reject) => {
    stream.on('data', (chunk) => hash.update(chunk));
    stream.on('end', () => resolve(hash.digest('hex')));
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
    // Build client
    const clientDir = buildClient(version);

    // Create package
    const zipPath = createPackage(clientDir, version);

    // Compute SHA-256
    console.log('\n🔐 Computing SHA-256...');
    const sha256 = await computeSha256(zipPath);
    console.log(`✓ SHA-256: ${sha256}`);

    // Create release info
    const releaseInfo: ReleaseInfo = {
      version,
      sha256,
      sizeBytes: fs.statSync(zipPath).size,
      downloadUrl: `/api/releases/download`,
      localPath: zipPath,
      uploadedAt: new Date().toISOString()
    };

    // Save release info locally
    const releaseInfoPath = path.join(PACKAGE_DIR, 'release-info.json');
    fs.writeFileSync(releaseInfoPath, JSON.stringify(releaseInfo, null, 2));
    console.log(`\n✓ Release info saved to ${releaseInfoPath}`);

    // Print summary
    console.log('\n╔══════════════════════════════════════╗');
    console.log('║   Release Ready for Upload           ║');
    console.log('╚══════════════════════════════════════╝');
    console.log(`\nVersion: ${version}`);
    console.log(`SHA-256: ${sha256}`);
    console.log(`Size: ${(releaseInfo.sizeBytes / 1024 / 1024).toFixed(1)} MB`);
    console.log(`Package: ${zipPath}`);
    console.log(`\nTo upload to Render backend:`);
    console.log(`  npm run release:upload`);

  } catch (error) {
    console.error('\n❌ Release creation failed:', error);
    process.exit(1);
  }
}

main();