# Gemini Live Widget (Windows .NET)

Floating, Always-on-Top AI Voice Assistant for Windows powered by **Gemini Multimodal Live API** (`BidiGenerateContent`), built with **.NET 10 (`net10.0-windows`, WPF + WinForms Tray + NAudio)**.

## Key Features
- **Floating Pill & Mini Orb UI:** Glassmorphism pill with live waveform, 4 themes (`Dark Glass`, `Midnight Blue`, `Minimal Light`, `Neon`), opacity slider, compact mode, Snap-to-Edge, Multi-Monitor guard, Windows 11 Acrylic backdrop, and `WDA_EXCLUDEFROMCAPTURE` to keep the widget invisible in screenshots/recordings.
- **2-Way Real-Time Audio + Barge-in:** 16kHz PCM mic capture + 24kHz PCM playback with instant buffer clear on interruption, Silence Gate (local VAD + adjustable threshold), Volume Ducking, WASAPI Loopback (system audio), Push-to-Talk, AI Voice Speed (`1.0x`/`1.2x`/`1.4x`), and 2-way WAV recording.
- **Vision & Context:** Active screen/window capture (`Alt+S`), Region Snip with red-pen annotation (`✂` + `Shift+Drag`), Live Vision 2s stream (`👁`), Webcam snapshot (right-click `📷`), Clipboard text & image (`📋`), Selected Text Quick Ask (`Alt+Q`), Smart Rewrite (`Alt+R`), Drag & Drop files, Local Knowledge Base, and Pinned Context.
- **Live Transcript & History:** Real-time speech-to-paragraph window (`📄`), 2-column Side-by-Side view (`🌐`), Hybrid text chat, Meeting Summary (`📝`), Obsidian Daily Note export (`📓`), and searchable Session History (`📚`).
- **Tools, Quota & Reliability:** Google Search Grounding, Safe Local Tools (`get_current_time`, `copy_to_clipboard`, `open_url`, `open_app`, `set_reminder`, `send_webhook`), Pomodoro 25m Focus Timer, Session Resumption + Auto-Reconnect, Backup API Key Pool (auto-rotate on quota/429), Usage/Token & Cost Tracker (with Tray tooltip), DPAPI-encrypted keys, and redacted Diagnostics Log.

## Global Hotkeys
| Hotkey | Action |
| :--- | :--- |
| `Ctrl + Alt + G` | Toggle Widget & Start/Stop Live Talk (customizable in Settings) |
| `Alt + M` | Mute / Unmute Microphone |
| `Alt + S` | Capture Screen / Active Window & Ask |
| `Alt + Q` | Quick Ask on Selected Text |
| `Alt + R` | Smart Rewrite Selected Text |
| `Esc` | Stop & Hide to System Tray |

## Run & Test
```powershell
dotnet build GeminiLiveWidget.sln
dotnet run --project tests/SelfTest/SelfTest.csproj
dotnet run --project src/GeminiLiveWidget/GeminiLiveWidget.csproj
```

## Build Standalone Single-File `.exe`
```powershell
./publish.ps1 -Version 1.1.0
```
