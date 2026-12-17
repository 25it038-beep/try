# HS MESSENGER – Dual Network Architecture (HS AI Solutions)

Secure messaging for Windows 10/11 (x64) with dual-network support: direct local Wi-Fi/LAN TCP and encrypted internet relay via Render (`https://try-ea2y.onrender.com`).

## One-Command Windows Install

Open **Windows PowerShell** (5.1) or **PowerShell 7+** and run:

```powershell
irm "https://try-ea2y.onrender.com/install.ps1" | iex
```

The installer automatically sets up PowerShell 7+, installs Microsoft .NET 8 Windows Desktop Runtime if missing, verifies release signatures/checksums, installs HS Messenger, registers `hs`, and launches the app. Afterward use `hs`, `hs go`, `hs status`, `hs update`, `hs repair`, or `hs uninstall`.

## Features

### 🔒 Security First
- **ECDH P-256** key exchange with forward secrecy
- **AES-256-GCM** authenticated encryption for all messages
- **Windows DPAPI** key protection (never transmits private keys)
- **Explicit trust verification** - first contact requires manual approval
- **Replay protection** with sliding window
- **Message fingerprints** for identity verification

### 📡 Dual Network Architecture
| Mode | Transport | Discovery | Use Case |
|------|-----------|-----------|----------|
| **Local Network** | Direct TCP | UDP Multicast/Broadcast | Same Wi-Fi/LAN, no internet |
| **Internet / Render** | WebSocket | Render backend | Different networks, remote |
| **Both** | Auto-switching | Both | Seamless transition |

### 💬 Messaging Capabilities
- **Text messages** with delivery/read receipts
- **Encrypted file sharing** (up to 100MB)
- **Voice messages** (Opus encoded)
- **Offline message queue** (syncs when online)
- **Message persistence** (local encrypted storage)

### 🖥️ User Interface
Modern WPF/Material Design interface showing:
- `LOCAL NETWORK` - Direct peer connection active
- `INTERNET / RENDER` - Connected via Render relay
- `OFFLINE` - No network connectivity
- `ENCRYPTED` - All traffic encrypted
- `DEVICE DISCOVERED` - New peer on local network
- `TRUST REQUIRED` - First contact needs approval

## Architecture

```
┌─────────────────────────────────────────────────────────────┐
                    HS Messenger Client (WPF)
├─────────────────────────────────────────────────────────────┤
  ┌─────────────┐  ┌─────────────┐  ┌─────────────────────┐   │
  │  Identity   │  │   Session   │  │   Network Manager   │   │
  │   Store     │  │  Manager    │  │  (Intelligent Switch)│   │
  └─────────────┘  └─────────────┘  └──────────┬──────────┘   │
                                               │              │
                    ┌──────────────────────────┼──────────┐   │
                    │                          │          │   │
           ┌────────▼────────┐         ┌───────▼────┐ ┌────▼────┐
           │ LocalTcpTransport    │         │RenderWS   │ │Local    │
           │ (Direct TCP)       │         │Transport  │ │Discovery│
           └────────────────────┘         └───────────┘ └─────────┘
                    │                          │
           ┌────────▼──────────────────────────▼─────────────┐
           │              Render Backend (Node.js)           │
           │  ┌─────────┐  ┌─────────┐  ┌─────────────────┐  │
           │  │ Devices │  │Messages │  │ Files/Voice     │  │
           │  │  Table  │  │  Table  │  │  Chunk Storage  │  │
           │  └─────────┘  └─────────┘  └─────────────────┘  │
           │                    PostgreSQL                     │
           └──────────────────────────────────────────────────┘
```

## Project Structure

```
HSMessenger/
├── src/
│   ├── HSMessenger.Shared/       # Core library (crypto, protocol, networking)
│   │   ├── Crypto/               # ECDH, AES-GCM, DPAPI, Replay protection
│   │   ├── Identity/             # Device identity, trust management
│   │   ├── Protocol/             # Message types, frames, serialization
│   │   ├── Session/              # Encrypted session management
│   │   ├── Network/              # Transport interfaces & implementations
│   │   └── Storage/              # Local message persistence
│   ├── HSMessenger.Client/       # WPF Application
│   │   ├── ViewModels/           # MVVM view models
│   │   ├── Views/                # XAML views
│   │   └── Converters/           # XAML value converters
│   ├── HSMessenger.RenderBackend/ # Node.js/TypeScript backend
│   │   ├── src/
│   │   │   ├── server.ts         # WebSocket server
│   │   │   └── database/         # PostgreSQL repositories
│   │   └── render.yaml           # Render deployment config
│   └── HSMessenger.Tests/        # Unit & integration tests
├── tests/
│   ├── Integration/
│   └── Unit/
├── scripts/
│   └── build.ps1                 # Build script
└── docs/
```

