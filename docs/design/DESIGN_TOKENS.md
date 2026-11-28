# Design Tokens & Hướng dẫn dịch sang WPF XAML — RemoteDesktop Mini

> **Nguồn thiết kế:** Stitch Project `RemoteDesktop Mini Launcher` (`Fluent Light` Design System)
> **Ảnh wireframe:** `docs/design/wireframes/01-launcher.png` → `05-utility-panels.png`
> **HTML tham chiếu:** `docs/design/stitch-html/01-launcher.html` → `05-utility-panels.html`

> [!IMPORTANT]
> **Quy tắc bắt buộc khi triển khai WPF (.NET 8):**
> - **KHÔNG nhúng web/HTML/CSS** (`WebView2`, `WebBrowser`, Electron...) vào ứng dụng WPF. Toàn bộ giao diện phải viết bằng **WPF XAML thuần** (`Window`, `UserControl`, `ResourceDictionary`, `Style`, `ControlTemplate`).
> - Các file trong `docs/design/stitch-html/` chỉ dùng để **tra cứu màu sắc, bố cục, khoảng cách và văn bản mẫu**.
> - Các panel phụ (Tiến trình, Truyền tệp tin, Chat) bắt buộc tách thành các cặp `.xaml` / `.xaml.cs` riêng trong `RemoteDesktop.App/Views/Panels/`.
> - Mọi cập nhật UI từ luồng nền phải đi qua `Dispatcher.InvokeAsync`.

---

## 1. Bảng mã màu Hex (Color Tokens)

Thiết kế theo phong cách **Windows 11 Fluent Light**, ưu tiên độ tương phản cao, phân cấp bằng viền mảnh `1px` (`#E2E8F0`) thay vì đổ bóng nặng.

### 1.1. Nền & Bề mặt (Background & Surface)

| Token Stitch | Mã Hex | Vai trò trong UI | Key gợi ý trong WPF (`ResourceDictionary`) |
|---|---|---|---|
| `background` | `#F8FAFC` | Nền cửa sổ ứng dụng chính, nền khu vực phụ (search bar, footer panel, hộp log/chat) | `BrushBackground` |
| `surface` | `#FFFFFF` | Nền thẻ (Card), header, toolbar, bảng dữ liệu, hộp thoại, ô nhập liệu | `BrushSurface` |
| `surface-subtle` | `#F1F5F9` | Nền thanh trạng thái đáy (`StatusBar`), header bảng `DataGrid`, badge trung tính, hover nút phụ | `BrushSurfaceSubtle` |
| `on-surface` *(viewport)* | `#0F172A` | Nền tối vùng hiển thị màn hình máy Host (tỷ lệ 16:9) & nền thanh trạng thái nổi (`Floating Pill`) | `BrushViewportDark` |

### 1.2. Viền (Borders & Dividers)

| Token Stitch | Mã Hex | Vai trò trong UI | Key gợi ý trong WPF |
|---|---|---|---|
| `outline-variant` | `#E2E8F0` | Viền mặc định 1px của cửa sổ, thẻ, ô nhập, nút phụ, đường kẻ phân cách (`Separator`) | `BrushBorderDefault` |
| `outline` | `#94A3B8` | Viền nút phụ khi hover, viền checkbox, placeholder text, dấu ngăn cách `\|` trên StatusBar | `BrushBorderHover` |
| `primary` *(focus/hover)* | `#2563EB` | Viền thẻ chọn chế độ khi hover, viền `TextBox` khi focus | `BrushBorderFocus` |
| `secondary` *(dark border)* | `#475569` | Viền thanh trạng thái nổi nền tối và khung bao màn hình remote 16:9 | `BrushBorderDark` |

### 1.3. Chữ (Typography Colors)

| Token Stitch | Mã Hex | Vai trò trong UI | Key gợi ý trong WPF |
|---|---|---|---|
| `on-background` / `on-surface` | `#0F172A` | Chữ chính (tiêu đề cửa sổ, tiêu đề thẻ, nội dung chính, giá trị IP/tên file) | `BrushTextPrimary` |
| `on-surface-variant` | `#475569` | Chữ phụ (mô tả, nhãn trường, timestamp, metadata, icon mặc định) | `BrushTextSecondary` |
| `on-primary` | `#FFFFFF` | Chữ/icon trên nút chính, nút nguy hiểm, nút đồng ý, thanh trạng thái nổi | `BrushTextOnAccent` |
| `on-primary-container` | `#1E40AF` | Chữ mật khẩu phiên (`A7K9Q2`), mã vân tay SHA-256, dòng `DataGrid` đang chọn, bong bóng chat Controller | `BrushPrimaryText` |
| `on-secondary-container` | `#334155` | Icon trong khung icon phụ (thẻ Controller ở Launcher) | `BrushSecondaryText` |

