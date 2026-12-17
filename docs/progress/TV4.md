# Tiến độ công việc — TV4

* **Họ tên:** Thanh An
* **Vùng code phụ trách:** Kết nối TCP, xác thực mật khẩu, `SystemOps/*`, `Files/*`
* **Danh sách US:** `US03`, `US04`, `US10`, `US11`, `US17`, `US18`, `US19`, `US23`, `US24`

---

## Trạng thái hiện tại (Cập nhật mới nhất ở trên cùng)

* **US đang làm / vừa xong:** Hoàn thành triển khai tự động cho `US23` — truyền tệp từ Controller sang Host sau khi được chủ máy cho phép
* **Nhánh Git hiện tại:** `feature/US_23_FileUpload`
* **Trạng thái Build / Test:** .NET SDK 11.0.100 (target .NET 8) · `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release` (197/197 passed; US23 9/9)
* **Bước tiếp theo:** Kiểm tra thủ công Controller/Host trên hai máy: duyệt nhận, từ chối, xác minh SHA-256 và thao tác chuột trong lúc truyền; chưa thực hiện kiểm thử hai máy.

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
* **Test report Excel:** [`TestCases_US03.xlsx`](../../BaoCao/TestCases_US03.xlsx) có sheet riêng `US03` và `US04`; ghi test case của hai US đã làm và trạng thái chạy gần nhất.
* **Cần thành viên tự kiểm tra (Manual):**
  * Sau khi UI Host/Controller được tích hợp, chạy Host tại `192.168.1.10`, kết nối Controller tới `192.168.1.10:5000`; xác nhận log Host và ping trên Controller.
  * Thử IP không truy cập được `192.168.1.250`; xác nhận thông báo tiếng Việt xuất hiện trong tối đa 5 giây và UI không bị treo.
* **Ghi chú / Việc còn dở (nếu có):**

### US04 — Xác thực bằng mật khẩu phiên

* **Ngày:** `2026-11-30`
* **US / Nhánh:** `US04` (`feature/US_4_KetNoiVaXacThucNext`)
* **Đã hoàn thành:**
  * Thêm `PasswordHelper` sinh password 6 ký tự từ bảng chữ cái an toàn bằng `RandomNumberGenerator`, xác thực định dạng, so sánh bằng `CryptographicOperations.FixedTimeEquals` và sinh session token ngẫu nhiên 32 byte.
  * Thêm `ControlSessionHandler`: sinh password mới khi khởi tạo session Host hoặc nhận password tường minh; xác nhận AUTH; sai password gửi `AUTH_FAIL` rồi đóng luồng; đúng password gửi `AUTH_PENDING`, chờ callback cho phép, sau đó mới gửi `AUTH_OK|<token>`; bị từ chối gửi `REJECTED`.
  * Tích hợp xác thực bắt buộc vào `HostServer`; lệnh nghiệp vụ chỉ được xử lý sau AUTH_OK.
  * Thêm `ControllerClient.AuthenticateAsync`, trạng thái chờ chủ máy duyệt, kiểm tra session token, chỉ bắt đầu heartbeat/cho gửi lệnh sau AUTH_OK.
  * Thêm test cho password, quyền duyệt, token, sai password, lệnh trước xác thực, từ chối và hủy/mất kết nối.
  * Kiểm thử mỗi session Host có password ngẫu nhiên mới.
* **Kết quả kiểm thử tự động:** .NET SDK 8.0.428 · `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release` (39/39 passed).
* **Tài liệu giải thích code:** [`GiaiThichCode_US03_US04_Corrected.docx`](../../BaoCao/GiaiThichCode_US03_US04_Corrected.docx) — giải thích kiến trúc, luồng TCP/xác thực, trách nhiệm lớp và các test US03/US04.
* **Cần thành viên tự kiểm tra (Manual):**
  * Khởi động Host, nhập password trên Controller; xác nhận Host nhận yêu cầu duyệt và Controller hiển thị trạng thái đang chờ.
  * Duyệt để xác nhận AUTH_OK/token và ping; thử `123456`, từ chối trên Host, và gửi thao tác trước AUTH_OK để xác nhận đều không cho điều khiển.
* **Ghi chú / Việc còn dở (nếu có):**

### US10 — CommandExecutor chạy lệnh hệ điều hành an toàn

