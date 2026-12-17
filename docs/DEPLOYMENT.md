# HS Messenger Deployment Guide

Complete deployment instructions for HS Messenger dual-network messaging system.

## Overview

HS Messenger consists of three components:
1. **Windows Client** (WPF, .NET 8) - Desktop application
2. **Render Backend** (Node.js/TypeScript) - WebSocket relay server
3. **PostgreSQL Database** (Render) - Persistent storage

## Prerequisites

### Development Machine
- Windows 10/11 (64-bit)
- PowerShell 7+
- .NET 8 SDK
- Node.js 20+
- Git

### Render Account
- Render.com account
- GitHub repository connected to Render

---

## 1. Render Backend Deployment

### 1.1 Create Render Services

1. **Go to Render Dashboard** → New → **Web Service**
2. **Connect your GitHub repository**
3. **Configure Web Service:**
   - Name: `hsmessenger-backend`
   - Runtime: `Node`
   - Build Command: `npm install --include=dev --legacy-peer-deps && npm run build`
   - Start Command: `npm start`
   - Plan: `Free` (or paid for production)

4. **Create PostgreSQL Database:**
   - New → **PostgreSQL**
   - Name: `hsmessenger-db`
   - Database: `hsmessenger`
   - User: `hsmessenger`
   - Plan: `Free`

### 1.2 Configure Environment Variables

In the Web Service settings, add these environment variables:

| Variable | Value | Description |
|----------|-------|-------------|
| `NODE_ENV` | `production` | Production mode |
| `DATABASE_URL` | *(auto-provided)* | PostgreSQL connection string |
| `PORT` | `3000` | Server port |
| `LOG_LEVEL` | `info` | Logging level |
| `RELEASE_UPLOAD_TOKEN` | `your-secure-random-token` | Secret for CI/CD uploads |
| `RELEASE_SIGNING_PRIVATE_KEY` | `-----BEGIN PRIVATE KEY-----...` | RSA-2048 private key PEM for signing `/api/releases/latest` |
| `APP_VERSION` | `1.0.0` | Application version |

**Generate an RSA-2048 release signing keypair:**
```bash
cd src/HSMessenger.RenderBackend
npx tsx scripts/generate-signing-keys.ts
```
Keep the **PRIVATE KEY** secret (set `RELEASE_SIGNING_PRIVATE_KEY` on Render and GitHub Secrets). Embed the **PUBLIC KEY** into `$TrustedReleasePublicKeyPem` inside `scripts/hs-command/Install-HSMessenger.ps1` and `scripts/hs-command/hs.psm1` (or distribute via `$env:HS_RELEASE_PUBLIC_KEY_PEM`).

**Generate a secure upload token:**
```powershell
# Run in PowerShell
[Convert]::ToBase64String((1..32 | ForEach-Object { Get-Random -Maximum 256 }))
```

### 1.3 Deploy

1. Push to `main` branch
2. Render auto-deploys on push
3. Check logs for "HS Messenger Render Backend started on port 3000"
4. Verify health endpoint: `https://your-app.onrender.com/health`

### 1.4 Run Database Migrations

```bash
# In Render shell (or locally with DATABASE_URL set)
cd src/HSMessenger.RenderBackend
npm run migrate
```

---

## 2. Client Build & Release

### 2.1 Local Build

```powershell
cd HSMessenger
.\scripts\build.ps1 -Configuration Release -Pack
```

Output: `build/output/HSMessenger-<version>-win-x64.zip`

### 2.2 Automated Release (CI/CD)

The GitHub Actions workflow (`.github/workflows/ci-cd.yml`) handles:
- Building on every push
- Creating releases on tags (`v*`)
- Uploading to Render backend
- Creating GitHub releases

**Required GitHub Secrets:**
| Secret | Description |
|--------|-------------|
| `RENDER_BACKEND_URL` | `https://try-ea2y.onrender.com` |
| `RELEASE_UPLOAD_TOKEN` | Same as Render env var |
| `RELEASE_SIGNING_PRIVATE_KEY` | RSA-2048 private key PEM for signing releases |
| `RENDER_SERVICE_ID` | From Render service settings |
| `RENDER_API_KEY` | From Render account settings |

**To release:**
```bash
git tag v1.0.0
git push origin v1.0.0
```

---

## 3. User Installation (Zero Configuration)

### 3.1 One-Command Install (Windows PowerShell 5.1 or PowerShell 7+)

> **Security Note:** Piping a remote script to `Invoke-Expression` (`irm | iex`) executes downloaded code immediately. To inspect the script first:
> ```powershell
> irm "https://try-ea2y.onrender.com/install.ps1" -OutFile Install-HSMessenger.ps1
> Get-Content .\Install-HSMessenger.ps1
> powershell -ExecutionPolicy Bypass -File .\Install-HSMessenger.ps1
> ```

Open **Windows PowerShell** (5.1) or **PowerShell 7+** on Windows 10/11 (x64) and run:
```powershell
irm "https://try-ea2y.onrender.com/install.ps1" | iex
```

