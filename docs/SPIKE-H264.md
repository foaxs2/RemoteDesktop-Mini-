# SPIKE-H264 — Thử truyền hình bằng H.264 (US22)

* **Người thực hiện:** TV2 (Quốc An) · **Nhánh:** làm trên `spike/h264`, đưa vào `develop` qua `feature/US22-spike-h264` (quyết định của TV2 — công cụ nằm ngoài `RemoteDesktopMini.sln`, không ảnh hưởng sản phẩm/CI) · **Giới hạn thời gian:** tối đa **8 giờ**
* **Câu hỏi cần trả lời:** Truyền màn hình bằng video H.264 (FFmpeg `gdigrab` → `libx264 ultrafast zerolatency`) có đủ tốt hơn JPEG từng khung để tích hợp ở `US28` không?
* **Quy tắc dừng:** Quá 8 giờ mà Controller chưa lên hình → dừng ngay, kết luận **No-go** (chuyển `US28` sang hỗ trợ đa màn hình).
* **Trạng thái:** ⏳ Đã có công cụ đo — **chờ đo trên 2 laptop thật** rồi điền bảng ở mục 4.

| Mốc | Thời gian dùng | Ghi chú |
| :--- | :-: | :--- |
| Chuẩn bị công cụ spike + tài liệu | ~1 giờ | Đã có trên `develop` (`spike/H264Spike/`) |
| Cài FFmpeg, chạy thử 2 máy | … giờ | |
| Đo 3 tình huống × 2 codec | … giờ | |
| **Tổng (≤ 8 giờ)** | **… giờ** | |

---

## 1. Thiết kế spike

```text
Host (ffmpeg)                                         Controller (ffplay)
gdigrab desktop @20fps → scale 0.7 → libx264          TCP 5003 → stdin ffplay
ultrafast zerolatency, bf=0, g=20, 2 Mbps        ──►  -fflags nobuffer -flags low_delay
→ MPEG-TS → stdout → TCP 5003 (luồng byte thô)         -framedrop -probesize 32 -analyzeduration 0
```

* Công cụ: [`spike/H264Spike/Program.cs`](../spike/H264Spike/Program.cs) — console .NET 8 **độc lập**, **không** nằm trong `RemoteDesktopMini.sln` nên không ảnh hưởng build/test/CI.
* Để so sánh công bằng, cùng công cụ có chế độ `--codec mjpeg` (JPEG từng khung — gần với cách `US08`/`US09` đang làm) chạy trên **cùng đường ống** FFmpeg → TCP → ffplay.
* Mỗi giây công cụ in **KB/s** và **%CPU** của tiến trình `ffmpeg` (Host) / `ffplay` (Controller); Ctrl+C in dòng **TỔNG KẾT** (trung bình KB/s, CPU TB/max).
* Kênh spike dùng **cổng riêng 5003** và luồng byte thô — **không** thêm/sửa `MessageType` của `RemoteDesktop.Core` (đã khóa sau `US02`). Nếu Go, `US28` phải đề xuất cho TV1 cách đóng gói H.264 vào giao thức (ví dụ gói `FRAME` chứa NAL unit) trước khi tích hợp.
* FFmpeg được gọi bằng `ProcessStartInfo.ArgumentList`, `UseShellExecute = false` — không qua `cmd.exe /c`.

## 2. Chuẩn bị (con người làm)

1. Cài FFmpeg bản Windows có `libx264` (ví dụ `winget install Gyan.FFmpeg`) trên **cả 2 máy**; mở PowerShell mới, kiểm tra `ffmpeg -version` và `ffplay -version`.
2. Ghi lại **dung lượng** `ffmpeg.exe` + `ffplay.exe` (chuột phải → Properties) vào mục 4.3.
3. Trên máy Host mở tường lửa cổng TCP `5003` (hoặc bấm *Allow* khi Windows hỏi lần đầu).
4. Cả 2 máy cắm sạc, cùng mạng Wi-Fi/LAN; ghi lại cấu hình máy (CPU, RAM, độ phân giải, Scale) vào mục 4.1.

## 3. Cách đo

Mỗi codec (`h264`, `mjpeg`) × 3 tình huống, mỗi tình huống đo **60 giây**:

| Tình huống | Thao tác trên Host |
| :--- | :--- |
| **A. Đứng yên** | Để Desktop đứng yên |
| **B. Gõ chữ** | Gõ liên tục trong Notepad |
| **C. Phát video** | Phát video YouTube toàn màn hình (720p) |

