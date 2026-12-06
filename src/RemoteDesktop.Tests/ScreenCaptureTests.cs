using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using RemoteDesktop.Host.Capture;
using Xunit.Abstractions;

namespace RemoteDesktop.Tests;

/// <summary>US08: ScreenCaptureService — scale bilinear, nén JPEG, không rò rỉ GDI handle.</summary>
public class ScreenCaptureTests
{
    private const int GrGdiObjects = 0;
    private readonly ITestOutputHelper _output;

    public ScreenCaptureTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Theory]
    [InlineData(1920, 1080, 0.7f, 1344, 756)]
    [InlineData(1920, 1080, 1.0f, 1920, 1080)]
    [InlineData(1920, 1080, 0.5f, 960, 540)]
    [InlineData(2560, 1440, 0.7f, 1792, 1008)]
    [InlineData(3, 3, 0.1f, 1, 1)]
    public void ComputeTargetSize_ReturnsRoundedSize(int w, int h, float scale, int expectedW, int expectedH)
    {
        var size = ScreenCaptureService.ComputeTargetSize(w, h, scale);

        Assert.Equal(new Size(expectedW, expectedH), size);
    }

    [Theory]
    [InlineData(0f, 0.7f)]
    [InlineData(-0.1f, 0.7f)]
    [InlineData(1.1f, 0.7f)]
    [InlineData(0.6f, 0f)]
    [InlineData(0.6f, 1.5f)]
    [InlineData(float.NaN, 0.7f)]
    [InlineData(0.6f, float.NaN)]
    public void EncodeScaledJpeg_InvalidArguments_Throws(float quality, float scale)
    {
        using var source = CreateDesktopLikeBitmap(64, 64);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ScreenCaptureService.EncodeScaledJpeg(source, quality, scale));
    }

    [Fact]
    public void EncodeScaledJpeg_FullHd_Quality06Scale07_Returns1344x756Jpeg()
    {
        using var source = CreateDesktopLikeBitmap(1920, 1080);

        var jpeg = ScreenCaptureService.EncodeScaledJpeg(source, 0.6f, 0.7f);

        Assert.True(jpeg.Length > 2);
        Assert.Equal(0xFF, jpeg[0]); // JPEG SOI marker
        Assert.Equal(0xD8, jpeg[1]);

        using var stream = new MemoryStream(jpeg);
        using var decoded = new Bitmap(stream);
        Assert.Equal(ImageFormat.Jpeg.Guid, decoded.RawFormat.Guid);
        Assert.Equal(1344, decoded.Width);
        Assert.Equal(756, decoded.Height);
        _output.WriteLine($"Synthetic 1920x1080 @ q0.6 s0.7: {jpeg.Length / 1024.0:0.0} KB");
    }

    [Fact]
    public void EncodeScaledJpeg_HigherQuality_ProducesLargerFile()
    {
        using var source = CreateDesktopLikeBitmap(1920, 1080);

        var low = ScreenCaptureService.EncodeScaledJpeg(source, 0.3f, 0.7f);
        var mid = ScreenCaptureService.EncodeScaledJpeg(source, 0.6f, 0.7f);
        var high = ScreenCaptureService.EncodeScaledJpeg(source, 0.9f, 0.7f);

        _output.WriteLine($"q0.3={low.Length / 1024.0:0.0} KB, q0.6={mid.Length / 1024.0:0.0} KB, q0.9={high.Length / 1024.0:0.0} KB");
        Assert.True(low.Length < mid.Length);
        Assert.True(mid.Length < high.Length);
    }

    [Fact]
    public void EncodeScaledJpeg_Repeated50Times_DoesNotLeakGdiHandles()
    {
        using var source = CreateDesktopLikeBitmap(1920, 1080);
        // Lượt khởi động: nạp codec / cache nội bộ của GDI+ trước khi đo.
        ScreenCaptureService.EncodeScaledJpeg(source, 0.6f, 0.7f);

        var before = GetGdiObjectCount();
        var stopwatch = Stopwatch.StartNew();
        long totalBytes = 0;
        for (var i = 0; i < 50; i++)
        {
            totalBytes += ScreenCaptureService.EncodeScaledJpeg(source, 0.6f, 0.7f).Length;
        }

        stopwatch.Stop();
        var after = GetGdiObjectCount();

        _output.WriteLine(
            $"50 lần scale+nén: TB {stopwatch.Elapsed.TotalMilliseconds / 50:0.0} ms, " +
            $"{totalBytes / 50 / 1024.0:0.0} KB; GDI objects {before} -> {after}");
        Assert.InRange(after - before, int.MinValue, 5);
    }

    /// <summary>
    /// Benchmark chụp màn hình thật 50 lần (in thời gian/dung lượng trung bình).
    /// Trên môi trường không có desktop tương tác (CI chạy dạng service) CopyFromScreen ném Win32Exception → bỏ qua.
    /// </summary>
    [Fact]
    public void CaptureWithStats_RealScreen_Benchmark50Runs()
    {
        var service = new ScreenCaptureService(_output.WriteLine);
        CaptureResult first;
        try
        {
            first = service.CaptureWithStats(0.6f, 0.7f);
        }
        catch (Win32Exception ex)
        {
            _output.WriteLine($"Bỏ qua: không có desktop tương tác ({ex.Message}).");
            return;
        }

        var screen = ScreenCaptureService.GetPrimaryScreenSize();
        var expected = ScreenCaptureService.ComputeTargetSize(screen.Width, screen.Height, 0.7f);
        Assert.Equal(expected, new Size(first.Width, first.Height));

        var quietService = new ScreenCaptureService();
        var before = GetGdiObjectCount();
        double totalMs = 0;
        long totalBytes = 0;
        for (var i = 0; i < 50; i++)
        {
            var result = quietService.CaptureWithStats(0.6f, 0.7f);
            totalMs += result.ElapsedMs;
            totalBytes += result.Jpeg.Length;
        }

        var after = GetGdiObjectCount();
        _output.WriteLine(
            $"Màn hình {screen.Width}x{screen.Height} -> {expected.Width}x{expected.Height}: " +
            $"TB {totalMs / 50:0.0} ms, {totalBytes / 50 / 1024.0:0.0} KB; GDI objects {before} -> {after}");
        Assert.InRange(after - before, int.MinValue, 5);
    }

    /// <summary>Ảnh giả lập desktop: nền, thanh taskbar, cửa sổ, chữ và vùng gradient.</summary>
    private static Bitmap CreateDesktopLikeBitmap(int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bitmap);
        using (var background = new System.Drawing.Drawing2D.LinearGradientBrush(
                   new Rectangle(0, 0, width, height), Color.SteelBlue, Color.MidnightBlue, 45f))
        {
            g.FillRectangle(background, 0, 0, width, height);
        }

        var random = new Random(42);
        using var font = new Font(FontFamily.GenericSansSerif, 12f);
        for (var i = 0; i < 6; i++)
        {
            var rect = new Rectangle(
                random.Next(0, Math.Max(1, width - width / 3)),
                random.Next(0, Math.Max(1, height - height / 3)),
                Math.Max(1, width / 3),
                Math.Max(1, height / 3));
            g.FillRectangle(Brushes.White, rect);
            g.FillRectangle(Brushes.LightGray, rect.X, rect.Y, rect.Width, Math.Max(1, rect.Height / 12));
            for (var line = 0; line < rect.Height / 20; line++)
            {
                g.DrawString(
                    $"Dòng {line} — RemoteDesktopMini {random.Next()}",
                    font,
                    Brushes.Black,
                    rect.X + 8,
                    rect.Y + 24 + line * 18);
            }
        }

        g.FillRectangle(Brushes.Black, 0, height - Math.Max(1, height / 27), width, Math.Max(1, height / 27));
        return bitmap;
    }

    private static int GetGdiObjectCount()
    {
        using var process = Process.GetCurrentProcess();
        return (int)GetGuiResources(process.Handle, GrGdiObjects);
    }

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);
}
