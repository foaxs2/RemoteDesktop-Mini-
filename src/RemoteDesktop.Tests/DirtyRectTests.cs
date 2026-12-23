using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RemoteDesktop.Controller.Rendering;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Security;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Capture;
using Xunit.Abstractions;
using Brushes = System.Drawing.Brushes;
using Color = System.Drawing.Color;
using FontFamily = System.Drawing.FontFamily;
using PixelFormat = System.Drawing.Imaging.PixelFormat;
using PixelFormats = System.Windows.Media.PixelFormats;
using Rectangle = System.Drawing.Rectangle;

namespace RemoteDesktop.Tests;

/// <summary>US27: lưới ô thay đổi (Host), ghép ô (Controller), SET_QUALITY và luồng FRAME_PART đầu-cuối.</summary>
public class DirtyRectTests
{
    private static readonly StreamQuality Exact = new(0.9f, 1.0f, 20);
    private readonly ITestOutputHelper _output;

    public DirtyRectTests(ITestOutputHelper output)
    {
        _output = output;
    }

    // ---------------- Grid diff (Host) ----------------

    [Fact]
    public void FindDirtyRects_IdenticalFrames_ReturnsNothing()
    {
        byte[] a = Pixels(256, 128);
        byte[] b = (byte[])a.Clone();

        var rects = DirtyRectEncoder.FindDirtyRects(a, b, 256, 128, 3, 64, out int dirty);

        Assert.Empty(rects);
        Assert.Equal(0, dirty);
    }

    [Fact]
    public void FindDirtyRects_OnePixel_MarksOnlyItsTile()
    {
        byte[] a = Pixels(256, 192);
        byte[] b = (byte[])a.Clone();
        Touch(b, 256, x: 100, y: 70); // ô (1, 1)

        var rects = DirtyRectEncoder.FindDirtyRects(a, b, 256, 192, 3, 64, out int dirty);

        Assert.Equal(1, dirty);
        Assert.Equal(new[] { new Rectangle(64, 64, 64, 64) }, rects);
    }

    [Fact]
    public void FindDirtyRects_AdjacentTiles_MergedHorizontallyThenVertically()
    {
        byte[] a = Pixels(320, 256);
        byte[] b = (byte[])a.Clone();
        // Khối 2×2 ô: (1,1) (2,1) (1,2) (2,2) → 1 hình chữ nhật 128×128.
        Touch(b, 320, 70, 70);
        Touch(b, 320, 150, 70);
        Touch(b, 320, 70, 150);
        Touch(b, 320, 150, 150);
        // Ô lẻ (4,0) → hình riêng.
        Touch(b, 320, 300, 10);

        var rects = DirtyRectEncoder.FindDirtyRects(a, b, 320, 256, 3, 64, out int dirty);

        Assert.Equal(5, dirty);
        Assert.Contains(new Rectangle(64, 64, 128, 128), rects);
        Assert.Contains(new Rectangle(256, 0, 64, 64), rects);
        Assert.Equal(2, rects.Count);
    }

    [Fact]
    public void FindDirtyRects_EdgeTiles_AreClippedToFrame()
    {
        byte[] a = Pixels(100, 70);
        byte[] b = (byte[])a.Clone();
        Touch(b, 100, 99, 69);

        var rects = DirtyRectEncoder.FindDirtyRects(a, b, 100, 70, 3, 64, out _);

        Assert.Equal(new[] { new Rectangle(64, 64, 36, 6) }, rects);
    }

    [Fact]
    public void FindDirtyRects_TileSize128_UsesBiggerCells()
    {
        byte[] a = Pixels(256, 256);
        byte[] b = (byte[])a.Clone();
        Touch(b, 256, 130, 5);

        var rects = DirtyRectEncoder.FindDirtyRects(a, b, 256, 256, 3, 128, out int dirty);

        Assert.Equal(1, dirty);
        Assert.Equal(new[] { new Rectangle(128, 0, 128, 128) }, rects);
    }

    // ---------------- Encoder (Host) ----------------

