# Kế Hoạch Chi Tiết: Gemini Live Widget (Windows Desktop)

## 1. Mục tiêu dự án
Xây dựng một **Floating Voice Assistant** siêu gọn cho Windows, khắc phục hoàn toàn nhược điểm của bản Web/PWA và Extension:
- **Không khung trình duyệt:** Chỉ là một thanh/viên thuốc nhỏ nổi trên cùng (**Always-on-Top**), kéo thả tự do hoặc ẩn gọn xuống **System Tray**.
- **Phím tắt toàn cục (Global Hotkey):** Đang ở bất kỳ ứng dụng nào chỉ cần bấm phím tắt là bật mic nói chuyện trực tiếp 2 chiều (Live Talk), hỗ trợ **ngắt lời tự nhiên (Barge-in)**.
- **Hỏi kèm ngữ cảnh màn hình:** Bấm phím tắt chụp nhanh màn hình hoặc lấy clipboard để hỏi thẳng bằng giọng nói.
- **Chi phí tối ưu:** Kết nối trực tiếp **Gemini Multimodal Live API** (WebSocket), dùng được **Free Tier** của Google AI Studio hoặc trả phí cực rẻ theo token model Flash.

---

## 2. Đề xuất Tech Stack
**Lựa chọn chính: Electron + Web Audio API + Gemini Live API (`@google/genai` hoặc WebSocket thuần)**
- **Lý do chọn Electron thay vì Python cho audio real-time:**
  - Nhân Chromium có sẵn bộ **AEC (chống vọng loa ngoài)**, **Noise Suppression (lọc ồn)** và **AudioWorklet** xử lý PCM 16kHz/24kHz cực mượt, ít bị lỗi driver mic/loa trên Windows.
  - Làm cửa sổ **Frameless + Transparent + Always-on-Top** (kiểu Dynamic Island / Spotlight) rất đẹp và dễ tùy biến.
  - Dễ đóng gói thành file `.exe` chạy độc lập.

---

## 3. Các chức năng cần thiết của Tool (Core Modules)

### 3.1. Giao diện nổi (Floating Pill UI)
- **Kích thước siêu gọn:** Dạng thanh viên thuốc (~260x56px), bo tròn, nền kính mờ (glassmorphism), không viền cửa sổ.
- **Always-on-Top & Drag:** Luôn nổi trên các app khác (có nút bật/tắt ghim), kéo thả đặt ở bất kỳ góc nào và tự nhớ vị trí lần sau.
- **Hiển thị trạng thái trực quan:**
  - `Idle`: Đèn xám/tối, chờ lệnh.
  - `Connecting`: Đèn vàng nhấp nháy nhẹ.
  - `Listening`: Đèn xanh dương + sóng âm (waveform) theo giọng nói người dùng.
  - `Speaking`: Đèn xanh lá/tím + sóng âm theo giọng AI.
  - `Error`: Đèn đỏ + tooltip báo lỗi ngắn (vd: sai API key, rớt mạng).
- **Nút thao tác nhanh trên thanh:** Mic (Mute/Unmute), Chụp màn hình, Cài đặt (Settings), Thu gọn xuống Tray.

### 3.2. Phím tắt toàn cục & Điều khiển (Global Hotkey)
- **`Alt + Space`** (tùy chỉnh được): Bật/tắt nhanh Widget & kích hoạt phiên Live Talk.
- **`Alt + M`**: Tắt/bật nhanh Micro (Mute/Unmute) khi đang trong cuộc trò chuyện.
- **`Alt + S`**: Chụp nhanh màn hình (hoặc vùng chọn) và gửi thẳng ảnh vào phiên Live đang mở để hỏi luôn.
- **`Esc`**: Thu gọn Widget / kết thúc phiên nói chuyện.

### 3.3. Đường ống âm thanh 2 chiều (Audio Pipeline)
- **Đầu vào (Mic -> Gemini):**
  - Thu âm qua `navigator.mediaDevices.getUserMedia` với `echoCancellation: true`, `noiseSuppression: true`, `autoGainControl: true`.
  - Dùng `AudioWorklet` chuyển đổi sang **PCM 16-bit Little-Endian, 16kHz, Mono**, đóng gói Base64 gửi qua WebSocket theo từng chunk nhỏ (~20–40ms) để đạt độ trễ thấp nhất.
