# AgentRules — Quy tắc bắt buộc cho AI Agent (`RemoteDesktopMini`)

Mọi AI Agent (Antigravity, Cursor, Claude Code, Copilot...) khi làm việc trên repo này **bắt buộc đọc và tuân thủ tuyệt đối** các quy tắc dưới đây trước khi sửa bất kỳ file nào.

---

## 1. Tài liệu nguồn chân lý (Single Source of Truth)

Trước khi bắt đầu mỗi User Story (US), Agent phải đọc đúng 3 file sau (không tự suy diễn kiến trúc ngoài đặc tả):
1. `docs/PROTOCOL.md` — Hợp đồng giao thức nhị phân 3 kênh (`5000`, `5001`, `5002`), 43 mã `MessageType` và giới hạn payload.
2. `docs/SPEC.md` — Kiến trúc Solution 5 project C# (.NET 8 + WPF), phân công vùng code và tiêu chí nghiệm thu 33 US.
3. `docs/progress/TVx.md` — File nhật ký tiến độ riêng của thành viên đang giao việc (`TV1`, `TV2`, `TV3`, hoặc `TV4`).

---

## 2. Rào chắn Gitflow (Tuyệt đối cấm vi phạm)

Dự án tuân thủ **Gitflow** (`main`, `develop`, `feature/*`, `release/*`, `hotfix/*`):
* **KHÔNG BAO GIỜ** chạy `git push`, `git merge`, `git rebase`, `git reset --hard` hoặc xóa nhánh. Việc tạo PR, review, merge (`--no-ff`) và gắn tag do **con người thực hiện trên GitHub**.
* **KHÔNG BAO GIỜ** chỉnh sửa hoặc commit trực tiếp trên nhánh `main` hoặc `develop`.
* Trước khi sửa code, kiểm tra nhánh hiện tại (`git branch --show-current`):
  * Phải đang ở đúng nhánh `feature/USxx-ten-ngan` (hoặc `spike/h264`, `docs/*`, `fix/*`).
  * Nếu đang đứng ở `main` hoặc `develop`, **dừng lại ngay** và nhắc người dùng tạo/chuyển nhánh trước.
* Nếu người dùng yêu cầu gợi ý commit message, tuân thủ **Conventional Commits** kèm mã US:
  * `feat(USxx): mô tả ngắn`
  * `fix(USxx): mô tả ngắn`
  * `test(USxx): mô tả ngắn`
  * `docs(USxx): mô tả ngắn`
  * `chore(USxx): mô tả ngắn`

---

## 3. Khóa phạm vi & Chống Merge Conflict (4 người làm song song)

* **Làm đúng 1 US mỗi lượt:** Không tự ý "tiện tay" làm trước US khác hoặc refactor code không liên quan.
* **Khóa cứng `RemoteDesktop.Core` sau khi `US02` hoàn thành:** Không tự ý đổi tên enum `MessageType`, đổi mã số gói tin, hay đổi chữ ký public của `MessageIO` và `ITransportFactory`. Nếu phát hiện thiếu trường, báo cáo để `TV1` quyết định.
* **Tôn trọng vùng sở hữu code (Code Ownership):**
  * `TV1`: `RemoteDesktop.Core/*`, `TlsTransportFactory`, `AuthRateLimiter`, tối ưu kênh mạng.
  * `TV2`: `RemoteDesktop.Host/Capture/*`, `Win32InputSimulator` (chuột), `RemoteDesktop.Controller/Rendering/*`, `spike/h264`.
  * `TV3`: `RemoteDesktop.App/Views/*`, bàn phím, `Chat`, `Clipboard`, `AutoReconnect`, hồ sơ giữa kì, đóng gói `.exe`.
  * `TV4`: Kết nối TCP, xác thực mật khẩu, `SystemOps/*` (Tiến trình, Kill, Chụp ảnh, Nguồn), `Files/*` (Kênh 5002 + SHA-256).
* **Tách file giao diện WPF:** Mỗi cửa sổ/panel phụ phải là một cặp `.xaml` / `.xaml.cs` riêng trong `Views/Panels/`. Không nhồi toàn bộ code xử lý vào `ControllerWindow.xaml.cs`.
* **Quy tắc cập nhật tiến độ:** Agent chỉ được ghi vào đúng file `docs/progress/TVx.md` của thành viên đang làm việc. **Cấm chạm vào file `TVy.md` của người khác.**