    [Fact]
    public void Encoder_FirstFrameFull_ThenNothing_ThenPartsForSmallChange()
    {
        var encoder = new DirtyRectEncoder();
        using Bitmap first = Scene(640, 360, squareX: -1);
        using Bitmap second = Scene(640, 360, squareX: 200);

        EncodedFrameUpdate full = encoder.Encode(first, Exact, forceFull: false);
        EncodedFrameUpdate same = encoder.Encode(first, Exact, forceFull: false);
        EncodedFrameUpdate parts = encoder.Encode(second, Exact, forceFull: false);

        Assert.True(full.IsFullFrame);
        Assert.Equal(MessageType.Frame, Assert.Single(full.Messages).Type);
        Assert.Empty(same.Messages);
        Assert.False(parts.IsFullFrame);
        Assert.All(parts.Messages, m => Assert.Equal(MessageType.FramePart, m.Type));

        // Ô vuông 40×40 tại (200,160) nằm trong ô (3,2) và (3,3)... → header phải bao trọn ô vuông.
        foreach (ProtocolMessage part in parts.Messages)
        {
            var (x, y, w, h) = ReadHeader(part.Payload);
            Assert.Equal(0, x % 64);
            Assert.Equal(0, y % 64);
            BitmapSource tile = JpegFrameDecoder.Decode(part.Payload[16..]);
            Assert.Equal(w, tile.PixelWidth);
            Assert.Equal(h, tile.PixelHeight);
        }

        Assert.True(parts.PayloadBytes < full.PayloadBytes / 2);
    }

    [Fact]
    public void Encoder_LargeChange_ForceFull_OrScaleChange_SendsFullFrame()
    {
        var encoder = new DirtyRectEncoder();
        using Bitmap a = Scene(640, 360, squareX: -1);
        using Bitmap b = Solid(640, 360, Color.DarkOrange);

        encoder.Encode(a, Exact, forceFull: false);
        Assert.True(encoder.Encode(b, Exact, forceFull: false).IsFullFrame);   // đổi > 50% diện tích
        Assert.True(encoder.Encode(b, Exact, forceFull: true).IsFullFrame);    // định kỳ / đổi chất lượng

        EncodedFrameUpdate rescaled = encoder.Encode(b, new StreamQuality(0.6f, 0.5f, 12), forceFull: false);
        Assert.True(rescaled.IsFullFrame);
        BitmapSource decoded = JpegFrameDecoder.Decode(rescaled.Messages[0].Payload);
        Assert.Equal(320, decoded.PixelWidth);
        Assert.Equal(180, decoded.PixelHeight);
    }

    [Fact]
    public void Encoder_DraggingSmallWindow_SavesAtLeast50PercentBandwidth()
    {
        // Tiêu chí US27: kéo cửa sổ nhỏ qua lại → KB/s giảm ≥ 50% so với gửi cả khung (US21).
        var dirtyEncoder = new DirtyRectEncoder();
        var fullEncoder = new DirtyRectEncoder();
        var medium = new StreamQuality(0.6f, 0.7f, 12);
        long dirtyBytes = 0;
        long fullBytes = 0;

        for (int i = 0; i < 20; i++)
        {
            using Bitmap frame = Scene(1920, 1080, squareX: 300 + i * 25, squareSize: 260, textured: true);
            dirtyBytes += dirtyEncoder.Encode(frame, medium, forceFull: false).PayloadBytes;
            fullBytes += fullEncoder.Encode(frame, medium, forceFull: true).PayloadBytes;
        }

        double saving = 1 - (double)dirtyBytes / fullBytes;
        _output.WriteLine($"20 khung 1920x1080 → 1344x756: full {fullBytes / 1024.0:0} KB, dirty rect {dirtyBytes / 1024.0:0} KB, giảm {saving:P0}");
        Assert.True(saving >= 0.5, $"Chỉ giảm {saving:P0}");
    }

    [Fact]
    public void BuildFramePartPayload_WritesBigEndianHeader()
    {
        byte[] payload = DirtyRectEncoder.BuildFramePartPayload(new Rectangle(128, 64, 64, 32), new byte[] { 0xFF, 0xD8 });

        Assert.Equal(18, payload.Length);
        Assert.Equal(new byte[] { 0, 0, 0, 128, 0, 0, 0, 64, 0, 0, 0, 64, 0, 0, 0, 32, 0xFF, 0xD8 }, payload);
    }

