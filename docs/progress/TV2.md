# Tiến độ công việc — TV2

* **Họ tên:** Quốc An
* **Vùng code phụ trách:** `Capture/*`, `Win32InputSimulator` (chuột), `Rendering/*`, `spike/h264`
* **Danh sách US:** `US08`, `US09`, `US12`, `US22`, `US27`, `US28`

---

## Trạng thái hiện tại (Cập nhật mới nhất ở trên cùng)

* **US đang làm / vừa xong:** `US09` xong phần lõi kênh hình 5001 + test tự động; `US08` đã merge (PR #8)
* **Nhánh Git hiện tại:** `feature/US09-stream` (tách từ `develop` @ `3d2508b`)
* **Trạng thái Build / Test:** `dotnet build -c Release` 0 Error · `dotnet test -c Release` 71/71 passed
* **Bước tiếp theo khi mở phiên mới:** Nối `VideoStreamServer`/`FrameReceiver` vào App (Host: token `AUTH_OK` → `SetSessionToken`; Controller: `FrameReady` → `RemoteScreenView.UpdateFrame` + FPS StatusBar) — cần thống nhất với TV1 (`US05`) và TV3 vì `HostWindow`/`ControllerWindow` chưa chạy `HostServer`/`ControllerClient`.

---

## Nhật ký bàn giao theo từng US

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
