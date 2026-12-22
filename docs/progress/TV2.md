# Tiến độ công việc — TV2

* **Họ tên:** Quốc An
* **Vùng code phụ trách:** `Capture/*`, `Win32InputSimulator` (chuột), `Rendering/*`, `spike/h264`
* **Danh sách US:** `US08`, `US09`, `US12`, `US22`, `US27`, `US28`

---

## Trạng thái hiện tại (Cập nhật mới nhất ở trên cùng)

* **US đang làm / vừa xong:** `US28` (hướng No-go: đa màn hình) xong code + test tự động — **chờ test tay trên máy Host có 2 màn hình**; `US27` đã merge (PR #26); `US22` đợt 1 đã đo 1 máy (PR #15); `US12`/`US09` nối dây đã merge — `US09`/`US12`/`US27` chờ test tay 2 máy; `US08` (PR #8)
* **Nhánh Git hiện tại:** `feature/US28-multi-monitor` (tách từ `develop` @ `217b939`)
* **Trạng thái Build / Test:** `dotnet build -c Release` 0 Error · `dotnet test -c Release` 282/282 passed
* **Bước tiếp theo khi mở phiên mới:** (1) Test tay `US09` + `US12` + `US27` + `US28` trên 2 máy, đạt thì chuyển `Done` trên Google Sheets. (2) Ghi kết luận **No-go** của `US22` vào `docs/SPIKE-H264.md` mục 6 (nhóm đã chọn làm đa màn hình) hoặc đo đợt 2 nếu nhóm muốn giữ số liệu cho báo cáo.

---

## Nhật ký bàn giao theo từng US

### US28 — Chọn Màn hình 1 / Màn hình 2 trên Host (hướng No-go của US22)

* **Ngày:** `2026-12-22`
* **US / Nhánh:** `US28` (`feature/US28-multi-monitor`) — TV2 chọn làm theo hướng No-go (đa màn hình) trước khi `US22` có số liệu đợt 2.
* **Quyết định giao thức (TV2 chọn, cần TV1 nắm):** 43 `MessageType` đã khóa không có gói liệt kê/chọn màn hình → **mở rộng payload, không thêm mã mới, không sửa `RemoteDesktop.Core`**:
  * `SCREEN_INFO` (H → C): `<rộng>|<cao>` **hoặc** `<rộng>|<cao>|<màn đang xem>|<số màn>` (đánh số từ 1, tối đa 16). Bên nhận chấp nhận cả 2 dạng.
  * `SET_QUALITY` (C → H): thêm trường thứ 4 tùy chọn `|<màn hình>`; không có = giữ màn đang xem. Host trả lời bằng `SCREEN_INFO` mới.
  * Đã cập nhật `docs/PROTOCOL.md` (dòng mã 9, 22 và sơ đồ §6.1).
* **Đã hoàn thành (file của TV2):**
  * `src/RemoteDesktop.Host/Capture/DisplaySelection.cs` (mới): liệt kê màn hình bằng Win32 `EnumDisplayMonitors` + `GetMonitorInfo`; Màn hình 1 luôn là màn chính, các màn còn lại sắp trái → phải, trên → dưới; đọc lại mỗi lần dùng nên rút màn hình đang xem thì tự quay về Màn hình 1; `TrySelect`, sự kiện `SelectionChanged`, `CreateScreenInfo()` 4 trường.
  * `src/RemoteDesktop.Host/Capture/ScreenCaptureService.cs`: thêm `CaptureRegion(Rectangle)` chụp đúng vùng màn hình trên desktop ảo (kể cả tọa độ âm); `CaptureScreen()` giữ nguyên hành vi.
  * `src/RemoteDesktop.Host/Capture/VideoStreamServer.cs`: thêm `ForDisplay(...)` (stream màn đang chọn, đổi màn → full `FRAME` ngay khung kế tiếp + ghi log) và `RequestFullFrame()`.
  * `src/RemoteDesktop.Host/Capture/StreamQuality.cs`: trường `Monitor` tùy chọn (1..16).
  * `src/RemoteDesktop.Host/Input/MouseCommandHandler.cs`: constructor mới nhận `Func<Rectangle>` của màn đang chọn → tọa độ `MOUSE_MOVE` được kẹp trong màn đó rồi cộng vị trí màn trên desktop ảo; constructor cũ (màn chính, gốc 0,0) giữ nguyên. `Win32InputSimulator.cs`: sửa chú thích (tọa độ desktop ảo, có thể âm) — `SendInput` đã chuẩn hóa theo desktop ảo từ US12.
  * `src/RemoteDesktop.Controller/Rendering/InputCoordinateMapper.cs`: `HostScreenInfo` thêm `CurrentMonitor`, `MonitorCount` (mặc định 1), đọc được payload 2 hoặc 4 trường.
  * `src/RemoteDesktop.Controller/Rendering/StreamQualityPreset.cs`: `ToMessage(int? monitor)`.
  * `src/RemoteDesktop.Tests/MultiMonitorTests.cs` (mới, 19 test): thứ tự màn hình (màn chính = 1, màn trái tọa độ âm = 2), chọn/không chọn được, rút màn hình → về Màn hình 1, không có màn nào → dùng màn chính, 9 payload `SCREEN_INFO`, `SET_QUALITY` 4 trường khớp parser Host, chuột trên màn trái (`100|200` → `-1820,200`, kẹp mép), constructor cũ không đổi, đầu-cuối kênh 5000 (chọn Màn hình 2 → nhận `SCREEN_INFO 1920|1080|2|3` → chuột tới `-960,540`), đầu-cuối kênh 5001 (đổi màn khi đứng yên → full FRAME đúng kích thước mới), `CaptureRegion`.
  * `src/RemoteDesktop.Tests/DirtyRectTests.cs`: ca `"0.6|0.7|12|1"` trước đây phải bị từ chối nay là hợp lệ (chọn Màn hình 1) → thay bằng `…|0`, `…|17`, `…|1|2`.
* **Sửa file của thành viên khác** (được TV2 cho phép):

  | File | Chủ sở hữu | Nội dung sửa |
  | :--- | :-: | :--- |
  | `docs/PROTOCOL.md` | TV1 | Mô tả trường tùy chọn của `SCREEN_INFO` (mã 9) và `SET_QUALITY` (mã 22), sơ đồ §6.1. Không đổi mã, enum hay giới hạn. |
  | `src/RemoteDesktop.App/Views/HostWindow.xaml.cs` | TV3 | Thêm `DisplaySelection`; `MouseCommandHandler` theo màn đang chọn; `VideoStreamServer.ForDisplay`; `ScreenInfoProvider = _display.CreateScreenInfo`; `SET_QUALITY` chuyển sang `MessageResponseHandler` (`HandleSetQuality`) để đổi màn và trả `SCREEN_INFO` mới; báo log khi Host không có màn được yêu cầu. |
  | `src/RemoteDesktop.App/Views/ControllerWindow.xaml` + `.xaml.cs` | TV3 | ComboBox **Màn hình** (chỉ hiện khi Host có ≥ 2 màn) cạnh ô Chất lượng; nhận `SCREEN_INFO` thì cập nhật danh sách + StatusBar `Màn hình 2/2 · 1920×1080`; chọn màn → nhả nút chuột đang giữ rồi gửi `SET_QUALITY` kèm số màn. |

* **Kết quả kiểm thử tự động:** `dotnet build` (0 Error, 0 Warning) · `dotnet test` (`282/282 passed`, chạy 3 lần liên tiếp đều xanh). Không có lỗi build; 1 ca test cũ đổi kỳ vọng như trên.
* **Cần thành viên tự kiểm tra (Manual — máy Host cắm thêm màn hình phụ / máy chiếu ở chế độ Extend):**
  1. Kết nối như US09: thanh công cụ Controller hiện **Màn hình: Màn hình 1**, StatusBar `Màn hình 1/2 · …`.
  2. Chọn **Màn hình 2** → trong ≤ 1 s thấy màn phụ của Host; click, kéo thả, cuộn trên màn phụ đúng chỗ (±2 px), kể cả khi màn phụ nằm bên trái màn chính.
  3. Quay lại Màn hình 1; rút cáp màn phụ khi đang xem Màn hình 2 → Host tự về Màn hình 1 (lần cập nhật kế tiếp), ComboBox ẩn khi chỉ còn 1 màn.
* **Ghi chú / Việc còn dở (nếu có):** Hai màn khác Scale (100% và 150%) vẫn đúng vì App bật `PerMonitorV2` (tọa độ vật lý) — cần xác nhận khi test tay. Rút màn hình đang xem: Host chuyển về Màn hình 1 ngay khung kế tiếp nhưng Controller chỉ cập nhật ComboBox/`SCREEN_INFO` sau lần `SET_QUALITY` kế tiếp (chuột vẫn đúng vì Host tính theo màn hiện tại).

### US27 — Dirty rect (`FRAME_PART`) + `SET_QUALITY` 3 mức

* **Ngày:** `2026-12-17`
* **US / Nhánh:** `US27` (`feature/US27-dirty-rect`) — phụ thuộc `US21` (TV1, PR #24) đã merge
* **Đã hoàn thành (file của TV2):**
  * `src/RemoteDesktop.Host/Capture/DirtyRectEncoder.cs` (mới): scale khung theo chất lượng hiện tại, chia lưới ô `64×64` (tùy chọn `128×128`), so sánh **với khung đã gửi** (không phải khung vừa chụp → khung bị bỏ ở hàng đợi US21 không làm mất thay đổi), gộp ô đổi liền kề (ngang rồi dọc) thành hình chữ nhật, mỗi vùng gửi 1 `FRAME_PART` = 16 byte `x,y,w,h` Int32 Big-Endian + JPEG. Gửi full `FRAME` khi: khung đầu, đổi kích thước, bị yêu cầu, hoặc vùng đổi ≥ 50% diện tích.
  * `src/RemoteDesktop.Host/Capture/StreamQuality.cs` (mới): đọc/kiểm tra `SET_QUALITY|quality|scale|fps` (InvariantCulture, quality/scale ∈ (0, 1], FPS 1..30).
  * `src/RemoteDesktop.Host/Capture/ScreenCaptureService.cs`: tách `ScaleTo(...)` và `EncodeJpegOnly(...)` dùng chung (hành vi `EncodeScaledJpeg` giữ nguyên).
  * `src/RemoteDesktop.Controller/Rendering/DirtyRectCompositor.cs` (mới): `FRAME` thay toàn ảnh; `FRAME_PART` kiểm tra header (không âm, nằm trong khung, JPEG đúng kích thước) rồi vẽ đè lên buffer BGR32 và xuất `BitmapSource` đã Freeze. Dùng buffer thay cho `WriteableBitmap` để chạy được trên luồng giải mã (WriteableBitmap gắn với UI thread) và kiểm thử được.
  * `src/RemoteDesktop.Controller/Rendering/FrameUpdateQueue.cs` (mới, internal): hàng đợi giữ thứ tự `FRAME_PART`; `FRAME` mới xóa các cập nhật cũ đang chờ (giữ tinh thần US21); dồn quá 512 ô thì bỏ ô tới full `FRAME` kế tiếp.
  * `src/RemoteDesktop.Controller/Rendering/StreamQualityPreset.cs` (mới): Thấp (0.4, 0.5, 8) · Vừa (0.6, 0.7, 12) · Cao (0.8, 1.0, 15) đúng backlog.
  * `src/RemoteDesktop.Tests/DirtyRectTests.cs` (mới, 26 test): lưới ô (không đổi / 1 điểm / gộp 2×2 / ô mép bị cắt / ô 128), encoder (full → rỗng → FRAME_PART; đổi lớn, ép full, đổi scale → full), **kéo cửa sổ nhỏ 20 khung 1920×1080: full 1454 KB → dirty rect 170 KB, giảm 88%** (tiêu chí ≥ 50%), header Big-Endian, compositor (vẽ đè, từ chối ô sai / tràn mép / sai kích thước / JPEG hỏng / chưa có nền, full FRAME thay ảnh ghép), preset khớp parser Host, 10 payload `SET_QUALITY` sai; đầu-cuối: ô vuông di chuyển → 11 `FRAME_PART`, chỗ cũ trở lại nền (không vệt); `SET_QUALITY` Thấp khi màn hình đứng yên → khung kế tiếp 320×180, 8 FPS; full FRAME định kỳ sau FRAME_PART rồi đứng yên không gửi thêm.
* **Sửa file thuộc vùng/US của thành viên khác** (được TV2 cho phép):

  | File | Chủ / US | Nội dung sửa |
  | :--- | :-: | :--- |
  | `src/RemoteDesktop.Host/Capture/VideoStreamServer.cs` | TV2, đã được TV1 sửa ở US21 | Giữ nguyên phần US21 (2 luồng chụp/gửi, `LatestFrameSlot`, `FrameChangeDetector`). Thêm `SetQuality`/`Quality` (FPS đọc lại mỗi vòng), luồng gửi dùng `DirtyRectEncoder` (mỗi kết nối 1 encoder), full `FRAME` mỗi 5 s khi đã gửi `FRAME_PART` — kể cả khi màn hình đã đứng yên — và ngay sau `SET_QUALITY`; bộ đếm `FullFramesSent`/`FramePartsSent`. Nguồn JPEG có sẵn (test cũ) vẫn gửi `FRAME` như trước. |
  | `src/RemoteDesktop.Controller/Rendering/FrameReceiver.cs` | TV2, đã được TV1 sửa ở US21 | Nhận `FRAME_PART` (trước đây bỏ qua); thay `LatestFrameSlot<byte[]>` bằng `FrameUpdateQueue` + `DirtyRectCompositor`; thêm `FramePartsReceived`; số liệu FPS/KB/s của US21 giữ nguyên (KB/s tính cả `FRAME_PART`). |
  | `src/RemoteDesktop.App/Views/HostWindow.xaml.cs` | TV3 (US06) | `MessageHandler` nhận `SET_QUALITY` → `VideoStreamServer.SetQuality`; payload sai ghi Nhật ký phiên. |
  | `src/RemoteDesktop.App/Views/ControllerWindow.xaml` + `.xaml.cs` | TV3 (US07) | ComboBox Chất lượng có `SelectionChanged` gửi `SET_QUALITY`; gửi mức đang chọn ngay sau `AUTH_OK`; nhãn "Cao (85%)" → "Cao (80%)" cho đúng backlog; StatusBar hiện `Vừa · JPEG 60% · 70% · 12 FPS`. |

* **Kết quả kiểm thử tự động:** `dotnet build` (0 Error, 0 Warning) · `dotnet test` (`242/242 passed`, chạy 3 lần liên tiếp đều xanh). 2 lỗi build trong quá trình làm: thiếu dấu cách trong XAML và trùng tên kiểu `System.Drawing`/`System.Windows.Media` trong test — đã sửa (2 lần).
* **Cần thành viên tự kiểm tra (Manual, 2 máy):**
  1. Kết nối như US09; kéo một cửa sổ nhỏ (Notepad) qua lại trên Host 10 s, ghi KB/s trên StatusBar Controller; so với bảng số liệu US21 (thêm cột "Dirty Rect" vào báo cáo) — mong đợi giảm ≥ 50%.
  2. Đổi Chất lượng Thấp / Vừa / Cao: thấy rõ thay đổi độ nét, độ phân giải và KB/s; Nhật ký phiên của Host ghi "áp dụng chất lượng mới".
  3. Kéo cửa sổ nhanh rồi dừng: sau tối đa 5 s không còn vệt ảnh cũ.
* **Ghi chú / Việc còn dở (nếu có):** Ô ở mép JPEG có thể lệch màu rất nhẹ so với ô bên cạnh cho tới full `FRAME` kế tiếp (≤ 5 s). `CHAT`/bàn phím không liên quan.

### US22 (đợt 1) — Đo trên 1 máy + sửa công cụ spike

* **Ngày:** `2026-12-09`
* **US / Nhánh:** `US22` (`feature/US22-spike-fixes`)
* **Đã hoàn thành:**
  * Cài FFmpeg 9.0.2 essentials (`winget install Gyan.FFmpeg.Essentials --location D:\Tools\FFmpeg`, 314 MB, có `libx264` + `gdigrab` + `ffplay`).
  * Đo trên 1 máy (Ryzen 9 5900HX, 1920×1080 @125%, loopback) theo yêu cầu TV2: H.264 giữ **20,0 FPS** (và **29,9 FPS** khi đặt 30), CPU ffmpeg **~3–6% toàn máy** (< 1 nhân), **~256–260 KB/s**; MJPEG cùng điều kiện **1856–2278 KB/s** → H.264 tiết kiệm băng thông ~7–9 lần. Ghi vào `docs/SPIKE-H264.md` mục 4.1, 4.2a, 4.3 (ffmpeg.exe 100,5 MB + ffplay.exe 102 MB ≈ 202 MB) và đối chiếu tiêu chí ở mục 6.
  * `spike/H264Spike/Program.cs` sửa 2 lỗi phát hiện khi đo: (1) `--codec mjpeg` không lên hình vì MJPEG bị gói trong MPEG-TS và ffplay `-probesize 32` không dò được → MJPEG dùng định dạng `mjpeg` thô, ffplay được khai báo sẵn `-f` theo codec (Controller nhận thêm `--codec`); (2) Host văng `Unhandled exception` (`IOException`) khi Controller ngắt → bắt `IOException`/Ctrl+C trong vòng chép, vẫn in TỔNG KẾT.
* **Kết quả kiểm thử:** Spike build 0 Error; chạy lại đầu-cuối 25 s cho cả MJPEG và H.264: lên hình, không còn lỗi, Host in TỔNG KẾT khi Controller ngắt. Solution `dotnet build` 0 Error · `dotnet test` 132/132 passed.
* **Cần thành viên tự kiểm tra (Manual):** đo độ trễ (chụp Stopwatch + ffplay), tình huống B (gõ Notepad) và C (phát video), rồi chạy trên 2 máy thật → điền mục 4.2b và chốt mục 6.
* **Ghi chú:** Spike đã dùng ~2/8 giờ. Nhóm cần quyết định tiêu chí 5 (+≈ 202 MB, giấy phép GPL-3.0) — nếu không chấp nhận thì No-go dù số liệu tốt.

### US22 — Spike H.264 (FFmpeg)

* **Ngày:** `2026-12-09` (chuẩn bị công cụ từ `2026-12-08`)
* **US / Nhánh:** `US22` — làm trên `spike/h264`, đưa vào `develop` qua `feature/US22-spike-h264`
* **Quyết định đưa spike vào `develop`:** `docs/SPEC.md` và file kế hoạch ghi spike "cô lập trong nhánh `spike/h264`". TV2 quyết định đưa công cụ + tài liệu vào `develop` để máy thứ hai chỉ cần `git pull` là đo được và kết quả nằm sẵn cho báo cáo `US32` / `US28`. An toàn vì công cụ **không nằm trong `RemoteDesktopMini.sln`** (không ảnh hưởng build/test/CI sản phẩm), không đụng `RemoteDesktop.Core` hay code sản phẩm.
* **Đã hoàn thành:**
  * `spike/H264Spike/H264Spike.csproj` + `Program.cs` (mới): công cụ console .NET 8 độc lập. Chế độ `host`: FFmpeg `gdigrab` → `libx264 -preset ultrafast -tune zerolatency -bf 0 -g <fps> -b:v 2M` (hoặc `--codec mjpeg` để so sánh với JPEG từng khung) → MPEG-TS → TCP cổng riêng `5003`. Chế độ `controller`: TCP → stdin `ffplay` với cờ độ trễ thấp. Mỗi giây in KB/s + %CPU của `ffmpeg`/`ffplay`, Ctrl+C in dòng TỔNG KẾT. Gọi FFmpeg bằng `ArgumentList`, `UseShellExecute = false`; kiểm tra tham số; báo lỗi tiếng Việt khi thiếu FFmpeg (mã thoát 3) hoặc không kết nối được (mã thoát 4).
  * `docs/SPIKE-H264.md` (mới): thiết kế spike, chuẩn bị, cách đo 3 tình huống × 2 codec (FPS, độ trễ bằng ảnh chụp đồng hồ bấm giờ, %CPU, KB/s), bảng số liệu để trống, dung lượng tăng thêm, tiêu chí Go/No-go (≥ 20 FPS, ≤ 300 ms, CPU Host ≤ 30%, dung lượng + giấy phép GPL của libx264, không đổi `MessageType` đã khóa), gợi ý trả lời vấn đáp JPEG vs H.264.
* **Kết quả kiểm thử tự động:** Solution `dotnet build` (0 Error) · `dotnet test` (`132/132 passed`) · Spike build 0 Error; đã chạy thử `--help`, tham số sai (`--codec vp9` → mã thoát 2) và Controller không kết nối được (→ thông báo lỗi mạng, mã thoát 4). Lỗi build gặp khi làm trên `spike/h264`: comment XML trong csproj chứa `--`, và thứ tự `catch` (`SocketException` kế thừa `Win32Exception`) — 2 lần sửa.
* **Cần thành viên tự kiểm tra (Manual):**
  1. `winget install Gyan.FFmpeg` trên 2 máy (kiểm tra `ffmpeg -version`, `ffplay -version`), mở tường lửa cổng 5003 trên Host.
  2. Host: `dotnet run --project spike/H264Spike -c Release -- host --codec h264`; Controller: `dotnet run --project spike/H264Spike -c Release -- controller --host <IP Host>`; lặp lại với `--codec mjpeg`.
  3. Đo 3 tình huống (đứng yên / gõ chữ / phát video) × 60 s, điền `docs/SPIKE-H264.md` mục 4, chốt Go/No-go mục 6.
* **Ghi chú / Việc còn dở (nếu có):** Chưa lên hình thử vì máy hiện tại chưa cài FFmpeg. Kênh spike là luồng byte thô cổng 5003, không đổi giao thức Core; nếu Go, `US28` cần TV1 đồng ý cách đóng gói H.264 vào giao thức. Đã dùng ~1/8 giờ spike.

### US12 (phần 2) — Nối dây App: SCREEN_INFO + điều khiển chuột

* **Ngày:** `2026-12-09`
* **US / Nhánh:** `US12` (`feature/US12-app-wiring`)
* **Sửa file của thành viên khác** (TV2 được phép, ghi lại để TV1/TV3/TV4 nắm):

  | File | Chủ sở hữu | Nội dung sửa |
  | :--- | :-: | :--- |
  | `src/RemoteDesktop.Host/Server/HostServer.cs` | TV4 (US03/US04) | **Chỉ thêm** thuộc tính `ScreenInfoProvider` (`Func<ProtocolMessage>?`): nếu được gán, Host gửi gói đó **ngay sau `AUTH_OK`** (đúng PROTOCOL.md §6.1). Để `null` thì giữ hành vi cũ (có test chứng minh). |
  | `src/RemoteDesktop.App/Views/HostWindow.xaml.cs` | TV3 (US06) | Gán `ScreenInfoProvider = MouseCommandHandler.CreateScreenInfo` (độ phân giải vật lý nhờ `PerMonitorV2`) và `MessageHandler` chuyển gói `MOUSE_*` sang `MouseCommandHandler` + `Win32InputSimulator`; log cảnh báo (payload sai, `SendInput` bị UAC chặn) vào Nhật ký phiên. |
  | `src/RemoteDesktop.App/Views/ControllerWindow.xaml.cs` | TV3 (US07) | Nhận `SCREEN_INFO` → StatusBar `Độ phân giải Host: W×H`; bắt `MouseMove/Down/Up/Wheel` trên `ScreenView` → `InputCoordinateMapper` (bỏ qua viền đen; đang giữ nút thì kẹp về mép) → `RemoteMouseInput` (throttle 30 ms) → `ControllerClient.SendAsync`; `CaptureMouse` khi kéo thả; cuộn đổi dấu + cộng dồn cho touchpad; mất focus / mất capture / đóng cửa sổ thì nhả mọi nút (chờ tối đa 0.5 s cho gói nhả kịp gửi). Không sửa `RemoteScreenView` (chỉ đăng ký sự kiện từ bên ngoài, tránh đụng `US13` của TV3). |

* **File của TV2:** `src/RemoteDesktop.Tests/MouseWiringTests.cs` (mới, 3 test): `SCREEN_INFO` gửi ngay sau `AUTH_OK` và Controller đọc được 1920×1080; không gán `ScreenInfoProvider` thì không gửi; click (400, 300) trên view 960×540 + cuộn đi qua kênh 5000 thật tới Host → chuột giả nhận đúng `move 800,600`, `down 1`, `up 1`, `wheel -3`.
* **Kết quả kiểm thử tự động:** `dotnet build` (OK, 0 Warning) · `dotnet test` (`132/132 passed`, chạy 3 lần liên tiếp đều xanh). Không gặp lỗi build/test.
* **Cần thành viên tự kiểm tra (Manual, 2 máy cùng LAN):**
  1. Kết nối như `US09`; StatusBar Controller hiện `Độ phân giải Host: 1920×1080` (hoặc độ phân giải thật của Host).
  2. Click lên icon trên Desktop Host → chuột Host tới đúng chỗ (±2 px); double-click mở icon, chuột phải hiện menu, kéo thả file sang thư mục khác, cuộn trang web.
  3. Lặp lại khi máy Host bật Scale 125%; thử click lên viền đen (không có gì xảy ra) và Alt+Tab khỏi cửa sổ Controller khi đang giữ chuột (Host không bị kẹt nút).
* **Ghi chú / Việc còn dở (nếu có):** Cửa sổ chạy quyền Admin/UAC trên Host không nhận được chuột (giới hạn UIPI của Windows) — ghi vào báo cáo. Bàn phím là `US13` (TV3).

### US09 (phần 2) — Nối dây App: Host chạy kênh 5000/5001, Controller xem màn hình

* **Ngày:** `2026-12-09`
* **US / Nhánh:** `US09` (`feature/US09-app-wiring`)
* **Được phép sửa code của thành viên khác** (theo yêu cầu của TV2, ghi lại tại đây để TV1/TV3/TV4 nắm):

  | File | Chủ sở hữu | Nội dung sửa |
  | :--- | :-: | :--- |
  | `src/RemoteDesktop.Host/Server/HostServer.cs` | TV4 (US03/US04) | **Chỉ thêm**, không đổi hành vi cũ: 2 sự kiện `SessionAuthenticated(IPEndPoint, token)` (gọi ngay sau `AUTH_OK`) và `SessionEnded(IPEndPoint)` (gọi trong `finally` khi phiên đã xác thực kết thúc) + biến cục bộ `authenticated`. |
  | `src/RemoteDesktop.App/Views/HostWindow.xaml.cs` | TV3 (US06) | Khi cửa sổ mở: chạy `VideoStreamServer` (5001) + `HostServer` (5000) với mật khẩu đang hiển thị; `SessionAuthenticated` → `SetSessionToken(token)` + trạng thái "Đang được điều khiển bởi …"; `SessionEnded` → `SetSessionToken(null)` + trạng thái chờ; log của 2 server vào Nhật ký phiên; **Đổi mật khẩu** và **Ngắt kết nối** mở lại kênh 5000 (ngắt phiên đang chạy); đóng cửa sổ dừng cả 2 server; báo lỗi khi cổng 5000/5001 đang bận. Hộp thoại Cho phép/Từ chối **tạm thời** bằng `MessageBox` (Yes/No). |
  | `src/RemoteDesktop.App/Views/ControllerWindow.xaml.cs` | TV3 (US07) | Khi cửa sổ mở: `ControllerClient` kết nối 5000 + `AuthenticateAsync` → `FrameReceiver` mở 5001 bằng token; khung hình vẽ lên `ScreenView` qua `Dispatcher` (chỉ giữ khung mới nhất, tối đa 1 lần vẽ chờ → không phình RAM); StatusBar hiện trạng thái kết nối, `Khung hình: W×H`, `FPS`, `Ping`; lỗi sai mật khẩu / bị từ chối / không kết nối được hiện `MessageBox` tiếng Việt; Ngắt kết nối / đóng cửa sổ giải phóng cả 2 kênh. |

* **File của TV2:** `src/RemoteDesktop.Tests/HostSessionEventsTests.cs` (mới, 3 test): token Host báo ra trùng token Controller nhận + `SessionEnded` khi Controller ngắt; bị từ chối / sai mật khẩu không phát sự kiện; nối dây giống App thật — xác thực xong mới xem được hình, Controller ngắt 5000 thì kênh hình 5001 tự đóng.
* **Kết quả kiểm thử tự động:** `dotnet build` (OK, 0 Warning) · `dotnet test` (`129/129 passed`, chạy 3 lần liên tiếp đều xanh).
* **Cần thành viên tự kiểm tra (Manual, 2 máy cùng LAN):**
  1. Máy Host: `dotnet run --project src/RemoteDesktop.App` → **Mở chế độ Host**, ghi IP + mật khẩu; Nhật ký phải có dòng "Đã mở cổng 5000 (điều khiển) và 5001 (hình ảnh)." (lần đầu Windows hỏi tường lửa → bấm *Allow*).
  2. Máy Controller: **Mở chế độ Controller** → nhập IP + mật khẩu → Host bấm **Yes** → thấy màn hình Host; gõ Notepad trên Host thấy trên Controller ≤ 1 s; StatusBar `FPS ≥ 8`, có `Ping`.
  3. Để chạy 10 phút, theo dõi RAM `RemoteDesktop.App` trong Task Manager ở cả 2 máy (không tăng dần). Thử thêm: sai mật khẩu, Host bấm **No**, Host bấm **Ngắt kết nối** (Controller báo mất kết nối).
* **Ghi chú / Việc còn dở (nếu có):**
  * Hộp thoại cho phép hiện **chưa có đếm ngược 30 s** → `US05` (TV1) thay bằng hộp thoại thật (chỉ cần sửa `AskPermissionAsync` trong `HostWindow.xaml.cs`).
  * Chưa giới hạn 1 phiên (`BUSY`) và chưa tự dọn phiên khi mất `PING` 15 s → `US15` (TV1).
  * `ResolutionText` đang hiện kích thước khung đã scale; độ phân giải thật của Host sẽ lấy từ `SCREEN_INFO` khi nối dây `US12`.
  * Đổi mật khẩu khi đang có hộp thoại cho phép mở: kênh 5000 chỉ mở lại sau khi chủ máy trả lời hộp thoại.

### US12 — Điều khiển chuột (`InputCoordinateMapper` + `RemoteMouseInput` + `Win32InputSimulator`)

* **Ngày:** `2026-12-08`
* **US / Nhánh:** `US12` (`feature/US12-mouse`)
* **Đã hoàn thành:**
  * `src/RemoteDesktop.Controller/Rendering/InputCoordinateMapper.cs` (mới): `HostScreenInfo.TryParse` cho `SCREEN_INFO|rộng|cao`; `TryMapToHost` quy đổi tọa độ trên view `Stretch="Uniform"` sang pixel vật lý Host, trừ viền đen letterbox/pillarbox (điểm trên viền đen → không gửi); `TryMapToHostClamped` kẹp về mép khi đang kéo thả.
  * `src/RemoteDesktop.Controller/Rendering/RemoteMouseInput.cs` (mới): throttle `MOUSE_MOVE` tối đa 1 gói / 30 ms (luôn gửi vị trí cuối), tự gửi vị trí đang chờ trước `MOUSE_PRESS`/`RELEASE`/`WHEEL` để click/kéo thả đúng chỗ, hàng đợi 1 luồng giữ đúng thứ tự, `ReleaseAll()` nhả nút khi mất focus, kẹp cuộn ±20 nấc.
  * `src/RemoteDesktop.Host/Input/Win32InputSimulator.cs` (mới): `IMouseSimulator` + P/Invoke `SendInput` với `MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK` (chuẩn hóa 0..65535 theo desktop ảo, đúng cả khi có màn phụ bên trái), nút trái/giữa/phải, cuộn (đổi dấu theo quy ước Windows). Struct `INPUT` dùng union lồng để đúng kích thước x64/x86. Phần bàn phím để `US13` (TV3) bổ sung.
  * `src/RemoteDesktop.Host/Input/MouseCommandHandler.cs` (mới): kiểm tra payload chặt (tọa độ số nguyên không âm ≤ 5 chữ số, nút 1/2/3, cuộn khác 0 trong ±20) rồi gọi simulator; kẹp tọa độ trong màn hình; payload sai bị bỏ qua + log, không làm sập phiên; `CreateScreenInfo()` tạo gói `SCREEN_INFO` từ độ phân giải vật lý.
  * `src/RemoteDesktop.Tests/CoordinateMapperTests.cs` (mới, 27 test) và `MouseInputTests.cs` (mới, 28 test): ví dụ backlog 960×540 → (400,300) ra (800,600) ±2 px, pillarbox/letterbox, phóng to 2x, Scale 125%, điểm trên viền đen, NaN; throttle 200 lần di chuột → khoảng cách ≥ 20 ms và vị trí cuối đúng; thứ tự move → press → release; kéo thả, chuột phải, cuộn; payload sai phía Host; chuẩn hóa desktop ảo; cờ Win32; kích thước struct `INPUT`. Test **không** gọi `SendInput` thật.
* **Kết quả kiểm thử tự động:** `dotnet build` (OK, 0 Warning) · `dotnet test` (`126/126 passed`, chạy 3 lần liên tiếp đều xanh). Lỗi duy nhất gặp khi chạy lần đầu: view `NaN` lọt kiểm tra `<= 0` → sửa bằng `!(x > 0)` (1 lần sửa).
* **Cần thành viên tự kiểm tra (Manual):** chưa thực hiện được — chờ nối dây App. Khi đã nối: (1) click (400, 300) trên ảnh 960×540 → chuột Host tới (800, 600) ±2 px; (2) double-click mở icon Desktop, chuột phải hiện menu, kéo thả file, cuộn trang web; (3) lặp lại trên Host bật Scale 125%.
* **Ghi chú / Việc còn dở (nếu có):** Gửi `SCREEN_INFO` ngay sau `AUTH_OK` cần sửa `ControlSessionHandler`/`HostServer` (vùng TV4) — đã có sẵn `MouseCommandHandler.CreateScreenInfo()` để gọi. `SendInput` không điều khiển được cửa sổ chạy quyền Admin/UAC (giới hạn UIPI của Windows) — ghi vào báo cáo.

### US09 — Kênh hình 5001 (`VideoStreamServer` + `FrameReceiver`)

* **Ngày:** `2026-12-08`
* **US / Nhánh:** `US09` (`feature/US09-stream`)
* **Đã hoàn thành:**
  * `src/RemoteDesktop.Host/Capture/VideoStreamServer.cs` (mới): mở cổng `5001` qua `ITransportFactory`; gói đầu tiên bắt buộc `CHANNEL_AUTH|token` (đọc với giới hạn 1 KB, timeout 5 s, so token bằng `CryptographicOperations.FixedTimeEquals`) — sai token / sai loại gói / header 2 GB → đóng kênh; sau xác thực chạy vòng lặp `ScreenCaptureService` (q0.6, s0.7) → `FRAME` → delay giữ ~10 FPS; chỉ 1 Controller xem tại một thời điểm (kết nối hợp lệ mới thay luồng cũ); `SetSessionToken(null)` đóng ngay luồng đang chạy.
  * `src/RemoteDesktop.Controller/Rendering/FrameReceiver.cs` (mới): kết nối `5001` (timeout 5 s), gửi `CHANNEL_AUTH`, nhận `FRAME` → giải mã trên luồng nền → sự kiện `FrameReady(BitmapSource đã Freeze)`; `FpsUpdated` mỗi giây; `Disconnected(lý do tiếng Việt)`; khung JPEG hỏng bị bỏ qua, không làm dừng stream; `FRAME_PART` tạm bỏ qua (để `US27`).
  * `src/RemoteDesktop.Controller/Rendering/JpegFrameDecoder.cs` (mới): `BitmapImage` với `CacheOption.OnLoad` + `MemoryStream` bọc `using` + `Freeze()`.
  * `src/RemoteDesktop.Controller/RemoteDesktop.Controller.csproj`: bật `UseWPF` (cần `BitmapSource`) và thêm `<Using Include="System.IO" />` vì `UseWPF` tắt implicit using `System.IO` mà `ControllerClient.cs` đang dùng (không sửa file của TV4).
  * `src/RemoteDesktop.Tests/VideoStreamTests.cs` (mới): 11 test — token đúng nhận ~10 FPS (21 khung/2.2 s, FPS báo 10/9), token sai, chưa có phiên, gói đầu không phải `CHANNEL_AUTH`, header 2 GB trước xác thực, kết thúc phiên đóng stream, Controller mới thay Controller cũ, JPEG hỏng bị bỏ qua, decoder trả bitmap Freeze, giải mã 600 khung 1344×756 không tăng bộ nhớ (2117 KB → 2143 KB), luồng đầy đủ AUTH 5000 → CHANNEL_AUTH 5001 → FRAME.
* **Kết quả kiểm thử tự động:** `dotnet build` (OK, 0 Warning) · `dotnet test` (`71/71 passed`, chạy 2 lần liên tiếp đều xanh)
* **Cần thành viên tự kiểm tra (Manual):** chưa thực hiện được — App chưa nối `HostServer`/`ControllerClient`/kênh hình (xem bước tiếp theo). Khi đã nối: (1) Host mở chế độ Host, Controller kết nối + được Cho phép → thấy màn hình Host, gõ Notepad trên Host thấy trên Controller ≤ 1 s, StatusBar FPS ≥ 8; (2) chạy 10 phút theo dõi RAM trong Task Manager; (3) dùng client test gửi token sai vào `5001` → bị ngắt.
* **Ghi chú / Việc còn dở (nếu có):** Cần thêm 1 hook phía Host để lấy token sau `AUTH_OK` (ví dụ sự kiện `SessionAuthenticated(token)` / `SessionEnded` trong `HostServer` — file của TV4) rồi gọi `VideoStreamServer.SetSessionToken`. Drop frame cũ / bỏ khung trùng thuộc `US21` (TV1).

### US08 — Chụp & nén màn hình JPEG

* **Ngày:** `2026-12-06`
* **US / Nhánh:** `US08` (`feature/US08-capture`)
* **Đã hoàn thành:**
  * `src/RemoteDesktop.Host/Capture/ScreenCaptureService.cs` (mới): `Capture(float quality, float scale)` → `byte[]` JPEG; `CaptureWithStats(...)` → `CaptureResult(Jpeg, Width, Height, ElapsedMs)`; `EncodeScaledJpeg(Bitmap, quality, scale)` (scale `InterpolationMode.Bilinear` + nén JPEG qua `EncoderParameter(Encoder.Quality, quality*100)`); `ComputeTargetSize`; `GetPrimaryScreenSize` (`GetSystemMetrics`). Mọi `Bitmap`/`Graphics`/`ImageAttributes`/`EncoderParameters`/`MemoryStream` bọc `using`. Callback `log` tùy chọn ghi thời gian (ms) + dung lượng (KB) mỗi khung. Tham số ngoài khoảng `(0, 1]` hoặc `NaN` → `ArgumentOutOfRangeException`.
  * `src/RemoteDesktop.Host/RemoteDesktop.Host.csproj`: thêm `PackageReference System.Drawing.Common 8.0.11` (GDI+).
  * `src/RemoteDesktop.Tests/ScreenCaptureTests.cs` (mới): 16 test — quy đổi kích thước (1920×1080 × 0.7 = 1344×756), chặn tham số sai, JPEG giải mã được đúng 1344×756, quality 0.3 < 0.6 < 0.9 về dung lượng, 50 lần scale+nén không tăng GDI handle, benchmark chụp màn hình thật 50 lần (tự bỏ qua nếu không có desktop tương tác như CI).
* **Kết quả kiểm thử tự động:** `dotnet build` (OK, 0 Warning) · `dotnet test` (`55/55 passed`)
  * Ảnh giả lập desktop 1920×1080, q0.6/s0.7: **~90 KB**, scale+nén TB **23.7 ms**; q0.3 = 64.8 KB, q0.9 = 161.9 KB.
  * Màn hình thật (benchmark 50 lần): chụp+scale+nén TB **34 ms**, **~76 KB**, GDI objects 3 → 3 (không rò rỉ).
  * Lưu ý: tiến trình test **không** bật DPI Awareness nên máy Scale 125% báo 1536×864 (đã thu theo DPI). Trong app thật, `app.manifest` bật `PerMonitorV2` nên sẽ lấy đúng 1920×1080 vật lý → 1344×756.
* **Cần thành viên tự kiểm tra (Manual):**
  1. Chạy `dotnet test -c Release --filter ScreenCaptureTests --logger "console;verbosity=detailed"` trên laptop Full HD, ghi lại dòng `TB ... ms, ... KB` để đưa vào bảng hiệu năng báo cáo.
  2. Kiểm chứng trên máy Scale 125%/150% khi `US09` tích hợp vào app (có `PerMonitorV2`): ảnh nhận được phải là 1344×756, không bị cắt mép.
* **Ghi chú / Việc còn dở (nếu có):** `US18` (TV4, `ScreenshotService`) có thể gọi lại `ScreenCaptureService` với `scale = 1.0` (và nén PNG riêng) thay vì chụp lại từ đầu — gói `System.Drawing.Common` đã có sẵn trong `Host.csproj`.

### [Mẫu — Agent sao chép khối này cho mỗi US]

* **Ngày:** `YYYY-MM-DD`
* **US / Nhánh:** `USxx` (`feature/USxx-...`)
* **Đã hoàn thành:**
  * (Liệt kê ngắn gọn các file đã tạo/sửa)
* **Kết quả kiểm thử tự động:** `dotnet build` (OK) · `dotnet test` (`X/X passed`)
* **Cần thành viên tự kiểm tra (Manual):**
  * (Ghi rõ 1–3 bước test trên máy thật)
* **Ghi chú / Việc còn dở (nếu có):** Không