### 1.4. Nút bấm & Tương tác (Primary / Secondary / Success / Danger)

| Loại nút | Trạng thái | Nền (Background) | Chữ (Foreground) | Viền (Border) | Key gợi ý trong WPF |
|---|---|---|---|---|---|
| **Nút chính (Primary)** | Mặc định | `#2563EB` | `#FFFFFF` | — | `BrushPrimary` |
| | Hover | `#1D4ED8` | `#FFFFFF` | — | `BrushPrimaryHover` |
| | Disabled | `#2563EB` (`Opacity="0.5"`) | `#FFFFFF` | — | — |
| **Nút phụ (Secondary)** | Mặc định | `#FFFFFF` | `#0F172A` | `#E2E8F0` (1px) | `BrushSurface` / `BrushBorderDefault` |
| | Hover | `#F1F5F9` | `#0F172A` | `#94A3B8` (1px) | `BrushSurfaceSubtle` / `BrushBorderHover` |
| **Nút đồng ý (Success)** | Mặc định | `#15803D` | `#FFFFFF` | — | `BrushSuccess` |
| | Hover | `#166534` | `#FFFFFF` | — | `BrushSuccessHover` |
| **Nút nguy hiểm (Danger)** | Mặc định | `#B91C1C` | `#FFFFFF` | — | `BrushDanger` |
| | Hover | `#991B1B` | `#FFFFFF` | — | `BrushDangerHover` |
| **Nút icon / Toolbar (Ghost)** | Mặc định | `Transparent` | `#475569` / `#0F172A` | — | — |
| | Hover | `#F1F5F9` | `#0F172A` | — | `BrushSurfaceSubtle` |

### 1.5. Trạng thái & Container nhấn (Status & Semantic Containers)

| Token Stitch | Mã Hex | Vai trò trong UI | Key gợi ý trong WPF |
|---|---|---|---|
| `primary-container` | `#EFF6FF` | Nền hộp mật khẩu phiên, hộp vân tay SHA-256, nền khung icon chính, dòng chọn `DataGrid`, bong bóng chat Controller | `BrushPrimaryContainer` |
| `secondary-container` | `#F1F5F9` | Nền khung icon thẻ Controller | `BrushSecondaryContainer` |
| `success` | `#15803D` | Chấm trạng thái LAN ở Launcher, icon ổ khóa TLS trên StatusBar, nút "Cho phép" | `BrushSuccess` |
| `success-container` | `#DCFCE7` | Nền pill trạng thái "Đã kết nối" | `BrushSuccessContainer` |
| `on-success-container` | `#166534` | Chữ trên pill trạng thái "Đã kết nối" | `BrushOnSuccessContainer` |
| `live-dot` | `#22C55E` | Chấm tròn xanh sáng (`10×10`) trên thanh nổi "Đang bị điều khiển bởi..." | `BrushLiveDot` |
| `warning` | `#D97706` | Chấm tròn cam (`8×8`) trên pill "Đang chờ kết nối", icon thư mục/file nén | `BrushWarning` |
| `warning-container` | `#FEF3C7` | Nền pill trạng thái "Đang chờ kết nối" | `BrushWarningContainer` |
| `on-warning-container` | `#92400E` | Chữ trên pill trạng thái "Đang chờ kết nối" | `BrushOnWarningContainer` |
| `error` | `#B91C1C` | Nút "Ngắt kết nối", "Từ chối", "Kết thúc tiến trình (Kill)", icon PDF, hover nút đóng `X` | `BrushDanger` |

---

## 2. Font chữ & Thang cỡ chữ (Typography)

### 2.1. Ánh xạ Font sang WPF (Windows 10/11)

