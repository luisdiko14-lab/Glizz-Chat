# Glizz Chat

A Windows-first community chat client built with **C# / .NET 10**, **ASP.NET Core SignalR**, **SQLite**, **Python build helpers**, and **Microsoft Edge WebView2**. The desktop UI uses a dark, translucent glass visual style and supports a Windows app icon and shortcuts.

> **Project status:** early development. Use the CI-generated release for the current state, not a promise that every Discord-scale feature is production-ready.

## What is implemented

- Account registration and sign-in, with PBKDF2 password hashing and signed 30-day bearer sessions.
- A first-run **Remember this device? Yes / No** choice. Yes stores the WebView2 profile, cookies and session in the current Windows user's local app-data folder. No uses a temporary WebView2 profile and session storage that is cleared when the app closes.
- Persistent SQLite users, servers, memberships, roles, channels, conversations and message history.
- Community servers, invite codes, text and voice channels, member lists, basic role creation/assignment and permission checks.
- Direct/group conversations, message history, emoji picker, live message delivery, typing indicators and online/offline presence.
- 1:1 audio/video calling and voice-channel audio rooms using WebRTC, with SignalR as the signaling transport.
- Native Windows confirmation before the app accesses the microphone or camera.
- A C# WinForms desktop host with Microsoft Edge WebView2. The browser surface is local app content; the API/server can be local or self-hosted.

## Architecture

`src/GlizzChat.Desktop` is the Windows application. `src/GlizzChat.Server` is the ASP.NET Core API and SignalR hub. The default bundled server runs at `http://127.0.0.1:5080` and stores its database and signing key under `%LOCALAPPDATA%\GlizzChat\ServerData`.

The bundled localhost server is useful for trying Glizz Chat on one Windows PC. **It is not a hosted multi-user service.** To chat between different devices, deploy the server on a machine reachable by everyone, configure HTTPS, and set that server's HTTPS URL in **Settings → Server URL** on each desktop client. The server's SQLite database must be on persistent storage.

A Docker image for the server is included:

```bash
docker build -t glizz-chat-server .
docker run -d --name glizz-chat-server \
  -p 8080:8080 \
  -e ASPNETCORE_URLS=http://0.0.0.0:8080 \
  -e GLIZZ_DATA_PATH=/data \
  -v glizz-chat-data:/data \
  --restart unless-stopped glizz-chat-server
```

For public deployments, put the server behind a trusted HTTPS reverse proxy and configure the client with that HTTPS origin. Do not expose the SQLite data directory or signing key. Back up the persistent `/data` volume.

## Build on Windows

Requirements: Windows 10/11 x64, **.NET 10 SDK**, Python 3.13 or newer, PowerShell 5.1+ or PowerShell 7, and internet access for NuGet/Python packages.

```powershell
git clone https://github.com/luisdiko14-lab/Glizz-Chat.git
cd Glizz-Chat
.scripts\build.bat
```

Or run `powershell -ExecutionPolicy Bypass -File scripts/build.ps1`. The script checks that the .NET 10 SDK and Python are available, installs the Pillow build dependency, generates the Windows icon, builds and publishes both C# projects self-contained for win-x64, stages the app/server sidecar and creates `artifacts/dist/Glizz-Chat-win-x64.zip`.

`scripts/Install-Dependencies.ps1` installs missing prerequisites: .NET 10 Windows Desktop Runtime, Microsoft Edge WebView2 Runtime and Python. Use `-InstallSdk` only on developer/build machines; the SDK is not required just to run the packaged app.

## Installers and releases

The GitHub Actions workflow in `.github/workflows/release.yml` is intended to build on pushes to `main` and on version tags. It packages:

- `Glizz-Chat-Setup.exe` — guided Inno Setup installer with Start Menu/Desktop shortcuts.
- `Glizz-Chat-Setup.msi` — Windows Installer package with a simple install-directory wizard.
- `Glizz-Chat-win-x64.zip` — portable app folder.
- `SHA256SUMS.txt` — SHA-256 checksums for the release files.

Both installers run the same prerequisite script and skip dependencies already detected. Administrator privileges are requested to install prerequisites for all users. The .NET SDK is optional and is not installed by default.

## Calling and network notes

WebRTC sends media peer-to-peer when a network path can be established. The initial signalling implementation uses a public STUN server; **a TURN relay is not bundled**. Users behind restrictive NATs, enterprise firewalls or some mobile networks may need a TURN service configured before calls can connect reliably. For production calling, deploy a trusted TURN service and update the ICE server configuration in `src/GlizzChat.Desktop/wwwroot/app.js`.

The current calling UI supports 1:1 direct calls and audio voice channels. Group voice-channel connections use a basic peer-to-peer mesh, so they are intended for small rooms rather than large broadcasts. File uploads/attachments, screen sharing, push notifications, moderation/audit tooling and end-to-end encryption are not implemented yet. Do not use this early build for sensitive communications.

## Project layout

- `src/GlizzChat.Server` — .NET 10 minimal API, SignalR hub, SQLite data access and token service.
- `src/GlizzChat.Desktop` — .NET 10 Windows Forms + WebView2 shell and web UI.
- `scripts` — Python icon/packaging/diagnostic helpers, PowerShell dependency/build scripts and batch launchers.
- `installer` — Inno Setup and WiX definitions.
- `.github/workflows` — build and release automation.

## Security reminders

Use HTTPS for remote server URLs. Keep the server signing key and SQLite file private, use strong unique passwords, and make regular database backups. This initial implementation is not independently security-audited and does not provide end-to-end encrypted messaging.