- **Đầu ra (Gemini -> Loa):**
  - Nhận audio chunk **PCM 24kHz** từ server, đẩy vào hàng đợi (Queue/Ring Buffer) trong `AudioWorklet` để phát mượt mà không bị rè/giật.
  - **Xử lý Barge-in (Ngắt lời):** Khi server gửi tín hiệu `interrupted: true` (do người dùng nói chen vào), lập tức xóa sạch hàng đợi âm thanh đang phát để AI dừng nói ngay và nghe tiếp.

### 3.4. Kết nối Gemini Multimodal Live API
- Kết nối WebSocket 2 chiều tới endpoint Live API.
- **Tùy chỉnh trong phiên:**
  - Chọn **Model** hỗ trợ Live Audio (ví dụ dòng Flash Live mới nhất).
  - Chọn **Giọng đọc (Voice)** (Aoede, Kore, Puck, Charon, Fenrir...).
  - **System Instruction:** Mặc định tối ưu cho giao tiếp giọng nói (vd: *"Trả lời ngắn gọn, súc tích, tự nhiên bằng tiếng Việt, không đọc ký tự markdown"*).
- Tự động giữ kết nối và thông báo gọn nếu hết hạn phiên.

### 3.5. Ngữ cảnh màn hình & Clipboard (Context Tools)
- **Screen Capture:** Dùng `desktopCapturer` của Electron chụp màn hình đang active, nén JPEG (chất lượng ~70–80%, resize hợp lý để tiết kiệm token và tăng tốc độ) rồi gửi qua WebSocket (`realtimeInput`).
- **Clipboard Quick Send:** Bấm nút gửi nhanh đoạn text vừa copy (`Ctrl + C`) vào luồng chat để AI đọc/giải thích bằng giọng nói.

### 3.6. System Tray & Quản lý Cấu hình
- **System Tray:** Icon ở khay hệ thống Windows với menu: *Hiện/Ẩn Widget*, *Cài đặt (Settings)*, *Khởi động cùng Windows*, *Thoát*.
- **Cửa sổ Settings riêng:**
  - Nhập & lưu **Gemini API Key** (mã hóa local bằng Electron `safeStorage`).
  - Chọn thiết bị Micro / Loa đầu ra.
  - Tùy chỉnh phím tắt, giọng AI, System Prompt.

---

## 4. Sơ đồ luồng hoạt động

### 4.1. Sơ đồ kiến trúc tổng thể
```mermaid
flowchart LR
    User["Người dùng (Mic / Phím tắt / Màn hình)"]
    
    subgraph Electron["Electron App (Windows)"]
        Main["Main Process\n- System Tray\n- Global Hotkey\n- Screen Capture\n- SafeStorage Config"]
        Renderer["Renderer Process (Floating UI)\n- Giao diện viên thuốc\n- AudioWorklet (Mic 16kHz / Loa 24kHz)\n- WebSocket Client"]
    end

    Gemini["Gemini Multimodal Live API\n(WebSocket BidiGenerateContent)"]

    User -->|"Bấm Alt+Space / Alt+S"| Main
    User <-->|"Nói & Nghe (Audio)"| Renderer
    Main <-->|"IPC (Ảnh màn hình, Lệnh, Config)"| Renderer
    Renderer <-->|"Stream PCM Audio + Ảnh JPEG"| Gemini
```