| Nhóm | Font trong Stitch (Web) | Font khuyến nghị trong WPF (Thuần Windows) | Ghi chú |
|---|---|---|---|
| **UI Sans-serif** | `Inter` | `Segoe UI Variable Text, Segoe UI` | Font hệ thống có sẵn trên Windows 10/11, hỗ trợ tiếng Việt đầy đủ, không tăng dung lượng `.exe` |
| **Monospace (Kỹ thuật)** | `JetBrains Mono` | `Cascadia Mono, Consolas` | Dùng cho IP, mật khẩu 6 ký tự, SHA-256, PID, bộ nhớ, đường dẫn file, log theo mốc giờ |
| **Biểu tượng (Icons)** | `Material Symbols Outlined` | `Segoe Fluent Icons` / `Segoe MDL2 Assets` hoặc `Path` vector XAML | Tuyệt đối không tải font icon từ Google Fonts CDN |

### 2.2. Thang cỡ chữ (Type Scale)

> Trong WPF, `FontSize` dùng đơn vị DIP (1 DIP = 1px ở 96 DPI), tương ứng trực tiếp với giá trị `px` bên dưới.

| Token | Font | FontSize | FontWeight | LineHeight | LetterSpacing | Ứng dụng tiêu biểu |
|---|---|---:|---|---:|---:|---|
| `headline-lg` | Sans | `20` | `SemiBold` (600) | `28` | `-0.2` | Tiêu đề cửa sổ (`RemoteDesktop Mini`, `Chế độ Host`, `Kết nối tới máy Host`) |
| `headline-md` | Sans | `16` | `SemiBold` (600) | `24` | `-0.1` | Tiêu đề thẻ chế độ, tiêu đề section (`Thông tin phiên kết nối`, `Nhật ký phiên`), tiêu đề modal TLS |
| `title-md` | Sans | `14` | `SemiBold` (600) | `20` | `0` | Tiêu đề 3 panel phụ (`Quản lý tiến trình`, `Truyền tệp tin`, `Trò chuyện phiên`), tiêu đề popup yêu cầu quyền |
| `body-md` | Sans | `14` | `Regular` (400) | `22` | `0` | Nội dung ô nhập IP, văn bản thân bài |
| `body-sm` | Sans | `13` | `Regular` (400) | `20` | `0` | Mô tả dưới tiêu đề, mô tả thẻ, tên file, nội dung bong bóng chat, dòng trạng thái đang chờ |
| `label-lg` | Sans | `14` | `Medium` (500) | `20` | `0` | Chữ trên nút lớn (`Mở chế độ Host`, `Kết nối`, `Ngắt kết nối`, `Cho phép`, `Từ chối`) |
| `label-sm` | Sans | `12` | `Medium` (500) | `16` | `0.1` | Nhãn form, nút toolbar, nút nhỏ, badge trạng thái, header bảng, thanh StatusBar, timestamp chat |
| `mono-sm` | Mono | `12` | `Medium` (500) | `16` | `0` | Đường dẫn thư mục chia sẻ, vân tay SHA-256, dòng Session Log, ô dữ liệu `DataGrid` (PID, tên tiến trình, MB) |
| `mono-lg` | Mono | `18` | `SemiBold` (600) | `24` | `0.5` | Địa chỉ IP LAN (`192.168.1.10`), ô nhập mật khẩu phiên 6 ký tự |
| `mono-xl` | Mono | `28` | `Bold` (700) | `34` | `3.0` | Mã mật khẩu phiên 6 ký tự trên màn hình Host (`A7K9Q2`) |

---

## 3. Kích thước cửa sổ, Bo góc & Khoảng cách (Layout, Radius & Spacing)

### 3.1. Kích thước cửa sổ mặc định (WPF `Window`)