    // ---------------- Compositor (Controller) ----------------

    [Fact]
    public void Compositor_PartIsPaintedOverFullFrame()
    {
        var compositor = new DirtyRectCompositor();
        Assert.True(compositor.ApplyFullFrame(Jpeg(Solid(256, 128, Color.Blue))));
        Assert.True(compositor.ApplyPart(Part(new Rectangle(64, 64, 64, 64), Solid(64, 64, Color.Red))));

        BitmapSource current = compositor.Current!;
        Assert.True(current.IsFrozen);
        Assert.Equal(256, current.PixelWidth);
        AssertColor(current, 90, 90, Color.Red);
        AssertColor(current, 10, 10, Color.Blue);
        AssertColor(current, 200, 100, Color.Blue);
    }

    [Fact]
    public void Compositor_RejectsInvalidParts()
    {
        var compositor = new DirtyRectCompositor();
        byte[] tile = Part(new Rectangle(0, 0, 64, 64), Solid(64, 64, Color.Red));
        Assert.False(compositor.ApplyPart(tile)); // chưa có khung nền

        compositor.ApplyFullFrame(Jpeg(Solid(128, 64, Color.Blue)));
        Assert.False(compositor.ApplyPart(Part(new Rectangle(100, 0, 64, 64), Solid(64, 64, Color.Red)))); // tràn mép phải
        Assert.False(compositor.ApplyPart(Part(new Rectangle(0, 0, 32, 32), Solid(64, 64, Color.Red))));    // sai kích thước
        Assert.False(compositor.ApplyPart(new byte[10]));                                                   // thiếu header
        byte[] negative = (byte[])tile.Clone();
        BinaryPrimitives.WriteInt32BigEndian(negative.AsSpan(0, 4), -1);
        Assert.False(compositor.ApplyPart(negative));
        byte[] garbage = Part(new Rectangle(0, 0, 64, 64), Solid(64, 64, Color.Red));
        garbage.AsSpan(16).Fill(0x11);
        Assert.False(compositor.ApplyPart(garbage));

        AssertColor(compositor.Current!, 10, 10, Color.Blue);
    }

    [Fact]
    public void Compositor_NewFullFrameReplacesComposite()
    {
        var compositor = new DirtyRectCompositor();
        compositor.ApplyFullFrame(Jpeg(Solid(128, 64, Color.Blue)));
        compositor.ApplyPart(Part(new Rectangle(0, 0, 64, 64), Solid(64, 64, Color.Red)));
        compositor.ApplyFullFrame(Jpeg(Solid(64, 32, Color.Green)));

        Assert.Equal(64, compositor.Current!.PixelWidth);
        AssertColor(compositor.Current, 10, 10, Color.Green);
    }

    // ---------------- SET_QUALITY ----------------

    [Fact]
    public void Presets_MatchBacklog_AndRoundTripThroughHostParser()
    {
        Assert.Equal(new[] { "0.4|0.5|8", "0.6|0.7|12", "0.8|1|15" },
            StreamQualityPreset.All.Select(p => p.ToMessage().GetText()));

        foreach (StreamQualityPreset preset in StreamQualityPreset.All)
        {
            Assert.True(StreamQuality.TryParse(preset.ToMessage(), out StreamQuality parsed));
            Assert.Equal(preset.Quality, parsed.Quality, 3);
            Assert.Equal(preset.Scale, parsed.Scale, 3);
            Assert.Equal(preset.Fps, parsed.Fps);
        }

        Assert.Equal(StreamQualityPreset.Medium, StreamQualityPreset.FromIndex(-1));
    }

