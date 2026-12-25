# Tiến độ công việc — TV1 (Nhóm trưởng · PO/SM)

* **Họ tên:** Quang Duy
* **Vùng code phụ trách:** `RemoteDesktop.Core/*`, `TlsTransportFactory`, `AuthRateLimiter`, tối ưu độ trễ, tích hợp & báo cáo
* **Danh sách US:** `US01`, `US02`, `US05`, `US14`, `US15`, `US21`, `US30`, `US32`

---

## Trạng thái hiện tại (Cập nhật mới nhất ở trên cùng)

* **US đang làm / vừa xong:** Đã hoàn thành `US30` (Nghiệm thu / kiểm thử chéo thực tế trên 2 máy cho các chức năng đã triển khai; không liệt kê tính năng màn hình phụ `US28` trong báo cáo)
* **Nhánh Git hiện tại:** `develop`
* **Trạng thái Build / Test:** Đã hoàn thành kiểm thử thủ công 2 máy cho các chức năng chính (`US03`–`US29`, trừ `US28`).
* **Bước tiếp theo khi mở phiên mới:** TV3 thực hiện `US31` (Publish `RemoteDesktopMini.exe` single-file, `HUONG-DAN.txt`, Release `v1.0`); TV1 hoàn thiện `US32` (Báo cáo, slide & kịch bản demo).

---

## Nhật ký bàn giao theo từng US

### US30 — Nghiệm thu & Kiểm thử chéo (QA/UAT)

* **Ngày:** `2026-12-25`
* **US / Nhánh:** `US30` (`develop`)
* **Đã hoàn thành:**
  * Kiểm thử chéo thực tế toàn bộ các chức năng đã triển khai trên 2 máy Windows (kết nối, xác thực, hộp thoại 30s, TLS/TOFU, bảo mật phiên `US15`, overlay/log, màn hình, chuột, bàn phím, toàn màn hình, tối ưu độ trễ, dirty rect & chất lượng, tiến trình/kill, chụp ảnh gốc, nguồn, truyền/tải file kênh `5002`, chat, clipboard/`TYPE_TEXT`, auto-reconnect).
  * Chốt phạm vi báo cáo: **không liệt kê** tính năng đa màn hình (`US28`) trong báo cáo cuối kỳ.
* **Kết quả kiểm thử:** Hoàn thành (Pass kiểm thử thủ công 2 máy; không phát sinh lỗi chặn release).
* **Ghi chú / Việc còn dở:** Sẵn sàng chuyển sang `US31` (TV3 đóng gói & tạo GitHub Release `v1.0`) và `US32` (TV1 hoàn thiện báo cáo & slide).

---

### US15 — Bảo mật phiên: Khóa IP 60s, giới hạn 1 phiên (`BUSY`), timeout `PING` 15s và `DISCONNECT`

