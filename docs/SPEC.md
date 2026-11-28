# Đặc tả Yêu cầu & Kiến trúc Hệ thống (`RemoteDesktopMini`)

> **Tài liệu liên quan:** Hợp đồng giao thức nhị phân, danh mục 43 `MessageType` và luồng tuần tự nằm tại `docs/PROTOCOL.md`. Khi có mâu thuẫn về định dạng gói tin, `docs/PROTOCOL.md` là nguồn chuẩn cao nhất.

---

## 1. Tổng quan & Phạm vi dự án

* **Tên dự án:** `RemoteDesktopMini` — Hệ thống điều khiển và giám sát máy tính từ xa trong mạng LAN / Wi-Fi.
* **Mô hình ứng dụng:** Một file thực thi duy nhất hỗ trợ 2 chế độ (giống UltraViewer):
  * **Host:** Cho phép máy khác xem màn hình, điều khiển và thao tác hệ thống.
  * **Controller:** Nhập IP + mật khẩu để kết nối và điều khiển máy Host.
* **Quy mô nhóm & thời gian:** 4 thành viên (`TV1`–`TV4`), 3 Sprint × 7 ngày = 21 ngày, **33 User Story (118 Story Point)**.
* **Phạm vi hệ điều hành (Giới hạn đã chốt):**
  * Chỉ hỗ trợ **Windows 10 / Windows 11 (x64)** do sử dụng Win32 API (`SendInput`, GDI+ chụp màn hình) và lệnh hệ thống (`tasklist`, `taskkill`, `shutdown`).
  * Hỗ trợ kết nối trực tiếp trong cùng mạng LAN / Wi-Fi / Hotspot điện thoại. Relay Server qua Internet và hỗ trợ Linux/macOS thuộc phần *Hướng phát triển*.

---

## 2. Stack công nghệ (C# / .NET 8 + WPF)

| Hạng mục | Công nghệ / API lựa chọn | Lý do chọn |
| :--- | :--- | :--- |
| **Ngôn ngữ & Runtime** | **C# 12 · .NET 8** (`net8.0` & `net8.0-windows`) | Hiệu năng cao, async/await gọn, hỗ trợ native Windows tốt, đóng gói ra 1 file `.exe`. |
| **Giao diện (UI)** | **WPF (XAML thuần)** — *không dùng WinForms Designer* | XAML là văn bản thuần dễ merge Git và dễ cho AI Agent đọc/sửa; render GPU, chuẩn DPI 125–150%. |
| **Mạng & Đóng khung** | `TcpListener`, `TcpClient`, `BinaryPrimitives`, `Stream.ReadExactlyAsync` | Tách 3 kênh TCP (`5000`, `5001`, `5002`), kiểm soát chính xác từng byte Big-Endian và chống OOM. |
| **Mã hóa & Chứng chỉ** | `SslStream` (TLS 1.2/1.3) + `CertificateRequest` (RSA-2048) | Tự sinh `.pfx` ngay trong code C# ở lần chạy đầu (không cần công cụ ngoài, không commit khóa bí mật). |
| **Chụp màn hình** | GDI+ (`Graphics.CopyFromScreen`) + JPEG/PNG Encoder (`System.Drawing.Common`) | Nhanh (< 50 ms trên Full HD), dễ tùy chỉnh tỉ lệ scale, chất lượng JPEG và cắt ô `FRAME_PART`. |
| **Chuột & Bàn phím** | Win32 P/Invoke `SendInput` + `KeyInterop.VirtualKeyFromKey` | Mô phỏng chính xác phím tắt hệ thống, chuột trái/phải/giữa/cuộn, xử lý tọa độ theo `SCREEN_INFO`. |
| **Lệnh hệ điều hành** | `System.Diagnostics.Process` (`UseShellExecute = false`, `ArgumentList`) | Truyền từng đối số rời rạc, chặn Command Injection, chỉ chạy whitelist (`tasklist`, `taskkill`, `shutdown`). |
| **Spike H.264 (Could)** | `FFmpeg` (`gdigrab` + `libx264 -preset ultrafast -tune zerolatency`) | Cô lập trong nhánh `spike/h264` tối đa 8 giờ; nếu No-go chuyển sang hỗ trợ đa màn hình. |
| **Kiểm thử tự động** | **xUnit** (`dotnet test`) + GitHub Actions CI | Kiểm thử tự động tầng `Core`, `Auth`, `CommandExecutor`, `FileTransfer` trên mọi Pull Request. |
| **Đóng gói bàn giao** | `dotnet publish -r win-x64 --self-contained true -p:PublishSingleFile=true` | Xuất ra đúng 1 file `RemoteDesktopMini.exe` chạy ngay trên máy chấm mà không cần cài thêm SDK. |

