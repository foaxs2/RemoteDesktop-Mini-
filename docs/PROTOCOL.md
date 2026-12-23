# Giao thức giao tiếp Host ↔ Controller (`RemoteDesktopMini`)

Tài liệu này là **hợp đồng kỹ thuật bắt buộc (Single Source of Truth)** cho tầng mạng trong `RemoteDesktop.Core`. Cả `RemoteDesktop.Host` và `RemoteDesktop.Controller` phải tuân thủ chính xác từng byte, mã lệnh và giới hạn kích thước dưới đây.

---

## 1. Kiến trúc kênh mạng & Tham số kết nối

Hệ thống sử dụng mô hình **Client–Server trực tiếp trong mạng LAN / Wi-Fi** (TCP/IPv4), tách thành **3 kênh độc lập** để dữ liệu file nặng không làm nghẽn thao tác chuột/phím và luồng hình ảnh:

| Cổng TCP | Tên kênh | Vai trò chính | Cấu hình Socket bắt buộc |
| :---: | :--- | :--- | :--- |
| **5000** | Control Channel | Đăng nhập, xác thực, giữ phiên (`PING`/`PONG`), chuột, bàn phím, hệ thống, chat, clipboard | `NoDelay = true` (tắt thuật toán Nagle để giảm độ trễ điều khiển) |
| **5001** | Video / Frame Channel | Truyền khung hình `FRAME` / `FRAME_PART` (và H.264 nếu tích hợp ở Sprint 3) | Luồng nhận/gửi độc lập, chỉ giữ khung mới nhất (drop frame cũ) |
| **5002** | File Channel | Duyệt thư mục chia sẻ, gửi/tải file theo khối và xác minh SHA-256 | Luồng riêng, không chặn kênh 5000 và 5001 |

**Tham số Timeout mặc định:**
* **Connect timeout:** `5.000 ms` (5 giây).
* **Permission timeout (Host bấm Cho phép/Từ chối):** `30.000 ms` (30 giây).
* **Heartbeat:** Controller gửi `PING` mỗi `3.000 ms`; nếu quá `10.000 ms` không nhận được `PONG` hoặc có ngoại lệ I/O → coi là mất kết nối.
* **Khóa chống dò mật khẩu:** Sai mật khẩu `5` lần liên tiếp theo địa chỉ IP → khóa IP đó trong `60` giây.

---

## 2. Bảo mật truyền tải (TLS & TOFU SHA-256)

* **Lộ trình triển khai:** Sprint 1 chạy TCP thuần qua lớp trừu tượng `ITransportFactory`; Sprint 2 (US14) nâng cấp toàn bộ 3 kênh (`5000`, `5001`, `5002`) lên **`SslStream` (TLS 1.2 / TLS 1.3)** mà không cần sửa logic nghiệp vụ.
* **Sinh chứng chỉ tự động (Host):**
  * Ở lần chạy đầu tiên, Host tự sinh cặp khóa RSA 2048-bit và chứng chỉ tự ký bằng API thuần .NET (`System.Security.Cryptography.X509Certificates.CertificateRequest`), lưu tại `%LocalAppData%\RemoteDesktopMini\host_cert.pfx` (hiệu lực 1 năm).
  * **Tuyệt đối không** commit file `.pfx`/`.p12`/`.cer` hay mật khẩu chứng chỉ vào GitHub.
* **Xác nhận vân tay lần đầu — TOFU (Controller):**
  * Tính vân tay SHA-256 từ raw DER bytes của chứng chỉ (`cert.GetCertHashString(HashAlgorithmName.SHA256)`), định dạng hiển thị từng cặp hex cách nhau bởi dấu `:` (ví dụ `3F:8A:1C:...`).
  * Lưu danh sách đã tin cậy theo IP tại `%LocalAppData%\RemoteDesktopMini\known_hosts.json`.
  * Nếu IP chưa có trong danh sách → hiển thị hộp thoại so sánh vân tay với Host để người dùng bấm *Tin cậy* hoặc *Hủy*.
  * Nếu IP đã tồn tại nhưng vân tay thay đổi → **từ chối kết nối ngay** và hiển thị cảnh báo rủi ro MITM (cho phép người dùng xóa bản ghi cũ thủ công nếu Host vừa cài lại).