* **Ngày:** `2026-12-21`
* **US / Nhánh:** `US15` (`feature/US15-session-security`)
* **Đã hoàn thành:**
  * Giữ nguyên public contract đã khóa của `RemoteDesktop.Core/Protocol` (không sửa file nào trong `Core`).
  * `src/RemoteDesktop.Host/Server/AuthRateLimiter.cs` (mới): đếm số lần nhập sai mật khẩu theo IP (thread-safe, chuẩn hóa IPv4-mapped IPv6), hỗ trợ inject `TimeProvider` để unit test không phải sleep thật; sai 5 lần liên tiếp → khóa IP 60s và trả số giây còn lại (> 0); hết thời gian khóa hoặc xác thực thành công thì reset bộ đếm.
  * `src/RemoteDesktop.Host/Server/ControlSessionHandler.cs` (sửa): giữ nguyên chữ ký constructor/method cũ; bổ sung constructor nhận `AuthRateLimiter` dùng chung (tránh reset bộ đếm khi đổi mật khẩu) và overload `internal` nhận callback chiếm slot phiên atomically. Sai lần 1–4 trả `AUTH_FAIL|Sai mật khẩu`; sai lần 5 hoặc đang trong thời gian khóa trả `AUTH_LOCKED|<số giây còn khóa>`.
  * `src/RemoteDesktop.Host/Server/HostServer.cs` (sửa):
    * Giới hạn chỉ 1 phiên hoạt động (`_sessionSlotOccupied` + `ActiveSession`): khi đang có phiên hoạt động hoặc đang chờ `AUTH_PENDING`, kết nối thứ 2 nhận ngay gói `BUSY` (payload trống) và đóng kết nối, không ảnh hưởng phiên 1; luôn giải phóng slot an toàn trong `finally`.
    * Theo dõi thời điểm nhận `PING` cuối cùng trên kênh 5000 (timeout mặc định `15s`, hỗ trợ cấu hình + `TimeProvider` qua `CreateTimer`); quá 15s không có `PING` → tự hủy phiên, đóng socket để ngắt ngay `ReadAsync`, kích hoạt `SessionEnded` (dọn cả kênh 5001/5002) và đưa Host về Chờ mà không rò rỉ tài nguyên.
    * Bổ sung `DisconnectActiveSessionAsync(reason = "Host đã ngắt kết nối")`: gửi `DISCONNECT|<lý do>` qua kênh 5000, chờ ngắn tối đa 250 ms để Controller đọc xong và đóng (tránh TCP RST), sau đó hủy phiên, kích hoạt `SessionEnded` và giữ listener mở sẵn sàng nhận phiên mới.
    * Nhận `DISCONNECT|<lý do>` từ Controller thì ghi log lý do và đóng sạch phiên.
  * `src/RemoteDesktop.Controller/Client/ControllerClient.cs` (sửa):
    * Bổ sung `DisconnectAsync(reason = "Controller đã ngắt kết nối")`: gửi `DISCONNECT|<lý do>` qua kênh 5000 và chờ ngắn tối đa 250 ms để Host đọc xong (tránh TCP RST trên Windows) trước khi đóng luồng; không phát `ConnectionError` giả khi chủ động ngắt.
    * Hiển thị thông báo tiếng Việt rõ ràng cho `AUTH_LOCKED` (kèm số giây còn khóa), `BUSY` (`"Host đang có phiên khác hoạt động"`), và `DISCONNECT` (kèm lý do từ Host).
  * `src/RemoteDesktop.App/Views/HostWindow.xaml.cs` (**file của TV3**, sửa tối thiểu): dùng chung field `_rateLimiter` khi tạo `ControlSessionHandler`; nút Ngắt kết nối gọi `_hostServer.DisconnectActiveSessionAsync()` thay vì restart toàn bộ listener.
  * `src/RemoteDesktop.App/Views/ControllerWindow.xaml.cs` (**file của TV3**, sửa tối thiểu): trong `CleanupAsync()`, gọi `_client.DisconnectAsync()` ngay sau khi flush chuột và **trước khi** đóng kênh hình (`_frameReceiver`) và các cửa sổ kênh file.
  * `src/RemoteDesktop.Tests/AuthAndRateLimitTests.cs` (mới, 10 test cases): phủ đủ `AuthRateLimiter` (khóa 60s sau 5 lần sai, hết hạn mở lại, IP khác không ảnh hưởng, reset khi thành công, thread-safe), tích hợp `AUTH_LOCKED|<số giây>` qua `HostServer`/`ControllerClient`, reset sau đăng nhập đúng, `BUSY` khi phiên 1 đang chạy hoặc đang `AUTH_PENDING` và mở lại sau khi phiên 1 kết thúc, mất `PING` quá 15s (dùng `ManualTimeProvider` có `ITimer`, xác nhận `SessionEnded` dọn cả `VideoStreamServer` và `FileChannelServer` rồi nhận phiên mới), và `DISCONNECT|<lý do>` từ cả Host lẫn Controller.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release` (261/261 passed; US15 10/10).
* **Cần thành viên tự kiểm tra (Manual, 2 máy / localhost):**
  1. Thử nhập sai mật khẩu 5 lần liên tiếp trên Controller → lần 5 (và khi thử lại ngay) báo tạm khóa IP kèm số giây còn lại; chờ hết 60s (hoặc thử từ IP khác) kết nối lại bình thường.
  2. Mở 1 phiên đang điều khiển, dùng máy/cửa sổ Controller thứ 2 kết nối vào cùng Host → báo `"Host đang có phiên khác hoạt động"` và phiên 1 không bị gián đoạn.
  3. Bấm Ngắt kết nối trên Host (rồi lặp lại bằng nút Ngắt/đóng cửa sổ trên Controller) → bên còn lại nhận thông báo `DISCONNECT` rõ ràng, Host quay về trạng thái `"Đang chờ kết nối"` và nhận lại phiên mới bình thường.
* **Ghi chú / Việc còn dở:** Chưa tự chạy app WPF; chờ người dùng kiểm thử thủ công và mở PR vào `develop`.

---

### US21 — Tối ưu độ trễ, bỏ khung cũ, bỏ qua khung không đổi và StatusBar hiệu năng

* **Ngày:** `2026-12-13`
* **US / Nhánh:** `US21` (`feature/US21-perf`)
* **Đã hoàn thành:**
  * **Kênh điều khiển `5000` (`NoDelay = true`):** Kiểm tra xác nhận `TcpTransportFactory`, `TlsTransportFactory`, `HostServer` (`client.NoDelay = true`) và `ControllerClient` (`noDelay: true`) đều tắt Nagle cho toàn bộ socket kênh `5000`; giữ nguyên chữ ký public đã khóa của `MessageType`, `ProtocolMessage`, `MessageIO`, `ITransportFactory`.
  * `src/RemoteDesktop.Core/Transport/LatestFrameSlot.cs` (mới): lớp tiện ích generic thread-safe bọc `Channel.CreateBounded<T>(1)` với `BoundedChannelFullMode.DropOldest`, tự động gọi `Dispose()` cho tài nguyên `IDisposable` bị bỏ qua hoặc còn sót khi đóng slot.
  * `src/RemoteDesktop.Host/Capture/FrameChangeDetector.cs` (mới): phát hiện thay đổi khung hình phía Host bằng kỹ thuật pixel sampling bước nhảy cố định (`DefaultSampleStep = 16`) qua `Bitmap.LockBits` + copy từng dòng lấy mẫu vào buffer dùng lại / `ReadOnlySpan<byte>` (không dùng `Bitmap.GetPixel()`). Khung đầu tiên, đổi độ phân giải hoặc đổi format luôn trả `true`; tách biệt hoàn toàn để không xung đột `US27` (`DirtyRectEncoder` / `FRAME_PART`).
  * `src/RemoteDesktop.Host/Capture/ScreenCaptureService.cs` & `src/RemoteDesktop.Host/Capture/VideoStreamServer.cs` (sửa): tách `CaptureScreen()` trả `Bitmap`; `VideoStreamServer` tách luồng chụp + kiểm tra `FrameChangeDetector` khỏi luồng nén JPEG + gửi mạng qua `LatestFrameSlot`. Khi màn hình đứng yên → bỏ qua nén JPEG và không gửi `FRAME`; khi mạng chậm hơn chụp → drop khung cũ và `Dispose()` ngay `Bitmap` bị bỏ qua. Bổ sung factory nội bộ `CreateWithBitmapSource` phục vụ test không cần desktop thật.
  * `src/RemoteDesktop.Controller/Rendering/StreamMetricsTracker.cs` (mới) & `src/RemoteDesktop.Controller/Rendering/FrameReceiver.cs` (sửa): tách luồng đọc socket khỏi luồng giải mã JPEG bằng `LatestFrameSlot<byte[]>` (drop khung trung gian chưa giải mã); `StreamMetricsTracker` tính `FPS` và `KB/s` (`bytes / 1024.0`) theo cửa sổ trượt 1 giây dùng `TimeProvider`, tự giảm về `0` / `0.0 KB/s` khi Host đứng yên (cập nhật định kỳ 500 ms qua `PeriodicTimer` và sự kiện `MetricsUpdated`).
  * `src/RemoteDesktop.App/Views/ControllerWindow.xaml(.cs)` (**file của TV3**, sửa tối thiểu): thêm `BandwidthText` (`-- KB/s`) vào StatusBar, nối `_uiFrameSlot` (`LatestFrameSlot<BitmapSource>`) và `MetricsUpdated` qua `Dispatcher.InvokeAsync` để hiển thị rõ `FPS`, `KB/s` và `Ping (ms)`.
  * `src/RemoteDesktop.Tests/PerformanceOptimizationTests.cs` (mới, 19 test cases): kiểm thử `FrameChangeDetector`, `LatestFrameSlot` (ghi 10 đọc khung 10, `Dispose` 9 khung cũ + khung sót), `StreamMetricsTracker` (với `ManualTimeProvider`, bao gồm tự về `0` và thread-safety), `NoDelay = true` (TCP & TLS loopback qua `HostServer`/`ControllerClient`), và tích hợp `VideoStreamServer` / `FrameReceiver` (skip khung tĩnh, drop + dispose `Bitmap` khi mạng chậm, drop khung trung gian khi decoder chậm, metrics về `0` khi idle).
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release` (207/207 passed; US21 19/19).
* **Cần thành viên tự kiểm tra (Manual, 2 máy):**
  1. Chạy Host + Controller qua LAN/localhost, giữ nguyên màn hình Host 2–3 giây → quan sát StatusBar phía Controller tự giảm về `FPS: 0 | 0.0 KB/s` (Ping vẫn cập nhật bình thường).
  2. Di chuyển cửa sổ, gõ chữ hoặc cuộn trang trên Host → `FPS` và `KB/s` tăng ngay lập tức, thao tác chuột/phím phản hồi mượt (không trễ dồn hàng đợi).
  3. Chạy liên tục 5–10 phút và theo dõi Task Manager (RAM/Handles) để xác nhận không tăng bộ nhớ/GDI handle bất thường.
