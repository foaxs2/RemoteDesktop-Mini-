# Tiến độ công việc — TV3

* **Họ tên:** Lệnh Hiếu
* **Vùng code phụ trách:** `RemoteDesktop.App/Views/*`, bàn phím, `Chat`, `Clipboard`, `AutoReconnect`, hồ sơ giữa kì, đóng gói `.exe`
* **Danh sách US:** `US33`, `US06`, `US07`, `US13`, `US16`, `US20`, `US25`, `US26`, `US29`, `US31`

---

## Trạng thái hiện tại (Cập nhật mới nhất ở trên cùng)

* **US đang làm / vừa xong:** Vừa triển khai `US29` — Tự động kết nối lại (AutoReconnect 3 lần × 3s), lớp phủ thử lại & phím tắt `Ctrl+Shift+S` — **chờ chạy `dotnet build` / `dotnet test` trên máy thật & kiểm thử tay**
* **Nhánh Git hiện tại:** `feature/US29-auto-reconnect`
* **Trạng thái Build / Test:** Chờ người dùng xác minh `dotnet build` & `dotnet test` trên PowerShell cá nhân.
* **Bước tiếp theo khi mở phiên mới:** Kiểm thử tay `US29` (ngắt Wi-Fi / dừng Host tạm thời, phím tắt `F11` và `Ctrl+Shift+S`), commit/push tạo PR vào `develop`. Sau khi `US30` hoàn tất sẽ làm `US31` (Publish `.exe` single-file).
* **US đang làm / vừa xong:** Vừa triển khai `US26` — Đồng bộ Clipboard văn bản 2 chiều & Gửi văn bản tiếng Việt (`TYPE_TEXT`) — **chờ chạy `dotnet build` / `dotnet test` trên máy thật & kiểm thử tay**
* **Nhánh Git hiện tại:** `feature/US26-clipboard`
* **Trạng thái Build / Test:** Chờ người dùng xác minh `dotnet build` & `dotnet test` trên PowerShell cá nhân (do sandbox không đọc được NuGet cache `System.Drawing.Common`).
* **Bước tiếp theo khi mở phiên mới:** Kiểm thử tay `US26`, commit/push tạo PR vào `develop`; sau đó sang `US29` (AutoReconnect & hoàn thiện UX).

---

## Nhật ký bàn giao theo từng US

### US31 — Đóng gói bàn giao `RemoteDesktopMini.exe` & `HUONG-DAN.txt`

* **Ngày:** `2026-12-28`
* **US / Nhánh:** `US31` (`feature/US31-publish-release`)
* **Đã hoàn thành:**
  * [`src/RemoteDesktop.App/RemoteDesktop.App.csproj`](../../src/RemoteDesktop.App/RemoteDesktop.App.csproj): Cấu hình `<AssemblyName>RemoteDesktopMini</AssemblyName>` để xuất đúng tên `RemoteDesktopMini.exe`.
  * [`HUONG-DAN.txt`](../../HUONG-DAN.txt): Hướng dẫn chạy, mở Windows Firewall cổng `5000–5002`, đối chiếu vân tay SHA-256 (TOFU) và lưu ý bảo mật.
  * Kiểm chứng lệnh `dotnet publish src/RemoteDesktop.App/RemoteDesktop.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true` tạo thành công `src/RemoteDesktop.App/bin/Release/net8.0-windows/win-x64/publish/RemoteDesktopMini.exe`.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release --no-build` (`296/296 passed`) · `dotnet publish` (OK)
* **Cần thành viên tự kiểm tra (Manual):**
  1. Copy `RemoteDesktopMini.exe` (trong `src\RemoteDesktop.App\bin\Release\net8.0-windows\win-x64\publish\`) và `HUONG-DAN.txt` sang một máy Windows 10/11 sạch (không cần cài .NET SDK) để chạy thử.
  2. Kiểm tra lại không có file `.pfx`, `.p12`, `known_hosts.json` hay mật khẩu nào bị đóng gói/commit kèm.
  3. Tạo GitHub Release `v1.0` và đính kèm `RemoteDesktopMini.exe` + `HUONG-DAN.txt`.
* **Ghi chú / Việc còn dở (nếu có):** Không.

### US29 — Tự động kết nối lại (`AutoReconnectService`) & Hoàn thiện UX

* **Ngày:** `2026-12-24`
* **US / Nhánh:** `US29` (`feature/US29-auto-reconnect`)
* **Đã hoàn thành:**
  * [`src/RemoteDesktop.Controller/Client/AutoReconnectService.cs`](../../src/RemoteDesktop.Controller/Client/AutoReconnectService.cs) (mới): Dịch vụ tự kết nối lại tối đa `3` lần cách nhau `3` giây (`TryReconnectAsync`), định dạng thông báo `"Mất kết nối, đang thử lại (1/3)..."`, và lọc bỏ các lý do ngắt chủ động / từ chối / sai mật khẩu (`ShouldAutoReconnect`).
  * [`src/RemoteDesktop.App/Views/ControllerWindow.xaml`](../../src/RemoteDesktop.App/Views/ControllerWindow.xaml) & [`ControllerWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/ControllerWindow.xaml.cs): Thêm lớp phủ `ReconnectOverlay` trên viewport khi mất kết nối bất ngờ (bao gồm quá 10s không có `PONG`), tự thử lại tối đa 3 lần (dọn tài nguyên cũ, tạo kết nối mới, xác thực và mở lại kênh hình 5001); bổ sung phím tắt **`Ctrl+Shift+S`** để chụp ảnh màn hình nhanh (giữ nguyên `F11`/`Esc` và tiêu đề có IP).
  * [`src/RemoteDesktop.Tests/AutoReconnectTests.cs`](../../src/RemoteDesktop.Tests/AutoReconnectTests.cs) (mới, 11 test cases): Phủ đủ thành công ngay lần 1, thử lại thành công lần 2 sau ngoại lệ, thất bại sau 3 lần thử và bộ lọc lý do ngắt kết nối `ShouldAutoReconnect`.