| Màn hình | File Wireframe | `Width × Height` mặc định | `MinWidth × MinHeight` gợi ý | Ghi chú bố cục |
|---|---|---:|---:|---|
| 01. Launcher | `01-launcher.png` | `900 × 560` | `820 × 520` | Cửa sổ chọn chế độ, `ResizeMode="CanMinimize"` hoặc cố định tỷ lệ |
| 02. Host Mode | `02-host-mode.png` | `1000 × 680` | `900 × 620` | 2 cột bằng nhau (50% / 50%). Kèm `FloatingStatusBar` (`Topmost="True"`, `WindowStyle="None"`) và `PermissionDialog` (`Width="384"`) |
| 03. Controller Connect | `03-controller-connect.png` | Form: `440 × 520`<br>TLS Dialog: `480 × 360` | Cố định (`NoResize`) | 2 hộp thoại riêng biệt (`ConnectWindow` và `TlsTrustDialog`), mở dạng modal `ShowDialog()` |
| 04. Controller Session | `04-controller-session.png` | `1280 × 760` | `960 × 600` | Top Toolbar `Height="48"`, Viewport chiếm toàn bộ phần giữa (`*`), Bottom StatusBar `Height="30"` |
| 05. Utility Panels | `05-utility-panels.png` | Mỗi panel: `440 × 700` | `380 × 520` | 3 cửa sổ/panel phụ độc lập đặt trong `Views/Panels/` (Tiến trình, Truyền file, Chat) |

### 3.2. Bo góc (`CornerRadius`)

| Token | Giá trị (`CornerRadius`) | Áp dụng cho |
|---|---:|---|
| `sm` | `6` | Nút điều khiển cửa sổ, khung màn hình remote 16:9, checkbox |
| `DEFAULT` | `8` | **Chuẩn mặc định:** Card, Button, TextBox, Icon badge, hộp thông tin IP/mật khẩu/SHA-256, khung Log |
| `md` | `10` | Container trung gian (nếu cần) |
| `lg` | `12` | Khung cửa sổ chính, hộp thoại modal, 3 panel phụ, bong bóng chat |
| `full` | `999` (hoặc `Height/2`) | Status pill, thanh trạng thái nổi (`Floating Pill`), chấm trạng thái (`Ellipse`), thanh `ProgressBar` |

### 3.3. Hệ thống khoảng cách (`Margin` / `Padding`) — Lưới 4px / 8px

| Token | Giá trị (DIP) | Áp dụng tiêu biểu |
|---|---:|---|
| `gutter-xs` | `4` | Khoảng cách nhãn–input, khoảng cách nút trong toolbar, khoảng cách trong pill |
| `gutter-sm` | `8` | Khoảng cách icon–chữ trong nút, khoảng cách giữa 2 nút hành động, giữa các khối nhỏ |
| `gutter-md` | `16` | Padding ngang toolbar/statusbar/panel, khoảng cách giữa các trường trong form, padding hộp SHA-256 & card tiến độ |
| `gutter-lg` | `24` | Padding trong Card chính (`Padding="24"`), khoảng cách giữa 2 cột chính (Launcher, Host, Utility Panels) |
| `gutter-xl` / `page-margin` | `32` | Padding ngang Header/Footer của Launcher, lề ngoài khung workspace |

### 3.4. Kích thước chuẩn Control thường dùng

- **Button lớn (`Primary` / `Secondary`):** `Padding="16,10"`, `Height="40"`, `CornerRadius="8"`.
- **Button nhỏ (Copy, Đổi mật khẩu, Làm mới, Hủy):** `Padding="12,6"`, `Height="32"`, `CornerRadius="8"`.
- **Toolbar Button (`ControllerWindow`):** `Height="32"`, `Padding="10,0"`, `CornerRadius="8"`.
- **Icon Button vuông:** `Width="32" Height="32"` (hoặc `28×28` trên title bar panel), `CornerRadius="6"`–`8`.
- **TextBox / PasswordBox:** `Padding="12,8"`, `Height="38"`–`40"`, `BorderThickness="1"`, `CornerRadius="8"`.
- **Hiệu ứng chuyển trạng thái (`Trigger` / `VisualStateManager`):** `120ms` (`EaseOut`), không dùng animation lặp trang trí.

---

## 4. Danh sách Control WPF tương ứng cho từng màn hình

### Màn hình 01 — Launcher (`LauncherWindow.xaml`)
*Tham chiếu:* `docs/design/wireframes/01-launcher.png` · `docs/design/stitch-html/01-launcher.html`