* **Ghi chú / Việc còn dở:** Chưa đụng `FRAME_PART`/`DirtyRectEncoder` (`US27`, Sprint 3 của TV2). Chờ người dùng tự chạy kiểm thử thực tế trên app WPF và mở PR vào `develop`.

---

### US14 — Mã hóa TLS 1.2/1.3 & xác nhận vân tay SHA-256 (TOFU)

* **Ngày:** `2026-12-12`
* **US / Nhánh:** `US14` (`feature/US14-tls`)
* **Đã hoàn thành:**
  * `src/RemoteDesktop.Core/Security/SelfSignedCertGenerator.cs` (mới): chứng chỉ tự ký RSA-2048, hiệu lực 1 năm, EKU Server Authentication; `LoadOrCreate(path?)` nạp/sinh/ghi nguyên tử `%LocalAppData%\RemoteDesktopMini\host_cert.pfx` (PFX hỏng hoặc còn < 7 ngày thì sinh lại; nạp lại từ PFX để dùng được với `SslStream`); `GetSha256Fingerprint` → `3F:8A:...` (64 hex + 31 dấu `:`).
  * `src/RemoteDesktop.Core/Security/KnownHostsStore.cs` (mới): `known_hosts.json` (`IP → vân tay + thời gian`), `Check` (`Unknown/Trusted/Mismatch`), `Trust`, `Remove`, an toàn luồng, ghi nguyên tử, đường dẫn tùy chỉnh.
  * `src/RemoteDesktop.Core/Transport/TlsTransportFactory.cs` + `TlsTrustModels.cs` (mới): triển khai `ITransportFactory` (không đổi chữ ký public của Core). Host: `AuthenticateAsServerAsync` (`Tls12|Tls13`, timeout bắt tay 10s, lỗi quy về `IOException` để `HostServer`/`VideoStreamServer` xử lý như mất kết nối). Controller: `AuthenticateAsClientAsync` + TOFU — đã biết & khớp → chấp nhận (kênh 5001/5002 không hỏi lại); vân tay đổi → **từ chối ngay trong bắt tay**, gọi `mismatchNotifier`, ném `TlsTrustException(FingerprintMismatch)` chứa vân tay cũ/mới, không ghi đè; chưa biết → hỏi qua callback sau bắt tay nhưng trước mọi gói ứng dụng (`AUTH`); Hủy/không có callback → đóng kết nối (`UserRejected`). `TlsTrustException` kế thừa `InvalidOperationException` nên `ControllerWindow` hiện có hiển thị được thông báo.
  * `src/RemoteDesktop.App/Views/TlsFingerprintDialog.xaml(.cs)` (mới): 2 chế độ — TOFU lần đầu (IP + vân tay, nút *Tin cậy & Kết nối* / *Hủy*) và cảnh báo đỏ MITM (vân tay đã lưu vs mới nhận, nút *Đóng (Khuyên dùng)* mặc định, nút phụ *Xóa vân tay cũ của IP này* có bước xác nhận). Theo `DESIGN_TOKENS.md`.
  * `src/RemoteDesktop.App/Views/HostWindow.xaml(.cs)` (**file của TV3**, sửa gọn): nạp/sinh chứng chỉ, hoán `TcpTransportFactory` → `TlsTransportFactory` cho `HostServer` + `VideoStreamServer`, hiển thị vân tay SHA-256 + nút *Sao chép*; nếu không có chứng chỉ thì **không mở cổng** (không hạ xuống TCP thuần).
  * `src/RemoteDesktop.App/Views/ControllerWindow.xaml.cs` (**file của TV3**, sửa gọn): luồng khởi tạo `ControllerClient`/`FrameReceiver` dùng `TlsTransportFactory` + `KnownHostsStore`, mở `TlsFingerprintDialog` qua `Dispatcher.InvokeAsync`; nhãn trạng thái `TCP` → `TLS`. `ConnectWindow` không cần sửa (chỉ chuyển IP/mật khẩu sang `ControllerWindow`, nơi khởi tạo transport).
  * `src/RemoteDesktop.Tests/TlsAndCertTests.cs` (mới, 11 test): sinh/nạp lại PFX (RSA-2048, ~1 năm, EKU), PFX hỏng, định dạng vân tay, chu trình `Unknown → Trust → Trusted → Mismatch → Remove → Unknown`, ghi đồng thời, TLS 1.2/1.3 thật qua loopback + `MessageIO`, kết nối thứ 2 không hỏi lại, từ chối TOFU (không lưu, server không nhận gói nào), không callback → từ chối, đổi chứng chỉ (MITM) bị chặn ở handshake trước `AUTH` và không bị ghi đè, server không có TLS → `HandshakeFailed`. Mọi `.pfx`/`known_hosts.json` nằm trong `Path.GetTempPath()` và được xóa ở `Dispose()`.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release` (188/188 passed; US14 11/11).
* **Cần thành viên tự kiểm tra (Manual, 2 máy):**
  1. Mở Host: thấy vân tay SHA-256 trong thẻ *Vân tay chứng chỉ TLS*. Controller kết nối lần đầu → hộp thoại TOFU; đối chiếu vân tay với Host rồi *Tin cậy & Kết nối* → vào phiên và thấy màn hình (kênh 5001 không hỏi lại).
  2. Ngắt rồi kết nối lại → không hỏi lại. Xóa `%LocalAppData%\RemoteDesktopMini\host_cert.pfx` trên Host rồi mở lại Host → Controller phải hiện **cảnh báo đỏ MITM** và không gửi mật khẩu; thử nút *Xóa vân tay cũ* rồi kết nối lại.
  3. Wireshark (lọc `tcp.port in {5000 5001 5002}`): thấy `Client Hello/Server Hello` TLS 1.2/1.3, payload là `Application Data` mã hóa (không đọc được `AUTH`/JPEG).
* **Ghi chú / Việc còn dở:** `host_cert.pfx` lưu không mật khẩu trong thư mục profile người dùng (bảo vệ bằng quyền hệ điều hành). Kênh 5002 (US23, TV4) chỉ cần dùng `TlsTransportFactory` đã có. Các `TcpTransportFactory` còn lại chỉ nằm trong test cũ. Chưa thực hiện kiểm thử thủ công hai máy và Wireshark.

---

### US05 — Hộp thoại Cho phép / Từ chối (timeout 30s)

* **Ngày:** `2026-12-11`
* **US / Nhánh:** `US05` (`feature/US05-permission-dialog`)
* **Đã hoàn thành:**
  * `src/RemoteDesktop.Host/Server/PermissionRequest.cs` (mới): `TaskCompletionSource` + timeout 30s + hủy ngoài; kết quả `Allowed/Denied/TimedOut/Cancelled`, chỉ kết quả đầu tiên có hiệu lực; không phụ thuộc WPF nên test được.
  * `src/RemoteDesktop.App/Views/PermissionPromptDialog.xaml(.cs)` (mới): hộp thoại 384px theo `DESIGN_TOKENS.md` (Topmost), đếm ngược `Tự động từ chối sau Ns` + thanh tiến độ, nút Cho phép (xanh) / Từ chối (đỏ, mặc định); Alt+F4 = Từ chối.
  * `src/RemoteDesktop.App/Views/HostWindow.xaml.cs` (**file của TV3**, chỉ sửa `AskPermissionAsync`): thay `MessageBox` bằng hộp thoại mới; hết giờ / từ chối / Controller ngắt đều trả `false` → `ControlSessionHandler` gửi `REJECTED`; ghi log từng trường hợp. Không đụng `ControlSessionHandler`/`HostServer`.
  * `src/RemoteDesktop.Tests/PermissionRequestTests.cs` (mới, 9 test).
* **Kết quả kiểm thử tự động:** build 0 Warning/0 Error · test `156/156 passed`.
* **Cần thành viên tự kiểm tra (Manual, 2 máy):**
  1. Cho phép trước 30s → Controller vào phiên, thấy màn hình.
  2. Từ chối → Controller báo bị từ chối; Nhật ký Host ghi "đã từ chối".
  3. Không bấm gì 30s → hộp thoại tự đóng, Controller báo bị từ chối.
* **Ghi chú / Việc còn dở:** Đang chờ test tay. Không giới hạn 1 phiên (`BUSY`) — thuộc `US15`.

### US02 — Tầng giao thức nhị phân lõi (`RemoteDesktop.Core/Protocol`)

* **Ngày:** `2026-11-28`
* **US / Nhánh:** `US02` (`feature/US02-protocol`)
* **Đã hoàn thành:**
  * `src/RemoteDesktop.Core/Protocol/MessageType.cs`: Định nghĩa đủ 43 mã `MessageType` theo 7 nhóm chuẩn `docs/PROTOCOL.md` + `MessageTypeExtensions.IsDefined(int)` / `FromCode(int)` (ném `ProtocolException` với mã lạ).
  * `src/RemoteDesktop.Core/Protocol/ProtocolMessage.cs`: Record `ProtocolMessage(MessageType Type, byte[] Payload)` với `GetText()`, `FromText()`, `Empty()`, `SplitText()` và `SplitText(int maxParts)` (tách an toàn theo `Split('|', count)`).
  * `src/RemoteDesktop.Core/Protocol/ProtocolException.cs`: Ngoại lệ `ProtocolException` kèm `ProtocolErrorCode` (`UnknownMessageType`, `NegativePayloadLength`, `PayloadTooLarge`, `UnexpectedEndOfStream`, `InvalidPayloadFormat`).
  * `src/RemoteDesktop.Core/Protocol/ProtocolLimits.cs`: Định nghĩa giới hạn `1 KB` trước xác thực, `32 MB` sau xác thực và đầy đủ giới hạn riêng cho từng loại trong 43 gói tin (`Chat` 16 KB, `Clipboard` 1 MB, `FileChunk` 8 KB, `TypeText` 64 KB, `FileOffer`/`FileReject`/`FileVerified`/`ListDir`/`FileGet` 4 KB, `Error`/`KillResult`/`PowerResult` 16 KB, các gói xác thực/điều khiển 1 KB...).
  * `src/RemoteDesktop.Core/Protocol/MessageIO.cs`: Đóng khung `[Int32 Big-Endian PayloadLength][Int32 Big-Endian MessageTypeCode][Payload]` dùng `BinaryPrimitives`, đọc bằng `Stream.ReadExactlyAsync`, kiểm tra độ dài âm / mã lạ / vượt giới hạn **trước khi** cấp phát `new byte[len]` (Anti-OOM), ghi đồng bộ an toàn đa luồng qua `SemaphoreSlim(1, 1)`.
  * `src/RemoteDesktop.Tests/ProtocolTests.cs`: 17 test cases xUnit phủ đủ round-trip `Ping`, tiếng Việt có dấu `"Xin chào|bạn"`, mảng nhị phân 1 MB, 1.000 gói liên tiếp qua TCP localhost, Anti-OOM 2 GB, mã lạ `999`, độ dài âm `-1`, gói 2 KB trước xác thực, vượt giới hạn riêng từng loại gói, luồng cắt cụt và ghi đồng thời từ nhiều Task.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release` (`18/18 passed`)
