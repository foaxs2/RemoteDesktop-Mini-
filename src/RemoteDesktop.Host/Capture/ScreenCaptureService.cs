using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace RemoteDesktop.Host.Capture;

/// <summary>
/// Kết quả một lần chụp + nén: ảnh JPEG, kích thước sau scale và thời gian xử lý.
/// </summary>
public sealed record CaptureResult(byte[] Jpeg, int Width, int Height, double ElapsedMs)
{
    public double SizeKb => Jpeg.Length / 1024.0;
}

/// <summary>
/// US08: chụp màn hình chính bằng GDI+ (<see cref="Graphics.CopyFromScreen(int, int, int, int, Size)"/>),
/// thu nhỏ bilinear theo <c>scale</c> và nén JPEG theo <c>quality</c>.
/// Mọi Bitmap/Graphics/MemoryStream đều được giải phóng bằng <c>using</c> để không rò rỉ GDI handle.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ScreenCaptureService
{
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;

    private static readonly ImageCodecInfo JpegCodec =
        ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    private readonly Action<string>? _log;

    /// <param name="log">Callback ghi log tùy chọn (thời gian ms + dung lượng KB mỗi khung).</param>
    public ScreenCaptureService(Action<string>? log = null)
    {
        _log = log;
    }

    /// <summary>Chụp màn hình chính, trả về mảng byte JPEG.</summary>
    /// <param name="quality">Chất lượng JPEG trong khoảng (0, 1], ví dụ 0.6.</param>
    /// <param name="scale">Tỉ lệ thu nhỏ trong khoảng (0, 1], ví dụ 0.7.</param>
    public byte[] Capture(float quality, float scale) => CaptureWithStats(quality, scale).Jpeg;

    /// <summary>Chụp màn hình chính, trả về JPEG kèm kích thước và thời gian xử lý.</summary>
    public CaptureResult CaptureWithStats(float quality, float scale)
    {
        ValidateArguments(quality, scale);

        var stopwatch = Stopwatch.StartNew();
        using var screenBitmap = CaptureScreen();
        var target = ComputeTargetSize(screenBitmap.Width, screenBitmap.Height, scale);
        var jpeg = EncodeScaledJpeg(screenBitmap, quality, scale);
        stopwatch.Stop();

        var result = new CaptureResult(jpeg, target.Width, target.Height, stopwatch.Elapsed.TotalMilliseconds);
        _log?.Invoke(
            $"[Capture] {screenBitmap.Width}x{screenBitmap.Height} -> {result.Width}x{result.Height}, " +
            $"q={quality:0.##}, {result.ElapsedMs:0.0} ms, {result.SizeKb:0.0} KB");
        return result;
    }

    /// <summary>
    /// Chụp màn hình chính thành <see cref="Bitmap"/> thô (chưa scale/nén).
    /// Người gọi phải tự <see cref="Bitmap.Dispose()"/> sau khi sử dụng.
    /// </summary>
    public Bitmap CaptureScreen()
    {
        var screen = GetPrimaryScreenSize();
        return CaptureRegion(new Rectangle(0, 0, screen.Width, screen.Height));
    }

    /// <summary>
    /// US28: chụp một vùng trên desktop ảo (ví dụ Màn hình 2 nằm ở <c>X = 1920</c> hoặc tọa độ âm).
    /// Người gọi phải tự <see cref="Bitmap.Dispose()"/>.
    /// </summary>
    public Bitmap CaptureRegion(Rectangle bounds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bounds.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bounds.Height);
        var screenBitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        try
        {
            using var graphics = Graphics.FromImage(screenBitmap);
            graphics.CopyFromScreen(bounds.X, bounds.Y, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
            return screenBitmap;
        }
        catch
        {
            screenBitmap.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Thu nhỏ ảnh nguồn theo <paramref name="scale"/> (bilinear) rồi nén JPEG.
    /// Tách riêng khỏi bước chụp để kiểm thử được mà không cần màn hình thật.
    /// </summary>
    public static byte[] EncodeScaledJpeg(Bitmap source, float quality, float scale)
    {
        ArgumentNullException.ThrowIfNull(source);
        ValidateArguments(quality, scale);

        var target = ComputeTargetSize(source.Width, source.Height, scale);
        if (target.Width == source.Width && target.Height == source.Height)
        {
            return EncodeJpeg(source, quality);
        }

        using var scaled = ScaleTo(source, target);
        return EncodeJpeg(scaled, quality);
    }

    /// <summary>
    /// US27: thu nhỏ bilinear về đúng <paramref name="target"/>, luôn trả ảnh 24bpp mới (người gọi tự Dispose).
    /// </summary>
    public static Bitmap ScaleTo(Bitmap source, Size target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(target.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(target.Height);

        var scaled = new Bitmap(target.Width, target.Height, PixelFormat.Format24bppRgb);
        try
        {
            using var graphics = Graphics.FromImage(scaled);
            using var attributes = new ImageAttributes();
            graphics.InterpolationMode = InterpolationMode.Bilinear;
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            // Tránh viền đen/mờ ở mép ảnh khi nội suy.
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(
                source,
                new Rectangle(0, 0, target.Width, target.Height),
                0, 0, source.Width, source.Height,
                GraphicsUnit.Pixel,
                attributes);
            return scaled;
        }
        catch
        {
            scaled.Dispose();
            throw;
        }
    }

    /// <summary>US27: nén JPEG một ảnh (không scale) — dùng cho từng ô <c>FRAME_PART</c>.</summary>
    public static byte[] EncodeJpegOnly(Bitmap bitmap, float quality)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ValidateArguments(quality, 1f);
        return EncodeJpeg(bitmap, quality);
    }

    /// <summary>Tính kích thước sau scale (làm tròn, tối thiểu 1 px). Ví dụ 1920x1080 × 0.7 = 1344x756.</summary>
    public static Size ComputeTargetSize(int width, int height, float scale)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ValidateScale(scale);

        return new Size(
            Math.Max(1, (int)Math.Round(width * (double)scale)),
            Math.Max(1, (int)Math.Round(height * (double)scale)));
    }

    /// <summary>Độ phân giải màn hình chính (pixel vật lý khi tiến trình bật DPI Awareness PerMonitorV2).</summary>
    public static Size GetPrimaryScreenSize()
    {
        var width = GetSystemMetrics(SmCxScreen);
        var height = GetSystemMetrics(SmCyScreen);
        if (width <= 0 || height <= 0)
        {
            throw new Win32Exception("Không lấy được độ phân giải màn hình chính.");
        }

        return new Size(width, height);
    }

    private static byte[] EncodeJpeg(Bitmap bitmap, float quality)
    {
        using var encoderParameters = new EncoderParameters(1);
        using var qualityParameter = new EncoderParameter(Encoder.Quality, (long)Math.Round(quality * 100f));
        encoderParameters.Param[0] = qualityParameter;

        using var stream = new MemoryStream();
        bitmap.Save(stream, JpegCodec, encoderParameters);
        return stream.ToArray();
    }

    private static void ValidateArguments(float quality, float scale)
    {
        if (!(quality > 0f && quality <= 1f))
        {
            throw new ArgumentOutOfRangeException(nameof(quality), quality, "quality phải nằm trong khoảng (0, 1].");
        }

        ValidateScale(scale);
    }

    private static void ValidateScale(float scale)
    {
        if (!(scale > 0f && scale <= 1f))
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "scale phải nằm trong khoảng (0, 1].");
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