* **Ngày:** `2026-11-30`
* **US / Nhánh:** `US10` (`feature/US_10_ChucNangHeThong`)
* **Đã hoàn thành:**
  * Thêm `CommandExecutor.RunAsync` trong `RemoteDesktop.Host/SystemOps`; chỉ cho phép `tasklist`, `taskkill`, `shutdown`, ánh xạ tới executable trong Windows System32.
  * Chạy với `UseShellExecute=false`, redirect stdout/stderr và truyền arguments riêng bằng `ProcessStartInfo.ArgumentList`; không gọi shell.
  * Hỗ trợ timeout và `CancellationToken`; khi hủy/timeout dừng toàn bộ cây tiến trình bằng `Kill(entireProcessTree: true)`.
  * Thêm `CommandExecutionResult` chứa exit code, stdout, stderr; lệnh trả mã khác 0 được trả kết quả để bên gọi xử lý.
  * Thêm test kiểm tra cấu trúc CSV tasklist gồm 5 trường, tham số sai trả mã lỗi không crash, và lệnh ngoài whitelist bị từ chối trước khi chạy.
  * Bổ sung kiểm thử timeout và caller cancellation xác nhận tiến trình chờ bị dừng trong giới hạn; API công khai vẫn chỉ gọi được 3 lệnh trong whitelist.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release` (44/44 passed; riêng `CommandExecutorTests` 5/5).
* **Test case Excel:** [`TestCases.xlsx`](../../BaoCao/TestCases.xlsx), sheet `US10`.
* **Giải thích code:** [`GiaiThichCode.docx`](../../BaoCao/GiaiThichCode.docx), mục US10.
* **Cần thành viên tự kiểm tra (Manual):** Không thực thi lệnh shutdown thật khi kiểm thử US10.
* **Ghi chú / Việc còn dở (nếu có):**

### US11 — Xem danh sách tiến trình trên Host

* **Ngày:** `2026-12-10`
* **US / Nhánh:** `US11` (`feature/US_11_ProcessList`)
* **Đã hoàn thành:**
  * Thêm `ProcessService` gọi `CommandExecutor` với `tasklist /fo csv /nh`; thêm response callback vào `HostServer` và nối service vào HostWindow.
  * Thêm `ProcessListParser`, `RemoteProcess` và `RemoteProcessClient`; parser xử lý CSV quote/escape, dấu phẩy hàng nghìn, PID và memory K/MB/GB.
  * Thêm `ProcessManagerWindow` có DataGrid tên/PID/MB, tìm kiếm tức thì, sắp xếp số memory và nút Làm mới; nối nút Tiến trình của ControllerWindow sau khi xác thực.
  * Thêm 11 kiểm thử tự động: parser, phản hồi lỗi command, và request-response qua TCP loopback.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release` (143/143 passed; US11 11/11).
* **Test case Excel:** [`TestCases.xlsx`](../../BaoCao/TestCases.xlsx), sheet `US11`.
* **Giải thích code:** [`GiaiThichCode.docx`](../../BaoCao/GiaiThichCode.docx), mục US11.
* **Cần thành viên tự kiểm tra (Manual):** Mở Notepad và Chrome trên Host; ở Controller đã kết nối bấm Tiến trình; xác nhận tiến trình và PID so với Task Manager > Details, lọc `note` và sắp xếp cột Bộ nhớ.
* **Ghi chú / Việc còn dở:**

### US17 — Kết thúc tiến trình trên Host