- **Khung gốc:** `Window` (`900×560`, `Background="#F8FAFC"`) → `Grid` 3 hàng (`Auto`, `*`, `Auto`).
- **Hàng 0 — Header (`Border`, `Background="#FFFFFF"`, `BorderThickness="0,0,0,1"`, `BorderBrush="#E2E8F0"`, `Padding="32,16,32,24"`):**
  - Trái (`StackPanel Horizontal`): Icon container (`Border 44×44`, `Background="#2563EB"`, `CornerRadius="8"`) + `StackPanel Vertical` gồm `TextBlock` tiêu đề (`RemoteDesktop Mini`, `20px SemiBold`) và phụ đề (`Điều khiển & giám sát máy tính trong mạng LAN (TLS)`, `13px`).
  - Phải: Status Badge (`Border`, `CornerRadius="999"`, `Background="#F1F5F9"`, `BorderBrush="#E2E8F0"`) chứa `Ellipse` (`6×6`, `#15803D`) + `TextBlock` (`Windows 10/11 · LAN`, `12px`).
- **Hàng 1 — Khu vực chọn chế độ (`Grid`, `Margin="32,24"`, 2 cột `1*` / `1*`, khoảng cách `24`):**
  - **Cột 0 — Thẻ Host (`Border`, `Background="#FFFFFF"`, `BorderBrush="#E2E8F0"`, `CornerRadius="8"`, `Padding="24"`):**
    - Icon container (`Border 48×48`, `Background="#EFF6FF"`, icon `#2563EB`), `TextBlock` tiêu đề (`Cho phép điều khiển máy này (Host)`, `16px SemiBold`), `TextBlock` mô tả (`TextWrapping="Wrap"`, `13px`), nút `Button` Primary full-width (`Mở chế độ Host`, `#2563EB`).
  - **Cột 1 — Thẻ Controller (`Border` cùng style):**
    - Icon container (`Border 48×48`, `Background="#F1F5F9"`, icon `#334155`), `TextBlock` tiêu đề (`Điều khiển máy khác (Controller)`), `TextBlock` mô tả, nút `Button` Secondary full-width (`Mở chế độ Controller`, `#FFFFFF` + viền `#E2E8F0`).
- **Hàng 2 — Footer bảo mật (`Border`, `Background="#FFFFFF"`, `BorderThickness="0,1,0,0"`, `Padding="32,16"`):**
  - `StackPanel Horizontal` căn giữa: Icon khiên (`#2563EB`) + `TextBlock` (`Mã hóa đầu cuối TLS · Xác thực vân tay SHA-256`, `12px`).

---

### Màn hình 02 — Chế độ Host (`HostWindow.xaml` + `HostStatusPillWindow.xaml` + `PermissionPromptDialog.xaml`)
*Tham chiếu:* `docs/design/wireframes/02-host-mode.png` · `docs/design/stitch-html/02-host-mode.html`

- **Cửa sổ chính `HostWindow` (`1000×680`, `Background="#F8FAFC"`):**
  - **Top Bar (`Border`, `Background="#FFFFFF"`, `BorderThickness="0,0,0,1"`, `Padding="24,16"`):**
    - Trái: Icon badge (`40×40`, `#2563EB`) + `TextBlock` (`Chế độ Host`, `20px SemiBold`).
    - Phải: Status Pill (`Border`, `CornerRadius="999"`, `Background="#FEF3C7"`, `Ellipse 8×8 #D97706` + `TextBlock` `Đang chờ kết nối` `#92400E` — đổi sang `#DCFCE7` / `#166534` khi đã kết nối) + nút `Button` Danger (`Ngắt kết nối`, `#B91C1C`).
  - **Nội dung chính (`Grid`, `Margin="24"`, 2 cột `1*` / `1*`, khoảng cách `24`):**
    - **Cột 0 — Card `Thông tin phiên kết nối` (`Border`, `Background="#FFFFFF"`, `Padding="24"`):**
      1. Header card: `TextBlock` (`Thông tin phiên kết nối`) + nhãn `TLS 1.3`.
      2. Khối **Địa chỉ IP LAN**: `TextBlock` nhãn + `Border` (`#F8FAFC`) chứa `TextBlock` (`192.168.1.10`, `Mono 18px`) + `Button` Secondary (`Sao chép`).
      3. Khối **Mật khẩu phiên**: `TextBlock` nhãn + `Border` (`#EFF6FF`) chứa `TextBlock` (`A7K9Q2`, `Mono 28px Bold`, `#1E40AF`) + 2 `Button` Secondary (`Sao chép`, `Đổi mật khẩu`).
      4. Khối **Thư mục chia sẻ (File)**: `TextBlock` nhãn + `Border` (`#F8FAFC`) chứa `TextBlock` đường dẫn (`Mono 12px`, `TextTrimming="CharacterEllipsis"`) + `Button` Secondary (`Chọn thư mục...`, mở `OpenFolderDialog`).
      5. Khối **Vân tay chứng chỉ TLS (SHA-256)**: Icon khiên + nhãn + `Border` (`#F8FAFC`) chứa `TextBlock` chuỗi SHA-256 (`Mono 12px`) + nhãn `Đã xác thực cục bộ`.
    - **Cột 1 — Card `Nhật ký phiên (Session Log)` (`Border`, `Background="#FFFFFF"`, `Padding="24"`):**
      - Header card: `TextBlock` (`Nhật ký phiên (Session Log)`) + bộ đếm sự kiện (`4 sự kiện`).
      - Danh sách log: `ListBox` hoặc `ItemsControl` bọc trong `ScrollViewer` (`Background="#F8FAFC"`, `BorderBrush="#E2E8F0"`, `CornerRadius="8"`), mỗi dòng hiển thị `TextBlock` `Mono 12px` có đường phân cách `1px`.