---

## 3. Khung gói tin nhị phân (Binary Framing) & Chống tràn bộ nhớ

Mọi thông điệp trên cả 3 kênh đều tuân theo cấu trúc khung cố định:

```text
+---------------------------+---------------------------+-----------------------------+
| PayloadLength (4 bytes)   | MessageTypeCode (4 bytes) | Payload (N bytes)           |
| Int32 Big-Endian          | Int32 Big-Endian          | UTF-8 text hoặc raw binary  |
+---------------------------+---------------------------+-----------------------------+
```

### Quy tắc đọc/ghi bắt buộc trong `MessageIO` (`RemoteDesktop.Core`)
1. **Thứ tự byte (Endianness):** Bắt buộc dùng **Big-Endian** thông qua `BinaryPrimitives.WriteInt32BigEndian` và `BinaryPrimitives.ReadInt32BigEndian`.
2. **Đọc đủ byte:** Bắt buộc dùng `Stream.ReadExactlyAsync(buffer, ct)` (không dùng `Stream.Read` một lần vì TCP là stream, gói tin có thể bị cắt mảnh).
3. **Kiểm tra giới hạn TRƯỚC khi cấp phát bộ nhớ (Anti-OOM):**
   * `PayloadLength < 0` → đóng kết nối ngay.
   * **Trước khi xác thực thành công (`AUTH_OK` / `CHANNEL_AUTH` hợp lệ):** Giới hạn tối đa **`1.024` bytes (1 KB)**.
   * **Sau khi xác thực thành công:** Giới hạn tối đa chung **`33.554.432` bytes (32 MB)**, đồng thời kiểm tra thêm giới hạn riêng của từng loại gói (`CHAT` ≤ 16 KB, `CLIPBOARD` ≤ 1 MB, `FILE_CHUNK` ≤ 8 KB).
   * **Mã `MessageTypeCode` không tồn tại trong enum** hoặc gói lệnh nghiệp vụ gửi trước khi xác thực → ghi log cảnh báo và **đóng kết nối ngay**.
4. **An toàn đa luồng khi ghi:** Mọi lệnh gửi trên cùng một `Stream` phải đi qua `SemaphoreSlim(1, 1)` để tránh xen kẽ byte giữa các luồng (ví dụ `PING` xen vào giữa `MOUSE_MOVE`).

---

## 4. Quy ước mã hóa Payload

* **Payload văn bản:** Chuỗi `Encoding.UTF8`, các trường phân tách bằng ký tự `|`.
  * Khi phân tách các gói có thông báo lỗi ở trường cuối (như `ERROR`, `KILL_RESULT`, `POWER_RESULT`, `FILE_VERIFIED`), bắt buộc dùng `payload.Split('|', 2)` để không cắt nhầm nếu nội dung thông báo chứa dấu `|`.
  * Gói `CHAT`, `CLIPBOARD`, `TYPE_TEXT`: Toàn bộ payload là nội dung nguyên bản, **không** dùng `Split('|')`.
  * Gói `LIST_DIR_RESULT`: Mỗi mục nằm trên một dòng (`\n`), các cột ngăn cách bởi ký tự Tab (`\t`): `<Tên>\t<Dung lượng bytes>\t<UnixTimeMs>\t<D|F>`.
* **Payload nhị phân có header phụ:**
  * `FRAME_PART`: 16 byte đầu là 4 số `Int32 Big-Endian` (`x`, `y`, `w`, `h`), phần còn lại là mảng byte JPEG của ô thay đổi.
  * `SCREENSHOT_RESULT`: 8 byte đầu là 2 số `Int32 Big-Endian` (`width`, `height`), phần còn lại là mảng byte PNG gốc.
