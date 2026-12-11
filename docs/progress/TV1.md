# Tiến độ công việc — TV1 (Nhóm trưởng · PO/SM)

* **Họ tên:** Quang Duy
* **Vùng code phụ trách:** `RemoteDesktop.Core/*`, `TlsTransportFactory`, `AuthRateLimiter`, tối ưu độ trễ, tích hợp & báo cáo
* **Danh sách US:** `US01`, `US02`, `US05`, `US14`, `US15`, `US21`, `US30`, `US32`

---

## Trạng thái hiện tại (Cập nhật mới nhất ở trên cùng)

* **US đang làm / vừa xong:** Vừa hoàn thành `US05` (hộp thoại Cho phép/Từ chối có đếm ngược 30s trên Host) — chờ test tay 2 máy
* **Nhánh Git hiện tại:** `feature/US05-permission-dialog` (tách từ `develop` @ `9027fbf`)
* **Trạng thái Build / Test:** `dotnet build RemoteDesktopMini.sln -c Release` (0 Warning, 0 Error) · `dotnet test -c Release` (`156/156 passed`)
* **Bước tiếp theo khi mở phiên mới:** Test tay `US05` trên 2 máy, tạo PR vào `develop`; sau đó làm `US15` / `US14` / `US21`.

---

## Nhật ký bàn giao theo từng US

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