    [Theory]
    [InlineData("0.6|0.7")]
    [InlineData("0.6|0.7|12|0")]      // US28: số màn hình bắt đầu từ 1
    [InlineData("0.6|0.7|12|17")]     // US28: tối đa 16 màn
    [InlineData("0.6|0.7|12|1|2")]    // quá 4 trường
    [InlineData("0|0.7|12")]
    [InlineData("0.6|1.5|12")]
    [InlineData("0.6|0.7|0")]
    [InlineData("0.6|0.7|99")]
    [InlineData("-0.6|0.7|12")]
    [InlineData("0,6|0.7|12")]
    [InlineData("abc")]
    [InlineData("")]
    public void StreamQuality_RejectsMalformedPayload(string payload)
    {
        Assert.False(StreamQuality.TryParse(payload, out _));
    }

    // ---------------- Đầu-cuối: VideoStreamServer → FrameReceiver ----------------

    [Fact]
    public async Task EndToEnd_MovingSquare_SendsFrameParts_AndLeavesNoTrail()
    {
        string token = PasswordHelper.GenerateSessionToken();
        int step = 0;
        Bitmap Source()
        {
            int i = Math.Min(Interlocked.Increment(ref step), 12);
            return Scene(640, 360, squareX: 40 + i * 30);
        }

        await using var server = VideoStreamServer.CreateWithBitmapSource(
            new TcpTransportFactory(), Source, IPAddress.Loopback, port: 0, targetFps: 20, sampleStep: 4);
        server.SetQuality(Exact);
        server.SetSessionToken(token);
        await server.StartAsync();

        await using var receiver = new FrameReceiver(new TcpTransportFactory());
        BitmapSource? latest = null;
        receiver.FrameReady += f => Volatile.Write(ref latest, f);
        await receiver.StartAsync("127.0.0.1", server.LocalEndpoint.Port, token);

        await WaitUntilAsync(() => Volatile.Read(ref step) > 16 && receiver.FramePartsReceived > 0, TimeSpan.FromSeconds(8));
        await Task.Delay(400);

        _output.WriteLine($"FRAME {receiver.FramesReceived}, FRAME_PART {receiver.FramePartsReceived}, Host full {server.FullFramesSent}, part {server.FramePartsSent}");
        Assert.True(receiver.FramePartsReceived > 0);
        BitmapSource frame = Volatile.Read(ref latest)!;
        Assert.Equal(640, frame.PixelWidth);
        // Ô vuông dừng ở x = 40 + 12*30 = 400: chỗ cũ phải trở lại nền, chỗ mới là ô vuông.
        AssertColor(frame, 420, 180, Color.Red);
        AssertColor(frame, 100, 180, Color.SteelBlue);
        AssertColor(frame, 250, 180, Color.SteelBlue);
    }

    [Fact]
    public async Task EndToEnd_SetQuality_ChangesResolutionFromNextFrame()
    {
        string token = PasswordHelper.GenerateSessionToken();
        await using var server = VideoStreamServer.CreateWithBitmapSource(
            new TcpTransportFactory(), () => Scene(640, 360, squareX: -1), IPAddress.Loopback, port: 0, targetFps: 20);
        server.SetQuality(Exact);
        server.SetSessionToken(token);
        await server.StartAsync();

        await using var receiver = new FrameReceiver(new TcpTransportFactory());
        int lastWidth = 0;
        receiver.FrameReady += f => Volatile.Write(ref lastWidth, f.PixelWidth);
        await receiver.StartAsync("127.0.0.1", server.LocalEndpoint.Port, token);

        await WaitUntilAsync(() => Volatile.Read(ref lastWidth) == 640, TimeSpan.FromSeconds(5));
        Assert.True(StreamQuality.TryParse(StreamQualityPreset.Low.ToMessage(), out StreamQuality low));
        server.SetQuality(low);

        // Màn hình đứng yên nhưng đổi chất lượng vẫn phải gửi full FRAME mới (320×180).
        await WaitUntilAsync(() => Volatile.Read(ref lastWidth) == 320, TimeSpan.FromSeconds(5));
        Assert.Equal(320, Volatile.Read(ref lastWidth));
        Assert.Equal(8, server.TargetFps);
    }