---

## 4. Quy chuẩn kỹ thuật & Bảo mật bắt buộc (C# / .NET 8 + WPF)

1. **Giao diện WPF thuần XAML:** Không sử dụng WinForms Designer (`.Designer.cs`). Mọi cập nhật UI từ luồng nền phải đi qua `Dispatcher.InvokeAsync`.
2. **Đóng khung nhị phân chuẩn `PROTOCOL.md`:**
   * Dùng `BinaryPrimitives.WriteInt32BigEndian` / `ReadInt32BigEndian`.
   * Đọc luồng bằng `Stream.ReadExactlyAsync` (không dùng `ReadAsync` một lần).
   * Kiểm tra `PayloadLength` **TRƯỚC khi `new byte[len]`** (≤ `1 KB` trước xác thực, ≤ `32 MB` sau xác thực, đúng giới hạn riêng từng gói).
   * Ghi đồng bộ trên cùng một `Stream` qua `SemaphoreSlim(1, 1)`.
3. **Bảo mật bắt buộc:**
   * Sinh mật khẩu và token bằng `RandomNumberGenerator`, so sánh bằng `CryptographicOperations.FixedTimeEquals`.
   * Lệnh hệ thống (`CommandExecutor`): bắt buộc `UseShellExecute = false`, dùng `ProcessStartInfo.ArgumentList`, chỉ chạy whitelist (`tasklist`, `taskkill`, `shutdown`). Tuyệt đối không nối chuỗi chạy `cmd.exe /c`.
   * Truyền file: tên file nhận bắt buộc lọc qua `Path.GetFileName`; duyệt/tải thư mục chia sẻ bắt buộc chặn Path Traversal và Symlink/Junction bằng `FileInfo.ResolveLinkTarget` + `Path.GetFullPath`.
   * **Không bao giờ** tạo/commit file `.pfx`, `.p12`, `.jks`, mật khẩu chứng chỉ hay `known_hosts.json` vào thư mục repo.
4. **Quản lý tài nguyên:** Mọi `Bitmap`, `Graphics`, `MemoryStream`, `TcpClient`, `SslStream`, `CancellationTokenSource` phải được giải phóng bằng `using` hoặc `Dispose()`.

---

## 5. Kỷ luật kiểm thử & Chống lặp đốt Quota

* **Phần AI tự chạy (Bắt buộc trước khi bàn giao):**
  * Chạy `dotnet build` → phải ra `0 Error(s)`.
  * Chạy `dotnet test` → toàn bộ test cũ và mới phải `Passed`.
  * Nếu build/test lỗi, được phép tự sửa tối đa **3 lần liên tiếp**. Nếu vẫn lỗi, dừng lại nêu rõ nguyên nhân và chờ người dùng quyết định (không lặp vô hạn).
* **Phần con người tự test (Cấm AI tự chạy lặp):**
  * **KHÔNG** tự khởi chạy app WPF để chụp ảnh màn hình kiểm tra giao diện hay giả lập kết nối 2 máy LAN.
  * Sau khi `dotnet build` và `dotnet test` xanh, **dừng ngay** và cung cấp hướng dẫn 3 bước để người dùng tự mở app kiểm tra bằng mắt.

---

## 6. Quy trình 4 bước chuẩn cho mỗi phiên làm việc

1. **Kiểm tra đầu vào:** Đọc `docs/progress/TVx.md`, kiểm tra nhánh Git hiện tại và xác nhận tiêu chí đạt của US trong `docs/SPEC.md` + `docs/PROTOCOL.md`.
2. **Triển khai gọn:** Chỉ viết code và xUnit test trong đúng phạm vi US được giao.
3. **Xác minh:** Chạy `dotnet build` và `dotnet test` đến khi xanh 100%.
4. **Cập nhật & Bàn giao:**
   * Ghi tóm tắt vào `docs/progress/TVx.md` (những file đã tạo/sửa, kết quả `dotnet test`, việc cần người dùng tự test tay, và bước tiếp theo).
   * Trả về một đoạn mô tả ngắn sẵn để người dùng dán vào Pull Request (kèm dòng bắt buộc: `Có dùng AI hỗ trợ: ...` và `Closes #<số issue>`).