* **Ngày:** `2026-12-10`
* **US / Nhánh:** `US17` (`feature/US_17_Kill`)
* **Đã hoàn thành:**
  * Thêm xử lý KILL trong `ProcessService`: chỉ nhận PID khớp `^[0-9]+$`, parse số nguyên dương rồi gọi whitelist `taskkill` với các đối số riêng `/PID`, PID, `/F`.
  * Trả `KILL_RESULT|OK` khi thành công; chuẩn hóa PID không tồn tại và lỗi quyền; PID không hợp lệ bị từ chối mà không gọi command executor.
  * Thêm `RemoteProcessClient.KillProcessAsync`; nối nút “Kết thúc tiến trình” trong ProcessManagerWindow với chọn dòng, hộp thoại xác nhận, hiển thị lỗi và tự làm mới danh sách sau thành công.
  * Thêm 4 test tự động gồm PID injection, PID không tồn tại, lỗi quyền và request/response TCP loopback. Command runner đều giả lập, không kết thúc process thật.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release` (147/147 passed; US17 4 test).
* **Test case Excel:** [`TestCases.xlsx`](../../BaoCao/TestCases.xlsx), sheet `US17` (4 auto Passed; 2 manual Not Run).
* **Giải thích code:** [`GiaiThichCode.docx`](../../BaoCao/GiaiThichCode.docx), mục US17.
* **Cần thành viên tự kiểm tra (Manual):** Mở Notepad trên Host, kết thúc từ Controller và xác nhận nó biến mất sau refresh; kiểm tra báo lỗi quyền với csrss.exe chỉ khi môi trường bảo vệ và không gây rủi ro.
* **Ghi chú / Việc còn dở:**

### US18 — Chụp ảnh màn hình Host chất lượng gốc

* **Ngày:** `2026-12-11`
* **US / Nhánh:** `US18` (`feature/US_18_ScreenShot`)
* **Đã hoàn thành:**
  * Thêm `ScreenshotService` trên Host: chụp màn hình chính bằng kích thước pixel vật lý, mã hóa PNG không scale và trả `SCREENSHOT_RESULT` theo giao thức (width/height big-endian + bytes PNG); lỗi capture trả `ERROR|44|...`.
  * Nối dịch vụ vào `HostWindow` sau `ProcessService`; Controller dùng request/response dispatcher tuần tự dùng chung với thao tác tiến trình để phản hồi không bị ghép nhầm.
  * Thêm `RemoteScreenshotClient`: xác thực signature/metadata PNG, lưu tên `screenshot_yyyyMMdd_HHmmss.png`, tránh ghi đè khi chụp nhiều lần cùng giây và dọn tệp dở nếu ghi thất bại.
  * Nối nút “Chụp ảnh” với chọn thư mục, lưu lựa chọn trong `%LocalAppData%\RemoteDesktopMini\settings.json`, báo kích thước/đường dẫn và cho phép mở thư mục.
  * Thêm 4 xUnit test dùng PNG tổng hợp 1920×1080; kiểm tra framing, lỗi capture, dữ liệu sai kích thước và round-trip lưu 5 ảnh khác tên có thể mở được.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release` (151/151 passed; US18 4/4).
* **Test case Excel:** [`TestCases.xlsx`](../../BaoCao/TestCases.xlsx), sheet `US18`.
* **Giải thích code:** [`GiaiThichCode.docx`](../../BaoCao/GiaiThichCode.docx), mục US18.
* **Cần thành viên tự kiểm tra (Manual):** Kết nối Host 1920×1080 với Controller, chụp và kiểm tra Properties > Details để xác nhận PNG 1920×1080; chụp 5 lần xác nhận có 5 tên tệp riêng, chọn lại thư mục để xác nhận lựa chọn trước được nhớ.
* **Ghi chú / Việc còn dở:**

### US19 — Tắt/khởi động lại Host từ xa và hủy lệnh