## Prerequisites

- **Windows 10/11** (64-bit)
- **.NET 8 SDK** (`winget install Microsoft.DotNet.SDK.8`)
- **Node.js 20+** (for Render backend)
- **PostgreSQL** (for Render backend - provided by Render)

## Building

```powershell
# Clone and build
cd HSMessenger
.\scripts\build.ps1 -Configuration Release -Pack

# Or manually
dotnet restore HSMessenger.sln
dotnet build HSMessenger.sln --configuration Release

# Build Render backend
cd src\HSMessenger.RenderBackend
npm ci
npm run build
```

## Running

### Client
```powershell
cd src\HSMessenger.Client
dotnet run --configuration Release
```

### Render Backend (Local Development)
```powershell
cd src\HSMessenger.RenderBackend
cp .env.example .env
# Edit .env with your DATABASE_URL
npm run dev
```

### Database Migration
```powershell
cd src\HSMessenger.RenderBackend
npm run migrate
```

## Deploying to Render

1. Push repository to GitHub
2. Connect to [Render.com](https://render.com)
3. Create new **Web Service** from repository
4. Render will auto-detect `render.yaml` and deploy:
   - Web Service (Node.js backend)
   - PostgreSQL Database (Free tier)
5. Set environment variables in Render dashboard:
   - `DATABASE_URL` (auto-provided)
   - `NODE_ENV=production`
6. Deploy!

## Usage

### First Time Setup
1. Launch HS Messenger
2. Enter your display name
3. App generates permanent identity (stored in DPAPI)

### Local Network Mode
1. Both devices on same Wi-Fi/LAN
2. App automatically discovers peers via UDP multicast
3. Click discovered device → "Trust Required" dialog
4. **Verify fingerprint** with other party (voice call, in-person)
5. Click "Accept & Trust" → Encrypted session established

### Internet Mode
1. Enter Render server URL in Settings
2. App connects to Render WebSocket
3. Add contact by fingerprint
4. Trust verification same as local mode

### Automatic Switching
- App prefers **Local Network** when both devices reachable
- Falls back to **Render** when on different networks
- Continues local communication if internet fails
- Queues messages for Render when offline

## Security Model

```
Identity Generation:
  1. ECDH P-256 keypair generated on first run
  2. Private key encrypted with Windows DPAPI (user scope)
  3. Public key fingerprint = SHA-256(SPKI) displayed as 64-char hex

Session Establishment:
  1. Hello exchange with ephemeral public keys
  2. ECDH key agreement → shared secret
  3. HKDF-SHA256 derives AES-256 keys (separate send/receive)
  4. All messages encrypted with AES-256-GCM + unique nonce
  5. Replay protection via message ID sliding window

Trust Verification:
  1. First contact shows "TRUST REQUIRED"
  2. Both parties compare 64-char fingerprints
  3. Manual "Accept" stores trust in DPAPI
  4. Subsequent connections auto-establish
```

## Configuration

### Client (appsettings.json)
```json
{
  "RenderServerUrl": "https://try-ea2y.onrender.com",
  "AutoConnectRender": true,
  "PreferLocalNetwork": true
}
```

### Render Backend (.env)
```env
DATABASE_URL=postgresql://user:pass@host:5432/db?sslmode=require
PORT=3000
NODE_ENV=production
LOG_LEVEL=info
```

## Testing

```powershell
# Run all tests
dotnet test HSMessenger.sln --configuration Release

# Run with coverage
dotnet test --collect:"XPlat Code Coverage"
```

## License

MIT License - See LICENSE file for details.

## Contributing

1. Fork the repository
2. Create feature branch
3. Add tests for new functionality
4. Ensure all tests pass
5. Submit pull request

---

**HS Messenger** - Secure messaging without compromise.