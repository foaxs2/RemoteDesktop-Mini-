# Tiến độ công việc — TV3

* **Họ tên:** Lệnh Hiếu
* **Vùng code phụ trách:** `RemoteDesktop.App/Views/*`, bàn phím, `Chat`, `Clipboard`, `AutoReconnect`, hồ sơ giữa kì, đóng gói `.exe`
* **Danh sách US:** `US33`, `US06`, `US07`, `US13`, `US16`, `US20`, `US25`, `US26`, `US29`, `US31`

---

## Trạng thái hiện tại (Cập nhật mới nhất ở trên cùng)

* **US đang làm / vừa xong:** Vừa hoàn thành `US07` — Giao diện `ConnectWindow`, `ControllerWindow` và `RemoteScreenView`
* **Nhánh Git hiện tại:** `feature/US07-controller-ui`
* **Trạng thái Build / Test:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release --no-build` (`60/60 passed`)
* **Bước tiếp theo khi mở phiên mới:** Tạo PR merge `feature/US07-controller-ui` → `develop`, sau đó chờ `US09` (Sprint 1) để triển khai `US13` (bắt phím trên `RemoteScreenView`) ở Sprint 2.

---

## Nhật ký bàn giao theo từng US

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