* **Mã phím (`KEY_PRESS`, `KEY_RELEASE`) chuẩn Windows / C#:**
  * Dùng **Win32 Virtual-Key Code** (`ushort`, ví dụ `17` = `VK_CONTROL`, `65` = `A`, `13` = `VK_RETURN`).
  * Bên Controller (WPF): chuyển đổi bằng `KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key)`.
  * Bên Host: truyền thẳng Virtual-Key Code vào Win32 `SendInput`.

---

## 5. Bảng danh mục 43 loại gói tin (`MessageType`)

> Quy ước hướng: `C → H` (Controller gửi Host), `H → C` (Host gửi Controller), `C ↔ H` (Hai chiều).

### Nhóm 1: Xác thực (`1–8`)
| Mã | Enum (`MessageType`) | Hướng | Kênh | Bố cục Payload | Ví dụ | Ghi chú / Phản hồi | Giới hạn | US |
| :-: | :--- | :-: | :-: | :--- | :--- | :--- | :-: | :-: |
| 1 | `AUTH` | C → H | 5000 | `<mật khẩu>` | `A7K9Q2` | Host trả `AUTH_PENDING` hoặc `AUTH_FAIL`/`AUTH_LOCKED`/`BUSY` | 1 KB | US04 |
| 2 | `AUTH_PENDING` | H → C | 5000 | *(trống)* | — | Mật khẩu đúng, đang chờ chủ máy bấm Cho phép | 1 KB | US04 |
| 3 | `AUTH_OK` | H → C | 5000 | `<token phiên Base64>` | `q8Zr...3w==` | Token 32-byte ngẫu nhiên, dùng cho `CHANNEL_AUTH` | 1 KB | US04 |
| 4 | `AUTH_FAIL` | H → C | 5000 | `<lý do>` | `Sai mật khẩu` | Host đóng kết nối ngay sau khi gửi | 1 KB | US04 |
| 5 | `AUTH_LOCKED` | H → C | 5000 | `<số giây còn khóa>` | `45` | Host đóng kết nối ngay sau khi gửi | 1 KB | US15 |
| 6 | `REJECTED` | H → C | 5000 | *(trống)* | — | Chủ máy từ chối hoặc quá 30 giây; Host đóng kết nối | 1 KB | US05 |
| 7 | `BUSY` | H → C | 5000 | *(trống)* | — | Host đang có phiên khác hoạt động; Host đóng kết nối | 1 KB | US15 |
| 8 | `CHANNEL_AUTH` | C → H | 5001 / 5002 | `<token phiên Base64>` | `q8Zr...3w==` | Gói đầu tiên bắt buộc trên kênh phụ; sai token → đóng kênh | 1 KB | US09 |

### Nhóm 2: Quản lý phiên (`9–13`)
| Mã | Enum (`MessageType`) | Hướng | Kênh | Bố cục Payload | Ví dụ | Ghi chú / Phản hồi | Giới hạn | US |
| :-: | :--- | :-: | :-: | :--- | :--- | :--- | :-: | :-: |
| 9 | `SCREEN_INFO` | H → C | 5000 | `<rộng>\|<cao>` hoặc `<rộng>\|<cao>\|<màn đang xem>\|<số màn>` | `1920\|1080` · `1920\|1080\|2\|2` | Gửi ngay sau `AUTH_OK` và trả lời mỗi `SET_QUALITY`; độ phân giải vật lý của **màn hình đang xem**. 2 trường sau (US28, đánh số từ 1, tối đa 16) là tùy chọn — bên nhận chấp nhận cả dạng 2 trường | 1 KB | US12, US28 |
| 10 | `PING` | C → H | 5000 | `<timestamp ms>` | `1733900000000` | Host trả `PONG` cùng nguyên giá trị timestamp | 1 KB | US03 |
| 11 | `PONG` | H → C | 5000 | `<timestamp ms>` | `1733900000000` | Controller tính `ping = NowMs - timestamp` | 1 KB | US03 |
| 12 | `DISCONNECT` | C ↔ H | 5000 | `<lý do>` | `Host đã ngắt kết nối` | Hai bên đóng sạch toàn bộ 3 kênh | 1 KB | US15 |
| 13 | `ERROR` | H → C | 5000 | `<mã lệnh lỗi>\|<thông báo>` | `44\|Không chụp được màn hình` | Lỗi chung cho lệnh không có gói `*_RESULT` riêng | 16 KB | US18 |