* **Ngày:** `2026-12-12`
* **US / Nhánh:** `US19` (`feature/US_19_Power`)
* **Đã hoàn thành:**
  * Thêm `PowerService`: chỉ nhận `SHUTDOWN|30/60/300`, `RESTART|30/60/300` và `CANCEL`; gọi `CommandExecutor` với từng argument riêng (`/s` hoặc `/r`, `/t`, số giây; hủy dùng `/a`), ghi nhật ký Host và trả `POWER_RESULT|OK/ERR`.
  * Thêm `RemotePowerClient` để gửi yêu cầu qua `ControllerClient.RequestAsync`, kiểm tra phản hồi và giới hạn thời gian chờ được phép.
  * Nối dịch vụ vào định tuyến Host; thay nút Nguồn trên Controller bằng menu tắt/khởi động lại theo 30/60/300 giây hoặc hủy. Lệnh tắt/khởi động lại cần xác nhận hai lần; hủy cần xác nhận trước khi gửi.
  * Thêm xUnit cho các khoảng thời gian hợp lệ, tham số sai, lỗi command, log Host và round-trip khởi động lại 300 giây rồi hủy. Tất cả command đều giả lập; không có lệnh nguồn thật được chạy.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release` (177/177 passed; US19 17/17).
* **Test case Excel:** [`TestCases.xlsx`](../../BaoCao/TestCases.xlsx), sheet `US19`.
* **Giải thích code:** [`GiaiThichCode.docx`](../../BaoCao/GiaiThichCode.docx), mục US19.
* **Cần thành viên tự kiểm tra (Manual):** Trên Host/Controller, chọn khởi động lại sau 300 giây, xác nhận hai lần, kiểm tra cảnh báo Windows rồi gửi Hủy lệnh và xác nhận cảnh báo biến mất; không kiểm tra tắt máy thật trong lượt này.
* **Ghi chú / Việc còn dở:**


### US23 — Gửi tệp từ Controller sang Host sau khi được duyệt

* **Ngày:** `2026-12-13`
* **US / Nhánh:** `US23` (`feature/US_23_FileUpload`)
* **Đã hoàn thành:**
  * Thêm `FileChannelServer` trên Host tại cổng 5002, dùng cùng TLS transport và token phiên `CHANNEL_AUTH`; kênh chạy bất đồng bộ, độc lập với điều khiển/luồng hình và bị hủy khi phiên kết thúc.
  * Thêm `FileTransferClient` và cửa sổ gửi tệp trên Controller; chọn tệp, hiển thị tiến độ, hủy được luồng đang gửi và kiểm tra phản hồi `FILE_VERIFIED`.
  * Host hỏi người dùng trước khi nhận; giới hạn 500 MB, nhận khối tối đa 8 KB, lọc tên và traversal, từ chối thư mục nhận có symlink/junction, lưu `.part` không ghi đè, đổi tên khi trùng và chỉ công bố tệp sau khi xác minh SHA-256.
  * Thêm 9 xUnit kiểm tra lọc tên, va chạm tên, TLS loopback với tệp 20 MB, đường dẫn traversal, token sai, checksum sai và dọn tệp dở, từ chối quyền, giới hạn 500 MB ở Host/Controller.
* **Kết quả kiểm thử tự động:** `dotnet build RemoteDesktopMini.sln --configuration Release` (0 Warning, 0 Error) · `dotnet test RemoteDesktopMini.sln --configuration Release` (197/197 passed; US23 9/9).
* **Test case Excel:** [`TestCases.xlsx`](../../BaoCao/TestCases.xlsx), sheet `US23`.
* **Giải thích code:** [`GiaiThichCode.docx`](../../BaoCao/GiaiThichCode.docx), mục US23.
* **Cần thành viên tự kiểm tra (Manual):** Trên hai máy, gửi `baocao.pdf` 20 MB, duyệt trên Host, xác nhận tiến độ 100%, file trong `Documents\RemoteDesktopMini\Received` và SHA-256 bằng `certutil -hashfile`; thử từ chối và tên `../../evil.txt`; xác nhận điều khiển chuột vẫn mượt.
* **Ghi chú / Việc còn dở:**

### US24 — Duyệt và tải tệp từ thư mục chia sẻ Host

* **Ngày:** `2026-12-17`
* **US / Nhánh:** `US24` (nhánh hiện tại)
* **Đã hoàn thành:**
  * Thêm `SafePathValidator`: từ chối đường dẫn tuyệt đối/traversal, phân giải `ResolveLinkTarget(returnFinalTarget: true)` theo từng thành phần và chỉ cho phép đích thực bên trong root Shared.
  * Mở rộng `FileChannelServer` trên 5002 để xử lý `LIST_DIR`, trả danh sách tên/kích thước/thời gian/loại, xác nhận Host trước `FILE_GET`, gửi tệp theo chunk 8 KB và xác minh phản hồi SHA-256; `FILE_CANCEL` dừng truyền.
  * Thêm `SharedDirectoryBrowser` và cửa sổ Controller để duyệt thư mục con, quay lại/làm mới, chọn nơi lưu, hiển thị tiến độ, hủy và chỉ công bố file sau khi hash khớp.
  * Host tạo thư mục Shared mặc định nếu có thể; hộp thoại xin quyền phân biệt chiều nhận và gửi file.
  * Thêm 9 xUnit kiểm tra traversal/đường dẫn tuyệt đối, junction ngoài root, liệt kê thư mục, tải TLS và SHA-256, từ chối quyền, hủy tải 100 MB và dọn `.part`.
* **Kết quả kiểm thử tự động:** `dotnet build .\RemoteDesktopMini.sln --configuration Release --no-restore` (0 Warning, 0 Error) · `dotnet test .\src\RemoteDesktop.Tests\RemoteDesktop.Tests.csproj --configuration Release --no-restore` (225/225 passed; US24 9/9).
* **Test case Excel:** [`TestCases_US24.xlsx`](../../BaoCao/TestCases_US24.xlsx), sheet `US24_Auto` và `US24_Manual`.
* **Giải thích code:** [`GiaiThichCode_US24.docx`](../../BaoCao/GiaiThichCode_US24.docx).
* **Cần thành viên tự kiểm tra (Manual):** Chưa chạy trên hai máy vật lý; dùng workbook US24_Manual để duyệt/tải `tailieu.docx`, cho phép/từ chối trên Host, so SHA-256 bằng `certutil`, thử junction trong thư mục lab và hủy file 100 MB.
* **Ghi chú / Việc còn dở:** Test tự động dùng TLS loopback; cần kiểm tra thủ công qua LAN, bao gồm độ mượt điều khiển khi đang tải.