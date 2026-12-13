using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Sockets;
using System.Windows.Media.Imaging;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Controller.Rendering;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Security;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Capture;
using RemoteDesktop.Host.Server;
using Xunit.Abstractions;

namespace RemoteDesktop.Tests;

/// <summary>US09: kênh hình 5001 — CHANNEL_AUTH, stream FRAME ~10 FPS, giải mã phía Controller.</summary>
public class VideoStreamTests
{
    private static readonly byte[] SampleJpeg = CreateSampleJpeg(320, 180);
    private readonly ITestOutputHelper _output;

    public VideoStreamTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task ValidToken_ControllerReceivesDecodedFramesAtAbout10Fps()
    {
        string token = PasswordHelper.GenerateSessionToken();
        await using var server = await StartServerAsync(token);
        await using var receiver = new FrameReceiver(new TcpTransportFactory());

        int decoded = 0;
        BitmapSource? lastFrame = null;
        var fpsReports = new List<int>();
        receiver.FrameReady += frame =>
        {
            Interlocked.Increment(ref decoded);
            lastFrame = frame;
        };
        receiver.FpsUpdated += fps =>
        {
            lock (fpsReports)
            {
                fpsReports.Add(fps);
            }
        };

        await receiver.StartAsync("127.0.0.1", server.LocalEndpoint.Port, token);
        await Task.Delay(TimeSpan.FromSeconds(2.2));

        _output.WriteLine($"2.2 s: {decoded} khung, FPS báo cáo [{string.Join(", ", fpsReports)}]");
        Assert.InRange(decoded, 12, 30);
        Assert.NotNull(lastFrame);
        Assert.True(lastFrame!.IsFrozen);
        Assert.Equal(320, lastFrame.PixelWidth);
        Assert.Equal(180, lastFrame.PixelHeight);
        Assert.Contains(fpsReports, fps => fps is >= 8 and <= 12);
        Assert.True(server.IsStreaming);
        Assert.Equal(receiver.FramesReceived * SampleJpeg.Length, receiver.BytesReceived);
    }

    [Fact]
    public async Task WrongToken_HostClosesChannelWithoutSendingFrames()
    {
        await using var server = await StartServerAsync(PasswordHelper.GenerateSessionToken());
        await using var receiver = new FrameReceiver(new TcpTransportFactory());
        var disconnected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.Disconnected += reason => disconnected.TrySetResult(reason);

        await receiver.StartAsync("127.0.0.1", server.LocalEndpoint.Port, PasswordHelper.GenerateSessionToken());
        string reason = await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(0, receiver.FramesReceived);
        Assert.False(server.IsStreaming);
        Assert.Contains("kênh hình", reason);
    }

    [Fact]
    public async Task NoActiveSession_AnyTokenIsRejected()
    {
        await using var server = await StartServerAsync(sessionToken: null);

        ProtocolMessage? reply = await SendRawAndReadAsync(
            server.LocalEndpoint.Port,
            ProtocolMessage.FromText(MessageType.ChannelAuth, PasswordHelper.GenerateSessionToken()));

        Assert.Null(reply);
        Assert.False(server.IsStreaming);
    }

    [Fact]
    public async Task FirstMessageIsNotChannelAuth_HostClosesChannel()
    {
        string token = PasswordHelper.GenerateSessionToken();
        await using var server = await StartServerAsync(token);

        // Gửi đúng token nhưng sai loại gói (PING) → vẫn phải bị đóng.
        ProtocolMessage? reply = await SendRawAndReadAsync(
            server.LocalEndpoint.Port,
            ProtocolMessage.FromText(MessageType.Ping, token));

        Assert.Null(reply);
        Assert.False(server.IsStreaming);
    }

    [Fact]
    public async Task OversizedPreAuthHeader_HostClosesWithoutAllocating()
    {
        await using var server = await StartServerAsync(PasswordHelper.GenerateSessionToken());

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.LocalEndpoint.Port);
        NetworkStream stream = client.GetStream();
        // Header báo payload 2 GB, mã CHANNEL_AUTH: Host phải đóng ngay (giới hạn 1 KB trước xác thực).
        byte[] header = [0x7F, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, (byte)MessageType.ChannelAuth];
        await stream.WriteAsync(header);