### Nhóm 3: Hình ảnh màn hình (`20–22`)
| Mã | Enum (`MessageType`) | Hướng | Kênh | Bố cục Payload | Ví dụ | Ghi chú / Phản hồi | Giới hạn | US |
| :-: | :--- | :-: | :-: | :--- | :--- | :--- | :-: | :-: |
| 20 | `FRAME` | H → C | 5001 | Binary: `[bytes JPEG]` | `[JPEG bytes]` | Toàn màn hình; không cần phản hồi | 32 MB | US09 |
| 21 | `FRAME_PART` | H → C | 5001 | Binary: `int32 x,y,w,h` (16B) + `[bytes JPEG]` | `128,64,64,64 + [JPEG]` | Controller vẽ đè ô thay đổi lên ảnh đang hiển thị | 32 MB | US27 |
| 22 | `SET_QUALITY` | C → H | 5000 | `<quality>\|<scale>\|<fps>` hoặc `<quality>\|<scale>\|<fps>\|<màn hình>` | `0.6\|0.7\|12` · `0.6\|0.7\|12\|2` | Host áp dụng cấu hình mới từ khung hình kế tiếp (gửi full `FRAME`) và trả lời `SCREEN_INFO`. Trường thứ 4 tùy chọn (US28): chọn màn hình 1..16 cần xem/điều khiển; không có = giữ màn đang xem | 1 KB | US27, US28 |

### Nhóm 4: Điều khiển chuột & bàn phím (`30–36`)
| Mã | Enum (`MessageType`) | Hướng | Kênh | Bố cục Payload | Ví dụ | Ghi chú / Phản hồi | Giới hạn | US |
| :-: | :--- | :-: | :-: | :--- | :--- | :--- | :-: | :-: |
| 30 | `MOUSE_MOVE` | C → H | 5000 | `<x>\|<y>` (tọa độ Host) | `800\|600` | Throttle tối đa 1 gói / 30 ms bên Controller | 1 KB | US12 |
| 31 | `MOUSE_PRESS` | C → H | 5000 | `<nút>` (`1` trái, `2` giữa, `3` phải) | `1` | Host gọi Win32 `SendInput` mouse down | 1 KB | US12 |
| 32 | `MOUSE_RELEASE` | C → H | 5000 | `<nút>` (`1` trái, `2` giữa, `3` phải) | `1` | Host gọi Win32 `SendInput` mouse up | 1 KB | US12 |
| 33 | `MOUSE_WHEEL` | C → H | 5000 | `<số nấc>` (âm = cuộn lên, dương = xuống) | `-3` | Host gọi Win32 `SendInput` wheel | 1 KB | US12 |
| 34 | `KEY_PRESS` | C → H | 5000 | `<Win32 VirtualKeyCode>` | `17` | Host gọi Win32 `SendInput` key down | 1 KB | US13 |
| 35 | `KEY_RELEASE` | C → H | 5000 | `<Win32 VirtualKeyCode>` | `17` | Host gọi Win32 `SendInput` key up | 1 KB | US13 |
| 36 | `TYPE_TEXT` | C → H | 5000 | `<đoạn chữ UTF-8>` | `Báo cáo tuần` | Host đưa vào Clipboard rồi mô phỏng `Ctrl+V` (hỗ trợ tiếng Việt) | 64 KB | US26 |