* **Kết quả kiểm thử tự động:** Chờ người dùng chạy `dotnet build` & `dotnet test` trên máy thật.
* **Cần thành viên tự kiểm tra (Manual):**
  1. Kết nối Controller ↔ Host, sau đó ngắt Wi-Fi / mạng LAN (hoặc kill tiến trình Host trong vài giây) → xác nhận Controller hiện lớp phủ *"Mất kết nối, đang thử lại (1/3)..."* đến `(3/3)`.
  2. Bật lại mạng / mở lại Host trong lúc đang thử lại → xác nhận tự kết nối lại và hiển thị màn hình bình thường (hoặc hiện thông báo thất bại sau 3 lần).
  3. Nhấn **`Ctrl+Shift+S`** trong `ControllerWindow` để xác nhận mở hộp thoại chụp ảnh màn hình gốc; kiểm tra **`F11`** và tiêu đề cửa sổ có IP Host.
### US26 — Đồng bộ Clipboard văn bản 2 chiều & Gửi văn bản tiếng Việt (`TYPE_TEXT`)

* **Ngày:** `2026-12-24`
* **US / Nhánh:** `US26` (`feature/US26-clipboard`)
* **Đã hoàn thành:**
  * [`src/RemoteDesktop.Host/Input/ClipboardSyncService.cs`](../../src/RemoteDesktop.Host/Input/ClipboardSyncService.cs) (mới): Logic đồng bộ Clipboard 2 chiều có công tắc Bật/Tắt (`IsEnabled`), giới hạn `1 MB` UTF-8 cho `CLIPBOARD`, cờ chống vòng lặp vọng ngược (`ShouldSendLocalText` / `ApplyRemoteText`), và `HandleTypeText` (giới hạn `64 KB` UTF-8, ghi Clipboard + đánh dấu chống vọng ngược + mô phỏng `Ctrl+V`). Không sửa `RemoteDesktop.Core`.
  * [`src/RemoteDesktop.App/Views/Panels/TypeTextDialog.xaml`](../../src/RemoteDesktop.App/Views/Panels/TypeTextDialog.xaml) & [`TypeTextDialog.xaml.cs`](../../src/RemoteDesktop.App/Views/Panels/TypeTextDialog.xaml.cs) (mới): Hộp thoại **Gửi văn bản tiếng Việt sang Host** có bộ đếm dung lượng UTF-8 (`65,536 byte`) và kiểm tra vượt giới hạn trước khi gửi.
  * [`src/RemoteDesktop.App/Views/ControllerWindow.xaml`](../../src/RemoteDesktop.App/Views/ControllerWindow.xaml) & [`ControllerWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/ControllerWindow.xaml.cs): Thêm công tắc `CheckBox` **Clipboard** và nút **Gửi văn bản** trên Toolbar; polling nhẹ 800 ms gửi `MessageType.Clipboard` khi bật & thay đổi; nhận `CLIPBOARD` từ Host qua `ApplyRemoteClipboard` (bắt `COMException`).
  * [`src/RemoteDesktop.App/Views/HostWindow.xaml`](../../src/RemoteDesktop.App/Views/HostWindow.xaml) & [`HostWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/HostWindow.xaml.cs): Thêm công tắc **Đồng bộ Clipboard** trên Top Bar; polling nhẹ 800 ms gửi `CLIPBOARD` xuống Controller; định tuyến `MessageType.Clipboard` và `MessageType.TypeText` (ghi Clipboard rồi chờ 50 ms gửi `Ctrl+V`).
  * [`src/RemoteDesktop.Tests/ClipboardSyncTests.cs`](../../src/RemoteDesktop.Tests/ClipboardSyncTests.cs) (mới, 5 test): Kiểm tra chống vọng ngược, công tắc Bật/Tắt, từ chối vượt giới hạn `1 MB`/`64 KB`, thứ tự phím `Ctrl+V` cho `TYPE_TEXT`, và round-trip `CLIPBOARD`/`TYPE_TEXT` qua TCP loopback.