    [Fact]
    public async Task EndToEnd_PeriodicFullFrame_SentEvenWhenScreenGoesStill()
    {
        string token = PasswordHelper.GenerateSessionToken();
        int step = 0;
        Bitmap Source()
        {
            int i = Math.Min(Interlocked.Increment(ref step), 6);
            return Scene(640, 360, squareX: 40 + i * 30);
        }

        await using var server = VideoStreamServer.CreateWithBitmapSource(
            new TcpTransportFactory(), Source, IPAddress.Loopback, port: 0, targetFps: 20, sampleStep: 4,
            fullFrameInterval: TimeSpan.FromMilliseconds(500));
        server.SetQuality(Exact);
        server.SetSessionToken(token);
        await server.StartAsync();

        await using var receiver = new FrameReceiver(new TcpTransportFactory());
        await receiver.StartAsync("127.0.0.1", server.LocalEndpoint.Port, token);

        await WaitUntilAsync(() => server.FullFramesSent >= 2 && server.FramePartsSent > 0, TimeSpan.FromSeconds(8));
        long fullAfterRefresh = server.FullFramesSent;
        await Task.Delay(1200);

        _output.WriteLine($"full {server.FullFramesSent}, part {server.FramePartsSent}, bỏ qua do đứng yên {server.FramesSkippedUnchanged}");
        Assert.True(fullAfterRefresh >= 2, "Không gửi full FRAME định kỳ sau FRAME_PART.");
        // Sau khi đã làm mới, màn hình đứng yên thì không gửi thêm (giữ KB/s ≈ 0 của US21).
        Assert.InRange(server.FullFramesSent - fullAfterRefresh, 0, 1);
        Assert.True(server.FramesSkippedUnchanged > 0);
    }

    // ---------------- Helpers ----------------

    private static byte[] Pixels(int width, int height) => Enumerable.Range(0, width * height * 3).Select(i => (byte)(i % 251)).ToArray();

    private static void Touch(byte[] pixels, int width, int x, int y) => pixels[(y * width + x) * 3] ^= 0xFF;

    private static Bitmap Solid(int width, int height, Color color)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(color);
        return bitmap;
    }

    /// <summary>Nền xanh + ô vuông đỏ tại <paramref name="squareX"/> (âm = không có ô vuông).</summary>
    private static Bitmap Scene(int width, int height, int squareX, int squareSize = 40, bool textured = false)
    {
        Bitmap bitmap = Solid(width, height, Color.SteelBlue);
        using var g = Graphics.FromImage(bitmap);
        if (textured)
        {
            using var font = new Font(FontFamily.GenericSansSerif, 14f);
            for (int y = 0; y < height; y += 40)
            {
                g.DrawString($"Dòng {y} RemoteDesktopMini — nội dung tĩnh của màn hình Host", font, Brushes.White, 10, y);
            }
        }

        if (squareX >= 0)
        {
            g.FillRectangle(Brushes.Red, squareX, height / 2 - squareSize / 2, squareSize, squareSize);
        }

        return bitmap;
    }

    private static byte[] Jpeg(Bitmap bitmap)
    {
        using (bitmap)
        {
            return ScreenCaptureService.EncodeJpegOnly(bitmap, 0.9f);
        }
    }

    private static byte[] Part(Rectangle rect, Bitmap tile) => DirtyRectEncoder.BuildFramePartPayload(rect, Jpeg(tile));

    private static (int X, int Y, int W, int H) ReadHeader(byte[] payload) => (
        BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(0, 4)),
        BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(4, 4)),
        BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(8, 4)),
        BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(12, 4)));

    /// <summary>So màu 1 điểm (sai số ±40 do nén JPEG).</summary>
    private static void AssertColor(BitmapSource source, int x, int y, Color expected)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
        byte[] pixel = new byte[4];
        converted.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), pixel, 4, 0);
        Assert.True(
            Math.Abs(pixel[2] - expected.R) <= 40 && Math.Abs(pixel[1] - expected.G) <= 40 && Math.Abs(pixel[0] - expected.B) <= 40,
            $"Điểm ({x},{y}) = RGB({pixel[2]},{pixel[1]},{pixel[0]}), mong đợi {expected.Name}");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline && !condition())
        {
            await Task.Delay(50);
        }
    }
}
