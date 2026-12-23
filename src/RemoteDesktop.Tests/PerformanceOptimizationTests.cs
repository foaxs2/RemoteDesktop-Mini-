using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Windows.Media.Imaging;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Controller.Rendering;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Security;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Capture;
using RemoteDesktop.Host.Server;

namespace RemoteDesktop.Tests;

/// <summary>
/// US21: kiểm thử NoDelay=true kênh 5000, drop khung cũ (LatestFrameSlot),
/// phát hiện khung không đổi (FrameChangeDetector) và bộ đếm FPS / KB/s (StreamMetricsTracker).
/// </summary>
public sealed class PerformanceOptimizationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "rdm-us21-" + Guid.NewGuid().ToString("N"));
    private readonly List<X509Certificate2> _certs = new();

    public PerformanceOptimizationTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        foreach (X509Certificate2 cert in _certs)
        {
            cert.Dispose();
        }

        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // ---------- 1. FrameChangeDetector ----------

    [Fact]
    public void FrameChangeDetector_FirstFrameAlwaysReturnsTrue()
    {
        var detector = new FrameChangeDetector(sampleStep: 16);
        using var frame = CreateSolidBitmap(64, 64, Color.SteelBlue);

        Assert.True(detector.HasChanged(frame));
    }

    [Fact]
    public void FrameChangeDetector_IdenticalFramesReturnFalse()
    {
        var detector = new FrameChangeDetector(sampleStep: 16);
        using var first = CreateSolidBitmap(128, 96, Color.SteelBlue);
        using var second = CreateSolidBitmap(128, 96, Color.SteelBlue);

        Assert.True(detector.HasChanged(first));
        Assert.False(detector.HasChanged(second));
        Assert.False(detector.HasChanged(second));
    }

    [Fact]
    public void FrameChangeDetector_SingleSampledPixelChangeReturnsTrue()
    {
        var detector = new FrameChangeDetector(sampleStep: 16);
        using var first = CreateSolidBitmap(64, 64, Color.Black);
        using var changed = CreateSolidBitmap(64, 64, Color.Black);
        changed.SetPixel(16, 32, Color.Lime);

        Assert.True(detector.HasChanged(first));
        Assert.True(detector.HasChanged(changed));
        Assert.False(detector.HasChanged(changed));
    }

    [Fact]
    public void FrameChangeDetector_ResolutionChangeAlwaysReturnsTrue()
    {
        var detector = new FrameChangeDetector(sampleStep: 16);
        using var small = CreateSolidBitmap(64, 64, Color.Navy);
        using var wider = CreateSolidBitmap(80, 64, Color.Navy);
        using var taller = CreateSolidBitmap(80, 80, Color.Navy);

        Assert.True(detector.HasChanged(small));
        Assert.True(detector.HasChanged(wider));
        Assert.True(detector.HasChanged(taller));
        Assert.False(detector.HasChanged(taller));
    }

    [Fact]
    public void FrameChangeDetector_RawBytesAndReset_WorkAsExpected()
    {
        var detector = new FrameChangeDetector(sampleStep: 16);
        const int width = 32;
        const int height = 32;
        const int bpp = 3;
        int stride = width * bpp;
        byte[] buffer = new byte[height * stride];

        Assert.True(detector.HasChanged(buffer, width, height, stride, bpp));
        Assert.False(detector.HasChanged(buffer, width, height, stride, bpp));

        // Đổi 1 pixel tại (16, 16)
        buffer[16 * stride + 16 * bpp] = 255;
        Assert.True(detector.HasChanged(buffer, width, height, stride, bpp));
        Assert.False(detector.HasChanged(buffer, width, height, stride, bpp));

        detector.Reset();
        Assert.True(detector.HasChanged(buffer, width, height, stride, bpp));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-8)]
    public void FrameChangeDetector_InvalidSampleStep_Throws(int step)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FrameChangeDetector(step));
    }

    // ---------- 2. LatestFrameSlot (DropOldest) ----------

    [Fact]
    public void LatestFrameSlot_Write10FramesWithoutReading_ReadsFrame10AndDrops9()
    {
        var dropped = new List<int>();
        using var slot = new LatestFrameSlot<int>(dropped.Add, disposeDropped: false);

        for (int i = 1; i <= 10; i++)
        {
            Assert.True(slot.Publish(i));
        }

        Assert.Equal(9, slot.DroppedCount);
        Assert.Equal(Enumerable.Range(1, 9), dropped);
        Assert.True(slot.TryTakeLatest(out int latest));
        Assert.Equal(10, latest);
        Assert.False(slot.TryTakeLatest(out _));
    }

    [Fact]
    public void LatestFrameSlot_DisposesDroppedAndLeftoverResources()
    {
        var items = Enumerable.Range(1, 12).Select(i => new TrackedDisposable(i)).ToArray();
        using (var slot = new LatestFrameSlot<TrackedDisposable>())
        {
            for (int i = 0; i < 10; i++)
            {
                Assert.True(slot.Publish(items[i]));
            }

            // 9 khung cũ đã bị bỏ và Dispose ngay; khung thứ 10 còn lại chưa Dispose.
            for (int i = 0; i < 9; i++)
            {
                Assert.True(items[i].Disposed);
            }

            Assert.False(items[9].Disposed);
            Assert.True(slot.TryTakeLatest(out TrackedDisposable? read));
            Assert.Same(items[9], read);
            Assert.False(items[9].Disposed);

            // Ghi khung thứ 11 mà không đọc → sẽ bị Dispose khi slot.Dispose().
            Assert.True(slot.Publish(items[10]));
            Assert.False(items[10].Disposed);
        }

        Assert.True(items[10].Disposed);

        // Publish sau Dispose phải trả false và giải phóng ngay item bị từ chối.
        using var closedSlot = new LatestFrameSlot<TrackedDisposable>();
        closedSlot.Dispose();
        Assert.False(closedSlot.Publish(items[11]));
        Assert.True(items[11].Disposed);
    }

    [Fact]
    public async Task LatestFrameSlot_ReadAsync_DeliversLatestPublishedItem()
    {
        using var slot = new LatestFrameSlot<string>();
        slot.Publish("old-1");
        slot.Publish("old-2");
        slot.Publish("latest-3");

        string value = await slot.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("latest-3", value);
        Assert.Equal(2, slot.DroppedCount);
    }

    // ---------- 3. StreamMetricsTracker ----------

    [Fact]
    public void StreamMetricsTracker_CalculatesAccurateFpsAndKilobytesPerSecond()
    {
        var time = new ManualTimeProvider();
        var tracker = new StreamMetricsTracker(time);

        for (int i = 0; i < 10; i++)
        {
            tracker.Record(frames: 1, bytes: 50 * 1024);
            if (i < 9)
            {
                time.Advance(TimeSpan.FromMilliseconds(100));
            }
        }

        // Tại t = 950 ms: toàn bộ 10 khung (500 KB) nằm trong cửa sổ 1 giây.
        time.Advance(TimeSpan.FromMilliseconds(50));
        StreamMetricsSnapshot active = tracker.GetSnapshot();
        Assert.Equal(10, active.Fps);
        Assert.Equal(500.0, active.KilobytesPerSecond, precision: 3);

        // Không có khung mới thêm quá 1 giây → tự giảm về 0 FPS và 0.0 KB/s.
        time.Advance(TimeSpan.FromSeconds(1));
        StreamMetricsSnapshot idle = tracker.GetSnapshot();
        Assert.Equal(0, idle.Fps);
        Assert.Equal(0.0, idle.KilobytesPerSecond, precision: 3);
    }

    [Fact]
    public void StreamMetricsTracker_SlidingWindowBoundary_EvictsOnlyExpiredSamples()
    {
        var time = new ManualTimeProvider();
        var tracker = new StreamMetricsTracker(time);

        // t = 0 ms: 4 khung, mỗi khung 10 KB
        for (int i = 0; i < 4; i++)
        {
            tracker.Record(frames: 1, bytes: 10 * 1024);
        }

        // t = 600 ms: 6 khung, mỗi khung 20 KB
        time.Advance(TimeSpan.FromMilliseconds(600));
        for (int i = 0; i < 6; i++)
        {
            tracker.Record(frames: 1, bytes: 20 * 1024);
        }

        time.Advance(TimeSpan.FromMilliseconds(300)); // t = 900 ms
        StreamMetricsSnapshot at900 = tracker.GetSnapshot();
        Assert.Equal(10, at900.Fps);
        Assert.Equal(160.0, at900.KilobytesPerSecond, precision: 3);

        // t = 1000 ms: 4 khung ở t=0 hết hạn, còn lại 6 khung ở t=600 ms
        time.Advance(TimeSpan.FromMilliseconds(100));
        StreamMetricsSnapshot at1000 = tracker.GetSnapshot();
        Assert.Equal(6, at1000.Fps);
        Assert.Equal(120.0, at1000.KilobytesPerSecond, precision: 3);

        // t = 1600 ms: 6 khung ở t=600 ms cũng hết hạn
        time.Advance(TimeSpan.FromMilliseconds(600));
        StreamMetricsSnapshot at1600 = tracker.GetSnapshot();
        Assert.Equal(0, at1600.Fps);
        Assert.Equal(0.0, at1600.KilobytesPerSecond, precision: 3);
    }

    [Fact]
    public async Task StreamMetricsTracker_ConcurrentUpdates_RemainConsistent()
    {
        var time = new ManualTimeProvider();
        var tracker = new StreamMetricsTracker(time);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(workerIndex => Task.Run(() =>
        {
            _ = workerIndex;
            for (int i = 0; i < 250; i++)
            {
                tracker.RecordBytes(1024);
                tracker.RecordFrame();
                _ = tracker.GetSnapshot();
            }
        })));

        StreamMetricsSnapshot snapshot = tracker.GetSnapshot();
        Assert.Equal(2000, snapshot.Fps);
        Assert.Equal(2000.0, snapshot.KilobytesPerSecond, precision: 3);
    }

    // ---------- 4. NoDelay = true trên kênh điều khiển 5000 ----------

    [Fact]
    public async Task TcpTransportFactory_ConnectAsync_HonorsNoDelayFlag()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var factory = new TcpTransportFactory();

        Task<TcpClient> accept1 = listener.AcceptTcpClientAsync();
        await using Stream noDelayStream = await factory.ConnectAsync("127.0.0.1", port, noDelay: true);
        using TcpClient server1 = await accept1;
        Assert.True(Assert.IsType<NetworkStream>(noDelayStream).Socket.NoDelay);

        Task<TcpClient> accept2 = listener.AcceptTcpClientAsync();
        await using Stream delayedStream = await factory.ConnectAsync("127.0.0.1", port, noDelay: false);
        using TcpClient server2 = await accept2;
        Assert.False(Assert.IsType<NetworkStream>(delayedStream).Socket.NoDelay);
    }

    [Fact]
    public async Task ControlChannel_HostServerAndControllerClient_BothEnableNoDelay_TcpAndTls()
    {
        await VerifyControlChannelNoDelayAsync(useTls: false);
        await VerifyControlChannelNoDelayAsync(useTls: true);
    }

    private async Task VerifyControlChannelNoDelayAsync(bool useTls)
    {
        ITransportFactory hostInner;
        ITransportFactory clientInner;
        if (useTls)
        {
            X509Certificate2 cert = SelfSignedCertGenerator.LoadOrCreate(
                Path.Combine(_tempDir, $"cert-{Guid.NewGuid():N}.pfx"));
            _certs.Add(cert);
            var knownHosts = new KnownHostsStore(Path.Combine(_tempDir, $"known-{Guid.NewGuid():N}.json"));
            knownHosts.Trust("127.0.0.1", SelfSignedCertGenerator.GetSha256Fingerprint(cert));
            hostInner = new TlsTransportFactory(serverCertificate: cert);
            clientInner = new TlsTransportFactory(knownHosts: knownHosts);
        }
        else
        {
            hostInner = new TcpTransportFactory();
            clientInner = new TcpTransportFactory();
        }

        var hostSpy = new NoDelayInspectingTransportFactory(hostInner);
        var clientSpy = new NoDelayInspectingTransportFactory(clientInner);

        var sessionHandler = new ControlSessionHandler("A7K9Q2", (_, _) => Task.FromResult(true));
        await using var host = new HostServer(hostSpy, sessionHandler, IPAddress.Loopback, port: 0);
        await host.StartAsync();

        await using var controller = new ControllerClient(clientSpy);
        await controller.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        await controller.AuthenticateAsync("A7K9Q2");

        Assert.Contains(true, clientSpy.RequestedNoDelayFlags);
        Assert.All(clientSpy.RequestedNoDelayFlags, flag => Assert.True(flag));
        Assert.All(clientSpy.ObservedClientSocketNoDelay, flag => Assert.True(flag));
        Assert.NotEmpty(hostSpy.ObservedServerSocketNoDelay);
        Assert.All(hostSpy.ObservedServerSocketNoDelay, flag => Assert.True(flag));
    }

    // ---------- 5. Tích hợp VideoStreamServer & FrameReceiver ----------

    [Fact]
    public async Task VideoStreamServer_StaticBitmap_SkipsUnchangedAndResumesOnPixelChange()
    {
        string token = PasswordHelper.GenerateSessionToken();
        int colorFlag = 0;

        Bitmap NextBitmap()
        {
            var bmp = CreateSolidBitmap(64, 64, Color.SteelBlue);
            if (Volatile.Read(ref colorFlag) != 0)
            {
                bmp.SetPixel(16, 16, Color.OrangeRed);
            }

            return bmp;
        }

        await using var server = VideoStreamServer.CreateWithBitmapSource(
            new TcpTransportFactory(),
            NextBitmap,
            IPAddress.Loopback,
            port: 0,
            targetFps: 25,
            sampleStep: 16);
        server.SetSessionToken(token);
        await server.StartAsync();

        await using var receiver = new FrameReceiver(new TcpTransportFactory());
        int decodedCount = 0;
        var firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.FrameReady += _ =>
        {
            int count = Interlocked.Increment(ref decodedCount);
            if (count == 1)
            {
                firstFrame.TrySetResult();
            }
            else if (count == 2)
            {
                secondFrame.TrySetResult();
            }
        };

        await receiver.StartAsync("127.0.0.1", server.LocalEndpoint.Port, token);
        await firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Đợi server kiểm tra thêm nhiều khung giống hệt nhau: phải bỏ qua, không gửi thêm FRAME.
        await WaitUntilAsync(() => server.FramesSkippedUnchanged >= 4, TimeSpan.FromSeconds(3));
        Assert.Equal(1, server.FramesSent);
        Assert.Equal(1, Volatile.Read(ref decodedCount));

        // Đổi 1 pixel tại điểm lấy mẫu (16, 16) → server phải nén và gửi ngay khung thứ 2.
        Volatile.Write(ref colorFlag, 1);
        await secondFrame.Task.WaitAsync(TimeSpan.FromSeconds(3));

        await WaitUntilAsync(() => server.FramesSkippedUnchanged >= 6, TimeSpan.FromSeconds(3));
        Assert.Equal(2, server.FramesSent);
    }

    [Fact]
    public async Task VideoStreamServer_SlowNetwork_DropsOldFramesAndDisposesBitmaps()
    {
        string token = PasswordHelper.GenerateSessionToken();
        int seq = 0;
        var createdBitmaps = new ConcurrentBag<Bitmap>();

        Bitmap NextChangingBitmap()
        {
            int current = Interlocked.Increment(ref seq);
            var bmp = CreateSolidBitmap(64, 64, Color.FromArgb((current * 17) % 255, (current * 31) % 255, 120));
            createdBitmaps.Add(bmp);
            return bmp;
        }

        var firstWriteDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecondWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowTransport = new SlowFrameWriteTransportFactory(firstWriteDone, releaseSecondWrite.Task);

        await using var server = VideoStreamServer.CreateWithBitmapSource(
            slowTransport,
            NextChangingBitmap,
            IPAddress.Loopback,
            port: 0,
            targetFps: 40,
            sampleStep: 16);
        server.SetSessionToken(token);
        await server.StartAsync();

        await using var receiver = new FrameReceiver(new TcpTransportFactory());
        int receivedFrames = 0;
        receiver.FrameReady += _ => Interlocked.Increment(ref receivedFrames);
        await receiver.StartAsync("127.0.0.1", server.LocalEndpoint.Port, token);

        await firstWriteDone.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await WaitUntilAsync(() => server.FramesDroppedOldest >= 3, TimeSpan.FromSeconds(3));

        long droppedBeforeRelease = server.FramesDroppedOldest;
        Assert.True(droppedBeforeRelease >= 3);
        Assert.Equal(1, server.FramesSent);

        releaseSecondWrite.TrySetResult();
        await WaitUntilAsync(() => server.FramesSent >= 2 && Volatile.Read(ref receivedFrames) >= 2, TimeSpan.FromSeconds(3));

        await receiver.DisposeAsync();
        await server.DisposeAsync();

        Assert.NotEmpty(createdBitmaps);
        foreach (Bitmap bmp in createdBitmaps)
        {
            Assert.Throws<ArgumentException>(() => _ = bmp.Width);
        }
    }

    [Fact]
    public async Task FrameReceiver_SlowDecoder_DropsIntermediateFramesAndRendersLatest()
    {
        string token = PasswordHelper.GenerateSessionToken();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var decoderEnteredFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseFirstDecode = new ManualResetEventSlim(false);
        int decodeCalls = 0;

        BitmapSource SlowDecoder(byte[] payload)
        {
            int call = Interlocked.Increment(ref decodeCalls);
            if (call == 1)
            {
                decoderEnteredFirst.TrySetResult();
                releaseFirstDecode.Wait();
            }

            return JpegFrameDecoder.Decode(payload);
        }

        await using var receiver = new FrameReceiver(new TcpTransportFactory(), SlowDecoder);
        var readyFrames = new ConcurrentQueue<BitmapSource>();
        receiver.FrameReady += readyFrames.Enqueue;

        try
        {
            Task<TcpClient> acceptTask = listener.AcceptTcpClientAsync();
            await receiver.StartAsync("127.0.0.1", port, token);
            using TcpClient serverClient = await acceptTask.WaitAsync(TimeSpan.FromSeconds(3));
            using var serverIo = new MessageIO(serverClient.GetStream(), leaveOpen: false);

            ProtocolMessage? auth = await serverIo.ReadAsync(isAuthenticated: false);
            Assert.NotNull(auth);
            Assert.Equal(MessageType.ChannelAuth, auth!.Type);
            Assert.Equal(token, auth.GetText());

            // Gửi khung #1 (đỏ sẫm) và đợi decoder giữ chân tại khung #1.
            await serverIo.WriteAsync(new ProtocolMessage(MessageType.Frame, CreateSolidJpeg(32, 32, Color.FromArgb(20, 0, 0))));
            await decoderEnteredFirst.Task.WaitAsync(TimeSpan.FromSeconds(3));

            // Đẩy liên tiếp khung #2..#10 trong lúc decoder đang bận với khung #1.
            for (int i = 2; i <= 10; i++)
            {
                byte red = (byte)(i * 20);
                await serverIo.WriteAsync(new ProtocolMessage(MessageType.Frame, CreateSolidJpeg(32, 32, Color.FromArgb(red, 0, 0))));
            }

            await WaitUntilAsync(() => receiver.FramesReceived == 10, TimeSpan.FromSeconds(3));
            releaseFirstDecode.Set();

            // Đóng kênh từ Host sau khi đã đẩy đủ 10 khung để receiver giải mã nốt khung mới nhất (#10).
            serverClient.Client.Shutdown(SocketShutdown.Send);
            await WaitUntilAsync(() => !receiver.IsRunning, TimeSpan.FromSeconds(3));

            Assert.Equal(10, receiver.FramesReceived);
            Assert.True(receiver.DroppedFrames >= 8, $"Kỳ vọng drop >= 8 khung trung gian nhưng chỉ drop {receiver.DroppedFrames}.");

            BitmapSource? lastFrame = readyFrames.LastOrDefault();
            Assert.NotNull(lastFrame);
            Assert.True(GetCenterRedChannel(lastFrame!) >= 185, "Khung cuối cùng hiển thị phải là khung #10 (màu đỏ ~200).");
        }
        finally
        {
            releaseFirstDecode.Set();
        }
    }

    [Fact]
    public async Task FrameReceiver_IdleStream_MetricsDecayToZero()
    {
        string token = PasswordHelper.GenerateSessionToken();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        await using var receiver = new FrameReceiver(
            new TcpTransportFactory(),
            decoder: null,
            TimeProvider.System,
            metricsInterval: TimeSpan.FromMilliseconds(100));

        var metricsHistory = new ConcurrentQueue<StreamMetricsSnapshot>();
        int decoded = 0;
        receiver.FrameReady += _ => Interlocked.Increment(ref decoded);
        receiver.MetricsUpdated += metricsHistory.Enqueue;

        Task<TcpClient> acceptTask = listener.AcceptTcpClientAsync();
        await receiver.StartAsync("127.0.0.1", port, token);
        using TcpClient serverClient = await acceptTask.WaitAsync(TimeSpan.FromSeconds(3));
        using var serverIo = new MessageIO(serverClient.GetStream(), leaveOpen: false);

        ProtocolMessage? auth = await serverIo.ReadAsync(isAuthenticated: false);
        Assert.Equal(MessageType.ChannelAuth, auth!.Type);

        byte[] jpeg = CreateSolidJpeg(64, 64, Color.Teal);
        await serverIo.WriteAsync(new ProtocolMessage(MessageType.Frame, jpeg));
        await WaitUntilAsync(() => Volatile.Read(ref decoded) >= 1, TimeSpan.FromSeconds(3));
        await serverIo.WriteAsync(new ProtocolMessage(MessageType.Frame, jpeg));
        await WaitUntilAsync(() => Volatile.Read(ref decoded) >= 2, TimeSpan.FromSeconds(3));

        await WaitUntilAsync(
            () => metricsHistory.Any(m => m.Fps >= 1 && m.KilobytesPerSecond > 0),
            TimeSpan.FromSeconds(3));

        // Xóa lịch sử cũ để không nhận nhầm bản ghi (0, 0) phát ra trước khi khung hình đến.
        while (metricsHistory.TryDequeue(out _)) { }

        // Giữ kết nối mở nhưng không gửi thêm khung nào → quá 1 giây FPS & KB/s phải tự về 0 qua MetricsUpdated.
        await WaitUntilAsync(
            () => metricsHistory.Any(m => m.Fps == 0 && m.KilobytesPerSecond == 0.0),
            TimeSpan.FromSeconds(5));

        Assert.Equal(new StreamMetricsSnapshot(0, 0.0), receiver.GetMetricsSnapshot());
    }

    // ---------- Helpers ----------

    private static Bitmap CreateSolidBitmap(int width, int height, Color color)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(color);
        return bmp;
    }

    private static byte[] CreateSolidJpeg(int width, int height, Color color)
    {
        using var bmp = CreateSolidBitmap(width, height, color);
        return ScreenCaptureService.EncodeScaledJpeg(bmp, 0.9f, 1.0f);
    }

    private static byte GetCenterRedChannel(BitmapSource bitmap)
    {
        int stride = (bitmap.PixelWidth * bitmap.Format.BitsPerPixel + 7) / 8;
        byte[] pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        int cx = bitmap.PixelWidth / 2;
        int cy = bitmap.PixelHeight / 2;
        int offset = cy * stride + cx * (bitmap.Format.BitsPerPixel / 8);
        return pixels[offset + 2]; // Bgra32 / Bgr24: R nằm ở byte +2
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException($"Điều kiện kiểm thử không đạt trong {timeout.TotalSeconds:0.#} giây.");
            }

            await Task.Delay(20);
        }
    }

    private sealed class TrackedDisposable(int id) : IDisposable
    {
        public int Id { get; } = id;
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public void Advance(TimeSpan delta) => Interlocked.Add(ref _ticks, delta.Ticks);
    }

    private sealed class NoDelayInspectingTransportFactory(ITransportFactory inner) : ITransportFactory
    {
        public ConcurrentQueue<bool> RequestedNoDelayFlags { get; } = new();
        public ConcurrentQueue<bool> ObservedClientSocketNoDelay { get; } = new();
        public ConcurrentQueue<bool> ObservedServerSocketNoDelay { get; } = new();

        public async Task<Stream> ConnectAsync(
            string host,
            int port,
            bool noDelay = false,
            CancellationToken cancellationToken = default)
        {
            RequestedNoDelayFlags.Enqueue(noDelay);
            var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = noDelay };
            try
            {
                await client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
                ObservedClientSocketNoDelay.Enqueue(client.NoDelay);
                return await inner.CreateClientStreamAsync(client, host, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        public Task<Stream> CreateClientStreamAsync(
            TcpClient client,
            string targetHost,
            CancellationToken cancellationToken = default)
        {
            ObservedClientSocketNoDelay.Enqueue(client.NoDelay);
            return inner.CreateClientStreamAsync(client, targetHost, cancellationToken);
        }

        public Task<Stream> CreateServerStreamAsync(
            TcpClient client,
            CancellationToken cancellationToken = default)
        {
            ObservedServerSocketNoDelay.Enqueue(client.NoDelay);
            return inner.CreateServerStreamAsync(client, cancellationToken);
        }
    }

    private sealed class SlowFrameWriteTransportFactory(
        TaskCompletionSource firstWriteDone,
        Task releaseSecondWrite) : ITransportFactory
    {
        private readonly TcpTransportFactory _inner = new();

        public Task<Stream> ConnectAsync(string host, int port, bool noDelay = false, CancellationToken cancellationToken = default) =>
            _inner.ConnectAsync(host, port, noDelay, cancellationToken);

        public Task<Stream> CreateClientStreamAsync(TcpClient client, string targetHost, CancellationToken cancellationToken = default) =>
            _inner.CreateClientStreamAsync(client, targetHost, cancellationToken);

        public async Task<Stream> CreateServerStreamAsync(TcpClient client, CancellationToken cancellationToken = default)
        {
            Stream innerStream = await _inner.CreateServerStreamAsync(client, cancellationToken).ConfigureAwait(false);
            return new GatedSlowWriteStream(innerStream, firstWriteDone, releaseSecondWrite);
        }
    }

    private sealed class GatedSlowWriteStream(
        Stream inner,
        TaskCompletionSource firstWriteDone,
        Task releaseSecondWrite) : Stream
    {
        private int _frameWrites;
        private int _pendingHeaderOnly;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            // MessageIO gọi WriteAsync cho header (8B) rồi WriteAsync cho payload (>8B).
            if (buffer.Length == ProtocolLimits.HeaderSize)
            {
                _pendingHeaderOnly = 1;
            }
            else if (Interlocked.Exchange(ref _pendingHeaderOnly, 0) == 1)
            {
                int frameNumber = Interlocked.Increment(ref _frameWrites);
                if (frameNumber == 2)
                {
                    await releaseSecondWrite.WaitAsync(cancellationToken).ConfigureAwait(false);
                }

                await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (frameNumber == 1)
                {
                    firstWriteDone.TrySetResult();
                }

                return;
            }

            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