---

## 3. Kiến trúc Solution 5 Project (Tối ưu chống xung đột Git)

Solution `RemoteDesktopMini.sln` bắt buộc tách thành **5 project độc lập** để 4 thành viên và AI Agent làm song song trên các thư mục khác nhau:

```text
RemoteDesktopMini/
├── .github/workflows/ci.yml              # CI: dotnet build + dotnet test trên windows-latest
├── docs/
│   ├── PROTOCOL.md                       # Hợp đồng giao thức nhị phân (khóa cứng sau US02)
│   ├── SPEC.md                           # Tài liệu này
│   ├── giua-ki/                          # Hồ sơ giữa kì (US33): Wireframe Stitch, sơ đồ, GiuaKy.pdf
│   ├── meetings/                         # Biên bản họp Scrum
│   └── progress/                         # Tiến độ riêng từng thành viên (chống conflict)
│       ├── TV1.md
│       ├── TV2.md
│       ├── TV3.md
│       └── TV4.md
├── AgentRules.md                         # Luật bắt buộc cho AI Agent & Gitflow
├── Directory.Build.props                 # Cấu hình chung (Nullable enable, TreatWarningsAsErrors=false)
├── RemoteDesktopMini.sln
└── src/
    ├── RemoteDesktop.Core/               # [net8.0] Khóa cứng sau US02 — KHÔNG tự ý đổi public API
    │   ├── Protocol/                     # MessageType, ProtocolMessage, MessageIO, ProtocolLimits, ProtocolException
    │   ├── Transport/                    # ITransportFactory, TcpTransportFactory, TlsTransportFactory
    │   ├── Security/                     # SelfSignedCertGenerator, KnownHostsStore, PasswordHelper, SessionToken
    │   └── Logging/                      # SessionLogger
    │
    ├── RemoteDesktop.Host/               # [net8.0-windows] Nghiệp vụ phía máy bị điều khiển
    │   ├── Server/                       # HostServer, ControlSessionHandler, AuthRateLimiter
    │   ├── Capture/                      # ScreenCaptureService, DirtyRectEncoder, VideoStreamServer
    │   ├── Input/                        # Win32InputSimulator (SendInput), ClipboardSyncService
    │   ├── SystemOps/                    # CommandExecutor (whitelist), ProcessService, PowerService, ScreenshotService
    │   └── Files/                        # FileChannelServer, SafePathValidator (chống Symlink/Junction)
    │
    ├── RemoteDesktop.Controller/         # [net8.0-windows] Nghiệp vụ phía máy điều khiển
    │   ├── Client/                       # ControllerClient, HeartbeatMonitor, AutoReconnectService
    │   ├── Rendering/                    # FrameReceiver, DirtyRectCompositor, InputCoordinateMapper
    │   ├── SystemOps/                    # RemoteProcessClient, RemotePowerClient, RemoteScreenshotClient
    │   └── Files/                        # FileTransferClient, SharedDirectoryBrowser
    │
    ├── RemoteDesktop.App/                # [net8.0-windows, UseWPF=true] Giao diện WPF (XAML thuần)
    │   ├── Views/
    │   │   ├── LauncherWindow.xaml       # Màn hình 1: Chọn Host / Controller
    │   │   ├── HostWindow.xaml           # Màn hình 2: IP, Mật khẩu, Thư mục chia sẻ, Vân tay, Log
    │   │   ├── HostOverlayWindow.xaml    # Thanh nổi cảnh báo luôn nằm trên cùng (US16)
    │   │   ├── ConnectWindow.xaml        # Màn hình 3: Nhập IP/Pass + Dialog xác nhận vân tay TLS
    │   │   ├── ControllerWindow.xaml     # Màn hình 4: Toolbar, RemoteScreenControl, StatusBar
    │   │   └── Panels/                   # Tách mỗi chức năng thành 1 Window/UserControl riêng
    │   │       ├── ProcessManagerWindow.xaml
    │   │       ├── FileTransferWindow.xaml
    │   │       └── ChatWindow.xaml
    │   ├── Controls/                     # RemoteScreenView.xaml (xử lý giữ tỉ lệ + bắt chuột/phím)
    │   └── Settings/                     # AppSettingsStore (nhớ IP, thư mục ảnh chụp, thư mục chia sẻ)
    │
    └── RemoteDesktop.Tests/              # [net8.0-windows] xUnit Tests
        ├── ProtocolTests.cs              # US02: Framing, tiếng Việt, 1MB, Anti-OOM 2GB, mã lạ 999
        ├── AuthAndRateLimitTests.cs      # US04, US15: FixedTimeEquals, khóa IP 5 lần sai
        ├── CommandExecutorTests.cs       # US10, US17: Whitelist, chặn Injection, regex PID
        ├── CoordinateMapperTests.cs      # US12: Quy đổi tọa độ ở nhiều tỉ lệ & letterbox
        └── FileSecurityTests.cs          # US23, US24: Chống Path Traversal & Junction/Symlink
```