### Nhóm 5: Chức năng hệ thống (`40–47`)
| Mã | Enum (`MessageType`) | Hướng | Kênh | Bố cục Payload | Ví dụ | Ghi chú / Phản hồi | Giới hạn | US |
| :-: | :--- | :-: | :-: | :--- | :--- | :--- | :-: | :-: |
| 40 | `PROCESS_LIST` | C → H | 5000 | *(trống)* | — | Host trả `PROCESS_LIST_RESULT` | 1 KB | US11 |
| 41 | `PROCESS_LIST_RESULT` | H → C | 5000 | Output CSV của `tasklist /fo csv /nh` | `"notepad.exe","1234",...` | Controller parse CSV, hiển thị `DataGrid` | 32 MB | US11 |
| 42 | `KILL` | C → H | 5000 | `<pid>` (chỉ chứa chữ số `0-9`) | `1234` | Kiểm tra regex `^\d+$` trước khi gọi `taskkill`; trả `KILL_RESULT` | 1 KB | US17 |
| 43 | `KILL_RESULT` | H → C | 5000 | `OK` hoặc `ERR\|<thông báo>` | `ERR\|Không tìm thấy tiến trình` | Dùng `Split('\|', 2)` | 16 KB | US17 |
| 44 | `SCREENSHOT` | C → H | 5000 | *(trống)* | — | Host trả `SCREENSHOT_RESULT` hoặc `ERROR` | 1 KB | US18 |
| 45 | `SCREENSHOT_RESULT` | H → C | 5000 | Binary: `int32 w, h` (8B) + `[bytes PNG]` | `1920, 1080 + [PNG]` | Ảnh gốc không scale; Controller lưu `.png` | 32 MB | US18 |
| 46 | `POWER` | C → H | 5000 | `SHUTDOWN\|<giây>` · `RESTART\|<giây>` · `CANCEL` | `RESTART\|300` | Chỉ chấp nhận lệnh nằm trong whitelist; trả `POWER_RESULT` | 1 KB | US19 |
| 47 | `POWER_RESULT` | H → C | 5000 | `OK` hoặc `ERR\|<thông báo>` | `OK` | Dùng `Split('\|', 2)` | 16 KB | US19 |

### Nhóm 6: Chat & Clipboard (`50–51`)
| Mã | Enum (`MessageType`) | Hướng | Kênh | Bố cục Payload | Ví dụ | Ghi chú / Phản hồi | Giới hạn | US |
| :-: | :--- | :-: | :-: | :--- | :--- | :--- | :-: | :-: |
| 50 | `CHAT` | C ↔ H | 5000 | `<nội dung tin nhắn>` | `Xin chào \| bạn` | Nguyên payload, không tách dấu `\|` | 16 KB | US25 |
| 51 | `CLIPBOARD` | C ↔ H | 5000 | `<nội dung văn bản>` | `Đồ án Remote Desktop` | Bên nhận ghi clipboard và đặt cờ chống gửi vọng ngược lại | 1 MB | US26 |

