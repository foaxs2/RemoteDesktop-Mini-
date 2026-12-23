# Tiến độ công việc — TV3

* **Họ tên:** Lệnh Hiếu
* **Vùng code phụ trách:** `RemoteDesktop.App/Views/*`, bàn phím, `Chat`, `Clipboard`, `AutoReconnect`, hồ sơ giữa kì, đóng gói `.exe`
* **Danh sách US:** `US33`, `US06`, `US07`, `US13`, `US16`, `US20`, `US25`, `US26`, `US29`, `US31`

---

## Trạng thái hiện tại (Cập nhật mới nhất ở trên cùng)

* **US đang làm / vừa xong:** Vừa hoàn thành `US20` — Chế độ Toàn màn hình (`F11`) & hoàn thiện Toolbar `ControllerWindow`
* **Nhánh Git hiện tại:** `feature/US20-toolbar-fullscreen`
* **Trạng thái Build / Test:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release --no-build` (`282/282 passed`)
* **Bước tiếp theo khi mở phiên mới:** Tạo PR merge `feature/US20-toolbar-fullscreen` → `develop`, sau đó chuyển sang Sprint 3 (`US25` — Chat).

---

## Nhật ký bàn giao theo từng US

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