### Quy tắc kiến trúc bắt buộc để tránh sửa dây chuyền
1. **`ITransportFactory` ngay từ Sprint 1 (US01/US03):** Toàn bộ `HostServer` và `ControllerClient` mở kết nối qua interface `ITransportFactory` (trả về `Stream`). Sprint 1 dùng `TcpTransportFactory`; sang Sprint 2 (US14) chỉ cần hoán đổi sang `TlsTransportFactory` (`SslStream`) tại điểm khởi tạo, không phải viết lại luồng xử lý của 3 kênh.
2. **DPI Awareness (US01/US12):** File `app.manifest` trong `RemoteDesktop.App` bắt buộc bật `PerMonitorV2` để tọa độ vật lý `SCREEN_INFO` khớp 100% với chuột trên màn hình Scale 125%–150%.
3. **Tách UI theo file riêng:** Mỗi thành viên chỉ làm việc trên file `.xaml`/`.xaml.cs` riêng của tính năng mình phụ trách (không dồn toàn bộ logic vào `ControllerWindow.xaml.cs`).

---

## 4. Phân công vùng code theo 4 thành viên

| Mã | Vai trò | Tổng SP (S1/S2/S3) | Vùng sở hữu chính (Code Ownership) |
| :-: | :--- | :-: | :--- |
| **TV1** | Nhóm trưởng (PO + SM) | **29** (10 / 11 / 8) | `RemoteDesktop.Core/*`, `TlsTransportFactory`, `AuthRateLimiter`, `HostServer` (tối ưu độ trễ), tích hợp & báo cáo (`US01, US02, US05, US14, US15, US21, US30, US32`) |
| **TV2** | Developer | **28** (8 / 10 / 10) | `RemoteDesktop.Host/Capture/*`, `Win32InputSimulator` (chuột), `RemoteDesktop.Controller/Rendering/*`, `spike/h264` (`US08, US09, US12, US22, US27, US28`) |
| **TV3** | Developer | **31** (11 / 9 / 11) | `RemoteDesktop.App/Views/*`, bàn phím (`KEY_PRESS`/`KEY_RELEASE`), `Chat`, `Clipboard`, `AutoReconnect`, hồ sơ giữa kì & đóng gói `.exe` (`US33, US06, US07, US13, US16, US20, US25, US26, US29, US31`) |
| **TV4** | Developer | **30** (10 / 10 / 10) | Kết nối TCP & xác thực mật khẩu, `SystemOps/*` (Tiến trình, Kill, Chụp ảnh, Nguồn), `Files/*` (Gửi/tải file kênh 5002 + SHA-256) (`US03, US04, US10, US11, US17, US18, US19, US23, US24`) |

---

## 5. Danh mục 33 User Story & Phân đợt chạy song song (Wave)

> **Cột Kiểm thử:**
> * `Auto (xUnit)`: AI Agent tự viết và chạy `dotnet test` để kiểm chứng bắt buộc.
> * `Manual (2 máy)`: Con người bắt buộc tự chạy thực tế (trên 1 hoặc 2 laptop Windows) để nghiệm thu.