- **Cửa sổ nổi `HostStatusPillWindow` (`WindowStyle="None"`, `AllowsTransparency="True"`, `Topmost="True"`):**
  - `Border` (`Background="#0F172A"`, `BorderBrush="#475569"`, `CornerRadius="999"`, `Padding="16,8"`) chứa `Ellipse` (`10×10`, `#22C55E`) + `TextBlock` (`Đang bị điều khiển bởi 192.168.1.20`, `#FFFFFF`) + `Button` pill đỏ (`Ngắt kết nối`, `#B91C1C`, `CornerRadius="999"`).
- **Hộp thoại xác nhận quyền `PermissionPromptDialog` (`Width="384"`, `WindowStyle="None"` hoặc `ToolWindow`, `Topmost="True"`):**
  - Icon khiên (`36×36`, `#EFF6FF`) + `TextBlock` (`Yêu cầu điều khiển từ 192.168.1.20`, `14px SemiBold`) + `TextBlock` đếm ngược (`Tự động từ chối sau 24s`, `13px`) + `Grid` 2 cột gồm nút `Button` Success (`Cho phép`, `#15803D`) và nút `Button` Danger (`Từ chối`, `#B91C1C`).

---

### Màn hình 03 — Kết nối Controller (`ConnectWindow.xaml` + `TlsTrustDialog.xaml`)
*Tham chiếu:* `docs/design/wireframes/03-controller-connect.png` · `docs/design/stitch-html/03-controller-connect.html`

- **Cửa sổ 1 — `ConnectWindow` (`Width="440"`, `SizeToContent="Height"`, `Background="#FFFFFF"`):**
  - Header: Icon mạng (`36×36`, `#EFF6FF`) + `TextBlock` (`Kết nối tới máy Host`, `20px SemiBold`).
  - Trường **Địa chỉ IP máy Host**: `Label` (`12px`) + `TextBox` (`Mono 14px`, gợi ý `192.168.1.10`) + `TextBlock` chú thích (`Cổng mặc định: 5000 (LAN / Wi-Fi)`, `12px`, `#475569`).
  - Trường **Mật khẩu phiên (6 ký tự)**: `Label` + `TextBox` (`MaxLength="6"`, `Mono 18px SemiBold`, `CharacterCasing="Upper"`).
  - Tùy chọn: `CheckBox` (`Ghi nhớ địa chỉ IP lần sau`).
  - Hành động: `Button` Primary full-width (`Kết nối`, `IsDefault="True"`) + `Button` Secondary full-width (`Quay lại`, `IsCancel="True"`).
  - Trạng thái nội tuyến (hiện khi đang chờ Host duyệt): `StackPanel Horizontal` căn giữa gồm vòng xoay tiến trình (hoặc `ProgressBar IsIndeterminate="True"`) + `TextBlock` (`Đang chờ chủ máy xác nhận...`, `13px`).