* **Kết quả kiểm thử tự động:** Chờ người dùng chạy `dotnet build` & `dotnet test` trên máy thật.
* **Cần thành viên tự kiểm tra (Manual, 1 máy hoặc 2 máy LAN):**
  1. Kết nối Host ↔ Controller, thử **Copy** một đoạn tiếng Việt có dấu trên Controller rồi **Ctrl+V** trên Host (và ngược lại) để xác nhận đồng bộ 2 chiều hoạt động và không lặp vô hạn.
  2. Tắt công tắc **Clipboard**, copy chuỗi mới → xác nhận chuỗi mới không bị đồng bộ sang bên kia.
  3. Mở Notepad trên Host, bấm **Gửi văn bản** trên Controller, nhập/dán *"Báo cáo tuần | Tiếng Việt có dấu"* → bấm **Gửi sang Host** và xác nhận văn bản xuất hiện đúng tại con trỏ Notepad.
* **Ghi chú / Việc còn dở (nếu có):** Không.

### US25 — Chat hai chiều (`CHAT`)

* **Ngày:** `2026-12-24`
* **US / Nhánh:** `US25` (`feature/US25-chat`)
* **Đã hoàn thành:**
  * [`src/RemoteDesktop.App/Views/Panels/ChatWindow.xaml`](../../src/RemoteDesktop.App/Views/Panels/ChatWindow.xaml) & [`ChatWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/Panels/ChatWindow.xaml.cs) (mới): Cửa sổ chat hai chiều Fluent Light riêng biệt trong `Views/Panels/`, hiển thị người gửi, nội dung nguyên bản UTF-8 (không cắt dấu `|`), mốc giờ `HH:mm`, kiểm tra giới hạn `16 KB` UTF-8 trước khi gửi, nhấn `Enter` để gửi (`Shift+Enter` xuống dòng), đóng cửa sổ chỉ ẩn để giữ lịch sử trong suốt phiên.
  * [`src/RemoteDesktop.Host/Server/HostServer.cs`](../../src/RemoteDesktop.Host/Server/HostServer.cs): Bổ sung `SendToActiveSessionAsync(ProtocolMessage, CancellationToken)` để Host gửi gói `CHAT` xuống Controller đang giữ phiên (không sửa `RemoteDesktop.Core`).
  * [`src/RemoteDesktop.App/Views/ControllerWindow.xaml`](../../src/RemoteDesktop.App/Views/ControllerWindow.xaml) & [`ControllerWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/ControllerWindow.xaml.cs): Gắn nút **Chat** mở `ChatWindow`, nhận `MessageType.Chat` nguyên payload, bật **chấm đỏ nhấp nháy** (`ChatUnreadBadge`) khi có tin nhắn mới lúc cửa sổ chat đang đóng, dọn sạch khi ngắt kết nối.
  * [`src/RemoteDesktop.App/Views/HostWindow.xaml`](../../src/RemoteDesktop.App/Views/HostWindow.xaml) & [`HostWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/HostWindow.xaml.cs): Thêm nút **Chat** + chấm đỏ nhấp nháy (`HostChatUnreadBadge`) trên Top Bar, định tuyến gói `MessageType.Chat`, đóng và xóa lịch sử khi kết thúc phiên.
  * [`src/RemoteDesktop.Tests/ChatTests.cs`](../../src/RemoteDesktop.Tests/ChatTests.cs) (mới, 3 test): Kiểm tra round-trip `CHAT` hai chiều qua TCP loopback (giữ nguyên dấu `|` và tiếng Việt), `SendToActiveSessionAsync` trả `false` khi chưa có phiên, và từ chối gói `CHAT` vượt quá `16 KB`.
* **Kết quả kiểm thử tự động:** Chưa chạy xanh trong sandbox do môi trường sandbox chặn quyền truy cập `.dotnet\10.0.401.toolpath.sentinel`, `.gitconfig` và NuGet cache (`System.Drawing.Common` báo `CS1069` ở `ScreenCaptureService.cs` / `VideoStreamServer.cs`). Cần chạy lại trực tiếp trên máy cá nhân.
* **Cần thành viên tự kiểm tra (Manual, 1 máy loopback hoặc 2 máy LAN):**
  1. Chạy `dotnet build RemoteDesktopMini.sln --configuration Release` và `dotnet test RemoteDesktopMini.sln --configuration Release` để xác nhận `0 Error(s)` và toàn bộ test (kể cả 3 test mới trong `ChatTests.cs`) đều `Passed`.
  2. Kết nối Controller ↔ Host, mở **Chat** ở cả hai bên và gửi tin nhắn chứa tiếng Việt có dấu + ký tự `|` (ví dụ: `Xin chào | đồ án RemoteDesktop`) — xác nhận cả 2 bên nhận đúng nguyên văn và hiển thị giờ `HH:mm`.
  3. Đóng cửa sổ `ChatWindow` trên Controller (hoặc Host), gửi tin từ bên còn lại → xác nhận nút **Chat** hiện **chấm đỏ nhấp nháy**; mở lại **Chat** → chấm đỏ tắt và lịch sử tin nhắn vẫn còn nguyên.
* **Ghi chú / Việc còn dở (nếu có):** Chưa xác nhận `dotnet build`/`dotnet test` ngoài sandbox.

### US20 — Toolbar `ControllerWindow` & Chế độ Toàn màn hình (`F11`)

* **Ngày:** `2026-12-22`
* **US / Nhánh:** `US20` (`feature/US20-toolbar-fullscreen`)
* **Đã hoàn thành:**
  * [`src/RemoteDesktop.App/Views/ControllerWindow.xaml`](../../src/RemoteDesktop.App/Views/ControllerWindow.xaml) & [`ControllerWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/ControllerWindow.xaml.cs): Gắn sự kiện **Toàn màn hình (`F11`)** (ẩn Toolbar/StatusBar, bỏ padding viewport, phóng đại `WindowStyle.None`), hỗ trợ thoát bằng `F11` hoặc `Esc`, giữ nguyên quy đổi tọa độ chuột; nút **Chat** hiển thị thông báo *"Tính năng này đang phát triển (Sprint 3)."*.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release --no-build` (`282/282 passed`)
* **Cần thành viên tự kiểm tra (Manual):**
  1. Kết nối Controller tới Host, bấm nút **Toàn màn hình (F11)** hoặc nhấn phím `F11` để vào chế độ toàn màn hình.
  2. Di chuyển và click chuột ở chế độ toàn màn hình để xác nhận tọa độ chuột vẫn khớp chính xác với màn hình Host.
  3. Nhấn `F11` hoặc `Esc` để thoát toàn màn hình, đồng thời bấm **Chat** để xác nhận thông báo *"Đang phát triển (Sprint 3)"*.
* **Ghi chú / Việc còn dở (nếu có):** Không.

### US16 — Thanh nổi `HostOverlayWindow` & `SessionLogger`

* **Ngày:** `2026-12-17`
* **US / Nhánh:** `US16` (`feature/US16-host-overlay`)
* **Đã hoàn thành:**
  * [`src/RemoteDesktop.Core/Logging/SessionLogger.cs`](../../src/RemoteDesktop.Core/Logging/SessionLogger.cs): Ghi nhật ký phiên an toàn đa luồng ra tệp `logs/session-yyyy-MM-dd.log`.
  * [`src/RemoteDesktop.App/Views/HostOverlayWindow.xaml`](../../src/RemoteDesktop.App/Views/HostOverlayWindow.xaml) & [`HostOverlayWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/HostOverlayWindow.xaml.cs): Thanh nổi (`Topmost=True`, `WindowStyle="None"`, `AllowsTransparency="True"`) ở mép trên giữa màn hình hiển thị chấm xanh, IP Controller và nút **Ngắt kết nối**.
  * [`src/RemoteDesktop.App/Views/HostWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/HostWindow.xaml.cs): Tự động hiển thị `HostOverlayWindow` khi có kết nối, đóng khi ngắt kết nối và ghi mọi sự kiện qua `SessionLogger`.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release --no-build` (`216/216 passed`)
* **Cần thành viên tự kiểm tra (Manual):**
  1. Mở Host, kết nối từ Controller và bấm **Cho phép**.
  2. Kiểm tra thanh nổi `HostOverlayWindow` xuất hiện ở mép trên màn hình, luôn nổi trên các cửa sổ khác; bấm **Ngắt kết nối** trên thanh nổi để xác nhận phiên kết thúc.
  3. Kiểm tra thư mục `logs/` có tệp `session-yyyy-MM-dd.log` ghi đầy đủ các mốc thời gian sự kiện.
* **Ghi chú / Việc còn dở (nếu có):** Không.

### US13 — Điều khiển bàn phím từ xa (`KEY_PRESS` / `KEY_RELEASE`)

* **Ngày:** `2026-12-17`
* **US / Nhánh:** `US13` (`feature/US13-keyboard`)
* **Đã hoàn thành:**
  * [`src/RemoteDesktop.App/Controls/RemoteScreenView.xaml.cs`](../../src/RemoteDesktop.App/Controls/RemoteScreenView.xaml.cs): Bắt `PreviewKeyDown` / `PreviewKeyUp` (bao gồm phím hệ thống `Key.System`, `Tab`, `Ctrl`, `Alt`, `Shift`), chuyển sang Win32 Virtual-Key qua `KeyInterop.VirtualKeyFromKey`, theo dõi phím đang giữ và tự nhả toàn bộ (`ReleaseAllKeys()`) khi mất focus (`LostKeyboardFocus`).
  * [`src/RemoteDesktop.App/Views/ControllerWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/ControllerWindow.xaml.cs): Gắn `ScreenView.KeyAction` gửi `KEY_PRESS` / `KEY_RELEASE` qua kênh 5000 và nhả phím khi cửa sổ `Deactivated`.
  * [`src/RemoteDesktop.Host/Input/Win32InputSimulator.cs`](../../src/RemoteDesktop.Host/Input/Win32InputSimulator.cs): Bổ sung `IKeyboardSimulator` (`KeyDown`, `KeyUp`) dùng Win32 `SendInput` (`INPUT_KEYBOARD`, hỗ trợ `KEYEVENTF_EXTENDEDKEY` và `KEYEVENTF_KEYUP`).
  * [`src/RemoteDesktop.Host/Input/KeyboardCommandHandler.cs`](../../src/RemoteDesktop.Host/Input/KeyboardCommandHandler.cs) & [`HostWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/HostWindow.xaml.cs): Xử lý và định tuyến `KEY_PRESS` / `KEY_RELEASE` trên Host.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release --no-build` (`216/216 passed`)
* **Cần thành viên tự kiểm tra (Manual):**
  1. Kết nối Controller tới Host trên 2 máy (hoặc loopback), mở Notepad trên Host.
  2. Click vào vùng màn hình `RemoteScreenView` trên Controller, gõ chữ, `Tab`, `Ctrl+A`, `Backspace` và kiểm tra Notepad trên Host nhận đúng phím.
  3. Nhấn giữ `Shift` rồi chuyển focus sang cửa sổ khác (`Alt+Tab` hoặc click ngoài) để xác nhận phím không bị kẹt.
* **Ghi chú / Việc còn dở (nếu có):** Không.

### US07 — Giao diện ConnectWindow, ControllerWindow & RemoteScreenView

* **Ngày:** `2026-12-08`
* **US / Nhánh:** `US07` (`feature/US07-controller-ui`)
* **Đã hoàn thành:**
  * [`src/RemoteDesktop.App/Controls/RemoteScreenView.xaml`](../../src/RemoteDesktop.App/Controls/RemoteScreenView.xaml) & [`RemoteScreenView.xaml.cs`](../../src/RemoteDesktop.App/Controls/RemoteScreenView.xaml.cs): Control hiển thị khung hình `Stretch="Uniform"` giữ nguyên tỷ lệ khi resize trên nền `#0F172A`.
  * [`src/RemoteDesktop.App/Views/ConnectWindow.xaml`](../../src/RemoteDesktop.App/Views/ConnectWindow.xaml) & [`ConnectWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/ConnectWindow.xaml.cs): Validate IPv4, mật khẩu 6 ký tự (`PasswordHelper.IsValidPassword`), ghi nhớ IP lần trước vào `%LocalAppData%\RemoteDesktopMini\last_ip.txt`.
  * [`src/RemoteDesktop.App/Views/ControllerWindow.xaml`](../../src/RemoteDesktop.App/Views/ControllerWindow.xaml) & [`ControllerWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/ControllerWindow.xaml.cs): Top Toolbar (Tiến trình, Chụp ảnh, Nguồn, Truyền file, Chat, Chất lượng, Toàn màn hình, Ngắt kết nối), Viewport `RemoteScreenView` và Bottom StatusBar.
  * [`src/RemoteDesktop.App/Views/LauncherWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/LauncherWindow.xaml.cs): Mở `ConnectWindow` khi bấm **Mở chế độ Controller**.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release --no-build` (`60/60 passed`)
* **Cần thành viên tự kiểm tra (Manual):**
  1. Chạy `dotnet run --project src/RemoteDesktop.App`, bấm **Mở chế độ Controller** để mở `ConnectWindow`.
  2. Thử nhập IP sai hoặc mật khẩu sai định dạng để kiểm tra thông báo lỗi; nhập IPv4 + mật khẩu 6 ký tự hợp lệ và bấm **Kết nối** để mở `ControllerWindow`.
  3. Resize `ControllerWindow` để kiểm tra `RemoteScreenView`, Toolbar và StatusBar hiển thị đúng bố cục.
* **Ghi chú / Việc còn dở (nếu có):** Các nút trên Toolbar hiện hiển thị thông báo chờ `US20` (Sprint 2) và Sprint 3.

### US06 — Giao diện LauncherWindow & HostWindow

* **Ngày:** `2026-12-08`
* **US / Nhánh:** `US06` (`feature/US06-host-ui`)
* **Đã hoàn thành:**
  * [`src/RemoteDesktop.App/Views/LauncherWindow.xaml`](../../src/RemoteDesktop.App/Views/LauncherWindow.xaml) & [`LauncherWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/LauncherWindow.xaml.cs): Thiết kế giao diện Fluent Light 2 chế độ (Host / Controller) theo `DESIGN_TOKENS.md`, mở `HostWindow` khi bấm **Mở chế độ Host**.
  * [`src/RemoteDesktop.App/Views/HostWindow.xaml`](../../src/RemoteDesktop.App/Views/HostWindow.xaml) & [`HostWindow.xaml.cs`](../../src/RemoteDesktop.App/Views/HostWindow.xaml.cs): Hiển thị IP LAN thực (lọc bỏ loopback, `169.254.x.x` và card mạng ảo), sinh mật khẩu 6 ký tự qua `PasswordHelper.GeneratePassword()`, nút Sao chép IP/Mật khẩu, Đổi mật khẩu, Chọn thư mục chia sẻ (`OpenFolderDialog`), trạng thái kết nối, Ngắt kết nối và Nhật ký phiên (`Session Log`).
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release --no-build` (`60/60 passed`)
* **Cần thành viên tự kiểm tra (Manual):**
  1. Chạy `dotnet run --project src/RemoteDesktop.App` và xác nhận `LauncherWindow` hiển thị đúng 2 thẻ **Host** và **Controller**.
  2. Bấm **Mở chế độ Host**, kiểm tra IP LAN thực, bấm **Sao chép** IP/Mật khẩu, bấm **Đổi mật khẩu** và **Chọn thư mục...** xem Nhật ký phiên cập nhật đúng.
  3. Bấm **Ngắt kết nối** để đóng `HostWindow` và quay lại `LauncherWindow`.
* **Ghi chú / Việc còn dở (nếu có):** Nút **Mở chế độ Controller** hiện hiển thị thông báo chờ `US07`.

### [Mẫu — Agent sao chép khối này cho mỗi US]

* **Ngày:** `YYYY-MM-DD`
* **US / Nhánh:** `USxx` (`feature/USxx-...`)
* **Đã hoàn thành:**
  * (Liệt kê ngắn gọn các file đã tạo/sửa)
* **Kết quả kiểm thử tự động:** `dotnet build` (OK) · `dotnet test` (`X/X passed`)
* **Cần thành viên tự kiểm tra (Manual):**
  * (Ghi rõ 1–3 bước test trên máy thật)
* **Ghi chú / Việc còn dở (nếu có):** Không
