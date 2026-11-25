# Gemini Live Widget (Windows .NET)

Floating, Always-on-Top AI Voice Assistant for Windows powered by **Gemini Multimodal Live API** (`BidiGenerateContent`), built with **.NET 10 (`net10.0-windows`, WPF + WinForms Tray + NAudio)**.

## Key Features
- **Floating Pill & Mini Orb UI:** Glassmorphism pill with live waveform, 4 themes (`Dark Glass`, `Midnight Blue`, `Minimal Light`, `Neon`), opacity slider, compact mode, Snap-to-Edge, Multi-Monitor guard, Windows 11 Acrylic backdrop, and `WDA_EXCLUDEFROMCAPTURE` to keep the widget invisible in screenshots/recordings.
- **2-Way Real-Time Audio + Barge-in:** 16kHz PCM mic capture + 24kHz PCM playback with instant buffer clear on interruption, Silence Gate (local VAD + adjustable threshold), Volume Ducking, WASAPI Loopback (system audio), Push-to-Talk, AI Voice Speed (`1.0x`/`1.2x`/`1.4x`), and 2-way WAV recording.
- **Vision & Context:** Active screen/window capture (`Alt+S`), Region Snip with red-pen annotation (`✂` + `Shift+Drag`), Live Vision 2s stream (`👁`), Webcam snapshot (right-click `📷`), Clipboard text & image (`📋`), Selected Text Quick Ask (`Alt+Q`), Smart Rewrite (`Alt+R`), Drag & Drop files, Local Knowledge Base, and Pinned Context.
- **Region Watch:** Right-click `👁` to select a screen region; Live Vision then streams only that region every 2s (great for a log tail, a chart, or a video call). Turning Live Vision off clears the region.
- **Quick Actions (`Alt+A`):** Select text anywhere and press `Alt+A` to open a compact popup at the cursor with one-click **Translate VI/EN**, **Explain briefly**, **Find bugs**, **3-bullet summary**, and **🧮 Convert / Math** (currency & unit conversion or solving a math expression), all via Gemini `generateContent`, plus Copy.
- **Screenshot OCR (`Alt+Shift+C`):** Snip any screen region; Gemini extracts all visible text and tables, copies the result to the clipboard, and confirms with a toast.
- **Clipboard Translate (`Alt+T`):** Select text anywhere and press `Alt+T` to see a natural Vietnamese translation (or English, if the text is already Vietnamese) in a toast.
- **Startup Health Check:** On launch the app checks in the background that the API key works, the network is reachable, and a microphone and speaker are present. A toast appears only when something needs attention. Results are also written to the Diagnostics Log.
- **Auto-Clean:** History transcripts (`*.md`) and WAV recordings (`*.wav`) older than **N days** (Settings → *Auto-clean*, default 30; `0` turns it off) are deleted on startup.
- **Whisper / Silent Mode:** Mutes Gemini's voice and keeps everything else working (transcript, subtitles, recording). Good for quiet rooms or late nights.
- **Auto-Theme:** Follows the Windows light/dark app theme (`Minimal Light` ↔ `Dark Glass`) and switches as soon as you change it in Windows.
- **Auto-Dim when Idle:** The pill fades to 35% opacity after 5 seconds idle without the mouse over it, and comes back when you hover or start a session.
- **Countdown Badge:** While a Pomodoro (`🍅`) or a Gemini-scheduled reminder (`⏰`) is running, the pill shows the remaining time (e.g. `🍅 24:59`).
- **Custom Vocabulary:** Add names, jargon, or product terms in Settings. They are sent with the system instruction so Gemini recognizes and spells them correctly.
- **Tray Quick Toggles & Mode Macros:** The tray menu toggles **Dictation**, **Silent Mode**, **Silence Gate**, and **Auto-Theme** with one click. **Mode Macros** apply presets: **Meeting** (system audio + silence gate + 2-column transcript) and **Coding** (context-aware app hint + active-window capture + Dev persona prompt).
- **Quick Note (`Alt+N`):** Press `Alt+N`, speak a note, and it is transcribed and saved to Session History automatically (press `Alt+N` again to finish early; max 60s).
- **Live Transcript & History:** Real-time speech-to-paragraph window (`📄`), 2-column Side-by-Side view (`🌐`), Hybrid text chat, Meeting Summary (`📝`), Obsidian Daily Note export (`📓`), **⭐ Bookmarks** (inserts a `⭐ [HH:mm:ss] — Bookmark` marker you can find later in saved history), and searchable Session History (`📚`). The transcript window remembers its position, size, and 2-column mode across restarts.
- **Toast Notifications:** Reminders, Pomodoro completion, Quick Note saves, OCR/translation results, health warnings, and first-run onboarding appear as non-blocking toasts in the bottom-right corner (click to dismiss) instead of modal dialogs.
- **Mic & Speaker Test:** Settings includes **🎙 Test Mic** (live level meter for the selected microphone) and **🔊 Test Speaker** (short chime on the selected output device).
- **Tools, Quota & Reliability:** Google Search Grounding, Safe Local Tools (`get_current_time`, `copy_to_clipboard`, `open_url`, `open_app`, `set_reminder`, `send_webhook`), Pomodoro 25m Focus Timer, Session Resumption + Auto-Reconnect, Backup API Key Pool (auto-rotate on quota/429), Usage/Token & Cost Tracker (with Tray tooltip), DPAPI-encrypted keys, and redacted Diagnostics Log.

## Global Hotkeys
| Hotkey | Action |
| :--- | :--- |
| `Ctrl + Alt + G` | Toggle Widget & Start/Stop Live Talk (customizable in Settings) |
| `Alt + M` | Mute / Unmute Microphone |
| `Alt + S` | Capture Screen / Active Window & Ask |
| `Alt + Q` | Quick Ask on Selected Text |
| `Alt + R` | Smart Rewrite Selected Text |
| `Alt + A` | Quick Actions popup on Selected Text (Translate / Explain / Find bugs / Summarize) |
| `Alt + N` | Quick Voice Note (saved to Session History) |
| `Alt + Shift + C` | Screenshot OCR: snip a region → extracted text copied to clipboard |
| `Alt + T` | Translate selected text (VI ⇄ EN) and show it in a toast |
| Right-click `👁` | Region Watch (Live Vision on a selected region) |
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