### Nhóm 7: Truyền & Quản lý tệp tin (`60–69`)
| Mã | Enum (`MessageType`) | Hướng | Kênh | Bố cục Payload | Ví dụ | Ghi chú / Phản hồi | Giới hạn | US |
| :-: | :--- | :-: | :-: | :--- | :--- | :--- | :-: | :-: |
| 60 | `FILE_OFFER` | C ↔ H | 5002 | `<tên file>\|<dung lượng bytes>\|<sha256 hex>` | `baocao.pdf\|20971520\|9f86d0...` | US23: Controller gửi file để Host nhận; US24: Host gửi metadata file sau khi chủ máy cho phép tải | 4 KB | US23, US24 |
| 61 | `FILE_ACCEPT` | C ↔ H | 5002 | `OK` | `OK` | Bên nhận chấp thuận bắt đầu truyền; US24 Controller gửi sau FILE_OFFER | 1 KB | US23, US24 |
| 62 | `FILE_REJECT` | H → C | 5002 | `<lý do>` | `Chủ máy đã từ chối nhận tệp.` | Kết thúc lượt truyền khi Host từ chối hoặc đường dẫn không hợp lệ | 4 KB | US23, US24 |
| 63 | `FILE_CHUNK` | C ↔ H | 5002 | Binary: `[bytes dữ liệu file]` | `[8192 bytes]` | Tối đa `8.192` bytes/gói; chiều C→H dùng US23, chiều H→C dùng US24 | 8 KB | US23, US24 |
| 64 | `FILE_DONE` | C ↔ H | 5002 | `OK` | `OK` | Bên gửi báo hết dữ liệu; bên nhận kiểm tra kích thước và SHA-256 | 1 KB | US23, US24 |
| 65 | `FILE_VERIFIED` | C ↔ H | 5002 | `OK\|<sha256 hex>` hoặc `ERR\|<thông báo>` | `OK\|9f86d0...` | Bên nhận báo hash; bên gửi xác nhận. Chỉ công bố file sau khi hash khớp | 4 KB | US23, US24 |
| 66 | `FILE_CANCEL` | C → H | 5002 | *(trống)* | — | Controller hủy tải; Host dừng gửi. Khi hủy upload, Host dọn file `.part` | 1 KB | US24 |
| 67 | `LIST_DIR` | C → H | 5002 | `<đường dẫn tương đối>` (rỗng = gốc) | `Anh` | Chuẩn hóa đường dẫn bằng `Path.GetFullPath`, kiểm tra nằm trong thư mục chia sẻ | 4 KB | US24 |
| 68 | `LIST_DIR_RESULT` | H → C | 5002 | Mỗi dòng `\n`: `<tên>\t<size>\t<mtimeMs>\t<D\|F>` | `tailieu.docx\t52310\t1733900000000\tF` | Tên file Windows không chứa `\t` hay `\n` | 32 MB | US24 |
| 69 | `FILE_GET` | C → H | 5002 | `<đường dẫn tương đối của file>` | `tailieu.docx` | Kiểm tra đường dẫn thực sau khi phân giải symlink/junction → Host hỏi chủ máy → `FILE_OFFER` → Controller `FILE_ACCEPT` → `FILE_CHUNK`/`FILE_DONE`; Controller xác minh và trả `FILE_VERIFIED` | 4 KB | US24 |

---

## 6. Luồng tuần tự cốt lõi (Sequence Flows)

### 6.1. Luồng kết nối, xác thực & mở kênh phụ
```text
Controller (C)                                       Host (H)
     | --- TCP + TLS Handshake (5000) --------------> | (Xác nhận vân tay SHA-256)
     | --- AUTH|<password> -------------------------> | (So sánh CryptographicOperations.FixedTimeEquals)
     |                                                | [Nếu đang bận -> BUSY + đóng]
     |                                                | [Nếu IP đang bị khóa -> AUTH_LOCKED|sec + đóng]
     |                                                | [Nếu sai mật khẩu -> AUTH_FAIL + đóng]
     | <-- AUTH_PENDING ----------------------------- | (Hiện hộp thoại Cho phép/Từ chối, timeout 30s)
     |                                                | [Nếu từ chối/hết giờ -> REJECTED + đóng]
     | <-- AUTH_OK|<sessionTokenBase64> ------------- |
     | <-- SCREEN_INFO|<width>|<height>[|<cur>|<n>] - |
     |                                                |
     | --- TCP + TLS (5001) + CHANNEL_AUTH|<token> -> | (Sai token -> đóng kênh 5001)
     | <-- FRAME / FRAME_PART (liên tục) ------------ |
```

### 6.2. Luồng truyền file an toàn (Kênh 5002)
```text
Bên gửi                                             Bên nhận
     | --- CHANNEL_AUTH|<token> (nếu chưa mở 5002) -> |
     | --- FILE_OFFER|<name>|<size>|<sha256> -------> | (Hỏi người dùng Cho phép/Từ chối)
     | <-- FILE_ACCEPT|OK --------------------------- | [Hoặc FILE_REJECT|<lý do> -> kết thúc]
     | --- FILE_CHUNK (<= 8 KB, lặp tới hết) -------> | (Ghi file .part + cập nhật tiến trình)
     | --- FILE_DONE|OK ---------------------------> | (Kiểm tra kích thước, tính SHA-256 file .part)
     | <-- FILE_VERIFIED|OK|<sha256> --------------- | (Đổi tên .part -> file thật; sai SHA -> xóa .part)
```