        ProtocolMessage? reply = await ReadOrNullAsync(stream);
        Assert.Null(reply);
    }

    [Fact]
    public async Task SessionEnded_ActiveStreamIsClosed()
    {
        string token = PasswordHelper.GenerateSessionToken();
        await using var server = await StartServerAsync(token);
        await using var receiver = new FrameReceiver(new TcpTransportFactory());
        var firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.FrameReady += _ => firstFrame.TrySetResult();
        receiver.Disconnected += reason => disconnected.TrySetResult(reason);

        await receiver.StartAsync("127.0.0.1", server.LocalEndpoint.Port, token);
        await firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(3));

        server.SetSessionToken(null);

        await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(server.IsStreaming);
    }

    [Fact]
    public async Task NewAuthenticatedViewer_ReplacesPreviousStream()
    {
        string token = PasswordHelper.GenerateSessionToken();
        await using var server = await StartServerAsync(token);
        await using var first = new FrameReceiver(new TcpTransportFactory());
        await using var second = new FrameReceiver(new TcpTransportFactory());
        var firstClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Disconnected += _ => firstClosed.TrySetResult();
        second.FrameReady += _ => secondFrame.TrySetResult();

        await first.StartAsync("127.0.0.1", server.LocalEndpoint.Port, token);
        await Task.Delay(300);
        await second.StartAsync("127.0.0.1", server.LocalEndpoint.Port, token);

        await firstClosed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await secondFrame.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(server.IsStreaming);
    }

    [Fact]
    public async Task CorruptJpeg_IsSkippedWithoutStoppingStream()
    {
        string token = PasswordHelper.GenerateSessionToken();
        int sent = 0;
        byte[] FrameSource() => Interlocked.Increment(ref sent) % 2 == 0 ? [0xFF, 0xD8, 0x00, 0x01] : SampleJpeg;

        await using var server = new VideoStreamServer(
            new TcpTransportFactory(), FrameSource, IPAddress.Loopback, port: 0, targetFps: 20);
        server.SetSessionToken(token);
        await server.StartAsync();

        await using var receiver = new FrameReceiver(new TcpTransportFactory());
        int decoded = 0;
        receiver.FrameReady += _ => Interlocked.Increment(ref decoded);
        await receiver.StartAsync("127.0.0.1", server.LocalEndpoint.Port, token);

        // Chờ theo điều kiện (tối đa 5 s) thay vì cố định 800 ms: trên máy CI, lần giải mã WPF đầu tiên
        // của tiến trình test có thể mất gần 1 s nên chưa kịp có khung nào.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline &&
               !(Volatile.Read(ref decoded) > 0 && receiver.FramesReceived > Volatile.Read(ref decoded)))
        {
            await Task.Delay(50);
        }

        Assert.True(receiver.IsRunning);
        Assert.True(decoded > 0, "Không giải mã được khung JPEG hợp lệ nào trong 5 giây.");
        Assert.True(receiver.FramesReceived > decoded, "Khung JPEG hỏng không được bỏ qua.");
    }

    [Fact]
    public void JpegFrameDecoder_ReturnsFrozenBitmap_AndRejectsGarbage()
    {
        BitmapSource frame = JpegFrameDecoder.Decode(SampleJpeg);

        Assert.True(frame.IsFrozen);
        Assert.Equal(320, frame.PixelWidth);
        Assert.Equal(180, frame.PixelHeight);
        Assert.Throws<ArgumentException>(() => JpegFrameDecoder.Decode([]));
        Assert.ThrowsAny<Exception>(() => JpegFrameDecoder.Decode([1, 2, 3, 4]));
    }

    [Fact]
    public void JpegFrameDecoder_Decoding600Frames_DoesNotGrowManagedMemory()
    {
        byte[] fullHdJpeg = CreateSampleJpeg(1344, 756);
        for (int i = 0; i < 20; i++)
        {
            JpegFrameDecoder.Decode(fullHdJpeg);
        }

        long before = ForceGcAndMeasure();
        for (int i = 0; i < 600; i++)
        {
            JpegFrameDecoder.Decode(fullHdJpeg);
        }

        long after = ForceGcAndMeasure();
        _output.WriteLine($"Bộ nhớ managed: {before / 1024} KB -> {after / 1024} KB sau 600 khung 1344x756");
        Assert.InRange(after - before, long.MinValue, 20L * 1024 * 1024);
    }

    /// <summary>Luồng đầy đủ: AUTH trên 5000 → lấy token → CHANNEL_AUTH trên 5001 → nhận FRAME.</summary>
    [Fact]
    public async Task EndToEnd_AuthOnControlChannel_ThenStreamOnVideoChannel()
    {
        const string password = "A7K9Q2";
        var sessionHandler = new ControlSessionHandler(password, (_, _) => Task.FromResult(true));
        await using var host = new HostServer(new TcpTransportFactory(), sessionHandler, IPAddress.Loopback, port: 0);
        await host.StartAsync();
        await using var video = await StartServerAsync(sessionToken: null);

        await using var controller = new ControllerClient(new TcpTransportFactory());
        await controller.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        string token = await controller.AuthenticateAsync(password);

        // Phía Host: token AUTH_OK được chuyển cho kênh hình (bước nối dây trong App).
        video.SetSessionToken(token);

        await using var receiver = new FrameReceiver(new TcpTransportFactory());
        var frame = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.FrameReady += f => frame.TrySetResult(f);
        await receiver.StartAsync("127.0.0.1", video.LocalEndpoint.Port, controller.SessionToken!);

        BitmapSource first = await frame.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(320, first.PixelWidth);
    }

    private static async Task<VideoStreamServer> StartServerAsync(string? sessionToken)
    {
        var server = new VideoStreamServer(
            new TcpTransportFactory(), () => SampleJpeg, IPAddress.Loopback, port: 0, targetFps: 10);
        server.SetSessionToken(sessionToken);
        await server.StartAsync();
        return server;
    }

    private static async Task<ProtocolMessage?> SendRawAndReadAsync(int port, ProtocolMessage message)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        NetworkStream stream = client.GetStream();
        await MessageIO.WriteAsync(stream, message);
        return await ReadOrNullAsync(stream);
    }

    /// <summary>Đọc 1 gói; trả null nếu Host đã đóng kết nối (EOF hoặc reset).</summary>
    private static async Task<ProtocolMessage?> ReadOrNullAsync(Stream stream)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            return await MessageIO.ReadAsync(stream, isAuthenticated: true, timeout.Token);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static long ForceGcAndMeasure()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return GC.GetTotalMemory(forceFullCollection: true);
    }

    private static byte[] CreateSampleJpeg(int width, int height)
    {
        using var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.SteelBlue);
            g.FillRectangle(Brushes.White, width / 4, height / 4, width / 2, height / 2);
        }

        return ScreenCaptureService.EncodeScaledJpeg(bitmap, 0.6f, 1.0f);
    }
}
