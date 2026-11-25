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
- **Prompt Template Variables:** The System Instruction and Pinned Context can contain `{date}` (`yyyy-MM-dd`), `{time}` (`HH:mm`), `{app}` (the foreground app's process name), and `{lang}` (`English` / `Tiếng Việt`). They are filled in each time a session connects or reconnects, e.g. `Today is {date}; I'm working in {app}. Reply in {lang}.`
- **14-Day Usage Dashboard:** Settings → **📊 14-Day Stats** opens a compact window listing today plus up to 14 past days, each with total tokens (and a bar sized against the busiest day), active minutes, and estimated cost. It refreshes live while open.
- **History WAV Replay & Meeting Minutes:** In Session History, **▶ Play WAV** plays the recording for the selected session. It looks for a `session_yyyy-MM-dd_HHmm*.wav` in the recordings folder first, then the nearest recording made before the session ended. If none is found, you can pick a file. Press **⏹ Stop** to stop. **📋 Minutes** saves the selected transcript as a Meeting Minutes Markdown file with Date, Summary & Decisions, Action Items, and Full Transcript sections.
- **Custom Quick Actions + Color Critique:** In Settings → *Custom Quick Actions*, enter one `Label | Prompt` per line (e.g. `Tweet | Rewrite as a tweet: {text}`). Custom buttons replace the built-in `Alt+A` actions. `{text}` is replaced by the selection; without it, the selection is appended to the prompt. The **🎨 Color / UI** button is always shown: it samples the pixel color under the mouse when `Alt+A` is pressed (`#RRGGBB (rgb(R, G, B))`) and asks Gemini for WCAG contrast against white and black, readable text colors, and a 5-color palette.
- **Docked Transcript:** With *Dock transcript window to pill* on (the default), the Live Transcript opens attached below the pill (or above it near the bottom of the screen) and follows it when you drag the pill. Turn it off to keep a free-floating transcript that remembers its own position.
- **Hot Corner:** When enabled, resting the mouse in the top-right 12 px corner of the primary screen for about half a second brings back a hidden widget.
- **Fullscreen Auto-Hide:** When enabled, the pill hides when a fullscreen app (game, video, presentation) comes to the front and reappears when you leave it. It is never hidden during a live session. If you show it again on purpose while the app is still fullscreen, it stays visible.
- **Clipboard Mini-History:** Right-click `📋` to see the last 5 clipboard texts the widget has read (from `📋`, `Alt+Q`, `Alt+A`, `Alt+R`, `Alt+T`, plus whatever is on the clipboard when you open the menu). Click an item to send it to Gemini Live. The list is kept in memory only, is never saved to disk, and can be cleared from the menu.
- **Tools, Quota & Reliability:** Google Search Grounding, Safe Local Tools (`get_current_time`, `copy_to_clipboard`, `open_url`, `open_app`, `set_reminder`, `send_webhook`), Pomodoro 25m Focus Timer, Session Resumption + Auto-Reconnect, Backup API Key Pool (auto-rotate on quota/429), Usage/Token & Cost Tracker (with Tray tooltip), DPAPI-encrypted keys, and redacted Diagnostics Log.

## Global Hotkeys
| Hotkey | Action |
| :--- | :--- |
| `Ctrl + Alt + G` | Toggle Widget & Start/Stop Live Talk (customizable in Settings) |
| `Alt + M` | Mute / Unmute Microphone |
| `Alt + S` | Capture Screen / Active Window & Ask |
| `Alt + Q` | Quick Ask on Selected Text |
| `Alt + R` | Smart Rewrite Selected Text |
| `Alt + A` | Quick Actions popup on Selected Text (built-in or custom actions + 🎨 Color / UI critique) |
| `Alt + N` | Quick Voice Note (saved to Session History) |
| `Alt + Shift + C` | Screenshot OCR: snip a region → extracted text copied to clipboard |
| `Alt + T` | Translate selected text (VI ⇄ EN) and show it in a toast |
| Right-click `👁` | Region Watch (Live Vision on a selected region) |
| Right-click `📋` | Clipboard Mini-History (last 5 texts, click to send) |
| Top-right screen corner | Hot Corner: reveal the hidden widget (when enabled) |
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