```powershell
# Máy Host (đổi --codec mjpeg cho lượt so sánh)
dotnet run --project spike/H264Spike -c Release -- host --codec h264 --fps 20 --bitrate 2M --scale 0.7

# Máy Controller
dotnet run --project spike/H264Spike -c Release -- controller --host <IP Host>
```

* **KB/s, %CPU:** lấy dòng `TỔNG KẾT` khi Ctrl+C ở cả 2 máy.
* **FPS:** đối chiếu chuyển động trong cửa sổ ffplay; có thể thêm `-stats` khi cần, hoặc đếm khung trên đoạn quay màn hình 10 s.
* **Độ trễ:** trên Host mở *Clock → Stopwatch* chạy mili-giây; đặt 2 laptop cạnh nhau, chụp **1 ảnh điện thoại** bao cả màn Host và cửa sổ ffplay → độ trễ = số trên Host − số trên Controller. Chụp 5 lần, lấy trung bình.

## 4. Kết quả đo

### 4.1. Môi trường

| Mục | Host | Controller |
| :--- | :--- | :--- |
| CPU / RAM | … | … |
| Độ phân giải / Scale | … | … |
| Mạng | … (Wi-Fi 5 GHz / LAN) | … |
| Phiên bản FFmpeg | … | … |

### 4.2. Số liệu

| Codec | Tình huống | FPS | Độ trễ TB (ms) | %CPU Host (ffmpeg) | %CPU Controller (ffplay) | KB/s TB |
| :--- | :--- | :-: | :-: | :-: | :-: | :-: |
| MJPEG | A. Đứng yên | … | … | … | … | … |
| MJPEG | B. Gõ chữ | … | … | … | … | … |
| MJPEG | C. Phát video | … | … | … | … | … |
| H.264 | A. Đứng yên | … | … | … | … | … |
| H.264 | B. Gõ chữ | … | … | … | … | … |
| H.264 | C. Phát video | … | … | … | … | … |

### 4.3. Dung lượng tăng thêm khi đóng gói

| Thành phần | Dung lượng |
| :--- | :-: |
| `ffmpeg.exe` (Host) | … MB |
| `ffplay.exe` hoặc thư viện giải mã (Controller) | … MB |
| **Tổng tăng thêm so với `RemoteDesktopMini.exe`** | **… MB** |

## 5. Tiêu chí Go / No-go (chốt tại Sprint Review 2)

**Go** khi đạt **tất cả**:

1. Lên hình ổn định trên 2 máy thật trong ≤ 8 giờ spike.
2. Tình huống C: H.264 **≥ 20 FPS** (tiêu chí `US28`) và mượt hơn rõ rệt so với MJPEG.
3. Độ trễ TB H.264 **≤ 300 ms** (ngưỡng cảm nhận chuột của `US21`).
4. %CPU `ffmpeg` trên Host **≤ 30%** ở tình huống C (không làm Host ì).
5. Dung lượng tăng thêm chấp nhận được cho bản `.exe` nộp (`US31`), và nhóm chấp nhận điều kiện giấy phép: `libx264` là **GPL** — phải phát hành kèm mã nguồn / ghi công nếu đóng gói FFmpeg build GPL.
6. Có hướng tích hợp không cần đổi `MessageType` đã khóa, hoặc TV1 đồng ý bổ sung.

Thiếu **bất kỳ** điều nào → **No-go**: `US28` chuyển sang chọn Màn hình 1 / Màn hình 2 trên Host.

## 6. Kết luận

* **Quyết định:** ⏳ *Chưa chốt — chờ số liệu mục 4.*
* **Lý do chính:** …
* **Ảnh hưởng tới `US28`:** …
* **Câu trả lời vấn đáp gợi ý (JPEG vs H.264):** JPEG nén từng khung độc lập (intra-only) nên đơn giản, chịu mất khung tốt, nhưng tốn băng thông khi màn hình đổi nhiều; H.264 nén liên khung (I/P-frame, bù chuyển động) nên tiết kiệm băng thông và mượt hơn khi phát video, đổi lại tốn CPU mã hóa, phụ thuộc thư viện ngoài (FFmpeg/libx264, giấy phép GPL) và một khung lỗi có thể ảnh hưởng các khung sau cho tới I-frame kế tiếp.