### 4.2. Sơ đồ tuần tự phiên Live Talk & Ngắt lời (Barge-in)
```mermaid
sequenceDiagram
    participant U as Người dùng
    participant UI as Floating Widget
    participant G as Gemini Live API

    U->>UI: Bấm Alt + Space
    UI->>G: Mở WebSocket & gửi Setup (Model, Voice, System Prompt)
    G-->>UI: setupComplete
    UI->>U: Chuyển trạng thái "Listening" (Sóng xanh dương)

    loop Đang nói chuyện 2 chiều
        U->>UI: Nói vào Micro
        UI->>G: Stream PCM 16kHz chunks
        G-->>UI: Stream PCM 24kHz chunks
        UI->>U: Phát loa (Trạng thái "Speaking")
        
        Note over U,G: Nếu người dùng nói chen vào (Barge-in)
        U->>UI: Phát hiện giọng nói mới
        UI->>G: Gửi Audio mới
        G-->>UI: serverContent.interrupted = true
        UI->>UI: Xóa ngay Audio Queue đang phát
        UI->>U: AI im lặng & nghe tiếp ("Listening")
    end

    U->>UI: Bấm Alt + Space / Esc để dừng
    UI->>G: Đóng WebSocket
    UI->>U: Về trạng thái "Idle" / Ẩn
```

### 4.3. Máy trạng thái của Widget
```mermaid
stateDiagram-v2
    [*] --> Hidden: Khởi động ngầm ở System Tray
    Hidden --> Idle: Bấm Tray Icon / Hotkey
    Idle --> Connecting: Bắt đầu Live Talk
    Connecting --> Listening: Kết nối WebSocket thành công
    Connecting --> Error: Sai API Key / Mất mạng
    Error --> Idle: Thử lại / Đóng thông báo
    Listening --> Speaking: Nhận Audio phản hồi từ Gemini
    Speaking --> Listening: Phát xong hoặc bị ngắt lời (Barge-in)
    Listening --> Idle: Tắt phiên nói chuyện
    Speaking --> Idle: Tắt phiên nói chuyện
    Idle --> Hidden: Bấm Esc / Thu gọn
```

---

## 5. Cấu trúc thư mục dự án dự kiến

```text
D:\code\gemini-live-widget\
├── package.json
├── PLAN.md                      # Tài liệu kế hoạch này
├── assets/
│   └── tray-icon.png            # Icon System Tray
└── src/
    ├── main/
    │   ├── main.js              # Khởi tạo app, cửa sổ Floating, IPC
    │   ├── tray.js              # Quản lý System Tray menu
    │   ├── hotkeys.js           # Đăng ký Global Hotkeys
    │   ├── capture.js           # Chụp màn hình & nén ảnh
    │   └── store.js             # Lưu & mã hóa API Key / Settings
    ├── preload/
    │   └── preload.js           # Cầu nối IPC an toàn Main <-> Renderer
    └── renderer/
        ├── widget.html          # Giao diện viên thuốc nổi
        ├── widget.css           # Style glassmorphism & animation sóng âm
        ├── widget.js            # Logic UI + điều phối phiên Live
        ├── settings.html        # Giao diện cài đặt (API key, Voice, Hotkey)
        ├── settings.js          # Logic lưu cài đặt
        └── audio/
            ├── gemini-live.js   # WebSocket client giao tiếp Gemini Live API
            ├── mic-processor.js # AudioWorklet thu & resample PCM 16kHz
            └── play-processor.js# AudioWorklet phát PCM 24kHz & clear buffer
```

---

## 6. Lộ trình triển khai (4 Giai đoạn)

- **Giai đoạn 1 — Khung App & Giao diện (MVP Shell):**
  - Khởi tạo project Electron, làm cửa sổ Floating Pill (frameless, always-on-top, kéo thả), System Tray, Global Hotkey (`Alt + Space`), và màn hình Settings lưu API Key.
- **Giai đoạn 2 — Live Talk 2 chiều (Core Audio):**
  - Viết `AudioWorklet` thu mic 16kHz + phát loa 24kHz, kết nối WebSocket Gemini Live API, test nói chuyện tiếng Việt và cơ chế ngắt lời (Barge-in).
- **Giai đoạn 3 — Ngữ cảnh màn hình & Tối ưu:**
  - Thêm tính năng `Alt + S` chụp màn hình gửi vào phiên Live, nút gửi Clipboard, tinh chỉnh sóng âm và xử lý tự động reconnect.
- **Giai đoạn 4 — Đóng gói & Trải nghiệm hoàn thiện:**
  - Build ra file `.exe` (chạy trực tiếp trên Windows không cần mở terminal), tùy chọn tự khởi động cùng Windows.
