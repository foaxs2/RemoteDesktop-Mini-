# Tiến độ công việc — TV1 (Nhóm trưởng · PO/SM)

* **Họ tên:** Quang Duy
* **Vùng code phụ trách:** `RemoteDesktop.Core/*`, `TlsTransportFactory`, `AuthRateLimiter`, tối ưu độ trễ, tích hợp & báo cáo
* **Danh sách US:** `US01`, `US02`, `US05`, `US14`, `US15`, `US21`, `US30`, `US32`

---

## Trạng thái hiện tại (Cập nhật mới nhất ở trên cùng)

* **US đang làm / vừa xong:** Vừa hoàn thành `US01` (Khởi tạo Solution 5 project .NET 8 + WPF)
* **Nhánh Git hiện tại:** `feature/US01-setup`
* **Trạng thái Build / Test:** `dotnet build --configuration Release` (0 Warning, 0 Error) · `dotnet test --configuration Release` (`1/1 passed`)
* **Bước tiếp theo khi mở phiên mới:** Tạo PR merge `feature/US01-setup` → `develop`; sau khi merge, tạo nhánh `feature/US02-protocol` để triển khai `RemoteDesktop.Core/Protocol` (43 `MessageType`, `ProtocolMessage`, `MessageIO`, `ProtocolLimits`, `ProtocolException` + bộ unit test xUnit).

---

## Nhật ký bàn giao theo từng US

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
* **Ghi chú / Việc còn dở (nếu có):** Không.