### Sprint 1 — Nền tảng, Hồ sơ giữa kì, Xác thực & Xem màn hình (11 US · 39 SP)
**Mục tiêu Sprint 1:** Nộp hồ sơ thiết kế giữa kì (`US33`); Controller nhập IP + mật khẩu, Host bấm Cho phép, Controller xem được màn hình Host chạy liên tục (TCP thuần, chưa mã hóa TLS).

| Wave | ID | Epic | Ưu tiên | SP | TV | Phụ thuộc | Mô tả ngắn & Tiêu chí đạt cốt lõi | Kiểm thử |
| :-: | :-: | :--- | :-: | :-: | :-: | :--- | :--- | :--- |
| **W1.0** | `US01` | Nền tảng | Must | 3 | TV1 | — | Khởi tạo Solution 5 project `.NET 8`, `app.manifest` (DPI), `.gitignore`, `.editorconfig`, CI workflow, nhánh `main`/`develop`, 33 Issues trên Board. | Auto (`dotnet build`) |
| **W1.1** | `US33` | Thiết kế giữa kì | Must | 5 | TV3 | — | 5 wireframe (xuất từ Stitch), sơ đồ kiến trúc 3 kênh, 4 sơ đồ tuần tự, bảng công nghệ C#/.NET 8, mô tả giao thức, gộp thành `docs/giua-ki/GiuaKy.pdf`. | Manual (Review nhóm) |
| **W1.1** | `US02` | Nền tảng | Must | 5 | TV1 | US01 | Hoàn thiện `RemoteDesktop.Core/Protocol`: `MessageType` (43 mã), `ProtocolMessage`, `MessageIO` Big-Endian, `ProtocolLimits` (1 KB / 32 MB). Chặn gói 2 GB không OOM, chặn mã 999. | Auto (xUnit) |
| **W1.2** | `US06` | Giao diện | Must | 3 | TV3 | US01 | `LauncherWindow` (2 chế độ) + `HostWindow` (lấy IP LAN thực bỏ loopback/ảo, mật khẩu 6 ký tự, Copy, Đổi mật khẩu, trạng thái, Ngắt). | Manual |
| **W1.2** | `US07` | Giao diện | Must | 3 | TV3 | US01 | `ConnectWindow` (validate IPv4, nhớ IP lần trước) + `ControllerWindow` (`RemoteScreenView` vẽ ảnh giữ tỉ lệ khi resize, Toolbar đặt sẵn nút, StatusBar). | Manual |
| **W1.2** | `US08` | Màn hình | Must | 3 | TV2 | US01 | `ScreenCaptureService.Capture(quality, scale)`: chụp màn hình, scale bilinear, nén JPEG; với `0.6 / 0.7` trên Full HD ra `1344×756`, `50–200 KB`, `< 100 ms`. | Auto + Benchmark |
| **W1.2** | `US10` | Hệ thống | Must | 2 | TV4 | US01 | `CommandExecutor`: chạy `Process` bằng `ArgumentList`, có timeout, whitelist chỉ cho phép `tasklist`, `taskkill`, `shutdown`. Từ chối mọi lệnh ngoài danh sách. | Auto (xUnit) |
| **W1.2** | `US03` | Kết nối | Must | 3 | TV4 | US02 | Kết nối kênh 5000 qua `ITransportFactory` (connect timeout 5s, báo lỗi tiếng Việt không treo UI), gửi `PING` mỗi 3s nhận `PONG` tính ping (ms). | Manual (2 máy) |
| **W1.3** | `US04` | Xác thực | Must | 5 | TV4 | US03 | Mật khẩu 6 ký tự (`A-Z`, `2-9`, bỏ `O/0/I/1`) bằng `RandomNumberGenerator`, so sánh `FixedTimeEquals`; luồng `AUTH` → `AUTH_PENDING` → chờ `askPermission()` → `AUTH_OK\|token`. Chặn mọi lệnh trước `AUTH_OK`. | Auto (xUnit) + Manual |
| **W1.4** | `US05` | Xác thực | Must | 2 | TV1 | US04, US06 | Cài đặt hộp thoại thật trên UI thread của Host: Cho phép / Từ chối với timeout 30s (`TaskCompletionSource<bool>`). Quá 30s hoặc Từ chối trả `REJECTED`. | Manual (2 máy) |
| **W1.4** | `US09` | Màn hình | Must | 5 | TV2 | US04, US07, US08 | Kênh hình `5001`: kiểm tra `CHANNEL_AUTH\|token`, stream `FRAME` ~10 FPS; Controller vẽ lên `RemoteScreenView`, hiển thị FPS ≥ 8 trong LAN, chạy 10 phút không rò rỉ RAM. | Manual (2 máy) |

