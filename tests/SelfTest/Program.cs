using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using GeminiLiveWidget.Models;
using GeminiLiveWidget.Services;

namespace SelfTest;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static void Assert(bool condition, string name)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        else
        {
            _failed++;
            Console.Error.WriteLine($"[FAIL] {name}");
        }
    }

    private static int Main()
    {
        TestSettingsStoreDpapi();
        TestGeminiLiveProtocol();
        TestLocalizationKeyParity();
        TestHotkeyParsing();
        TestAudioRms();
        TestUpdateService();
        TestWave1Protocol();
        TestUsageTracker();
        TestSilenceGateRms();
        TestClassifyDroppedFile();
        TestHistoryService();
        TestLocalToolsService();
        TestWave3Protocol();
        TestWave3LocalizationKeys();
        TestWave4Features();
        TestWave5Features();
        TestPass1Features();
        TestPass2Features();
        TestPass3Features();

        Console.WriteLine($"\nSummary: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private static void TestSettingsStoreDpapi()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "glw-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(tempDir);
            var originalKey = "AIzaSyTestKey_1234567890";
            var encrypted = SettingsStore.EncryptApiKey(originalKey);
            Assert(!string.IsNullOrEmpty(encrypted) && encrypted != originalKey, "DPAPI encrypts API key");
            Assert(SettingsStore.DecryptApiKey(encrypted) == originalKey, "DPAPI round-trip decrypts API key");

            var settings = new AppSettings
            {
                EncryptedApiKey = encrypted,
                Voice = "Kore",
                Language = "en",
                WindowLeft = 123.5,
                WindowTop = 45.0
            };
            store.Save(settings);
            var loaded = store.Load();
            Assert(loaded.Voice == "Kore" && loaded.Language == "en" && loaded.WindowLeft == 123.5, "SettingsStore save/load");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static void TestGeminiLiveProtocol()
    {
        var uri = GeminiLiveProtocol.BuildWebSocketUri("abc+123");
        Assert(uri.AbsoluteUri.Contains("key=abc%2B123", StringComparison.Ordinal), "BuildWebSocketUri escapes API key");

        var setup = GeminiLiveProtocol.BuildSetupMessage("gemini-2.5-flash", "Puck", "Be concise");
        Assert(setup.Contains("models/gemini-2.5-flash", StringComparison.Ordinal) && setup.Contains("Puck", StringComparison.Ordinal),
            "BuildSetupMessage includes normalized model and voice");
        Assert(setup.Contains("\"inputAudioTranscription\":{}", StringComparison.Ordinal) &&
               setup.Contains("\"outputAudioTranscription\":{}", StringComparison.Ordinal),
            "BuildSetupMessage enables input/output audio transcription");

        var audioMsg = GeminiLiveProtocol.BuildRealtimeAudioMessage([1, 2, 3, 4], 4);
        Assert(audioMsg.Contains("audio/pcm;rate=16000", StringComparison.Ordinal), "BuildRealtimeAudioMessage mimeType");

        var imgMsg = GeminiLiveProtocol.BuildRealtimeImageMessage([0xFF, 0xD8, 0xFF]);
        Assert(imgMsg.Contains("image/jpeg", StringComparison.Ordinal), "BuildRealtimeImageMessage mimeType");

        var textMsg = GeminiLiveProtocol.BuildClientTextMessage("Hello");
        Assert(textMsg.Contains("Hello", StringComparison.Ordinal) && textMsg.Contains("turnComplete", StringComparison.Ordinal),
            "BuildClientTextMessage structure");

        var setupResp = GeminiLiveProtocol.ParseServerMessage("{\"setupComplete\":{}}");
        Assert(setupResp.IsSetupComplete, "ParseServerMessage detects setupComplete");

        var interruptResp = GeminiLiveProtocol.ParseServerMessage("{\"serverContent\":{\"interrupted\":true}}");
        Assert(interruptResp.IsInterrupted, "ParseServerMessage detects interrupted (barge-in)");

        var audioB64 = Convert.ToBase64String([10, 20, 30, 40]);
        var audioResp = GeminiLiveProtocol.ParseServerMessage(
            $"{{\"serverContent\":{{\"modelTurn\":{{\"parts\":[{{\"inlineData\":{{\"mimeType\":\"audio/pcm;rate=24000\",\"data\":\"{audioB64}\"}}}}]}}}}}}");
        Assert(audioResp.AudioChunks.Count == 1 && audioResp.AudioChunks[0].Length == 4,
            "ParseServerMessage extracts PCM 24kHz audio chunk");

        var transcriptResp = GeminiLiveProtocol.ParseServerMessage(
            "{\"serverContent\":{\"inputTranscription\":{\"text\":\"Xin chào\"},\"outputTranscription\":{\"text\":\" Hello there\"}}}");
        Assert(transcriptResp.InputTranscript == "Xin chào" && transcriptResp.OutputTranscript == " Hello there" &&
               transcriptResp.ErrorMessage is null,
            "ParseServerMessage extracts input/output transcription");
        Assert(audioResp.InputTranscript is null && audioResp.OutputTranscript is null,
            "ParseServerMessage transcripts null when absent");

        var modelsUri = GeminiLiveProtocol.BuildModelsListUri("abc+123");
        Assert(modelsUri.AbsoluteUri.StartsWith("https://generativelanguage.googleapis.com/v1beta/models?", StringComparison.Ordinal) &&
               modelsUri.AbsoluteUri.Contains("key=abc%2B123", StringComparison.Ordinal),
            "BuildModelsListUri escapes API key");

        const string modelsJson = """
            {
              "models": [
                { "name": "models/gemini-2.5-flash", "supportedGenerationMethods": ["generateContent", "countTokens"] },
                { "name": "models/gemini-2.0-flash-live-001", "supportedGenerationMethods": ["bidiGenerateContent"] },
                { "name": "models/gemini-2.5-flash-native-audio-preview-12-2025", "supportedGenerationMethods": ["countTokens", "BIDIGENERATECONTENT"] },
                { "name": "models/no-methods" },
                { "supportedGenerationMethods": ["bidiGenerateContent"] }
              ]
            }
            """;
        var liveModels = GeminiLiveProtocol.ParseLiveModels(modelsJson);
        Assert(liveModels.Count == 2 &&
               liveModels.Contains("models/gemini-2.0-flash-live-001") &&
               liveModels.Contains("models/gemini-2.5-flash-native-audio-preview-12-2025"),
            "ParseLiveModels filters bidiGenerateContent models (case-insensitive)");
        Assert(GeminiLiveProtocol.ParseLiveModels("not json").Count == 0 &&
               GeminiLiveProtocol.ParseLiveModels("{}").Count == 0,
            "ParseLiveModels handles malformed/empty input");
    }

    private static void TestWave1Protocol()
    {
        var plain = GeminiLiveProtocol.BuildSetupMessage("gemini-2.5-flash", "Puck", "Be concise");
        Assert(plain.Contains("\"contextWindowCompression\":{\"slidingWindow\":{}}", StringComparison.Ordinal),
            "BuildSetupMessage enables sliding-window context compression");
        Assert(plain.Contains("\"sessionResumption\":{}", StringComparison.Ordinal),
            "BuildSetupMessage requests session resumption without handle");
        Assert(!plain.Contains("googleSearch", StringComparison.Ordinal) && !plain.Contains("\"tools\"", StringComparison.Ordinal),
            "BuildSetupMessage omits tools when Google Search disabled");

        var grounded = GeminiLiveProtocol.BuildSetupMessage(
            "gemini-2.5-flash", "Puck", "Be concise", enableGoogleSearch: true, resumptionHandle: "handle-abc");
        Assert(grounded.Contains("\"tools\":[{\"googleSearch\":{}}]", StringComparison.Ordinal),
            "BuildSetupMessage includes googleSearch tool when enabled");
        Assert(grounded.Contains("\"sessionResumption\":{\"handle\":\"handle-abc\"}", StringComparison.Ordinal),
            "BuildSetupMessage includes resumption handle");

        var usage = GeminiLiveProtocol.ParseServerMessage(
            "{\"usageMetadata\":{\"promptTokenCount\":120,\"responseTokenCount\":80,\"totalTokenCount\":200}}");
        Assert(usage.PromptTokens == 120 && usage.ResponseTokens == 80 && usage.TotalTokens == 200 && usage.ErrorMessage is null,
            "ParseServerMessage extracts root-level usageMetadata");

        var usageWithContent = GeminiLiveProtocol.ParseServerMessage(
            "{\"serverContent\":{\"turnComplete\":true},\"usageMetadata\":{\"totalTokenCount\":42}}");
        Assert(usageWithContent.IsTurnComplete && usageWithContent.TotalTokens == 42,
            "ParseServerMessage extracts usageMetadata alongside serverContent");

        var resumption = GeminiLiveProtocol.ParseServerMessage(
            "{\"sessionResumptionUpdate\":{\"newHandle\":\"h-123\",\"resumable\":true}}");
        Assert(resumption.ResumptionHandle == "h-123", "ParseServerMessage extracts sessionResumptionUpdate.newHandle");

        var goAway = GeminiLiveProtocol.ParseServerMessage("{\"goAway\":{\"timeLeft\":\"10s\"}}");
        Assert(goAway.IsGoAway && goAway.ErrorMessage is null, "ParseServerMessage detects goAway");

        var none = GeminiLiveProtocol.ParseServerMessage("{\"setupComplete\":{}}");
        Assert(!none.IsGoAway && none.ResumptionHandle is null && none.TotalTokens == 0,
            "ParseServerMessage wave-1 fields default when absent");
    }

    private static void TestUsageTracker()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "glw-usage-" + Guid.NewGuid().ToString("N"));
        try
        {
            var now = new DateTime(2026, 11, 25, 10, 0, 0);
            var tracker = new UsageTrackerService(tempDir, () => now);

            var updates = 0;
            tracker.UsageUpdated += _ => updates++;

            tracker.RecordUsageMetadata(100, 50, 150);
            tracker.RecordUsageMetadata(10, 5, 15);
            tracker.RecordAudioSent(3200);
            tracker.RecordAudioReceived(4800);
            tracker.RecordImageSent();
            tracker.RecordTextSent();
            tracker.AddActiveSeconds(90);

            var snap = tracker.GetSnapshot();
            Assert(snap.Date == "2026-11-25" && snap.PromptTokens == 110 && snap.ResponseTokens == 55 && snap.TotalTokens == 165,
                "UsageTracker accumulates token usage");
            Assert(snap.ImagesSent == 1 && snap.TextMessagesSent == 1 && snap.TotalSeconds == 90 &&
                   snap.EstimatedAudioBytesSent == 3200 && snap.EstimatedAudioBytesReceived == 4800,
                "UsageTracker records images/text/seconds/audio bytes");
            Assert(updates >= 5, "UsageTracker raises UsageUpdated");

            tracker.Flush();
            var reloaded = new UsageTrackerService(tempDir, () => now).GetSnapshot();
            Assert(File.Exists(Path.Combine(tempDir, "usage.json")) &&
                   reloaded.TotalTokens == 165 && reloaded.EstimatedAudioBytesSent == 3200 && reloaded.TotalSeconds == 90,
                "UsageTracker persists to usage.json");

            now = now.AddDays(1);
            var rolled = tracker.GetSnapshot();
            Assert(rolled.Date == "2026-11-26" && rolled.TotalTokens == 0 && rolled.ImagesSent == 0,
                "UsageTracker auto-resets on new day");

            tracker.RecordUsageMetadata(1, 1, 2);
            tracker.ResetToday();
            var reset = tracker.GetSnapshot();
            Assert(reset.TotalTokens == 0 && reset.Date == "2026-11-26", "UsageTracker ResetToday clears counters");
            Assert(new UsageTrackerService(tempDir, () => now).GetSnapshot().TotalTokens == 0,
                "UsageTracker ResetToday persists");

            var summary = UsageTrackerService.FormatSummary(snap);
            Assert(summary.Contains("1", StringComparison.Ordinal) && summary.Contains('|'),
                "UsageTracker FormatSummary produces usage line");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static void TestLocalizationKeyParity()
    {
        var enKeys = LocalizationService.EnglishTable.Keys.ToHashSet(StringComparer.Ordinal);
        var viKeys = LocalizationService.VietnameseTable.Keys.ToHashSet(StringComparer.Ordinal);
        Assert(enKeys.SetEquals(viKeys), "Localization EN/VI key parity");
        Assert(enKeys.All(k => !string.IsNullOrWhiteSpace(LocalizationService.EnglishTable[k])), "Localization EN non-empty");
        Assert(viKeys.All(k => !string.IsNullOrWhiteSpace(LocalizationService.VietnameseTable[k])), "Localization VI non-empty");
    }

    private static void TestHotkeyParsing()
    {
        Assert(HotkeyService.TryParseHotkey("Alt+Space", out var mod1, out var vk1) && mod1 == 0x0001 && vk1 == 0x20,
            "TryParseHotkey Alt+Space");
        Assert(HotkeyService.TryParseHotkey("Alt+M", out var mod2, out var vk2) && mod2 == 0x0001 && vk2 == 0x4D,
            "TryParseHotkey Alt+M");
        Assert(!HotkeyService.TryParseHotkey("InvalidKeyOnly", out _, out _),
            "TryParseHotkey rejects invalid key");
    }

    private static void TestAudioRms()
    {
        var silence = new byte[64];
        Assert(AudioService.ComputeRmsLevel(silence, silence.Length) == 0f, "ComputeRmsLevel silence is 0");

        var loud = new byte[] { 0x00, 0x40, 0x00, 0x40 }; // +16384
        Assert(AudioService.ComputeRmsLevel(loud, loud.Length) > 0.5f, "ComputeRmsLevel non-zero signal");
    }

    private static void TestSilenceGateRms()
    {
        Assert(AudioService.ComputeRawRms(new byte[64], 64) == 0f, "ComputeRawRms silence is 0");
        Assert(AudioService.ComputeRawRms([0x10], 1) == 0f, "ComputeRawRms handles <2 bytes");

        // Constant +16384 => RMS exactly 0.5.
        var half = new byte[] { 0x00, 0x40, 0x00, 0x40, 0x00, 0x40 };
        Assert(Math.Abs(AudioService.ComputeRawRms(half, half.Length) - 0.5f) < 1e-4f, "ComputeRawRms constant half-scale = 0.5");

        // Quiet hiss (amplitude 100 ≈ 0.003) sits below the default 0.02 gate; speech-level audio above it.
        var quiet = new byte[320];
        for (var i = 0; i < quiet.Length; i += 2)
        {
            short s = (short)(i % 4 == 0 ? 100 : -100);
            quiet[i] = (byte)(s & 0xFF);
            quiet[i + 1] = (byte)((s >> 8) & 0xFF);
        }

        using var audio = new AudioService { EnableSilenceGate = true };
        Assert(audio.EnableSilenceGate && Math.Abs(audio.SilenceGateThreshold - 0.02f) < 1e-6f,
            "AudioService silence gate defaults (threshold 0.02)");
        Assert(AudioService.ComputeRawRms(quiet, quiet.Length) < audio.SilenceGateThreshold,
            "Silence gate: quiet audio below threshold");
        Assert(AudioService.ComputeRawRms(half, half.Length) >= audio.SilenceGateThreshold,
            "Silence gate: loud audio passes threshold");

        audio.SilenceGateThreshold = 5f;
        var clampedHigh = audio.SilenceGateThreshold;
        audio.SilenceGateThreshold = -1f;
        Assert(clampedHigh == 1f && audio.SilenceGateThreshold == 0f, "Silence gate threshold clamped to 0..1");
    }

    private static void TestClassifyDroppedFile()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "glw-drop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var pngPath = Path.Combine(tempDir, "shot.PNG");
            using (var bmp = new System.Drawing.Bitmap(40, 20))
            {
                bmp.SetPixel(1, 1, System.Drawing.Color.Red);
                bmp.Save(pngPath, System.Drawing.Imaging.ImageFormat.Png);
            }

            var image = CaptureService.ClassifyDroppedFile(pngPath);
            Assert(image.IsImage && !image.IsText && image.ContentOrEmpty.Length == 0,
                "ClassifyDroppedFile detects image (case-insensitive ext)");

            var jpeg = CaptureService.LoadImageFileAsJpeg(pngPath);
            Assert(jpeg.Length > 4 && jpeg[0] == 0xFF && jpeg[1] == 0xD8, "LoadImageFileAsJpeg re-encodes PNG to JPEG");

            var missingImage = CaptureService.ClassifyDroppedFile(Path.Combine(tempDir, "missing.jpg"));
            Assert(!missingImage.IsImage && !missingImage.IsText, "ClassifyDroppedFile rejects missing image");

            var txtPath = Path.Combine(tempDir, "notes.md");
            File.WriteAllText(txtPath, "Xin chào Gemini");
            var text = CaptureService.ClassifyDroppedFile(txtPath);
            Assert(!text.IsImage && text.IsText && text.ContentOrEmpty == "Xin chào Gemini",
                "ClassifyDroppedFile reads text file content");

            var bigPath = Path.Combine(tempDir, "big.log");
            File.WriteAllText(bigPath, new string('a', CaptureService.MaxDroppedTextBytes + 1000));
            var big = CaptureService.ClassifyDroppedFile(bigPath);
            Assert(big.IsText && big.ContentOrEmpty.Length == CaptureService.MaxDroppedTextBytes,
                "ClassifyDroppedFile truncates text to 64KB");

            var exePath = Path.Combine(tempDir, "tool.exe");
            File.WriteAllBytes(exePath, [0x4D, 0x5A]);
            var exe = CaptureService.ClassifyDroppedFile(exePath);
            Assert(!exe.IsImage && !exe.IsText && exe.ContentOrEmpty.Length == 0,
                "ClassifyDroppedFile rejects unsupported type");
            Assert(!CaptureService.ClassifyDroppedFile("").IsText, "ClassifyDroppedFile handles empty path");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static void TestHistoryService()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "glw-hist-" + Guid.NewGuid().ToString("N"));
        try
        {
            var now = new DateTime(2026, 11, 25, 10, 0, 0);
            var history = new HistoryService(tempDir, () => now);

            Assert(history.ListRecentFiles().Count == 0, "HistoryService ListRecentFiles empty when no dir");
            Assert(history.SaveSession("   ") is null, "HistoryService ignores empty transcript");

            var first = history.SaveSession("Bạn: Xin chào\n\nGemini: Chào bạn!");
            Assert(first is not null && Path.GetFileName(first) == "2026-11-25_100000.md" &&
                   File.ReadAllText(first) == "Bạn: Xin chào\n\nGemini: Chào bạn!",
                "HistoryService SaveSession writes yyyy-MM-dd_HHmmss.md (UTF-8)");

            var collision = history.SaveSession("second");
            Assert(collision is not null && Path.GetFileName(collision) == "2026-11-25_100000_2.md",
                "HistoryService SaveSession avoids filename collisions");

            now = now.AddMinutes(5);
            var latest = history.SaveSession("third");

            var recent = history.ListRecentFiles();
            Assert(recent.Count == 3 && recent[0] == latest, "HistoryService ListRecentFiles newest first");
            Assert(history.ListRecentFiles(2).Count == 2 && history.ListRecentFiles(0).Count == 0,
                "HistoryService ListRecentFiles honors maxCount");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static void TestPass1Features()
    {
        var defaults = new AppSettings();
        Assert(!defaults.AutoTheme && !defaults.SilentMode && !defaults.AutoDimWhenIdle &&
               defaults.CustomVocabulary == string.Empty && defaults.RetentionDays == 30 &&
               defaults.OcrHotkey == "Alt+Shift+C" && defaults.TranslateHotkey == "Alt+T",
            "Pass1 AppSettings defaults");

        string[] keys =
        [
            "BtnRunHealthCheck", "HealthCheckTitle", "HealthAllOk", "HealthIssueFound", "LblAutoTheme",
            "LblSilentMode", "LblAutoDim", "LblVocabulary", "LblRetentionDays", "LblOcrHotkey",
            "LblTranslateHotkey", "BtnResetPrompt", "BtnBookmark", "QaConvert", "OcrCopied",
            "TrayQuickToggles", "TrayMacros", "MacroMeeting", "MacroCoding"
        ];
        Assert(keys.All(k => LocalizationService.EnglishTable.ContainsKey(k) && LocalizationService.VietnameseTable.ContainsKey(k)),
            "Pass1 localization keys present in EN & VI");
        Assert(LocalizationService.EnglishTable["HealthIssueFound"].Contains("{0}", StringComparison.Ordinal) &&
               LocalizationService.VietnameseTable["HealthIssueFound"].Contains("{0}", StringComparison.Ordinal),
            "HealthIssueFound has {0} placeholder in EN & VI");

        var imageBody = GeminiLiveProtocol.BuildGenerateContentBodyWithImage([1, 2, 3], "Extract text");
        var parts = System.Text.Json.Nodes.JsonNode.Parse(imageBody)?["contents"]?[0]?["parts"];
        Assert(parts?[0]?["inlineData"]?["mimeType"]?.GetValue<string>() == "image/jpeg" &&
               parts?[0]?["inlineData"]?["data"]?.GetValue<string>() == "AQID" &&
               parts?[1]?["text"]?.GetValue<string>() == "Extract text",
            "BuildGenerateContentBodyWithImage inlineData + text parts");

        var previousLang = LocalizationService.CurrentLanguage;
        try
        {
            LocalizationService.CurrentLanguage = "en";
            Assert(HealthCheckService.BuildSummary(true, true, true, true, true) == LocalizationService.Get("HealthAllOk"),
                "HealthCheck summary all OK");
            var warn = HealthCheckService.BuildSummary(false, false, false, false, true);
            Assert(warn.Contains("API key missing", StringComparison.Ordinal) && warn.Contains("no microphone", StringComparison.Ordinal),
                "HealthCheck summary lists issues");
            Assert(!new HealthCheckResult(true, false, true, true, true, "x").AllOk, "HealthCheckResult.AllOk false on invalid key");
        }
        finally
        {
            LocalizationService.CurrentLanguage = previousLang;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "glw-clean-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert(HistoryService.CleanupOldFiles(tempDir, 30) == 0, "CleanupOldFiles no-op when dir missing");
            Directory.CreateDirectory(tempDir);
            var oldMd = Path.Combine(tempDir, "old.md");
            var oldWav = Path.Combine(tempDir, "old.wav");
            var fresh = Path.Combine(tempDir, "fresh.md");
            File.WriteAllText(oldMd, "a");
            File.WriteAllText(oldWav, "b");
            File.WriteAllText(fresh, "c");
            File.SetLastWriteTime(oldMd, DateTime.Now.AddDays(-40));
            File.SetLastWriteTime(oldWav, DateTime.Now.AddDays(-40));

            Assert(HistoryService.CleanupOldFiles(tempDir, 0) == 0 && File.Exists(oldMd), "CleanupOldFiles no-op when retentionDays <= 0");
            Assert(HistoryService.CleanupOldFiles(tempDir, 30, "*.md") == 1 && !File.Exists(oldMd) && File.Exists(oldWav) && File.Exists(fresh),
                "CleanupOldFiles honors pattern and age");
            Assert(HistoryService.CleanupOldFiles(tempDir, 30) == 1 && !File.Exists(oldWav) && File.Exists(fresh),
                "CleanupOldFiles default pattern deletes remaining old files");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        // Registry read must never throw regardless of machine state.
        _ = WindowEffectsService.IsWindowsLightTheme();
        Assert(true, "IsWindowsLightTheme does not throw");
    }

    private static void TestPass2Features()
    {
        var defaults = new AppSettings();
        Assert(HotkeyService.TryParseHotkey(defaults.OcrHotkey, out var ocrMod, out var ocrVk) && ocrMod == (0x0001 | 0x0004) && ocrVk == 0x43,
            "OCR default hotkey Alt+Shift+C parses");
        Assert(HotkeyService.TryParseHotkey(defaults.TranslateHotkey, out var trMod, out var trVk) && trMod == 0x0001 && trVk == 0x54,
            "Translate default hotkey Alt+T parses");

        var tempDir = Path.Combine(Path.GetTempPath(), "glw-p2-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(tempDir);
            store.Save(new AppSettings
            {
                AutoTheme = true, SilentMode = true, AutoDimWhenIdle = true, RetentionDays = 7,
                CustomVocabulary = "Kubernetes, Nguyễn", OcrHotkey = "Ctrl+Shift+O", TranslateHotkey = "Ctrl+Alt+T"
            });
            var loaded = store.Load();
            Assert(loaded.AutoTheme && loaded.SilentMode && loaded.AutoDimWhenIdle && loaded.RetentionDays == 7 &&
                   loaded.CustomVocabulary == "Kubernetes, Nguyễn" && loaded.OcrHotkey == "Ctrl+Shift+O" &&
                   loaded.TranslateHotkey == "Ctrl+Alt+T",
                "SettingsStore persists AutoTheme/SilentMode/AutoDim/RetentionDays/vocabulary/OCR+Translate hotkeys");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        using (var audio = new AudioService())
        {
            Assert(!audio.SuppressPlayback, "AudioService.SuppressPlayback defaults to false");
            audio.SuppressPlayback = true;
            Assert(audio.SuppressPlayback, "AudioService.SuppressPlayback can be turned on");

            // Playback buffer only exists once an output device is open; skip on machines without one.
            var playbackStarted = false;
            try
            {
                audio.StartPlaybackOnly(-1);
                playbackStarted = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SKIP] SuppressPlayback buffer check (no output device: {ex.GetType().Name})");
            }

            if (playbackStarted)
            {
                audio.EnqueuePlaybackAudio(AudioService.GenerateTestTonePcm24k(440, 100));
                Assert(!audio.HasBufferedPlaybackAudio, "AudioService.SuppressPlayback drops AI audio before the speaker");
            }

            audio.SuppressPlayback = false;
            Assert(!audio.SuppressPlayback, "AudioService.SuppressPlayback can be turned off");
        }

        Assert(GeminiLiveWidget.Views.SettingsWindow.ParseRetentionDays("14", 30) == 14 &&
               GeminiLiveWidget.Views.SettingsWindow.ParseRetentionDays("0", 30) == 0 &&
               GeminiLiveWidget.Views.SettingsWindow.ParseRetentionDays("abc", 30) == 30 &&
               GeminiLiveWidget.Views.SettingsWindow.ParseRetentionDays("-5", 30) == 30 &&
               GeminiLiveWidget.Views.SettingsWindow.ParseRetentionDays("99999", 30) == GeminiLiveWidget.Views.SettingsWindow.MaxRetentionDays,
            "ParseRetentionDays validates and clamps");

        var toggles = new AppSettings();
        foreach (var (setting, labelKey) in TrayService.QuickToggleDefinitions)
        {
            Assert(TrayService.TrySetQuickToggle(toggles, setting, true) &&
                   TrayService.TryGetQuickToggle(toggles, setting, out var isOn) && isOn &&
                   LocalizationService.EnglishTable.ContainsKey(labelKey) && LocalizationService.VietnameseTable.ContainsKey(labelKey),
                $"Tray Quick Toggle {setting} round-trips");
        }
        Assert(toggles.DictationMode && toggles.SilentMode && toggles.EnableSilenceGate && toggles.AutoTheme &&
               !TrayService.TrySetQuickToggle(toggles, "Bogus", true),
            "Tray Quick Toggles cover DictationMode/SilentMode/EnableSilenceGate/AutoTheme only");

        var meeting = new AppSettings();
        Assert(GeminiLiveWidget.Views.FloatingWidgetWindow.ApplyMacroToSettings(meeting, TrayService.MacroMeeting) &&
               meeting.CaptureSystemAudio && meeting.EnableSilenceGate && meeting.TranscriptSideBySide,
            "Meeting macro enables system audio, silence gate, 2-col transcript");
        var coding = new AppSettings();
        Assert(GeminiLiveWidget.Views.FloatingWidgetWindow.ApplyMacroToSettings(coding, TrayService.MacroCoding) &&
               coding.EnableContextPersona && coding.CaptureActiveWindowOnly &&
               coding.SystemInstruction != new AppSettings().SystemInstruction,
            "Coding macro enables context persona, active-window capture, Dev prompt");
        Assert(!GeminiLiveWidget.Views.FloatingWidgetWindow.ApplyMacroToSettings(new AppSettings(), "party"),
            "Unknown macro rejected");

        Assert(GeminiLiveWidget.Views.FloatingWidgetWindow.FormatCountdown("🍅", TimeSpan.FromSeconds(1499.2)) == "🍅 25:00" &&
               GeminiLiveWidget.Views.FloatingWidgetWindow.FormatCountdown("⏰", TimeSpan.FromSeconds(65)) == "⏰ 01:05" &&
               GeminiLiveWidget.Views.FloatingWidgetWindow.FormatCountdown("⏰", TimeSpan.FromMinutes(90)) == "⏰ 1:30:00",
            "FormatCountdown mm:ss / h:mm:ss");

        Assert(GeminiLiveWidget.Views.TranscriptWindow.FormatBookmark(new DateTime(2026, 11, 25, 9, 5, 7)) == "⭐ [09:05:07] — Bookmark",
            "Transcript bookmark format");

        var convertPrompt = GeminiLiveWidget.Views.QuickActionWindow.BuildPrompt("Convert", "100 USD");
        Assert(convertPrompt.EndsWith("\n\n100 USD", StringComparison.Ordinal) &&
               convertPrompt.Contains("convert", StringComparison.OrdinalIgnoreCase) &&
               convertPrompt.Contains("math", StringComparison.OrdinalIgnoreCase),
            "Quick Action Convert prompt");
    }

    private static void TestPass3Features()
    {
        // Prompt template variables
        var at = new DateTime(2026, 11, 25, 9, 5, 0);
        Assert(PromptTemplateService.Expand("{date} {time} {app} {lang}", "Code", "en", at) == "2026-11-25 09:05 Code English",
            "PromptTemplate expands {date} {time} {app} {lang} (en)");
        Assert(PromptTemplateService.Expand("Lang={lang}; App={app}", null, "vi", at) == "Lang=Tiếng Việt; App=",
            "PromptTemplate {lang}=Tiếng Việt for vi, {app} empty when unknown");
        Assert(PromptTemplateService.Expand(string.Empty, "x", "en", at) == string.Empty &&
               PromptTemplateService.Expand("no vars", "x", "en", at) == "no vars",
            "PromptTemplate leaves empty/plain text unchanged");

        // Clipboard mini-history
        var clip = new ClipboardHistoryService();
        for (var i = 1; i <= 7; i++)
        {
            clip.Add($"item{i}");
        }
        clip.Add("   ");
        var clipItems = clip.GetItems();
        Assert(clipItems.Count == ClipboardHistoryService.MaxItems && ClipboardHistoryService.MaxItems == 5 &&
               clipItems[0] == "item7" && clipItems[4] == "item3",
            "ClipboardHistory keeps 5 most-recent items, ignores blanks");
        clip.Add("item4");
        clipItems = clip.GetItems();
        Assert(clipItems.Count == 5 && clipItems[0] == "item4" && clipItems.Count(x => x == "item4") == 1,
            "ClipboardHistory dedupes and moves re-added item to front");
        clip.Clear();
        Assert(clip.GetItems().Count == 0, "ClipboardHistory.Clear empties history");
        Assert(GeminiLiveWidget.Views.FloatingWidgetWindow.FormatClipboardMenuLabel("a\r\n  b\tc", 60) == "a b c" &&
               GeminiLiveWidget.Views.FloatingWidgetWindow.FormatClipboardMenuLabel(new string('x', 70), 60) == new string('x', 60) + "…",
            "Clipboard menu label is single-line and capped");

        // Fullscreen detection
        var monitor = new System.Drawing.Rectangle(0, 0, 1920, 1080);
        Assert(FullscreenDetectorService.IsRectFullscreen(monitor, monitor, "Chrome_WidgetWin_1"),
            "IsRectFullscreen detects full monitor rect");
        Assert(FullscreenDetectorService.IsRectFullscreen(System.Drawing.Rectangle.FromLTRB(-8, -8, 1928, 1088), monitor, "GameWnd"),
            "IsRectFullscreen accepts rect overhanging the monitor");
        Assert(!FullscreenDetectorService.IsRectFullscreen(monitor, monitor, "Progman") &&
               !FullscreenDetectorService.IsRectFullscreen(monitor, monitor, "WorkerW") &&
               !FullscreenDetectorService.IsRectFullscreen(monitor, monitor, "Shell_TrayWnd"),
            "IsRectFullscreen ignores Progman/WorkerW/Shell_TrayWnd");
        Assert(!FullscreenDetectorService.IsRectFullscreen(new System.Drawing.Rectangle(0, 0, 1920, 1040), monitor, "Notepad") &&
               !FullscreenDetectorService.IsRectFullscreen(System.Drawing.Rectangle.Empty, monitor, "Notepad"),
            "IsRectFullscreen rejects maximized-with-taskbar and empty rects");
        var second = new System.Drawing.Rectangle(1920, 0, 2560, 1440);
        Assert(FullscreenDetectorService.IsRectFullscreen(second, second, "mpv") &&
               !FullscreenDetectorService.IsRectFullscreen(monitor, second, "mpv"),
            "IsRectFullscreen works on a secondary monitor");

        // Hot corner geometry (12px top-right square; Right is exclusive)
        Assert(GeminiLiveWidget.Views.FloatingWidgetWindow.IsInTopRightHotCorner(new System.Drawing.Point(1919, 0), monitor, 12) &&
               GeminiLiveWidget.Views.FloatingWidgetWindow.IsInTopRightHotCorner(new System.Drawing.Point(1908, 11), monitor, 12) &&
               !GeminiLiveWidget.Views.FloatingWidgetWindow.IsInTopRightHotCorner(new System.Drawing.Point(1907, 0), monitor, 12) &&
               !GeminiLiveWidget.Views.FloatingWidgetWindow.IsInTopRightHotCorner(new System.Drawing.Point(1919, 12), monitor, 12) &&
               !GeminiLiveWidget.Views.FloatingWidgetWindow.IsInTopRightHotCorner(new System.Drawing.Point(0, 0), monitor, 12),
            "Hot corner detects only the 12px top-right square");

        // Color info
        Assert(CaptureService.FormatColorInfo(System.Drawing.Color.FromArgb(255, 18, 52, 86)) == "#123456 (rgb(18, 52, 86))" &&
               CaptureService.FormatColorInfo(System.Drawing.Color.FromArgb(255, 255, 0, 10)) == "#FF000A (rgb(255, 0, 10))",
            "FormatColorInfo #RRGGBB (rgb(R, G, B))");

        // Meeting minutes
        var minutes = HistoryService.FormatMeetingMinutes("  Alice: hello  ", new DateTime(2026, 11, 25, 14, 30, 0));
        var iTitle = minutes.IndexOf("# Meeting Minutes", StringComparison.Ordinal);
        var iDate = minutes.IndexOf("**Date:** 2026-11-25 14:30", StringComparison.Ordinal);
        var iSummary = minutes.IndexOf("## Summary & Decisions", StringComparison.Ordinal);
        var iActions = minutes.IndexOf("## Action Items", StringComparison.Ordinal);
        var iTranscript = minutes.IndexOf("## Full Transcript", StringComparison.Ordinal);
        var iBody = minutes.IndexOf("Alice: hello", StringComparison.Ordinal);
        Assert(iTitle == 0 && iTitle < iDate && iDate < iSummary && iSummary < iActions && iActions < iTranscript && iTranscript < iBody &&
               minutes.Contains("- [ ] ", StringComparison.Ordinal),
            "FormatMeetingMinutes structure (Date, Summary, Action Items, Transcript)");
        Assert(HistoryService.FormatMeetingMinutes("   ", new DateTime(2026, 1, 1)).Contains("_(empty)_", StringComparison.Ordinal),
            "FormatMeetingMinutes empty placeholder");

        // History WAV matching
        string[] wavs =
        [
            @"C:\rec\session_2026-11-25_141005.wav",
            @"C:\rec\session_2026-11-25_093000.wav",
            @"C:\rec\session_2026-11-25_143005.wav",
            @"C:\rec\other.wav"
        ];
        Assert(GeminiLiveWidget.Views.HistoryWindow.FindMatchingWav(@"C:\h\2026-11-25_143012.md", wavs) == wavs[2],
            "FindMatchingWav prefers session_yyyy-MM-dd_HHmm prefix match");
        Assert(GeminiLiveWidget.Views.HistoryWindow.FindMatchingWav(@"C:\h\2026-11-25_142500_2.md", wavs) == wavs[0],
            "FindMatchingWav falls back to a recording started before the session over a closer later one");
        Assert(GeminiLiveWidget.Views.HistoryWindow.FindMatchingWav(@"C:\h\2026-11-26_235900.md", wavs) is null &&
               GeminiLiveWidget.Views.HistoryWindow.FindMatchingWav(@"C:\h\notes.md", wavs) is null,
            "FindMatchingWav returns null when nothing is close or the name has no timestamp");

        // Usage dashboard rows
        var snap = new UsageStats
        {
            Date = "2026-11-25", PromptTokens = 1_000_000, ResponseTokens = 0, TotalTokens = 1_000, TotalSeconds = 90,
            DailyHistory =
            [
                new DailyUsageEntry { Date = "2026-11-23", TotalTokens = 4_000, PromptTokens = 3_000, ResponseTokens = 1_000, TotalSeconds = 600 },
                new DailyUsageEntry { Date = "2026-11-24", TotalTokens = 2_000, TotalSeconds = 120 }
            ]
        };
        var rows = GeminiLiveWidget.Views.UsageDashboardWindow.BuildRows(snap);
        Assert(rows.Count == 3 && rows[0].IsToday && rows[0].Date == "2026-11-25" &&
               rows[1].Date == "2026-11-24" && rows[2].Date == "2026-11-23" &&
               rows[2].BarFraction == 1.0 && Math.Abs(rows[0].BarFraction - 0.25) < 1e-9 &&
               rows[0].Minutes == 1.5 && rows[2].Minutes == 10 &&
               rows[0].CostUsd == UsageTrackerService.EstimateCostUsd(1_000_000, 0),
            "UsageDashboard rows: today first, newest-first history, proportional bars, minutes, cost");
        var manyDays = new UsageStats { Date = "2026-12-31" };
        for (var d = 1; d <= 20; d++)
        {
            manyDays.DailyHistory.Add(new DailyUsageEntry { Date = $"2026-12-{d:00}", TotalTokens = d });
        }
        var capped = GeminiLiveWidget.Views.UsageDashboardWindow.BuildRows(manyDays);
        Assert(capped.Count == 1 + GeminiLiveWidget.Views.UsageDashboardWindow.MaxHistoryDays && capped[1].Date == "2026-12-20" &&
               GeminiLiveWidget.Views.UsageDashboardWindow.BuildRows(new UsageStats { Date = "2026-01-01" }).Single().BarFraction == 0,
            "UsageDashboard caps history at 14 days and handles zero usage");

        // Custom quick actions
        var parsed = GeminiLiveWidget.Views.SettingsWindow.ParseCustomQuickActions(
            "Tweet | Rewrite as a tweet: {text}\r\n\r\nno separator\n | missing label\nEmpty prompt |  \n  SQL  |  Explain this SQL | carefully ");
        Assert(parsed.Count == 2 && parsed[0] == new QuickActionItem("Tweet", "Rewrite as a tweet: {text}") &&
               parsed[1] == new QuickActionItem("SQL", "Explain this SQL | carefully"),
            "ParseCustomQuickActions splits on first '|' and skips invalid lines");
        var formatted = GeminiLiveWidget.Views.SettingsWindow.FormatCustomQuickActions(parsed);
        Assert(GeminiLiveWidget.Views.SettingsWindow.ParseCustomQuickActions(formatted).SequenceEqual(parsed) &&
               GeminiLiveWidget.Views.SettingsWindow.FormatCustomQuickActions(null) == string.Empty,
            "Custom Quick Actions format/parse round-trip");
        Assert(GeminiLiveWidget.Views.QuickActionWindow.BuildCustomPrompt("Tweet: {text}", "hi") == "Tweet: hi" &&
               GeminiLiveWidget.Views.QuickActionWindow.BuildCustomPrompt(" Explain ", "x = 1") == "Explain\n\nx = 1",
            "Custom quick action prompt substitutes {text} or appends selection");
        var colorPrompt = GeminiLiveWidget.Views.QuickActionWindow.BuildColorCritiquePrompt("#123456 (rgb(18, 52, 86))", "Login button");
        Assert(colorPrompt.Contains("#123456", StringComparison.Ordinal) &&
               colorPrompt.Contains("contrast", StringComparison.OrdinalIgnoreCase) &&
               colorPrompt.Contains("palette", StringComparison.OrdinalIgnoreCase) &&
               colorPrompt.EndsWith("Login button", StringComparison.Ordinal) &&
               GeminiLiveWidget.Views.QuickActionWindow.BuildColorCritiquePrompt(null, string.Empty).Contains("No screen color", StringComparison.Ordinal),
            "Color critique prompt includes color, contrast, palette and context");

        // AppSettings defaults + SettingsStore round-trip
        var defaults = new AppSettings();
        Assert(!defaults.AutoHideFullscreen && !defaults.EnableHotCorner && defaults.DockTranscriptToPill &&
               defaults.CustomQuickActions is { Count: 0 },
            "Pass3 AppSettings defaults (AutoHideFullscreen/HotCorner off, DockTranscript on, no custom actions)");

        var tempDir = Path.Combine(Path.GetTempPath(), "glw-p3-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(tempDir);
            store.Save(new AppSettings
            {
                AutoHideFullscreen = true,
                EnableHotCorner = true,
                DockTranscriptToPill = false,
                CustomQuickActions = [new QuickActionItem("Dịch", "Dịch sang tiếng Anh: {text}"), new QuickActionItem("SQL", "Explain")]
            });
            var loaded = store.Load();
            Assert(loaded.AutoHideFullscreen && loaded.EnableHotCorner && !loaded.DockTranscriptToPill &&
                   loaded.CustomQuickActions.Count == 2 &&
                   loaded.CustomQuickActions[0] == new QuickActionItem("Dịch", "Dịch sang tiếng Anh: {text}") &&
                   loaded.CustomQuickActions[1] == new QuickActionItem("SQL", "Explain"),
                "SettingsStore persists AutoHideFullscreen/EnableHotCorner/DockTranscriptToPill/CustomQuickActions");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        // Localization parity for Pass 3 keys
        string[] keys =
        [
            "LblAutoHideFullscreen", "LblHotCorner", "LblDockTranscript", "BtnUsageDashboard", "UsageDashboardTitle",
            "BtnPlayWav", "BtnStopWav", "BtnExportMinutes", "QaColorCritique", "LblCustomQuickActions",
            "UsageColDate", "UsageColTokens", "UsageColMinutes", "UsageColCost", "UsageTodayLabel",
            "UsageDashboardTotal", "UsageDashboardEmpty", "WavPickTitle", "MinutesSaved", "ClipboardHistoryEmpty"
        ];
        Assert(keys.All(k => LocalizationService.EnglishTable.ContainsKey(k) && LocalizationService.VietnameseTable.ContainsKey(k)),
            "Pass3 localization keys present in EN & VI");
        Assert(LocalizationService.EnglishTable.Keys.ToHashSet().SetEquals(LocalizationService.VietnameseTable.Keys),
            "EN/VI localization tables have identical key sets");
        Assert(new[] { "UsageDashboardTotal", "MinutesSaved" }.All(k =>
                   LocalizationService.EnglishTable[k].Contains("{0}", StringComparison.Ordinal) &&
                   LocalizationService.VietnameseTable[k].Contains("{0}", StringComparison.Ordinal)) &&
               LocalizationService.EnglishTable["UsageDashboardTotal"].Contains("{2:F4}", StringComparison.Ordinal) &&
               LocalizationService.VietnameseTable["UsageDashboardTotal"].Contains("{2:F4}", StringComparison.Ordinal),
            "Pass3 format strings keep placeholders in EN & VI");
    }

    private static string RunTool(string name, string argsJson)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(argsJson);
        var result = LocalToolsService.ExecuteToolAsync(name, doc.RootElement.Clone()).GetAwaiter().GetResult();
        return System.Text.Json.JsonSerializer.Serialize(result);
    }

    private static void TestLocalToolsService()
    {
        var time = RunTool("get_current_time", "{}");
        Assert(time.Contains("\"ok\":true", StringComparison.Ordinal) &&
               time.Contains(DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal) &&
               time.Contains("\"timeZone\"", StringComparison.Ordinal),
            "LocalTools get_current_time returns local date & timezone");

        var fileUrl = RunTool("open_url", "{\"url\":\"file:///C:/Windows/win.ini\"}");
        Assert(fileUrl.Contains("\"ok\":false", StringComparison.Ordinal), "LocalTools open_url rejects file://");
        var jsUrl = RunTool("open_url", "{\"url\":\"javascript:alert(1)\"}");
        var noUrl = RunTool("open_url", "{}");
        Assert(jsUrl.Contains("\"ok\":false", StringComparison.Ordinal) && noUrl.Contains("\"ok\":false", StringComparison.Ordinal),
            "LocalTools open_url rejects javascript:/missing URL");
        Assert(LocalToolsService.IsAllowedUrl("https://example.com/a?b=1", out _) &&
               LocalToolsService.IsAllowedUrl("http://example.com", out _) &&
               !LocalToolsService.IsAllowedUrl("ftp://example.com", out _) &&
               !LocalToolsService.IsAllowedUrl("example.com", out _),
            "LocalTools IsAllowedUrl accepts only absolute http(s)");

        var evilExe = RunTool("open_app", "{\"app\":\"C:\\\\Temp\\\\evil.exe\"}");
        var powershell = RunTool("open_app", "{\"app\":\"powershell\"}");
        var traversal = RunTool("open_app", "{\"app\":\"..\\\\notepad\"}");
        Assert(evilExe.Contains("\"ok\":false", StringComparison.Ordinal) &&
               powershell.Contains("\"ok\":false", StringComparison.Ordinal) &&
               traversal.Contains("\"ok\":false", StringComparison.Ordinal),
            "LocalTools open_app rejects arbitrary executables");
        Assert(LocalToolsService.TryResolveApp("Notepad", out var exe) && exe == "notepad.exe" &&
               LocalToolsService.TryResolveApp("calc.exe", out var calc) && calc == "calc.exe",
            "LocalTools open_app allowlist resolves safe utilities");

        var unknown = RunTool("format_disk", "{}");
        Assert(unknown.Contains("\"ok\":false", StringComparison.Ordinal), "LocalTools rejects unknown tool");

        var declarations = System.Text.Json.JsonSerializer.Serialize(LocalToolsService.GetToolDeclarations());
        Assert(declarations.Contains("\"get_current_time\"", StringComparison.Ordinal) &&
               declarations.Contains("\"copy_to_clipboard\"", StringComparison.Ordinal) &&
               declarations.Contains("\"open_url\"", StringComparison.Ordinal) &&
               declarations.Contains("\"open_app\"", StringComparison.Ordinal) &&
               declarations.Contains("\"enum\":[", StringComparison.Ordinal),
            "LocalTools GetToolDeclarations lists all 4 tools");
    }

    private static void TestWave3Protocol()
    {
        var withTools = GeminiLiveProtocol.BuildSetupMessage("gemini-2.5-flash", "Puck", "x", enableLocalTools: true);
        Assert(withTools.Contains("\"tools\":[{\"functionDeclarations\":[", StringComparison.Ordinal) &&
               withTools.Contains("\"open_app\"", StringComparison.Ordinal) &&
               !withTools.Contains("googleSearch", StringComparison.Ordinal),
            "BuildSetupMessage includes functionDeclarations when local tools enabled");

        var both = GeminiLiveProtocol.BuildSetupMessage("gemini-2.5-flash", "Puck", "x", enableGoogleSearch: true, enableLocalTools: true);
        Assert(both.Contains("\"tools\":[{\"googleSearch\":{}},{\"functionDeclarations\":[", StringComparison.Ordinal),
            "BuildSetupMessage combines googleSearch + functionDeclarations");

        var response = GeminiLiveProtocol.BuildToolResponseMessage("fc-1", "get_current_time", new { ok = true, time = "10:00" });
        using (var doc = System.Text.Json.JsonDocument.Parse(response))
        {
            var fr = doc.RootElement.GetProperty("toolResponse").GetProperty("functionResponses")[0];
            Assert(fr.GetProperty("id").GetString() == "fc-1" &&
                   fr.GetProperty("name").GetString() == "get_current_time" &&
                   fr.GetProperty("response").GetProperty("output").GetProperty("ok").GetBoolean() &&
                   fr.GetProperty("response").GetProperty("output").GetProperty("time").GetString() == "10:00",
                "BuildToolResponseMessage structure");
        }

        var toolMsg = GeminiLiveProtocol.ParseServerMessage(
            "{\"toolCall\":{\"functionCalls\":[{\"id\":\"fc-1\",\"name\":\"open_url\",\"args\":{\"url\":\"https://example.com\"}},{\"id\":\"fc-2\",\"name\":\"get_current_time\"},{\"id\":\"bad\"}]}}");
        Assert(toolMsg.ErrorMessage is null && toolMsg.ToolCalls is { Count: 2 } calls &&
               calls[0].Id == "fc-1" && calls[0].Name == "open_url" &&
               calls[0].Args.GetProperty("url").GetString() == "https://example.com" &&
               calls[1].Name == "get_current_time" && calls[1].Args.ValueKind == System.Text.Json.JsonValueKind.Object,
            "ParseServerMessage extracts toolCall.functionCalls");

        var plain = GeminiLiveProtocol.ParseServerMessage("{\"serverContent\":{\"turnComplete\":true}}");
        Assert(plain.ToolCalls is null, "ParseServerMessage ToolCalls null when absent");
    }

    private static void TestWave3LocalizationKeys()
    {
        string[] keys =
        [
            "LblSilenceGate", "LblVolumeDucking", "LblSoundCues", "LblCaptureSystemAudio", "LblCaptureActiveWindow",
            "LblEnableLocalTools", "LblShowSubtitles", "LblMiniOrb", "LblPushToTalk",
            "TipSnip", "TipLiveVision", "TipOrb", "TipSubtitles", "DropSent", "DropUnsupported"
        ];
        Assert(keys.All(k => LocalizationService.EnglishTable.ContainsKey(k) && LocalizationService.VietnameseTable.ContainsKey(k)),
            "Localization Wave 3 keys present in EN & VI");
        Assert(LocalizationService.EnglishTable["DropSent"].Contains("{0}", StringComparison.Ordinal) &&
               LocalizationService.VietnameseTable["DropSent"].Contains("{0}", StringComparison.Ordinal),
            "Localization DropSent has {0} placeholder in EN & VI");
    }

    private static void TestWave5Features()
    {
        // 24kHz 16-bit mono: 350ms => 8400 samples => 16800 bytes.
        var tone = AudioService.GenerateTestTonePcm24k();
        Assert(tone.Length == 24000 * 350 / 1000 * 2, "GenerateTestTonePcm24k default length (350ms @ 24kHz 16-bit mono)");
        Assert(AudioService.ComputeRawRms(tone, tone.Length) > 0.1f, "GenerateTestTonePcm24k produces audible signal");

        var firstSample = (short)(tone[0] | (tone[1] << 8));
        var lastSample = (short)(tone[^2] | (tone[^1] << 8));
        Assert(firstSample == 0 && Math.Abs((int)lastSample) < 200, "GenerateTestTonePcm24k fades in/out (no clicks)");

        var peak = 0;
        for (var i = 0; i < tone.Length; i += 2)
        {
            peak = Math.Max(peak, Math.Abs((int)(short)(tone[i] | (tone[i + 1] << 8))));
        }
        Assert(peak > 8000 && peak < short.MaxValue, "GenerateTestTonePcm24k amplitude within range");

        var shortTone = AudioService.GenerateTestTonePcm24k(880, 100);
        Assert(shortTone.Length == 4800 && shortTone.Length % 2 == 0, "GenerateTestTonePcm24k custom duration");
        Assert(AudioService.GenerateTestTonePcm24k(440, 0).Length == 0 &&
               AudioService.GenerateTestTonePcm24k(-1, 100).Length == 0,
            "GenerateTestTonePcm24k rejects invalid args");

        var defaults = new AppSettings();
        Assert(defaults.QuickActionHotkey == "Alt+A" && defaults.QuickNoteHotkey == "Alt+N",
            "AppSettings Quick Action/Note hotkey defaults");
        Assert(defaults.TranscriptLeft is null && defaults.TranscriptTop is null &&
               defaults.TranscriptWidth is null && defaults.TranscriptHeight is null && !defaults.TranscriptSideBySide,
            "AppSettings transcript layout defaults");
        Assert(HotkeyService.TryParseHotkey(defaults.QuickActionHotkey, out var qaMod, out var qaVk) && qaMod == 0x0001 && qaVk == 0x41 &&
               HotkeyService.TryParseHotkey(defaults.QuickNoteHotkey, out var qnMod, out var qnVk) && qnMod == 0x0001 && qnVk == 0x4E,
            "Quick Action/Note default hotkeys parse");

        var tempDir = Path.Combine(Path.GetTempPath(), "glw-w5-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(tempDir);
            store.Save(new AppSettings
            {
                TranscriptLeft = 10, TranscriptTop = 20, TranscriptWidth = 400, TranscriptHeight = 300,
                TranscriptSideBySide = true, QuickActionHotkey = "Ctrl+Alt+A"
            });
            var loaded = store.Load();
            Assert(loaded.TranscriptLeft == 10 && loaded.TranscriptTop == 20 && loaded.TranscriptWidth == 400 &&
                   loaded.TranscriptHeight == 300 && loaded.TranscriptSideBySide && loaded.QuickActionHotkey == "Ctrl+Alt+A" &&
                   loaded.QuickNoteHotkey == "Alt+N",
                "SettingsStore persists transcript layout & new hotkeys");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        var body = GeminiLiveProtocol.BuildGenerateContentBody("Xin \"chào\"\n");
        using (var doc = System.Text.Json.JsonDocument.Parse(body))
        {
            Assert(doc.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString() == "Xin \"chào\"\n",
                "BuildGenerateContentBody structure & escaping");
        }

        string[] keys =
        [
            "LblQuickActionHotkey", "LblQuickNoteHotkey", "BtnTestMic", "BtnTestSpeaker", "QaTranslate",
            "QaExplain", "QaFindBugs", "QaSummarize", "QuickNoteSaved", "RegionWatchActive"
        ];
        Assert(keys.All(k => LocalizationService.EnglishTable.ContainsKey(k) && LocalizationService.VietnameseTable.ContainsKey(k)),
            "Localization Wave 5 keys present in EN & VI");
    }

    private static void TestUpdateService()
    {
        var v1 = UpdateService.ParseVersion("v1.2.3");
        var v2 = UpdateService.ParseVersion("1.2.4");
        Assert(v1 == new Version(1, 2, 3) && v2 is not null && UpdateService.IsNewer(v2, v1!), "ParseVersion & IsNewer");

        var svc = new UpdateService();
        var releaseJson = """
        {
          "tag_name": "v1.2.0",
          "draft": false,
          "prerelease": false,
          "assets": [
            { "name": "GeminiLiveWidget-v1.2.0-win-x64.zip", "browser_download_url": "https://github.com/ThanhNguyenVN93/gemini-live-widget/releases/download/v1.2.0/GeminiLiveWidget-v1.2.0-win-x64.zip" },
            { "name": "SHA256SUMS.txt", "browser_download_url": "https://github.com/ThanhNguyenVN93/gemini-live-widget/releases/download/v1.2.0/SHA256SUMS.txt" }
          ]
        }
        """;
        var parsed = svc.ParseRelease(releaseJson);
        Assert(parsed is not null && parsed.Version == new Version(1, 2, 0), "ParseRelease valid release");

        var sha = UpdateService.ParseSha256(
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  GeminiLiveWidget-v1.2.0-win-x64.zip",
            "GeminiLiveWidget-v1.2.0-win-x64.zip");
        Assert(sha is not null && sha.Length == 64, "ParseSha256 extracts hash");

        var tempDir = Path.Combine(Path.GetTempPath(), "glw-upd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var zipPath = Path.Combine(tempDir, "pkg.zip");
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("GeminiLiveWidget.exe");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("dummy-exe");
            }

            var outDir = Path.Combine(tempDir, "out");
            var exePath = UpdateService.ExtractExe(zipPath, outDir);
            Assert(File.Exists(exePath), "ExtractExe extracts target exe");

            var traversalZip = Path.Combine(tempDir, "evil.zip");
            using (var archive = ZipFile.Open(traversalZip, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("../../evil.exe");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("evil");
            }

            var blocked = false;
            try
            {
                UpdateService.ExtractExe(traversalZip, outDir);
            }
            catch (InvalidDataException)
            {
                blocked = true;
            }
            Assert(blocked, "ExtractExe blocks zip path-traversal");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static void TestWave4Features()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "glw-w4-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "notes.md"), "Gemini Live architecture uses WebSocket PCM 16kHz.");
            var snippet = KnowledgeBaseService.BuildContextSnippet(tempDir, "WebSocket");
            Assert(snippet.Contains("notes.md") && snippet.Contains("WebSocket"), "KnowledgeBaseService retrieves matching note");

            var obsDir = Path.Combine(tempDir, "vault");
            var notePath = HistoryService.AppendToObsidianDailyNote(obsDir, "Test dialogue", new DateTime(2026, 11, 25, 19, 30, 0));
            Assert(notePath is not null && File.Exists(notePath) && File.ReadAllText(notePath).Contains("Test dialogue"),
                "HistoryService.AppendToObsidianDailyNote writes daily note");

            Assert(UsageTrackerService.EstimateCostUsd(1_000_000, 1_000_000) == 1.85m, "EstimateCostUsd calculates blended cost");
            Assert(CallDetectorService.IsKnownCallProcessName("Zoom") && !CallDetectorService.IsKnownCallProcessName("notepad"),
                "CallDetectorService recognizes call apps");

            var (left, top) = CaptureService.EnsureVisibleOnAnyScreen(-99999, -99999, 420, 62);
            Assert(left > -99999 && top > -99999, "EnsureVisibleOnAnyScreen recovers off-screen coordinates");

            using var audio = new AudioService();
            var wavPath = audio.StartRecording(tempDir);
            Assert(audio.IsRecording && File.Exists(wavPath), "AudioService StartRecording creates WAV");
            var stoppedPath = audio.StopRecording();
            Assert(!audio.IsRecording && stoppedPath == wavPath, "AudioService StopRecording closes WAV");

            using var badArgs = System.Text.Json.JsonDocument.Parse("""{"minutes": 0, "message": "x"}""");
            var badRes = LocalToolsService.ExecuteToolAsync(LocalToolsService.SetReminderTool, badArgs.RootElement).GetAwaiter().GetResult();
            Assert(System.Text.Json.JsonSerializer.Serialize(badRes).Contains("\"ok\":false"), "LocalTools set_reminder rejects invalid minutes");

            DiagnosticsService.Clear();
            DiagnosticsService.Log("Net", "wss://example.com?key=AIzaSecretKey12345678901234567890");
            var diagText = DiagnosticsService.GetAllText();
            Assert(diagText.Contains("key=***") && !diagText.Contains("AIzaSecretKey"), "DiagnosticsService redacts API key");

            LocalToolsService.ConfiguredWebhookUrl = "file:///etc/passwd";
            using var whArgs = System.Text.Json.JsonDocument.Parse("""{"content": "hello"}""");
            var whRes = LocalToolsService.ExecuteToolAsync(LocalToolsService.SendWebhookTool, whArgs.RootElement).GetAwaiter().GetResult();
            Assert(System.Text.Json.JsonSerializer.Serialize(whRes).Contains("\"ok\":false"), "LocalTools send_webhook rejects non-http URL");

            var pcmIn = new byte[120];
            var pcmFast = AudioService.ResamplePcm16(pcmIn, 1.5);
            Assert(pcmFast.Length < pcmIn.Length && pcmFast.Length % 2 == 0, "AudioService.ResamplePcm16 speeds up PCM");

            var genUri = GeminiLiveProtocol.BuildGenerateContentUri("k+1");
            Assert(genUri.AbsoluteUri.Contains("generateContent?key=k%2B1"), "BuildGenerateContentUri escapes key");
            var parsedRewrite = GeminiLiveProtocol.ParseGenerateContentText("""{"candidates":[{"content":{"parts":[{"text":"Improved text"}]}}]}""");
            Assert(parsedRewrite == "Improved text", "ParseGenerateContentText extracts rewritten text");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
