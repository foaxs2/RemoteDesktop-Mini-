# RemoteDesktopMini

Ứng dụng điều khiển và giám sát máy tính từ xa trong mạng LAN / Wi-Fi, xây dựng bằng **C# (.NET 8) & WPF** theo mô hình ứng dụng kép (**Host / Controller**) trong một tệp thực thi duy nhất.

> **Kế hoạch Scrum, Phân cụm Wave & Biểu đồ Burndown (Google Sheets):**  
> [Mở bảng kế hoạch RemoteDesktopMini](https://docs.google.com/spreadsheets/d/1-nxrm7SygZHN7Q1s6Bhg3FawnZevI9bHfZkQgN2N3ww/edit?usp=sharing)

---

## 1. Phạm vi & Công nghệ

* **Hệ điều hành hỗ trợ:** Windows 10 / Windows 11 (x64).
* **Nền tảng:** C# 12 · .NET 8 · WPF (XAML thuần) · xUnit · GitHub Actions CI.
* **Kiến trúc mạng:** TCP/IPv4 tách **3 kênh độc lập** (`5000` Điều khiển, `5001` Hình ảnh, `5002` Truyền tệp tin).
* **Bảo mật:** Mã hóa **TLS 1.2 / 1.3** (`SslStream`), tự sinh chứng chỉ trên Host (`CertificateRequest`), xác thực vân tay **SHA-256 (TOFU)**, xác thực mật khẩu 6 ký tự (`FixedTimeEquals`), khóa IP chống dò mật khẩu và xác minh tệp tin bằng SHA-256.

---

## 2. Thành viên & Phân công vùng code

| Mã | Họ tên | Vai trò | Vùng sở hữu chính (Code Ownership) | Tiến độ |
| :-: | :--- | :--- | :--- | :--- |
| **TV1** | Quang Duy | Nhóm trưởng (PO + SM) | `RemoteDesktop.Core/*`, `TlsTransportFactory`, `AuthRateLimiter`, tối ưu kênh mạng, tích hợp & báo cáo | [`docs/progress/TV1.md`](docs/progress/TV1.md) |
| **TV2** | Quốc An | Developer | `RemoteDesktop.Host/Capture/*`, `Win32InputSimulator` (chuột), `RemoteDesktop.Controller/Rendering/*`, `spike/h264` | [`docs/progress/TV2.md`](docs/progress/TV2.md) |
| **TV3** | Lệnh Hiếu | Developer | `RemoteDesktop.App/Views/*`, bàn phím, `Chat`, `Clipboard`, `AutoReconnect`, hồ sơ giữa kì, đóng gói `.exe` | [`docs/progress/TV3.md`](docs/progress/TV3.md) |
| **TV4** | Thanh An | Developer | Kết nối TCP, xác thực mật khẩu, `SystemOps/*` (Tiến trình, Kill, Chụp ảnh, Nguồn), `Files/*` (Kênh 5002 + SHA-256) | [`docs/progress/TV4.md`](docs/progress/TV4.md) |

---

## 3. Tài liệu cốt lõi trong Repository

* [`docs/SPEC.md`](docs/SPEC.md) — Đặc tả yêu cầu, kiến trúc 5 project C# và danh mục 33 User Story (118 SP).
* [`docs/PROTOCOL.md`](docs/PROTOCOL.md) — Hợp đồng giao thức nhị phân Big-Endian, 43 `MessageType` và giới hạn Anti-OOM.
* [`AgentRules.md`](AgentRules.md) — Quy tắc bắt buộc cho AI Agent & kỷ luật Gitflow chống xung đột.
* [`docs/design/`](docs/design/) — Wireframe 5 màn hình và bảng Design Tokens xuất từ Stitch.

---

## 4. Hướng dẫn cài đặt & Chạy dự án

### Yêu cầu môi trường
* [.NET 8.0 SDK (Windows x64)](https://dotnet.microsoft.com/download/dotnet/8.0)
* Git for Windows

### Các lệnh cơ bản
```powershell
# Khôi phục gói phụ thuộc
dotnet restore RemoteDesktopMini.sln

# Biên dịch toàn bộ Solution
dotnet build RemoteDesktopMini.sln --configuration Release

# Chạy toàn bộ kiểm thử tự động (xUnit)
dotnet test RemoteDesktopMini.sln --configuration Release

# Chạy ứng dụng WPF
dotnet run --project src/RemoteDesktop.App
```

---

## 5. Quy trình làm việc hằng ngày (Gitflow + Excel + AI Agent)

1. **Xem thứ tự làm việc:** Kiểm tra sheet **`Phân cụm Song song (Wave)`** trên Google Sheets để chọn US nằm trong Wave đang mở của mình.
2. **Cập nhật trạng thái bắt đầu:** Đổi trạng thái US của mình trên sheet **`Product Backlog`** thành `In Progress`.
3. **Tách nhánh từ `develop` mới nhất:**
   ```powershell
   git checkout develop
   git pull origin develop
   git checkout -b feature/USxx-ten-ngan
   ```
4. **Triển khai & Kiểm thử:** Tuân thủ `AgentRules.md`, đảm bảo `dotnet build` và `dotnet test` xanh 100%, cập nhật `docs/progress/TVx.md`.
5. **Mở Pull Request:** Push nhánh `feature/*`, tạo PR vào `develop` (ghi rõ `Closes #<issue>` và mức độ dùng AI), chờ CI xanh + review rồi merge (`--no-ff`).
6. **Chốt tiến độ trên Google Sheets:** Sau khi PR được merge vào `develop`, đổi trạng thái US thành `Done` và **bắt buộc điền `Ngày hoàn thành`** để biểu đồ `Burndown` tự động cập nhật.

---

## 6. Bảo mật Repository

Tuyệt đối **không commit** các tệp chứng chỉ, khóa bí mật hoặc cấu hình cục bộ (`*.pfx`, `*.p12`, `*.jks`, `known_hosts.json`, `appsettings.local.json`, `logs/`). Pipeline CI sẽ tự động báo lỗi nếu phát hiện các tệp này trong Pull Request.