- **Cửa sổ 2 — `TlsTrustDialog` (`Width="480"`, `SizeToContent="Height"`, modal `ShowDialog()`):**
  - Header: Icon khiên (`44×44`, `#EFF6FF`) + `TextBlock` (`Xác nhận chứng chỉ bảo mật (Lần đầu kết nối)`, `16px SemiBold`, `TextWrapping="Wrap"`).
  - Cảnh báo: `TextBlock` (`Đối chiếu mã vân tay SHA-256 bên dưới với màn hình máy Host...`, `13px`).
  - Khung mã vân tay: `Border` (`Background="#EFF6FF"`, `BorderBrush="#E2E8F0"`, `CornerRadius="8"`, `Padding="16"`) chứa `TextBlock` nhãn (`Vân tay SHA-256`) + `TextBox IsReadOnly="True"` (`Mono 12px`, `#1E40AF`, `TextWrapping="Wrap"`, cho phép bôi đen/copy).
  - Hành động (`Grid` 2 cột): `Button` Secondary (`Hủy kết nối`) và `Button` Primary (`Tin cậy & Tiếp tục`).

---

### Màn hình 04 — Phiên điều khiển (`ControllerWindow.xaml`)
*Tham chiếu:* `docs/design/wireframes/04-controller-session.png` · `docs/design/stitch-html/04-controller-session.html`

- **Khung gốc:** `Window` (`1280×760`) → `DockPanel` hoặc `Grid` 3 hàng (`48`, `*`, `30`).
- **Hàng 0 — Top Toolbar (`Border`, `Height="48"`, `Background="#FFFFFF"`, `BorderThickness="0,0,0,1"`, `Padding="16,0"`):**
  - Nhóm trái (`StackPanel Horizontal`, khoảng cách `4`):
    - `Button` (Ghost): `Tiến trình` (mở `ProcessManagerPanel`)
    - `Button` (Ghost): `Chụp ảnh` (gửi lệnh chụp màn hình Host)
    - `Button` / `Menu` dropdown: `Nguồn ▾` (`ContextMenu`: Khóa màn hình, Khởi động lại, Tắt máy)
    - `Button` (Ghost): `Truyền file` (mở `FileTransferPanel`)
    - `Button` (Ghost): `Chat` + chấm xanh dương (`Ellipse 8×8`, `#2563EB`, `Visibility` binding khi có tin chưa đọc)
    - `Rectangle` ngăn cách (`Width="1" Height="20" Fill="#E2E8F0" Margin="4,0"`)
    - `ComboBox` (hoặc `Button` + `ContextMenu`): `Chất lượng: Trung bình ▾` (`Thấp / Trung bình / Cao`)
  - Nhóm phải (`StackPanel Horizontal`, khoảng cách `8`):
    - `Button` icon (`32×32`): `Toàn màn hình` (`ToolTip="Toàn màn hình"`)
    - `Button` Danger (`Height="32"`, `#B91C1C`): `Ngắt kết nối`
- **Hàng 1 — Main Viewport (`Border`, `Background="#0F172A"`, `Padding="16"`):**
  - `Viewbox` hoặc `Grid` căn giữa giữ đúng tỷ lệ khung hình Host (`Stretch="Uniform"`), bên trong là control `Image` (bind `WriteableBitmap`, `RenderOptions.BitmapScalingMode="HighQuality"`, `Focusable="True"`) để hiển thị luồng khung hình và bắt sự kiện chuột/bàn phím.
- **Hàng 2 — Bottom StatusBar (`Border`, `Height="30"`, `Background="#F1F5F9"`, `BorderThickness="0,1,0,0"`, `Padding="16,0"`):**
  - Trái: Icon khóa (`#15803D`) + `TextBlock` (`TLS 1.3 · 192.168.1.10`, `12px`).
  - Giữa: `TextBlock` (`Độ phân giải: 1920×1080`, `12px`, `#475569`).
  - Phải (`StackPanel Horizontal`): `FPS: 14` | `Ping: 6 ms` | `JPEG 60%` (các `TextBlock` `12px`, ngăn cách bởi `|` màu `#94A3B8`).

---

### Màn hình 05 — 3 Panel công cụ tiện ích (`Views/Panels/`)
*Tham chiếu:* `docs/design/wireframes/05-utility-panels.png` · `docs/design/stitch-html/05-utility-panels.html`

> Mỗi panel là một `Window` hoặc `UserControl` độc lập, đặt trong `RemoteDesktop.App/Views/Panels/`.