* **Cần thành viên tự kiểm tra (Manual):**
  1. Chạy `git status` và `git diff --stat` để xác nhận chỉ thay đổi trong `RemoteDesktop.Core/Protocol/`, `RemoteDesktop.Tests/` và `docs/progress/TV1.md`.
  2. Chạy lại `dotnet test RemoteDesktopMini.sln --configuration Release` trên máy cá nhân nếu muốn kiểm chứng trực tiếp.
  3. Commit, push nhánh `feature/US02-protocol` và mở Pull Request vào `develop` để kiểm tra CI xanh và thông báo cho TV4 bắt đầu `US03`.
* **Ghi chú / Việc còn dở (nếu có):** Không. Sau khi merge PR này, khóa cứng public API của `RemoteDesktop.Core/Protocol` theo `AgentRules.md`.

---

### US01 — Khởi tạo khung Solution C# / .NET 8 + WPF

* **Ngày:** `2026-11-28`
* **US / Nhánh:** `US01` (`feature/US01-setup`)
* **Đã hoàn thành:**
  * Tạo `RemoteDesktopMini.sln` (định dạng `.sln` tương thích `.NET 8` CI) và `Directory.Build.props` (`Nullable=enable`, `ImplicitUsings=enable`, `TreatWarningsAsErrors=false`).
  * Khởi tạo đủ 5 project trong `src/` đúng cấu trúc và tham chiếu theo `docs/SPEC.md`:
    * `src/RemoteDesktop.Core` (`net8.0`)
    * `src/RemoteDesktop.Host` (`net8.0-windows`, reference `Core`)
    * `src/RemoteDesktop.Controller` (`net8.0-windows`, reference `Core`)
    * `src/RemoteDesktop.App` (`net8.0-windows`, `UseWPF=true`, `app.manifest` bật `PerMonitorV2`, `Views/LauncherWindow.xaml`, reference `Core`, `Host`, `Controller`)
    * `src/RemoteDesktop.Tests` (`net8.0-windows`, xUnit, reference `Core`, `Host`, `Controller`)
  * Tạo interface `src/RemoteDesktop.Core/Transport/ITransportFactory.cs` với các phương thức async (`ConnectAsync`, `CreateClientStreamAsync`, `CreateServerStreamAsync`) sẵn sàng cho TCP ở Sprint 1 và TLS `SslStream` ở Sprint 2.
  * Tạo bộ thư mục khung (`.gitkeep`) theo sơ đồ `docs/SPEC.md` và smoke test `src/RemoteDesktop.Tests/SetupSmokeTests.cs`.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release` (`1/1 passed`)
* **Cần thành viên tự kiểm tra (Manual):**
  1. Mở terminal tại thư mục repo, chạy `dotnet run --project src/RemoteDesktop.App` và xác nhận cửa sổ `RemoteDesktopMini` (`LauncherWindow`) mở lên sắc nét (đúng DPI).
  2. Kiểm tra nhanh `git status` và `git diff` để chắc chắn không có file thừa (`bin/`, `obj/`, `.pfx`, ...).
  3. Commit, push nhánh `feature/US01-setup` và tạo Pull Request vào `develop` để kiểm tra GitHub Actions CI chạy xanh.
* **Ghi chú / Việc còn dở (nếu có):** Đã merge vào `develop` qua PR #1 (CI xanh).