### Sprint 2 — Điều khiển Chuột/Phím, Bảo mật TLS & Chức năng Hệ thống (12 US · 40 SP)
**Mục tiêu Sprint 2:** Điều khiển chuột/bàn phím mượt qua kênh mã hóa **TLS + vân tay SHA-256**; hoàn thiện các chức năng hệ thống (Tiến trình, Kill, Chụp ảnh, Nguồn); chốt Go/No-go cho H.264.

| Wave | ID | Epic | Ưu tiên | SP | TV | Phụ thuộc | Mô tả ngắn & Tiêu chí đạt cốt lõi | Kiểm thử |
| :-: | :-: | :--- | :-: | :-: | :-: | :--- | :--- | :--- |
| **W2.1** | `US11` | Hệ thống | Must | 3 | TV4 | US04, US10 | `PROCESS_LIST` → `tasklist /fo csv /nh` → `PROCESS_LIST_RESULT`; Controller hiển thị `DataGrid` (PID, Tên, Bộ nhớ MB), tìm kiếm, sắp xếp, Làm mới. | Auto (Parser) + Manual |
| **W2.1** | `US12` | Điều khiển | Must | 5 | TV2 | US09 | Host gửi `SCREEN_INFO` sau `AUTH_OK`; quy đổi tọa độ trừ viền letterbox (chuẩn Scale 125%); throttle `MOUSE_MOVE` 30 ms; hỗ trợ click, double-click, phải, kéo thả, cuộn bằng Win32 `SendInput`. | Auto (Mapper) + Manual |
| **W2.1** | `US13` | Điều khiển | Must | 3 | TV3 | US09 | Bắt phím trong `RemoteScreenView` (gồm Tab, Ctrl+A, Alt+Tab, Shift) gửi Virtual-Key qua `KEY_PRESS`/`KEY_RELEASE`; tự nhả các phím đang giữ khi cửa sổ mất focus. | Manual (2 máy) |
| **W2.1** | `US14` | Bảo mật | Must | 5 | TV1 | US04, US06, US09 | Tự sinh `host_cert.pfx` lần đầu bằng `CertificateRequest`; bật `SslStream` (TLS 1.2/1.3) cho cả 3 kênh; Controller xác nhận vân tay SHA-256 (`known_hosts.json`), đổi chứng chỉ phải cảnh báo đỏ & ngắt trước khi gửi `AUTH`. Chứng minh bằng Wireshark. | Auto (Cert) + Manual (Wireshark) |
| **W2.1** | `US15` | Bảo mật | Must | 3 | TV1 | US04 | Khóa IP 60s sau 5 lần sai (`AUTH_LOCKED`); chỉ cho 1 phiên (`BUSY`); mất `PING` quá 15s tự dọn tài nguyên về trạng thái Chờ; ngắt chủ động gửi `DISCONNECT`. | Auto (xUnit) + Manual |
| **W2.1** | `US16` | Bảo mật | Must | 3 | TV3 | US05, US06 | `HostOverlayWindow` luôn nổi ở mép trên màn hình (`Topmost=True`) có nút Ngắt kết nối; `SessionLogger` ghi `logs/session-yyyy-MM-dd.log`. | Manual |
| **W2.2** | `US17` | Hệ thống | Must | 2 | TV4 | US11 | Nút Kết thúc tiến trình có hộp thoại xác nhận; gửi `KILL\|pid`; Host kiểm tra `^\d+$` trước khi gọi `taskkill /PID <pid> /F`; trả `KILL_RESULT` và tự làm mới bảng. | Auto (Validation) + Manual |
| **W2.2** | `US18` | Hệ thống | Must | 2 | TV4 | US09 | `SCREENSHOT` → Host chụp Full HD gốc nén PNG trả `SCREENSHOT_RESULT`; Controller lưu `screenshot_yyyyMMdd_HHmmss.png` vào thư mục đã nhớ + nút Mở thư mục. | Manual (2 máy) |
| **W2.2** | `US19` | Hệ thống | Must | 3 | TV4 | US10 | Menu Nguồn (Tắt máy / Khởi động lại / Hủy lệnh; hẹn 30/60/300s), xác nhận 2 lần; Host chạy `shutdown /s /t`, `/r /t`, `/a`, ghi log và thông báo. | Manual (Test 300s rồi Hủy) |
| **W2.2** | `US21` | Hiệu năng | Should | 3 | TV1 | US09 | `NoDelay = true` kênh 5000; bỏ khung cũ (chỉ giữ khung mới nhất); bỏ qua gửi khi màn hình không đổi (sampling pixel); hiển thị FPS, KB/s, ping trên StatusBar. | Manual (Đo số liệu) |
| **W2.2** | `US22` | Hiệu năng | Could | 5 | TV2 | US09 | **Spike tối đa 8 giờ** trên nhánh riêng `spike/h264`: thử truyền H.264 (`gdigrab` → `libx264 ultrafast zerolatency`). Ghi kết quả FPS, độ trễ, %CPU, dung lượng vào `SPIKE-H264.md` để chốt Go/No-go. | Manual (Spike) |
| **W2.3** | `US20` | Giao diện | Should | 3 | TV3 | US07, US11, US18, US19 | Gắn sự kiện thật cho Toolbar (Tiến trình, Chụp ảnh, Nguồn), đặt thông báo *"Đang phát triển"* cho nút Sprint 3; chế độ Toàn màn hình (`F11` bật/tắt, chuột vẫn đúng tọa độ). | Manual |