#### Panel A — Quản lý tiến trình (`ProcessManagerPanel.xaml`)
- **Title Bar:** Icon chip (`28×28`, `#EFF6FF`) + `TextBlock` (`Quản lý tiến trình (Host)`, `14px SemiBold`) + nút đóng `X`.
- **Thanh tìm kiếm (`Border`, `Background="#F8FAFC"`, `Padding="16"`):** `TextBox` tìm kiếm có icon kính lúp (`Tìm theo tên tiến trình...`) + `Button` Secondary (`Làm mới`).
- **Bảng dữ liệu:** `DataGrid` (`AutoGenerateColumns="False"`, `IsReadOnly="True"`, `SelectionMode="Single"`, `HeadersVisibility="Column"`, `GridLinesVisibility="Horizontal"`, `HorizontalGridLinesBrush="#E2E8F0"`):
  - Cột `PID` (`Mono 12px`, `#475569`)
  - Cột `Tên tiến trình` (`Mono 12px`, `#0F172A`, `Width="*"`)
  - Cột `Bộ nhớ (MB)` (`Mono 12px`, căn phải)
  - Dòng đang chọn (`DataGridRow.IsSelected`): `Background="#EFF6FF"`, `Foreground="#1E40AF"`.
- **Footer (`Background="#F8FAFC"`, `Padding="16"`):** `TextBlock` (`Đã chọn: PID 4120`) + `Button` Danger (`Kết thúc tiến trình (Kill)`, `#B91C1C`).

#### Panel B — Truyền tệp tin (`FileTransferPanel.xaml`)
- **Title Bar:** Icon thư mục chia sẻ + `TextBlock` (`Truyền tệp tin (Kênh 5002)`, `14px SemiBold`) + nút đóng `X`.
- **Chuyển tab:** `TabControl` (2 `TabItem`: `Gửi file lên Host` và `Tải file từ thư mục chia sẻ`; tab active có gạch chân `2px` màu `#2563EB`, chữ `#2563EB`).
- **Danh sách tệp:** `ListBox` / `ItemsControl` trong `ScrollViewer`, mỗi dòng gồm icon loại file (PDF `#B91C1C`, ZIP `#D97706`, TXT `#475569`, DOCX `#2563EB`) + `TextBlock` tên file (`13px`) + `TextBlock` dung lượng & thời gian (`12px`, `#475569`) + `Button` icon tải xuống (`32×32`, viền `#E2E8F0`, icon `#2563EB`).
- **Card tiến độ ở đáy (`Border`, `Background="#FFFFFF"`, `BorderBrush="#E2E8F0"`, `CornerRadius="8"`, `Padding="16"`):**
  - Hàng 1: Tên file & dung lượng (`baocao_doan.pdf (20.4 MB)`) + phần trăm (`68%`, `#2563EB`).
  - Hàng 2: `ProgressBar` (`Height="8"`, nền `#F1F5F9`, thanh chạy `#2563EB`, `CornerRadius="4"`).
  - Hàng 3: Trạng thái (`Đang kiểm tra SHA-256...`) + `Button` Secondary (`Hủy`).

#### Panel C — Trò chuyện phiên (`ChatPanel.xaml`)
- **Title Bar:** Icon chat + `TextBlock` (`Trò chuyện phiên (Chat)`, `14px SemiBold`) + nút đóng `X`.
- **Luồng tin nhắn (`ScrollViewer`, `Background="#F8FAFC"`, `Padding="16"`):** `ItemsControl` hiển thị danh sách bong bóng chat (`MaxWidth` ~85%):
  - Tin nhắn từ **Host** (căn trái `HorizontalAlignment="Left"`): `Border` (`Background="#FFFFFF"`, `BorderBrush="#E2E8F0"`, `CornerRadius="12"`, `Padding="12,8"`, chữ `#0F172A`) + nhãn thời gian `Host · 14:03` (`12px`, `#475569`).
  - Tin nhắn từ **Controller** (căn phải `HorizontalAlignment="Right"`): `Border` (`Background="#EFF6FF"`, `BorderBrush="#E2E8F0"`, `CornerRadius="12"`, `Padding="12,8"`, chữ `#1E40AF`) + nhãn thời gian `Controller · 14:04`.
- **Thanh nhập tin ở đáy (`Border`, `Background="#FFFFFF"`, `BorderThickness="0,1,0,0"`, `Padding="16"`):** `TextBox` (`Nhập tin nhắn...`, `Background="#F8FAFC"`) + `Button` Primary (`Gửi`, `#2563EB`).