### 6.3. Duyệt và tải tệp từ thư mục chia sẻ (US24)
```text
Controller                                         Host
     | --- CHANNEL_AUTH|<token> ------------------> |
     | --- LIST_DIR|<đường_dẫn_tương_đối> --------> | (xác minh đường dẫn dưới root Shared)
     | <-- LIST_DIR_RESULT|<tên>\t<size>\t<mtimeMs>\t<D|F> ... |
     |
     | --- CHANNEL_AUTH|<token> ------------------> | (kết nối riêng cho từng yêu cầu)
     | --- FILE_GET|<đường_dẫn_tương_đối> --------> | (xác minh Path.GetFullPath + ResolveLinkTarget)
     |                                               | (hỏi chủ Host Cho phép/Từ chối)
     | <-- FILE_REJECT ----------------------------- | [nếu bị từ chối hoặc đường dẫn không an toàn]
     | <-- FILE_OFFER|<name>|<size>|<sha256> ------- | [sau khi Host cho phép]
     | --- FILE_ACCEPT ----------------------------> |
     | <-- FILE_CHUNK (<= 8 KB, lặp tới hết) ------- |
     | <-- FILE_DONE ------------------------------- |
     | (xác minh SHA-256 trong file .part cục bộ)
     | --- FILE_VERIFIED|OK|<sha256> --------------> |
     | <-- FILE_VERIFIED|OK|<sha256> --------------- | (Host xác nhận, Controller đổi tên .part)
     |
     | --- FILE_CANCEL ----------------------------> | (dừng gửi; Controller xóa file .part)
```

`LIST_DIR` và `FILE_GET` chỉ nhận đường dẫn tương đối. Host từ chối traversal và mọi liên kết có đích thực nằm ngoài root `Shared`; download được phép tối đa 500 MB. File chỉ được công bố ở máy Controller sau khi kích thước và SHA-256 khớp.

---

## 7. Hợp đồng C# tham chiếu (`RemoteDesktop.Core`)

Các thành viên phải giữ nguyên tên và chữ ký công khai (public contract) của 3 kiểu lõi này sau khi hoàn tất US02:

```csharp
namespace RemoteDesktop.Core.Protocol;

public enum MessageType : int
{
    // Xác thực (1-8)
    Auth = 1, AuthPending = 2, AuthOk = 3, AuthFail = 4,
    AuthLocked = 5, Rejected = 6, Busy = 7, ChannelAuth = 8,

    // Phiên (9-13)
    ScreenInfo = 9, Ping = 10, Pong = 11, Disconnect = 12, Error = 13,

    // Hình ảnh (20-22)
    Frame = 20, FramePart = 21, SetQuality = 22,

    // Điều khiển (30-36)
    MouseMove = 30, MousePress = 31, MouseRelease = 32, MouseWheel = 33,
    KeyPress = 34, KeyRelease = 35, TypeText = 36,

    // Hệ thống (40-47)
    ProcessList = 40, ProcessListResult = 41, Kill = 42, KillResult = 43,
    Screenshot = 44, ScreenshotResult = 45, Power = 46, PowerResult = 47,

    // Chat & Clipboard (50-51)
    Chat = 50, Clipboard = 51,

    // File (60-69)
    FileOffer = 60, FileAccept = 61, FileReject = 62, FileChunk = 63,
    FileDone = 64, FileVerified = 65, FileCancel = 66,
    ListDir = 67, ListDirResult = 68, FileGet = 69
}

public sealed record ProtocolMessage(MessageType Type, byte[] Payload)
{
    public string GetText() => System.Text.Encoding.UTF8.GetString(Payload);
    public static ProtocolMessage FromText(MessageType type, string text) =>
        new(type, System.Text.Encoding.UTF8.GetBytes(text));
    public static ProtocolMessage Empty(MessageType type) =>
        new(type, Array.Empty<byte>());
}
```