### Sprint 3 — File, Chat, Clipboard, Tối ưu & Bàn giao (10 US · 39 SP)
**Mục tiêu Sprint 3:** Hoàn thiện truyền file kênh 5002 có SHA-256, chat, clipboard tiếng Việt, tối ưu lưới ô thay đổi; đóng tính năng ngày 17, đóng gói `.exe`, kiểm thử chéo 2 máy và hoàn thiện báo cáo + ôn thi lý thuyết.

| Wave | ID | Epic | Ưu tiên | SP | TV | Phụ thuộc | Mô tả ngắn & Tiêu chí đạt cốt lõi | Kiểm thử |
| :-: | :-: | :--- | :-: | :-: | :-: | :--- | :--- | :--- |
| **W3.1** | `US23` | Truyền file | Should | 5 | TV4 | US14 | Kênh `5002` (TLS + token): gửi file từ Controller → Host theo khối 8 KB (`FILE_OFFER` → `FILE_ACCEPT` → `FILE_CHUNK` → `FILE_DONE` → `FILE_VERIFIED`), kiểm tra SHA-256, giới hạn 500 MB, chống Path Traversal (`Path.GetFileName`), lưu tại `Received`. | Auto (xUnit) + Manual |
| **W3.1** | `US25` | Chat | Should | 3 | TV3 | US14 | `ChatWindow` hai chiều (`CHAT` nguyên payload không cắt dấu `\|`), hiện giờ `HH:mm`, báo chấm đỏ/nhấp nháy trên Toolbar khi cửa sổ chat đang đóng. | Manual (2 máy) |
| **W3.1** | `US26` | Clipboard | Should | 3 | TV3 | US14 | Đồng bộ Clipboard văn bản 2 chiều có công tắc Bật/Tắt và chống vòng lặp vọng ngược; nút *"Gửi văn bản"* (`TYPE_TEXT`) hỗ trợ gõ/dán tiếng Việt có dấu sang Host. | Manual (2 máy) |
| **W3.1** | `US27` | Hiệu năng | Should | 5 | TV2 | US21 | Chia lưới ô `64×64`/`128×128`, chỉ gửi các ô đổi bằng `FRAME_PART` (kèm full `FRAME` định kỳ mỗi 5s); `SET_QUALITY` 3 mức Thấp/Vừa/Cao; giảm ≥ 50% KB/s khi kéo cửa sổ nhỏ. | Auto (Grid diff) + Manual |
| **W3.2** | `US24` | Truyền file | Should | 5 | TV4 | US23 | Duyệt thư mục chia sẻ (`LIST_DIR`/`LIST_DIR_RESULT`) và tải file về (`FILE_GET`, hỗ trợ `FILE_CANCEL`); chặn Path Traversal & Symlink/Junction bằng `FileInfo.ResolveLinkTarget` + `Path.GetFullPath`. | Auto (xUnit) + Manual |
| **W3.2** | `US28` | Hiệu năng | Could | 5 | TV2 | US22, US27 | **Nếu US22 Go:** tích hợp chuyển đổi JPEG / Video H.264 qua kênh TLS 5001 (≥ 20 FPS). **Nếu No-go:** hỗ trợ chọn nhiều màn hình (Màn hình 1 / Màn hình 2) trên Host. | Manual (2 máy) |
| **W3.2** | `US29` | Giao diện | Should | 3 | TV3 | US15, US20 | Tự phát hiện mất kết nối (quá 10s không `PONG`), hiện lớp phủ *"Mất kết nối, đang thử lại (1/3)..."*, thử 3 lần cách nhau 3s; hoàn thiện icon, tiêu đề có IP, phím tắt `F11`, `Ctrl+Shift+S`. | Manual (Ngắt Wi-Fi) |
| **W3.3** | `US30` | Bàn giao | Must | 3 | TV1 | Tất cả Must | Kiểm thử chéo toàn bộ 100% US Must trên ≥ 2 cặp máy thật và cả mạng Hotspot điện thoại; mở Issue `[Bug]` và xử lý sạch lỗi mức cao trước khi tạo release. | Manual (QA/UAT) |
| **W3.3** | `US31` | Bàn giao | Must | 2 | TV3 | US14, US30 | Publish `RemoteDesktopMini.exe` (single-file self-contained `win-x64`) + `HUONG-DAN.txt` (mở firewall 5000–5002, so vân tay SHA-256). Tạo GitHub Release `v1.0` (không chứa `.pfx`/mật khẩu). | Manual (Máy sạch) |
| **W3.3** | `US32` | Bàn giao | Must | 5 | TV1 | US30, US33 | Báo cáo đầy đủ (có chương Cơ sở lý thuyết OSI/TCP-IP/TLS Handshake, mục *Vì sao dùng TCP thay vì UDP*, bảng số liệu hiệu năng, Scrum/Burndown), Slide 10–15 trang, kịch bản demo 7–10 phút & hỏi đáp thử. | Manual (Diễn tập) |

