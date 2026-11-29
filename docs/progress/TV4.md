# Tiến độ công việc — TV4

* **Họ tên:** Thanh An
* **Vùng code phụ trách:** Kết nối TCP, xác thực mật khẩu, `SystemOps/*`, `Files/*`
* **Danh sách US:** `US03`, `US04`, `US10`, `US11`, `US17`, `US18`, `US19`, `US23`, `US24`

---

## Trạng thái hiện tại (Cập nhật mới nhất ở trên cùng)

* **US đang làm / vừa xong:** Vừa hoàn thành `US03` — Kết nối TCP kênh 5000
* **Nhánh Git hiện tại:** `feature/US_3_KetNoiVaXacThuc`
* **Trạng thái Build / Test:** `dotnet build` thành công · `dotnet test RemoteDesktopMini.sln --configuration Release` (`25/25 passed`)
* **Bước tiếp theo khi mở phiên mới:** Kiểm tra test report Excel; tiếp theo triển khai US04 xác thực sau khi US03 được tích hợp.

---

## Nhật ký bàn giao theo từng US

### [Mẫu — Agent sao chép khối này cho mỗi US]

* **Ngày:** `YYYY-MM-DD`
* **US / Nhánh:** `USxx` (`feature/USxx-...`)
* **Đã hoàn thành:**
  * (Liệt kê ngắn gọn các file đã tạo/sửa)
* **Kết quả kiểm thử tự động:** `dotnet build` (OK) · `dotnet test` (`X/X passed`)
* **Cần thành viên tự kiểm tra (Manual):**
  * (Ghi rõ 1–3 bước test trên máy thật)
* **Ghi chú / Việc còn dở (nếu có):** Không

### US03 — Kết nối TCP kênh 5000

* **Ngày:** `2026-11-28`
* **US / Nhánh:** `US03` (`feature/US_3_KetNoiVaXacThuc`)
* **Đã hoàn thành:**
  * Thêm `TcpTransportFactory` dùng TCP/IPv4, hỗ trợ `NoDelay` và hủy thao tác.
  * Thêm `HostServer` lắng nghe cổng 5000, xử lý từng kết nối bất đồng bộ, ghi log IP Controller và phản hồi PING/PONG.
  * Thêm `ControllerClient` kết nối IPv4 hoặc `IPv4:port`, timeout 5 giây, heartbeat 3 giây, đo ping và báo lỗi tiếng Việt qua API bất đồng bộ.
  * Thêm kiểm thử xUnit kết nối loopback và heartbeat PING lặp lại; Host log IP Controller và trả PONG cùng timestamp.
  * Kiểm thử IP sai cú pháp, Host không truy cập được, timeout 5 giây, hủy connect và Host đóng socket.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release` (25/25 passed).
* **Danh sách test case:**
  * `ControllerConnectsToHost_LogsClientAndReportsPing` — kết nối loopback; xác nhận Host log IP và Controller nhận ping liên tục.
  * `HostRepliesToPingWithTheSameTimestamp` — gửi PING; xác nhận PONG trả đúng timestamp và Host log địa chỉ Controller.
  * `ControllerRejectsInvalidHostAddressWithVietnameseMessage` — từ chối IPv4 sai cú pháp.
  * `ControllerReportsUnreachableHostInVietnamese` — cổng không có listener trả thông báo tiếng Việt.
  * `ControllerTimesOutForUnresponsiveHostWithinFiveSeconds` — transport không phản hồi bị timeout trong giới hạn.
  * `ControllerCancellationDuringConnectLeavesItDisconnected` — hủy trong lúc connect; trạng thái trở về Disconnected.
  * `ControllerReportsWhenHostClosesConnection` — Host đóng socket; Controller phát trạng thái Disconnected và thông báo.
* **Test report Excel:** [`docs/TestCases_US03.xlsx`](./TestCases_US03.xlsx) gồm sheet `TongQuan` và `TestCases`, ghi đủ 25 ca và trạng thái Passed.
* **Cần thành viên tự kiểm tra (Manual):**
  * Sau khi UI Host/Controller được tích hợp, chạy Host tại `192.168.1.10`, kết nối Controller tới `192.168.1.10:5000`; xác nhận log Host và ping trên Controller.
  * Thử IP không truy cập được `192.168.1.250`; xác nhận thông báo tiếng Việt xuất hiện trong tối đa 5 giây và UI không bị treo.
* **Ghi chú / Việc còn dở (nếu có):** Tích hợp giao diện nhập IP và hiển thị trạng thái thuộc US07; kiểm thử LAN 2 máy cần thực hiện sau bước tích hợp đó.