This automatically:
1. Bootstraps **PowerShell 7+** if launched from Windows PowerShell 5.1 (via `winget` or verified official Microsoft PowerShell release, per-user without unnecessary admin prompts) and relaunches cleanly without loops
2. Verifies Windows 10/11 (x64), installs **Microsoft .NET 8 Windows Desktop Runtime (`Microsoft.WindowsDesktop.App` 8.x)** if missing (verified via official Microsoft `releases.json` SHA-512 + Authenticode signature), and waits for backend `/health` (handling Render cold starts)
3. Validates every HTTP redirect against trusted HTTPS hosts (`AllowAutoRedirect = $false`)
4. Verifies RSA-SHA256 manifest signature, exact byte size, and SHA-256 checksum
5. Downloads/reuses the verified package in `%LOCALAPPDATA%\HS-Messenger-Cache`
6. Validates ZIP safety (path traversal, entry/size/compression-ratio limits, duplicates), PE header, version, and `--smoke-test` in staging before atomic swap with automatic rollback
7. Creates Start Menu & Desktop shortcuts and preserves/creates `%APPDATA%\HSMessenger\config.json`
8. Extracts the bundled PowerShell module, registers `$env:PSModulePath`, and persists `hs` in `$PROFILE.CurrentUserAllHosts`
9. Launches the application and displays `hs go` for future launches

### 3.2 Persistent `hs` Command (For Developers/Power Users)

```powershell
# Clone repo, then run:
.\scripts\Register-HSCommand.ps1

# Then anytime:
hs             # Show usage and commands
hs go          # Install or launch
hs update      # Check for and install latest verified release
hs repair      # Verify and repair binary, config, module, and shortcuts
hs status      # Check network/identity/.NET runtime/PSModulePath status
hs uninstall   # Remove app & CLI module (preserves user data by default; pass -RemoveUserData to purge)
```

---

## 4. Verification Checklist

### Backend Health
- [ ] `GET /health` returns `{ "status": "ok" }`
- [ ] WebSocket connections work
- [ ] Database migrations applied
- [ ] Release upload endpoint works (`POST /api/releases/upload`)

### Client Installation
- [ ] `hs go` installs without admin rights
- [ ] Shortcuts created in Start Menu & Desktop
- [ ] Device identity generated (fingerprint shown)
- [ ] Local network discovery works (UDP multicast)
- [ ] Render connection works (WebSocket)
- [ ] Trust verification UI appears for new contacts

### Network Modes
- [ ] **Local Only**: Two devices on same Wi-Fi, no internet
- [ ] **Internet Only**: Devices on different networks
- [ ] **Auto-Switch**: Prefers local, falls back to Render
- [ ] **Offline Queue**: Messages queued when offline, delivered on reconnect

### Security
- [ ] ECDH P-256 key exchange
- [ ] AES-256-GCM encryption
- [ ] DPAPI key protection
- [ ] Explicit trust verification required
- [ ] No private keys transmitted

---

## 5. Troubleshooting

### Installation Fails
| Error | Solution |
|-------|----------|
| "PowerShell 7+ required" | Install PS7 (`winget install Microsoft.PowerShell`) and run inside `pwsh` |
| "Checksum mismatch" | Clear cache: `Remove-Item $env:LOCALAPPDATA\HS-Messenger-Cache -Recurse` |
| "Access denied" | Run PowerShell as user (not admin), check antivirus |

### Backend Issues
| Error | Solution |
|-------|----------|
| WebSocket connection fails | Check `DATABASE_URL`, run migrations |
| "Device not found" | Verify fingerprint, check device registration |
| Messages not delivering | Check offline queue, verify trust relationships |

### Network Discovery
| Issue | Solution |
|-------|----------|
| Devices not discovered | Check firewall (UDP 54321), same subnet |
| Local connection fails | Check Windows Firewall, allow HSMessenger.exe |
| Switch to Render fails | Verify Render URL in config, check backend health |

---

## 6. Configuration Files

### Client Config (`%APPDATA%\HSMessenger\config.json`)
```json
{
  "renderServerUrl": "https://try-ea2y.onrender.com",
  "autoConnectRender": true,
  "preferLocalNetwork": true,
  "localPort": 0,
  "discoveryPort": 54321,
  "firstRun": true,
  "installedAt": "2026-12-17T18:00:00.0000000+00:00"
}
```

### Backend Environment
```env
NODE_ENV=production
DATABASE_URL=postgresql://user:pass@host:5432/db?sslmode=require
PORT=3000
LOG_LEVEL=info
RELEASE_UPLOAD_TOKEN=your-secure-token
APP_VERSION=1.0.0
```

---

## 7. Updates

### Automatic Updates
- Client checks for updates on launch
- `hs update` forces update check
- User data preserved in `%APPDATA%\HSMessenger`

### Manual Update
```powershell
hs update        # Check and install latest
hs update -Force # Force reinstall current version
```

---

## 8. Uninstall

```powershell
hs uninstall                 # Remove binaries, shortcuts & PowerShell module (preserves user data by default)
hs uninstall -RemoveUserData # Also delete configuration, identity keys & local message history
hs uninstall -Force          # Skip confirmation prompt
```

Removes:
- Application files (`%LOCALAPPDATA%\HSMessenger`)
- Package cache (`%LOCALAPPDATA%\HS-Messenger-Cache`)
- Shortcuts (Start Menu, Desktop)
- Installed `HSMessenger` PowerShell module & `$PROFILE` registration
- Optionally user data (`%APPDATA%\HSMessenger`) only when `-RemoveUserData` is explicitly specified

---

## 9. Support

- **Issues**: GitHub Issues
- **Logs**: `%APPDATA%\HSMessenger\logs` (client), Render dashboard (backend)
- **Debug**: Set `LOG_LEVEL=debug` in backend env

---

**HS Messenger** - Secure messaging without compromise.