---

## 6. Yêu cầu phi chức năng & Bảo mật bắt buộc (Acceptance Gate)

1. **Chống sập do gói tin độc hại:** Gói tin báo kích thước `2 GB` hoặc vượt `1 KB` trước xác thực phải bị từ chối bằng `ProtocolException` trước khi cấp phát mảng byte; không được phát sinh `OutOfMemoryException`.
2. **Bảo mật mật khẩu & phiên:** Mật khẩu phiên sinh bằng `RandomNumberGenerator`, so sánh bằng `CryptographicOperations.FixedTimeEquals`. Mọi gói tin nghiệp vụ gửi trước `AUTH_OK` đều bị ghi log và đóng kết nối.
3. **Bảo mật lệnh & tệp tin:** Không bao giờ nối chuỗi chạy `cmd.exe /c`. `KILL` chỉ nhận PID thuần số; `LIST_DIR`/`FILE_GET` bắt buộc kiểm tra đường dẫn thực sau khi giải phân giải Symlink/Junction nằm trong thư mục `Shared`; `FILE_OFFER` chỉ lấy tên file cuối cùng và xác minh `SHA-256`.
4. **Không rò rỉ tài nguyên:** Chạy stream màn hình liên tục 10 phút không tăng RAM bất thường (mọi `Bitmap`, `Graphics`, `MemoryStream`, `TcpClient`, `SslStream` đều dùng `using` hoặc `Dispose` tường minh).
5. **Không lộ bí mật trong Repo / Release:** `.gitignore` bắt buộc chặn `*.pfx`, `*.p12`, `*.jks`, `known_hosts.json`, `appsettings.local.json`, `bin/`, `obj/`, `.vs/`.
